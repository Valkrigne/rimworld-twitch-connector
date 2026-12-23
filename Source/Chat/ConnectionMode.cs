namespace TwitchConnector
{
    /// <summary>How the connection logs in to Twitch chat.</summary>
    public enum ConnectionMode
    {
        ReadOnly,      // anonymous: reads chat, can't post; no account needed
        Authenticated, // as a bot account: reads and posts
        AuthenticatedWithAnnouncements, // as a bot account that may also post announcements (TwitchChat.Announce)
    }

    public static class ConnectionModes
    {
        /// <summary>
        /// A mode that logs in as a bot account and can post (any but read-only), so callers needn't list each one:
        /// <c>TwitchChat.Mode.IsBotAccount()</c>. To know whether a message can be sent right now, use <see cref="TwitchChat.CanSend"/>.
        /// </summary>
        public static bool IsBotAccount(this ConnectionMode mode) => mode != ConnectionMode.ReadOnly;
    }
}
