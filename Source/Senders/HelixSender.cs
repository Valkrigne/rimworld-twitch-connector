using System.Threading;

namespace TwitchConnector
{
    // The senders that post chat: IRC and Helix, used the same way. Part of TwitchChat, whose session they use.
    public static partial class TwitchChat
    {
        /// <summary>A chat message or announcement through Twitch's API (<see cref="TwitchHelix"/>).</summary>
        private sealed class HelixSender : ChatSender
        {
            private readonly bool announce;

            public HelixSender(bool announce) => this.announce = announce;

            public override bool Prepare(Session session)
            {
                if (session.broadcasterId == null)
                    session.broadcasterId = TwitchHelix.ChannelId(session.access, session.clientId, session.channel);
                return session.broadcasterId != null;
            }

            /// <summary>
            /// Retries while Twitch asks to wait. HeldBack when the token stopped working (so this closes the
            /// connection, and the reconnect refreshes the token and sends it), or the connection went down meanwhile.
            /// </summary>
            public override SendOutcome Send(Session session, Connection connection, Outgoing message, out string problem)
            {
                problem = null;
                while (!session.stopped && !connection.closed)
                {
                    TwitchHelix.SendResult result = TwitchHelix.Send(session.access, session.clientId, session.broadcasterId, session.userId,
                        message.text, announce, out problem);
                    switch (result)
                    {
                        case TwitchHelix.SendResult.Sent:
                            session.heldBackFailedOnce = false;
                            return SendOutcome.Sent;
                        case TwitchHelix.SendResult.Dropped:
                            session.heldBackFailedOnce = false;
                            return SendOutcome.Refused;
                        case TwitchHelix.SendResult.Unauthorized when !session.heldBackFailedOnce:
                            session.heldBack = message;
                            session.heldBackFailedOnce = true;
                            session.access = null; // the reconnect validates, and refreshes or expires the login
                            try { session.tcp?.Close(); } catch { }
                            return SendOutcome.HeldBack;
                        case TwitchHelix.SendResult.Unauthorized:
                            session.heldBackFailedOnce = false;
                            return SendOutcome.Refused; // refused even with a fresh token: give up on this one
                        default: // RetryLater
                            LastNotice = problem;
                            for (int waited = 0; waited < 5000 && !session.stopped && !connection.closed; waited += 250)
                                Thread.Sleep(250);
                            break;
                    }
                }
                session.heldBack = message; // the connection went down while retrying: this session's next connection sends it
                return SendOutcome.HeldBack;
            }
        }
    }
}
