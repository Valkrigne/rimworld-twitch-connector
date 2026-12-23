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

        /// <summary>
        /// A made-up Twitch user ID for a chatter's login, the same every time, so test chat and test data (such as a
        /// colonist linked to a chatter) agree on who they are.
        /// </summary>
        public static string UserIdFor(string login) => "test-" + (login ?? "").Trim().ToLowerInvariant();

        /// <summary>A chatter a mod knows about (e.g. one linked to a colonist), to pick in the simulated message tool.</summary>
        public struct KnownChatter
        {
            public string userId;
            public string login;
            public string label; // what the list shows, e.g. "alice: colonist Alice"
        }

        private static readonly List<Func<IEnumerable<KnownChatter>>> chatterSources = new List<Func<IEnumerable<KnownChatter>>>();

        /// <summary>
        /// Lets the "[DEV] simulated twitch message" tool offer a mod's chatters. <paramref name="source"/> is asked each
        /// time the list opens, on the main thread. Call once, e.g. from the mod's constructor.
        /// </summary>
        public static void AddChatterSource(Func<IEnumerable<KnownChatter>> source)
        {
            if (source == null)
                throw new ArgumentNullException(nameof(source));
            chatterSources.Add(source);
        }

        /// <summary>Every source's chatters; a source that fails is logged and skipped.</summary>
        internal static List<KnownChatter> KnownChatters()
        {
            var all = new List<KnownChatter>();
            foreach (Func<IEnumerable<KnownChatter>> source in chatterSources)
            {
                try { all.AddRange(source() ?? Array.Empty<KnownChatter>()); }
                catch (Exception e) { Log.Error("[Twitch Connector] A chatter source threw: " + e); }
            }
            return all;
        }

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
