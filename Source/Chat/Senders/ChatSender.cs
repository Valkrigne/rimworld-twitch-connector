namespace TwitchConnector
{
    // The senders that post chat: IRC and Helix, used the same way. Part of TwitchChat, whose session they use.
    public static partial class TwitchChat
    {
        private enum SendOutcome { Sent, Refused, HeldBack }

        private static readonly ChatSender Irc = new IrcSender();
        private static readonly ChatSender HelixChat = new HelixSender(announce: false);
        private static readonly ChatSender Announcements = new HelixSender(announce: true);

        /// <summary>A way to post a message to the channel. Senders keep no state of their own: it's all in the session.</summary>
        private abstract class ChatSender
        {
            /// <summary>
            /// Looks up what sending needs, before connecting (with a valid token). False if Twitch has no such
            /// channel; throws for trouble worth retrying.
            /// </summary>
            public virtual bool Prepare(Session session) => true;

            /// <summary>
            /// Posts one message. Refused, with why in <paramref name="problem"/>, when Twitch won't take it; HeldBack
            /// when the next connection should send it. Throws if the connection fails while writing.
            /// </summary>
            public abstract SendOutcome Send(Session session, Connection connection, Outgoing message, out string problem);
        }
    }
}
