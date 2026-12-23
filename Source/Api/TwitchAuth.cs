using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using UnityEngine;

namespace TwitchConnector
{
    /// <summary>
    /// Talks to Twitch's OAuth endpoints (id.twitch.tv) for the bot account: the device-code login, token
    /// validation and refresh. Every call blocks on the network, so it's only used from background threads.
    /// Tokens are never logged; error texts come from Twitch's responses.
    /// </summary>
    internal static class TwitchAuth
    {
        /// <summary>
        /// Client ID of the Twitch app this mod logs in through (a "Public" app at dev.twitch.tv/console,
        /// so no secret is involved). Empty: each user enters their own app's client ID in the settings.
        /// </summary>
        public const string BakedClientId = "7vz6e1xc4w04genh01j6wmgh1dnh4u";

        /// <summary>Read chat and post to it.</summary>
        public const string Scopes = "chat:read chat:edit"; // IRC: reading and posting chat
        // The announcements mode posts through Helix (TwitchHelix): chat messages and announcements.
        private const string HelixScopes = "user:write:chat moderator:manage:announcements";
        private const string AnnounceScope = "moderator:manage:announcements";

        /// <summary>The scopes a login asks for in a mode: the announcements mode also asks to post through Helix.</summary>
        public static string ScopesFor(ConnectionMode mode) =>
            mode == ConnectionMode.AuthenticatedWithAnnouncements ? Scopes + " " + HelixScopes : Scopes;

        private const string DeviceUrl = "https://id.twitch.tv/oauth2/device";
        private const string TokenUrl = "https://id.twitch.tv/oauth2/token";
        private const string ValidateUrl = "https://id.twitch.tv/oauth2/validate";
        private const string RevokeUrl = "https://id.twitch.tv/oauth2/revoke";

        public static string ClientId =>
            BakedClientId.Length > 0 ? BakedClientId : (TwitchConnectorMod.Settings?.clientId ?? "").Trim();

        static TwitchAuth()
        {
            // Older Mono defaults can leave TLS 1.2 off; Twitch requires it.
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
        }

        /// <summary>What a valid token says about itself.</summary>
        public class Account
        {
            public string login;
            public string userId;
            public string clientId;     // the app the token was made for, which Helix calls must name
            public bool canSendViaHelix; // has user:write:chat
            public bool canAnnounce;     // has moderator:manage:announcements
        }

        /// <summary>A token pair plus the account it belongs to.</summary>
        public class Tokens
        {
            public string access;
            public string refresh;
            public string login;
        }

        public class AuthException : Exception
        {
            public AuthException(string message) : base(message) { }
        }

        // ---- Twitch responses (JsonUtility maps public fields by name) ----
#pragma warning disable 0649 // fields are set by JsonUtility through reflection

        [Serializable]
        private class DeviceCodeResponse
        {
            public string device_code;
            public string user_code;
            public string verification_uri;
            public int expires_in;
            public int interval;
        }

        [Serializable]
        private class TokenResponse
        {
            public string access_token;
            public string refresh_token;
        }

        [Serializable]
        private class ValidateResponse
        {
            public string login;
            public string user_id;
            public string client_id;
            public string[] scopes;
        }

        [Serializable]
        private class ErrorResponse
        {
            public string message;
        }
#pragma warning restore 0649

        // ---- Validation and refresh ----

        /// <summary>
        /// The bot account if the token is valid and can read and post chat; null if Twitch says the
        /// token is invalid or expired. Throws <see cref="AuthException"/> when the token lacks the chat scopes
        /// (retrying won't help), and <see cref="IOException"/> or <see cref="WebException"/> for trouble worth
        /// retrying (network errors, Twitch outages, rate limits).
        /// </summary>
        public static Account Validate(string accessToken)
        {
            if (string.IsNullOrEmpty(accessToken))
                return null;
            int status = Request("GET", ValidateUrl, null, "OAuth " + accessToken, out string body);
            if (status == 401)
                return null;
            if (status != 200)
                throw new IOException(ErrorText(body, status));
            ValidateResponse response = JsonUtility.FromJson<ValidateResponse>(body);
            if (response.scopes == null || Array.IndexOf(response.scopes, "chat:read") < 0 || Array.IndexOf(response.scopes, "chat:edit") < 0)
                throw new AuthException("The token can't read and post chat (it needs the chat:read and chat:edit scopes).");
            return new Account
            {
                login = response.login,
                userId = response.user_id,
                clientId = response.client_id,
                canSendViaHelix = Array.IndexOf(response.scopes, "user:write:chat") >= 0,
                canAnnounce = Array.IndexOf(response.scopes, AnnounceScope) >= 0,
            };
        }

        /// <summary>
        /// New tokens (without the login) from a refresh token, or null if Twitch won't refresh it (log in again).
        /// Throws <see cref="IOException"/> or <see cref="WebException"/> for trouble worth retrying. Twitch
        /// refresh tokens of public apps are single-use: the caller must keep the new pair, even if a later
        /// step fails.
        /// </summary>
        public static Tokens Refresh(string refreshToken)
        {
            if (string.IsNullOrEmpty(refreshToken) || ClientId.Length == 0)
                return null;
            int status = Request("POST", TokenUrl,
                Form("client_id", ClientId, "grant_type", "refresh_token", "refresh_token", refreshToken), null, out string body);
            if (status == 400 || status == 401)
                return null; // invalid, used or revoked refresh token
            if (status != 200)
                throw new IOException(ErrorText(body, status));
            TokenResponse response = JsonUtility.FromJson<TokenResponse>(body);
            if (string.IsNullOrEmpty(response.access_token))
                throw new IOException("Twitch sent no access token.");
            return new Tokens { access = response.access_token, refresh = response.refresh_token };
        }

        /// <summary>
        /// Asks Twitch to revoke a token, on a background thread, so a logged-out token stops working. Best
        /// effort: errors are ignored (the token may already be invalid, or come from another app).
        /// </summary>
        public static void RevokeInBackground(string accessToken)
        {
            if (string.IsNullOrEmpty(accessToken) || ClientId.Length == 0)
                return;
            string clientId = ClientId;
            new Thread(() =>
            {
                try { Request("POST", RevokeUrl, Form("client_id", clientId, "token", accessToken), null, out _); }
                catch { /* best effort */ }
            }) { IsBackground = true, Name = "TwitchConnector revoke" }.Start();
        }

        // ---- Device-code login ----

        /// <summary>
        /// One device-code login, run on its own thread: asks Twitch for a code, then waits while the user
        /// approves it at twitch.tv/activate (logged in as the bot account). The settings window reads
        /// <see cref="UserCode"/>, <see cref="Status"/>, <see cref="Result"/> and <see cref="Error"/> each frame.
        /// </summary>
        public class DeviceLogin
        {
            public volatile string UserCode;
            public volatile string VerificationUri;
            public volatile string Status = "Asking Twitch for a code...";
            public volatile Tokens Result;
            public volatile string Error;
            private volatile bool cancelled;
            private string scopes;

            public bool Finished => Result != null || Error != null || cancelled;

            /// <summary>Starts a login asking for <paramref name="scopes"/> (<see cref="ScopesFor"/>).</summary>
            public static DeviceLogin Start(string scopes)
            {
                var login = new DeviceLogin { scopes = scopes };
                new Thread(login.Run) { IsBackground = true, Name = "TwitchConnector login" }.Start();
                return login;
            }

            public void Cancel() => cancelled = true;

            private void Run()
            {
                try
                {
                    if (ClientId.Length == 0)
                        throw new AuthException("Enter your Twitch app's client ID first.");
                    int status = Request("POST", DeviceUrl, Form("client_id", ClientId, "scopes", scopes), null, out string body);
                    if (status != 200)
                        throw new AuthException(ErrorText(body, status));
                    DeviceCodeResponse code = JsonUtility.FromJson<DeviceCodeResponse>(body);
                    UserCode = code.user_code;
                    VerificationUri = code.verification_uri;
                    Status = "Waiting for you to approve the code...";

                    int interval = Math.Max(1, code.interval);
                    DateTime expires = DateTime.UtcNow.AddSeconds(code.expires_in > 0 ? code.expires_in : 1800);
                    while (!cancelled)
                    {
                        Thread.Sleep(interval * 1000);
                        if (cancelled)
                            return;
                        if (DateTime.UtcNow > expires)
                            throw new AuthException("The code expired before it was approved. Try again.");
                        status = Request("POST", TokenUrl, Form("client_id", ClientId, "scopes", scopes, "device_code", code.device_code,
                            "grant_type", "urn:ietf:params:oauth:grant-type:device_code"), null, out body);
                        if (status == 200)
                        {
                            TokenResponse token = JsonUtility.FromJson<TokenResponse>(body);
                            Status = "Approved, checking the account...";
                            string account = Validate(token.access_token)?.login ?? throw new AuthException("Twitch returned a token that doesn't work.");
                            Result = new Tokens { access = token.access_token, refresh = token.refresh_token, login = account };
                            return;
                        }
                        string error = ErrorMessage(body);
                        if (error == "authorization_pending")
                            continue;
                        if (error == "slow_down")
                            interval++;
                        else
                            throw new AuthException(error == "access_denied" ? "The login was declined." : ErrorText(body, status));
                    }
                }
                catch (Exception e)
                {
                    if (!cancelled)
                        Error = e is AuthException ? e.Message : "Couldn't reach Twitch (" + e.Message + ").";
                }
            }
        }

        // ---- HTTP helpers ----

        private static string Form(params string[] pairs)
        {
            var sb = new StringBuilder();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                if (sb.Length > 0)
                    sb.Append('&');
                sb.Append(Uri.EscapeDataString(pairs[i])).Append('=').Append(Uri.EscapeDataString(pairs[i + 1]));
            }
            return sb.ToString();
        }

        /// <summary>
        /// Sends a request and returns the HTTP status; the body comes back for errors too. <paramref name="content"/>
        /// is a form unless <paramref name="json"/>; <paramref name="clientId"/>, if given, goes in the Client-Id header (Helix).
        /// </summary>
        internal static int Request(string method, string url, string content, string authorization, out string body,
            bool json = false, string clientId = null)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = method;
            request.Timeout = 15000;
            request.ReadWriteTimeout = 15000;
            if (authorization != null)
                request.Headers[HttpRequestHeader.Authorization] = authorization;
            if (clientId != null)
                request.Headers["Client-Id"] = clientId;
            if (content != null)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(content);
                request.ContentType = json ? "application/json" : "application/x-www-form-urlencoded";
                request.ContentLength = bytes.Length;
                using (Stream stream = request.GetRequestStream())
                    stream.Write(bytes, 0, bytes.Length);
            }
            HttpWebResponse response;
            try
            {
                response = (HttpWebResponse)request.GetResponse();
            }
            catch (WebException e) when (e.Response is HttpWebResponse errorResponse)
            {
                response = errorResponse;
            }
            using (response)
            using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
            {
                body = reader.ReadToEnd();
                return (int)response.StatusCode;
            }
        }

        private static string ErrorMessage(string body)
        {
            try { return JsonUtility.FromJson<ErrorResponse>(body)?.message ?? ""; }
            catch { return ""; }
        }

        internal static string ErrorText(string body, int status)
        {
            string message = ErrorMessage(body);
            return "Twitch said: " + (message.Length > 0 ? message : "HTTP " + status);
        }
    }
}
