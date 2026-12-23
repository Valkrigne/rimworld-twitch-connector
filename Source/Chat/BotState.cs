namespace TwitchConnector
{
    public enum BotState
    {
        Off,          // disabled in the settings
        NotLoggedIn,  // no bot account (or no channel) set up
        Connecting,
        Connected,
        Reconnecting, // lost the connection; retrying by itself
        LoginExpired, // Twitch rejected the token and it couldn't be refreshed: log in again
    }
}
