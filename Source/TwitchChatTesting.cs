using System;
using System.Collections.Generic;
using Verse;

namespace TwitchConnector
{
    /// <summary>
    /// A simulated connection, for automated tests (such as Pickle scenarios) of mods built on Twitch Connector.
    /// Works only in dev mode, so it can never take over a player's real chat.
    /// <code>
    /// TwitchChatTesting.Begin();
    /// TwitchChatTesting.Inject(new ChatMessage { login = "alice", displayName = "Alice", text = "!join",
    ///     tags = new Dictionary&lt;string, string&gt; { ["user-id"] = "123" } });
    /// // a frame later, MessageReceived and subscriptions have it; what mods Send is in TwitchChatTesting.Sent
    /// TwitchChatTesting.End();
    /// </code>
    /// </summary>
    public static class TwitchChatTesting
    {
        /// <summary>Whether a simulated connection is running.</summary>
        public static bool Active => TwitchChat.simulatedSent != null;

        /// <summary>
        /// Stops the real connection, if any, and acts as a connected bot account in <paramref name="channel"/>,
        /// logged in as <paramref name="botLogin"/>: <see cref="TwitchChat.CanSend"/> is true and nothing reaches
        /// Twitch. Chat already queued from the real connection is dropped. Calling it again starts afresh.
        /// </summary>
        public static void Begin(string channel = "testchannel", string botLogin = "testbot")
        {
            if (!Prefs.DevMode)
                throw new InvalidOperationException("TwitchChatTesting only works in dev mode.");
            TwitchChat.BeginSimulation(channel, botLogin);
        }

        /// <summary>
        /// Queues a chat message as if it came from Twitch. It is delivered like real chat: on the main thread, during
        /// a game, to <see cref="TwitchChat.MessageReceived"/> and matching subscriptions (normally the next frame).
        /// Put Twitch's tags in <c>tags</c> (user-id, badges, mod, ...); null means none.
        /// </summary>
        public static void Inject(ChatMessage message) => Enqueue(message, notice: false);

        /// <summary>Queues a USERNOTICE (sub, raid, ...) for <see cref="TwitchChat.UserNoticeReceived"/>, like <see cref="Inject"/>.</summary>
        public static void InjectNotice(ChatMessage notice) => Enqueue(notice, notice: true);

        /// <summary>Messages mods sent since <see cref="Begin"/> or <see cref="ClearSent"/>, oldest first, as they would have been posted.</summary>
        public static IReadOnlyList<string> Sent
        {
            get
            {
                List<string> sent = TwitchChat.simulatedSent;
                if (sent == null)
                    return Array.Empty<string>();
                lock (sent)
                    return sent.ToArray();
            }
        }

        /// <summary>The ones of <see cref="Sent"/> that were sent with <see cref="TwitchChat.Announce"/>, oldest first.</summary>
        public static IReadOnlyList<string> Announced
        {
            get
            {
                lock (TwitchChat.simulatedAnnounced)
                    return TwitchChat.simulatedAnnounced.ToArray();
            }
        }

        public static void ClearSent()
        {
            List<string> sent = TwitchChat.simulatedSent;
            if (sent != null)
                lock (sent)
                    sent.Clear();
            lock (TwitchChat.simulatedAnnounced)
                TwitchChat.simulatedAnnounced.Clear();
        }

        /// <summary>Ends the simulated connection and restarts the real one from Twitch Connector's settings.</summary>
        public static void End()
        {
            if (Active)
                TwitchChat.Start(TwitchConnectorMod.Settings);
        }

        private static void Enqueue(ChatMessage message, bool notice)
        {
            if (!Active)
                throw new InvalidOperationException("Call TwitchChatTesting.Begin first.");
            if (message == null)
                throw new ArgumentNullException(nameof(message));
            if (message.login.NullOrEmpty())
                throw new ArgumentException("A chat message needs a login.", nameof(message));
            message.displayName = message.displayName.NullOrEmpty() ? message.login : message.displayName;
            message.text = message.text ?? "";
            message.color = message.color ?? "";
            message.tags = message.tags ?? new Dictionary<string, string>();
            TwitchChat.Enqueue(message, notice);
        }
    }
}
