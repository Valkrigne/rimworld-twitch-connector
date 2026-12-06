using System;
using System.Threading;
using UnityEngine;
using Verse;

namespace TwitchConnector
{
    public class TwitchConnectorMod : Mod
    {
        internal static TwitchConnectorSettings Settings;

        // What the running connection was started with, so closing the settings only restarts it on a change.
        private static bool appliedEnabled;
        private static ConnectionMode appliedMode;
        private static string appliedChannel, appliedToken;

        // Settings-window state.
        private TwitchAuth.DeviceLogin deviceLogin;
        private bool pasting;
        private string pastedToken = "";
        private TokenCheck tokenCheck;
        private string authMessage;
        private string testMessage = "Hello from RimWorld!";
        private string testResult;

        public TwitchConnectorMod(ModContentPack content) : base(content)
        {
            Settings = GetSettings<TwitchConnectorSettings>();
            ApplyConnection();
            TwitchStatusReadout.Register();
            LongEventHandler.ExecuteWhenFinished(TwitchConnectorUpdater.Create); // main thread, once loading is done
        }

        public override string SettingsCategory() => "TwitchConnector_SettingsCategory".Translate();

        public override void WriteSettings()
        {
            base.WriteSettings();
            if (Settings.enabled != appliedEnabled || Settings.mode != appliedMode || TwitchChat.NormalizeChannel(Settings.channel) != appliedChannel ||
                Settings.accessToken != appliedToken)
                ApplyConnection();
        }

        private static void ApplyConnection()
        {
            appliedEnabled = Settings.enabled;
            appliedMode = Settings.mode;
            appliedChannel = TwitchChat.NormalizeChannel(Settings.channel);
            appliedToken = Settings.accessToken;
            TwitchChat.Start(Settings);
        }

        /// <summary>
        /// Saves tokens the connection refreshed by itself, right away: Twitch refresh tokens are single-use, so
        /// quitting before saving would mean logging in again. Main thread, every frame (<see cref="TwitchConnectorUpdater"/>).
        /// </summary>
        internal static void SaveRefreshedTokens()
        {
            TwitchAuth.Tokens tokens = TwitchChat.TakeRefreshedTokens();
            if (tokens == null)
                return;
            Settings.accessToken = tokens.access;
            Settings.refreshToken = tokens.refresh ?? "";
            if (!tokens.login.NullOrEmpty())
                Settings.botLogin = tokens.login;
            appliedToken = tokens.access; // the running connection already uses them
            Settings.Write();
        }

        private static void UseTokens(string access, string refresh, string login)
        {
            Settings.accessToken = access;
            Settings.refreshToken = refresh ?? "";
            Settings.botLogin = login ?? "";
            Settings.Write();
            ApplyConnection();
        }

        /// <summary>Checks a pasted token on a background thread (it's a network call).</summary>
        private class TokenCheck
        {
            public readonly string token;
            public volatile string login;
            public volatile string error;
            public bool Done => login != null || error != null;

            public TokenCheck(string token)
            {
                this.token = token;
                new Thread(() =>
                {
                    try
                    {
                        string account = TwitchAuth.Validate(token);
                        if (account == null)
                            error = "TwitchConnector_TokenInvalid".Translate();
                        else
                            login = account;
                    }
                    catch (TwitchAuth.AuthException e) { error = e.Message; }
                    catch (System.Exception e) { error = "TwitchConnector_CantReach".Translate(e.Message); }
                }) { IsBackground = true, Name = "TwitchConnector token check" }.Start();
            }
        }

        public override void DoSettingsWindowContents(Rect inRect)
        {
            var list = new Listing_Standard();
            list.Begin(inRect);

            list.CheckboxLabeled("TwitchConnector_Enabled".Translate(), ref Settings.enabled);
            Settings.channel = list.TextEntryLabeled("TwitchConnector_Channel".Translate(), Settings.channel);

            list.GapLine();
            if (list.RadioButton("TwitchConnector_ModeReadOnly".Translate(), Settings.mode == ConnectionMode.ReadOnly,
                    tooltip: "TwitchConnector_ModeReadOnlyTip".Translate()))
                Settings.mode = ConnectionMode.ReadOnly;
            if (list.RadioButton("TwitchConnector_ModeAuthenticated".Translate(), Settings.mode == ConnectionMode.Authenticated,
                    tooltip: "TwitchConnector_ModeAuthenticatedTip".Translate()))
                Settings.mode = ConnectionMode.Authenticated;
            if (Settings.mode == ConnectionMode.Authenticated)
                DoAuthentication(list);

            list.GapLine();
            list.Label("TwitchConnector_Status".Translate(TwitchChat.Status));
            Hint(list, "TwitchConnector_MessageCounts".Translate(TwitchChat.ReceivedCount, TwitchChat.DeliveredCount));
            if (!TwitchChat.LastNotice.NullOrEmpty())
                Hint(list, "TwitchConnector_LastNotice".Translate(TwitchChat.LastNotice));
            if (list.ButtonText("TwitchConnector_Reconnect".Translate()))
                ApplyConnection();

            if (Settings.mode == ConnectionMode.Authenticated)
            {
                list.GapLine();
                Rect testRow = list.GetRect(30f);
                testMessage = Widgets.TextField(new Rect(testRow.x, testRow.y, testRow.width - 160f, testRow.height), testMessage);
                if (Widgets.ButtonText(new Rect(testRow.xMax - 150f, testRow.y, 150f, testRow.height), "TwitchConnector_SendTest".Translate()))
                    testResult = TwitchChat.Send(testMessage)
                        ? (TwitchChat.IsConnected ? "TwitchConnector_TestSent" : "TwitchConnector_TestQueued").Translate()
                        : "TwitchConnector_TestNotSent".Translate();
                if (!testResult.NullOrEmpty())
                    Hint(list, testResult);
            }

            list.End();
        }

        /// <summary>Client ID (if none is baked in), the bot account and its login buttons.</summary>
        private void DoAuthentication(Listing_Standard list)
        {
            if (TwitchAuth.BakedClientId.Length == 0)
            {
                Settings.clientId = list.TextEntryLabeled("TwitchConnector_ClientId".Translate(), Settings.clientId);
                Hint(list, "TwitchConnector_ClientIdHint".Translate());
            }
            list.Label(Settings.LoggedIn
                ? "TwitchConnector_LoggedInAs".Translate(Settings.botLogin.NullOrEmpty() ? "?" : Settings.botLogin)
                : "TwitchConnector_NotLoggedIn".Translate());
            if (deviceLogin != null)
                DoDeviceLogin(list);
            else if (pasting)
                DoPasteToken(list);
            else
                DoAccountButtons(list);
            if (!authMessage.NullOrEmpty())
                Hint(list, authMessage);
        }

        private void DoAccountButtons(Listing_Standard list)
        {
            Rect row = list.GetRect(30f);
            float width = (row.width - 20f) / 3f;
            if (Widgets.ButtonText(new Rect(row.x, row.y, width, row.height), "TwitchConnector_LogIn".Translate()))
            {
                authMessage = null;
                deviceLogin = TwitchAuth.DeviceLogin.Start();
            }
            if (Widgets.ButtonText(new Rect(row.x + width + 10f, row.y, width, row.height), "TwitchConnector_UseToken".Translate()))
            {
                authMessage = null;
                pasting = true;
                pastedToken = "";
            }
            if (Settings.LoggedIn && Widgets.ButtonText(new Rect(row.x + 2f * (width + 10f), row.y, width, row.height), "TwitchConnector_LogOut".Translate()))
            {
                TwitchAuth.RevokeInBackground(Settings.accessToken);
                UseTokens("", "", "");
                authMessage = "TwitchConnector_LoggedOut".Translate();
            }
        }

        private void DoDeviceLogin(Listing_Standard list)
        {
            TwitchAuth.DeviceLogin login = deviceLogin;
            if (login.Result != null)
            {
                UseTokens(login.Result.access, login.Result.refresh, login.Result.login);
                authMessage = "TwitchConnector_LoginDone".Translate(login.Result.login);
                deviceLogin = null;
                return;
            }
            if (login.Error != null)
            {
                authMessage = login.Error;
                deviceLogin = null;
                return;
            }

            Hint(list, login.Status);
            if (!login.UserCode.NullOrEmpty())
            {
                list.Label("TwitchConnector_EnterCode".Translate(login.VerificationUri));
                Text.Font = GameFont.Medium;
                list.Label(login.UserCode);
                Text.Font = GameFont.Small;
                Hint(list, "TwitchConnector_EnterCodeHint".Translate());
            }
            Rect row = list.GetRect(30f);
            float width = (row.width - 10f) / 2f;
            if (!login.VerificationUri.NullOrEmpty() &&
                Widgets.ButtonText(new Rect(row.x, row.y, width, row.height), "TwitchConnector_OpenPage".Translate()))
                Application.OpenURL(login.VerificationUri);
            if (Widgets.ButtonText(new Rect(row.x + width + 10f, row.y, width, row.height), "CancelButton".Translate()))
            {
                login.Cancel();
                deviceLogin = null;
            }
        }

        private void DoPasteToken(Listing_Standard list)
        {
            if (tokenCheck != null && tokenCheck.Done)
            {
                if (tokenCheck.login != null)
                {
                    UseTokens(tokenCheck.token, "", tokenCheck.login);
                    authMessage = "TwitchConnector_LoginDone".Translate(tokenCheck.login);
                    pasting = false;
                }
                else
                    authMessage = tokenCheck.error;
                tokenCheck = null;
                return;
            }

            Hint(list, "TwitchConnector_TokenHint".Translate());
            // Masked: the settings window may be on stream.
            pastedToken = GUI.PasswordField(list.GetRect(30f), pastedToken, '*');
            Rect row = list.GetRect(30f);
            float width = (row.width - 10f) / 2f;
            bool checking = tokenCheck != null;
            if (Widgets.ButtonText(new Rect(row.x, row.y, width, row.height),
                    (checking ? "TwitchConnector_Checking" : "TwitchConnector_UseThisToken").Translate(), active: !checking) && !checking)
            {
                string token = pastedToken.Trim();
                if (token.StartsWith("oauth:"))
                    token = token.Substring("oauth:".Length);
                authMessage = null;
                if (token.Length > 0)
                    tokenCheck = new TokenCheck(token);
            }
            if (Widgets.ButtonText(new Rect(row.x + width + 10f, row.y, width, row.height), "CancelButton".Translate()))
            {
                pasting = false;
                pastedToken = "";
                tokenCheck = null;
            }
        }

        private static void Hint(Listing_Standard list, string text)
        {
            GUI.color = Color.gray;
            list.Label(text);
            GUI.color = Color.white;
        }
    }

    /// <summary>
    /// Runs every frame on the main thread, at the main menu too: saves refreshed tokens at once, and during a game
    /// hands chat messages to <see cref="TwitchChat.MessageReceived"/> and subscriptions. A Unity object of its own
    /// rather than a patch on the game's update, so nothing in the game can skip it.
    /// </summary>
    internal sealed class TwitchConnectorUpdater : MonoBehaviour
    {
        internal static void Create()
        {
            var host = new GameObject("TwitchConnector");
            DontDestroyOnLoad(host); // survives scene changes (main menu <-> game)
            host.AddComponent<TwitchConnectorUpdater>();
        }

        private void Update()
        {
            try
            {
                TwitchConnectorMod.SaveRefreshedTokens();
                if (Current.ProgramState == ProgramState.Playing)
                    TwitchChat.DispatchIncoming();
            }
            catch (System.Exception e)
            {
                Log.ErrorOnce("[Twitch Connector] Update failed: " + e, 0x5D1C0A7);
            }
        }
    }
}
