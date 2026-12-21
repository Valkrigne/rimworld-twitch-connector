using System;
using System.Collections.Generic;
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
            // A restart stops the running session, which would drop tokens it refreshed and nobody saved yet; the
            // old refresh token is used up by then. Save them first, unless the login itself is what changed
            // (logging out or in): then the old session's tokens mustn't come back.
            if (Settings.accessToken == appliedToken)
                SaveRefreshedTokens();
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
                        string account = TwitchAuth.Validate(token)?.login;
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

        private Vector2 settingsScroll;
        private float settingsHeight; // measured on the previous frame

        public override void DoSettingsWindowContents(Rect inRect)
        {
            // Scroll: the login steps and the incoming messages can overflow the window.
            var viewRect = new Rect(0f, 0f, inRect.width - 16f, Mathf.Max(settingsHeight, inRect.height));
            Widgets.BeginScrollView(inRect, ref settingsScroll, viewRect);
            var list = new Listing_Standard { maxOneColumn = true };
            list.Begin(viewRect);

            CheckboxRow(list, "TwitchConnector_Enabled".Translate(), ref Settings.enabled);
            Settings.channel = Widgets.TextField(FormRow(list, "TwitchConnector_Channel".Translate()), Settings.channel);

            Section(list, "TwitchConnector_SectionMode");
            ModeRow(list, ConnectionMode.ReadOnly, "TwitchConnector_ModeReadOnly", "TwitchConnector_ModeReadOnlyTip");
            ModeRow(list, ConnectionMode.Authenticated, "TwitchConnector_ModeAuthenticated", "TwitchConnector_ModeAuthenticatedTip");
            ModeRow(list, ConnectionMode.AuthenticatedWithAnnouncements, "TwitchConnector_ModeAnnouncements", "TwitchConnector_ModeAnnouncementsTip");

            bool bot = Settings.mode.IsBotAccount();
            Section(list, "TwitchConnector_SectionBot", bot ? null : "TwitchConnector_NeedsBotMode");
            SetDisabled(!bot); // shown greyed out in read-only mode, so it's clear what bot mode adds
            DoAuthentication(list);
            SetDisabled(false);

            Section(list, "TwitchConnector_SectionConnection");
            ValueRow(list, "TwitchConnector_StatusLabel".Translate(), TwitchChat.Status);
            ValueRow(list, "TwitchConnector_MessagesLabel".Translate(),
                "TwitchConnector_MessageCounts".Translate(TwitchChat.ReceivedCount, TwitchChat.DeliveredCount));
            if (Settings.mode == ConnectionMode.AuthenticatedWithAnnouncements && TwitchChat.IsConnected)
                ValueRow(list, "TwitchConnector_AnnouncementsLabel".Translate(), (TwitchChat.CanAnnounce
                    ? "TwitchConnector_AnnouncementsOn" : "TwitchConnector_AnnouncementsOff").Translate());
            if (!TwitchChat.LastNotice.NullOrEmpty())
                ValueRow(list, "TwitchConnector_LastNoticeLabel".Translate(), TwitchChat.LastNotice);
            if (Widgets.ButtonText(FormRow(list, ""), "TwitchConnector_Reconnect".Translate()))
                ApplyConnection();

            Section(list, "TwitchConnector_SectionDebug");
            SetDisabled(!bot);
            Rect test = FormRow(list, "TwitchConnector_SendTest".Translate(), bot ? null : "TwitchConnector_NeedsBotMode".Translate().ToString());
            testMessage = Widgets.TextField(test, testMessage);
            if (Button(new Rect(test.xMax + 10f, test.y, 100f, test.height), "TwitchConnector_Send".Translate()))
                testResult = TwitchChat.Send(testMessage)
                    ? (TwitchChat.IsConnected ? "TwitchConnector_TestSent" : "TwitchConnector_TestQueued").Translate()
                    : "TwitchConnector_TestNotSent".Translate();
            if (bot && !testResult.NullOrEmpty())
                ValueRow(list, "", testResult, hint: true);
            SetDisabled(false);
            CheckboxRow(list, "TwitchConnector_ShowIncoming".Translate(), ref showIncoming, "TwitchConnector_ShowIncomingTip".Translate());
            if (showIncoming)
                DoIncoming(list);

            settingsHeight = list.CurHeight;
            list.End();
            Widgets.EndScrollView();
        }

        // ---- Form layout: labels on the left, every control in one column (as in Twitch Colonists' settings) ----

        private const float LabelWidth = 380f, ControlWidth = 240f, RowHeight = 30f;

        /// <summary>A heading that starts a group of settings, with why it's greyed out, if it is (<paramref name="disabledKey"/>).</summary>
        private static void Section(Listing_Standard list, string key, string disabledKey = null)
        {
            list.Gap(12f);
            Text.Font = GameFont.Medium;
            Rect heading = list.Label(key.Translate());
            Text.Font = GameFont.Small;
            if (disabledKey != null)
            {
                Text.Font = GameFont.Medium;
                float width = Text.CalcSize(key.Translate()).x;
                Text.Font = GameFont.Small;
                GUI.color = Color.gray;
                Text.Anchor = TextAnchor.LowerLeft;
                Widgets.Label(new Rect(heading.x + width + 12f, heading.y, heading.width - width - 12f, heading.height - 2f), disabledKey.Translate());
                Text.Anchor = TextAnchor.UpperLeft;
                GUI.color = Color.white;
            }
            list.GapLine(6f);
        }

        /// <summary>
        /// While set, rows are drawn greyed out and don't respond (for settings that don't apply right now, such as the
        /// bot account in read-only mode). Reset it after the rows.
        /// </summary>
        private static bool disabled;

        private static void SetDisabled(bool value)
        {
            disabled = value;
            GUI.enabled = !value;
            GUI.color = TextColor;
        }

        /// <summary>The colour to put back after drawing something in another colour.</summary>
        private static Color TextColor => disabled ? Color.gray : Color.white;

        /// <summary>A button that's greyed out and does nothing while <see cref="disabled"/> (or not <paramref name="active"/>).</summary>
        private static bool Button(Rect rect, string label, bool active = true) =>
            Widgets.ButtonText(rect, label, active: active && !disabled) && active && !disabled;

        /// <summary>A form row with its label (and tooltip); returns where its control goes. A long label wraps.</summary>
        private static Rect FormRow(Listing_Standard list, string label, string tooltip = null)
        {
            float height = Mathf.Max(RowHeight, Text.CalcHeight(label, LabelWidth - 10f));
            Rect row = list.GetRect(height);
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(new Rect(row.x, row.y, LabelWidth - 10f, height), label);
            Text.Anchor = TextAnchor.UpperLeft;
            if (tooltip != null)
            {
                Widgets.DrawHighlightIfMouseover(row);
                TooltipHandler.TipRegion(row, tooltip);
            }
            list.Gap(4f);
            return new Rect(row.x + LabelWidth, row.y + (height - RowHeight) / 2f, Mathf.Min(ControlWidth, row.width - LabelWidth), RowHeight);
        }

        private static void CheckboxRow(Listing_Standard list, string label, ref bool value, string tooltip = null)
        {
            Rect control = FormRow(list, label, tooltip);
            Widgets.Checkbox(control.x, control.y + (control.height - 24f) / 2f, ref value, disabled: disabled);
        }

        private static void ModeRow(Listing_Standard list, ConnectionMode mode, string labelKey, string tipKey)
        {
            Rect control = FormRow(list, labelKey.Translate(), tipKey.Translate());
            if (Widgets.RadioButton(control.x, control.y + (control.height - 24f) / 2f, Settings.mode == mode) && !disabled)
                Settings.mode = mode;
        }

        /// <summary>A label and a read-only value in the control column, wrapping into the rest of the row.</summary>
        private static void ValueRow(Listing_Standard list, string label, string value, bool hint = false)
        {
            float valueWidth = list.ColumnWidth - LabelWidth;
            float height = Mathf.Max(RowHeight, Text.CalcHeight(value, valueWidth), Text.CalcHeight(label, LabelWidth - 10f));
            Rect row = list.GetRect(height);
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(new Rect(row.x, row.y, LabelWidth - 10f, height), label);
            if (hint)
                GUI.color = Color.gray;
            Widgets.Label(new Rect(row.x + LabelWidth, row.y, valueWidth, height), value);
            GUI.color = TextColor;
            Text.Anchor = TextAnchor.UpperLeft;
            list.Gap(4f);
        }

        /// <summary>Client ID (if none is baked in), the bot account, and logging in or out.</summary>
        private void DoAuthentication(Listing_Standard list)
        {
            if (TwitchAuth.BakedClientId.Length == 0)
                Settings.clientId = Widgets.TextField(FormRow(list, "TwitchConnector_ClientId".Translate(), "TwitchConnector_ClientIdHint".Translate()),
                    Settings.clientId);
            ValueRow(list, "TwitchConnector_AccountLabel".Translate(), Settings.LoggedIn
                ? (Settings.botLogin.NullOrEmpty() ? "?" : Settings.botLogin)
                : "TwitchConnector_NotLoggedIn".Translate().ToString());
            if (deviceLogin != null)
                DoDeviceLogin(list);
            else if (pasting)
                DoPasteToken(list);
            else
                DoAccountButtons(list);
            if (!authMessage.NullOrEmpty())
                ValueRow(list, "", authMessage, hint: true);
        }

        /// <summary>Logging in (two ways) while logged out; logging out while logged in.</summary>
        private void DoAccountButtons(Listing_Standard list)
        {
            if (Settings.LoggedIn)
            {
                if (Button(FormRow(list, ""), "TwitchConnector_LogOut".Translate()))
                {
                    TwitchAuth.RevokeInBackground(Settings.accessToken);
                    UseTokens("", "", "");
                    authMessage = "TwitchConnector_LoggedOut".Translate();
                }
                return;
            }
            if (Button(FormRow(list, "TwitchConnector_LogInHint".Translate()), "TwitchConnector_LogIn".Translate()))
            {
                authMessage = null;
                deviceLogin = TwitchAuth.DeviceLogin.Start(TwitchAuth.ScopesFor(Settings.mode));
            }
            if (Button(FormRow(list, "TwitchConnector_UseTokenHint".Translate()), "TwitchConnector_UseToken".Translate()))
            {
                authMessage = null;
                pasting = true;
                pastedToken = "";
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

            ValueRow(list, "TwitchConnector_LoginStatusLabel".Translate(), login.Status, hint: true);
            if (!login.UserCode.NullOrEmpty())
            {
                Rect code = FormRow(list, "TwitchConnector_EnterCode".Translate(login.VerificationUri), "TwitchConnector_EnterCodeHint".Translate());
                Text.Font = GameFont.Medium;
                Text.Anchor = TextAnchor.MiddleLeft;
                Widgets.Label(new Rect(code.x, code.y - 4f, code.width, code.height + 8f), login.UserCode);
                Text.Anchor = TextAnchor.UpperLeft;
                Text.Font = GameFont.Small;
                ValueRow(list, "", "TwitchConnector_EnterCodeHint".Translate(), hint: true);
            }
            Rect buttons = FormRow(list, "");
            if (!login.VerificationUri.NullOrEmpty() && Button(buttons, "TwitchConnector_OpenPage".Translate()))
                Application.OpenURL(login.VerificationUri);
            if (Button(new Rect(buttons.xMax + 10f, buttons.y, 100f, buttons.height), "CancelButton".Translate()))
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

            // Masked: the settings window may be on stream.
            pastedToken = GUI.PasswordField(FormRow(list, "TwitchConnector_TokenLabel".Translate(), "TwitchConnector_TokenHint".Translate()), pastedToken, '*');
            ValueRow(list, "", "TwitchConnector_TokenHint".Translate(), hint: true);
            Rect buttons = FormRow(list, "");
            bool checking = tokenCheck != null;
            if (Button(buttons, (checking ? "TwitchConnector_Checking" : "TwitchConnector_UseThisToken").Translate(), active: !checking))
            {
                string token = pastedToken.Trim();
                if (token.StartsWith("oauth:"))
                    token = token.Substring("oauth:".Length);
                authMessage = null;
                if (token.Length > 0)
                    tokenCheck = new TokenCheck(token);
            }
            if (Button(new Rect(buttons.xMax + 10f, buttons.y, 100f, buttons.height), "CancelButton".Translate()))
            {
                pasting = false;
                pastedToken = "";
                tokenCheck = null;
            }
        }

        private bool showIncoming; // debug view, not saved
        private Vector2 incomingScroll;
        private const float IncomingHeight = 160f, LineHeight = 18f;

        /// <summary>
        /// Debug view: the last messages read from Twitch, newest first, from a copy kept for it, so nothing is taken
        /// from the queue (<see cref="TwitchChat.Recent"/>). Shows whether chat is arriving, at the main menu too.
        /// </summary>
        private void DoIncoming(Listing_Standard list)
        {
            Hint(list, "TwitchConnector_IncomingWaiting".Translate(TwitchChat.WaitingCount));
            List<TwitchChat.Received> recent = TwitchChat.Recent();
            Rect box = list.GetRect(IncomingHeight);
            Widgets.DrawBoxSolidWithOutline(box, new Color(0f, 0f, 0f, 0.35f), Color.gray);
            Rect outer = box.ContractedBy(4f);
            if (recent.Count == 0)
            {
                Hint(new Rect(outer.x, outer.y, outer.width, LineHeight), "TwitchConnector_IncomingNone".Translate());
                return;
            }
            var view = new Rect(0f, 0f, outer.width - 16f, recent.Count * LineHeight);
            Widgets.BeginScrollView(outer, ref incomingScroll, view);
            Text.Font = GameFont.Tiny;
            for (int i = 0; i < recent.Count; i++)
            {
                var row = new Rect(0f, i * LineHeight, view.width, LineHeight);
                string line = IncomingLine(recent[i]);
                Widgets.Label(row, line.Truncate(row.width));
                TooltipHandler.TipRegion(row, line);
            }
            Text.Font = GameFont.Small;
            Widgets.EndScrollView();
        }

        /// <summary>"12:03:41  alice: hello", "12:03:45  [subgift] bob" or "12:04:02  carol (100 bits): Cheer100".</summary>
        private static string IncomingLine(TwitchChat.Received received)
        {
            ChatMessage m = received.message;
            string kind = received.notice && m.tags.TryGetValue("msg-id", out string id) ? "[" + id + "] " : "";
            string bits = m.tags.TryGetValue("bits", out string b) ? " (" + b + " bits)" : "";
            // Chat is shown as plain text: no rich-text tags from viewers, one line each.
            string text = (m.text ?? "").StripTags().Replace('\n', ' ').Replace('\r', ' ');
            return received.at.ToString("HH:mm:ss") + "  " + kind + m.displayName + bits + (text.Length > 0 ? ": " + text : "");
        }

        private static void Hint(Rect rect, string text)
        {
            GUI.color = Color.gray;
            Widgets.Label(rect, text);
            GUI.color = TextColor;
        }

        private static void Hint(Listing_Standard list, string text)
        {
            GUI.color = Color.gray;
            list.Label(text);
            GUI.color = TextColor;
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

        private static Game dispatchingFor; // the game chat was last handed to
        private const int DispatchBudgetMs = 4; // of each frame, at most, for handing chat to mods

        private void Update()
        {
            try
            {
                TwitchConnectorMod.SaveRefreshedTokens();
                if (Current.ProgramState == ProgramState.Playing)
                {
                    if (Current.Game != dispatchingFor) // a new or loaded game: what's waiting is its backlog
                    {
                        dispatchingFor = Current.Game;
                        TwitchChat.GameStarted();
                    }
                    TwitchChat.DispatchIncoming(DispatchBudgetMs); // a big backlog goes out over several frames
                }
            }
            catch (System.Exception e)
            {
                Log.ErrorOnce("[Twitch Connector] Update failed: " + e, 0x5D1C0A7);
            }
        }
    }
}
