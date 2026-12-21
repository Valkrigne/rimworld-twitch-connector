namespace TwitchConnector
{
    // The senders that post chat: IRC and Helix, used the same way. Part of TwitchChat, whose session they use.
    public static partial class TwitchChat
    {
        /// <summary>A PRIVMSG on the IRC connection. Twitch doesn't say whether it arrived (a NOTICE may, later).</summary>
        private sealed class IrcSender : ChatSender
        {
            public override SendOutcome Send(Session session, Connection connection, Outgoing message, out string problem)
            {
                problem = null;
                connection.write("PRIVMSG #" + session.channel + " :" + message.text);
                return SendOutcome.Sent;
            }
        }
    }
}
