using System;
using System.Collections.Generic;
using System.Linq;

namespace TwitchConnector
{
    /// <summary>
    /// Which chat messages a <see cref="TwitchChat.Subscribe"/> handler gets. An empty or null list doesn't restrict;
    /// with both set, a message must contain a keyword AND come from a listed user.
    /// <see cref="IgnoreBots"/> (on by default, also with no filter) leaves out chatters with Twitch's bot badge whatever the lists say.
    /// </summary>
    public sealed class ChatFilter
    {
        /// <summary>The message text contains any of these, ignoring case (also inside longer words).</summary>
        public IEnumerable<string> Keywords;
        /// <summary>The chatter's login is one of these, ignoring case; a leading "@" or "#" is ignored.</summary>
        public IEnumerable<string> Users;
        /// <summary>Leave out messages from bot accounts (<see cref="ChatMessage.IsBot"/>: Twitch's Chat Bot badge, "bot-badge"). On by default.</summary>
        public bool IgnoreBots = true;
        /// <summary>
        /// Leave out the backlog: chat that arrived before the running game started (at the main menu, or while it
        /// loaded), which is otherwise handed over once it runs. Off by default.
        /// </summary>
        public bool SkipBacklog;
    }

    /// <summary>A <see cref="TwitchChat.Subscribe"/> handler; dispose to stop it.</summary>
    public sealed class ChatSubscription : IDisposable
    {
        internal readonly Action<ChatMessage> handler;
        private readonly string[] keywords; // null: any
        private readonly HashSet<string> users; // null: any
        private readonly bool ignoreBots;
        private volatile bool disposed;

        /// <summary>Copied from <see cref="ChatFilter.SkipBacklog"/>.</summary>
        internal bool SkipsBacklog { get; }

        internal ChatSubscription(Action<ChatMessage> handler, ChatFilter filter)
        {
            this.handler = handler;
            string[] words = filter?.Keywords?.Where(k => !string.IsNullOrEmpty(k)).ToArray();
            keywords = words != null && words.Length > 0 ? words : null;
            var logins = filter?.Users?.Select(u => (u ?? "").Trim().TrimStart('@', '#')).Where(u => u.Length > 0).ToList();
            users = logins != null && logins.Count > 0 ? new HashSet<string>(logins, StringComparer.OrdinalIgnoreCase) : null;
            ignoreBots = filter?.IgnoreBots ?? true;
            SkipsBacklog = filter?.SkipBacklog ?? false;
        }

        public bool Disposed => disposed;

        internal bool Matches(ChatMessage message)
        {
            if (users != null && !users.Contains(message.login))
                return false;
            if (ignoreBots && message.IsBot)
                return false;
            if (keywords == null)
                return true;
            if (message.text == null)
                return false;
            foreach (string keyword in keywords)
                if (message.text.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            return false;
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            TwitchChat.Unsubscribe(this);
        }
    }
}
