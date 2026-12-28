using System;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Verse;

namespace TwitchConnector
{
    /// <summary>
    /// Saved in RimWorld's mod settings file (Config folder). The tokens are secrets: they're never drawn on
    /// screen or logged, and they're saved encrypted for the current user (<see cref="Protect"/>).
    /// </summary>
    internal class TwitchConnectorSettings : ModSettings
    {
        public bool enabled;
        public ConnectionMode mode = ConnectionMode.ReadOnly;
        public string channel = "";
        public string clientId = "";
        public string accessToken = "";
        public string refreshToken = "";
        public string botLogin = "";
        public int maxIncoming = TwitchChat.DefaultMaxIncoming; // waiting chat messages kept (TwitchChat.SetMaxIncoming)
        public int maxPerFrame;                                  // chat messages handed to mods per frame; 0: no limit

        public const int MaxPerFrameLimit = 100;

        public bool LoggedIn => !accessToken.NullOrEmpty();

        public override void ExposeData()
        {
            Scribe_Values.Look(ref enabled, "enabled");
            Scribe_Values.Look(ref mode, "mode", ConnectionMode.ReadOnly);
            Scribe_Values.Look(ref channel, "channel", "");
            Scribe_Values.Look(ref clientId, "clientId", "");
            ExposeTokens();
            Scribe_Values.Look(ref botLogin, "botLogin", "");
            Scribe_Values.Look(ref maxIncoming, "maxIncoming", TwitchChat.DefaultMaxIncoming);
            Scribe_Values.Look(ref maxPerFrame, "maxPerFrame");
            if (Scribe.mode == LoadSaveMode.LoadingVars) // a hand-edited file
            {
                maxIncoming = Math.Max(TwitchChat.MinMaxIncoming, Math.Min(TwitchChat.MaxMaxIncoming, maxIncoming));
                maxPerFrame = Math.Max(0, Math.Min(MaxPerFrameLimit, maxPerFrame));
            }
        }

        private void ExposeTokens()
        {
            string access = null, refresh = null;
            if (Scribe.mode == LoadSaveMode.Saving)
            {
                try
                {
                    access = Protect(accessToken);
                    refresh = Protect(refreshToken);
                }
                catch (Exception e)
                {
                    // Never fall back to plain text: the login just isn't kept past this session.
                    access = refresh = null;
                    Log.Warning("[Twitch Connector] Couldn't encrypt the Twitch login, so it isn't saved; you'll need to log in again next time (" + e.GetType().Name + ").");
                }
            }
            Scribe_Values.Look(ref access, "accessTokenProtected");
            Scribe_Values.Look(ref refresh, "refreshTokenProtected");
            if (Scribe.mode != LoadSaveMode.LoadingVars)
                return;
            try
            {
                accessToken = Unprotect(access);
                refreshToken = Unprotect(refresh);
            }
            catch (Exception e)
            {
                // e.g. a settings file copied from another computer or user account.
                accessToken = refreshToken = "";
                Log.Warning("[Twitch Connector] Couldn't decrypt the saved Twitch login; log in again in the Twitch Connector settings (" + e.GetType().Name + ").");
            }
        }

        // Ties the encryption to this mod, on top of the user account.
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("valkrigne.twitchconnector tokens");

        /// <summary>
        /// Encrypts a token for the current user: Windows' DPAPI, or on macOS and Linux Mono's equivalent, whose
        /// key is kept in the user's home folder (~/.config/.mono/keypairs). Null for no token.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)] // a missing System.Security then fails inside the try, not in ExposeTokens
        private static string Protect(string token) =>
            token.NullOrEmpty() ? null
                : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(token), Entropy, DataProtectionScope.CurrentUser));

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string Unprotect(string data) =>
            data.NullOrEmpty() ? ""
                : Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(data), Entropy, DataProtectionScope.CurrentUser));
    }
}
