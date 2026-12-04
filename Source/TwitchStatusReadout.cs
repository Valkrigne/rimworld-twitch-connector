using UnityEngine;
using Valkrigne.StatusReadout;
using Verse;

namespace TwitchConnector
{
    /// <summary>
    /// The connection state as a line under the date (bottom right), drawn by <see cref="StatusReadout"/>.
    /// One short line whatever the state, so it fits the narrow date column: the color says connected, connecting
    /// or needs attention; the tooltip has the full status. Shown only while the connection is enabled.
    /// </summary>
    internal static class TwitchStatusReadout
    {
        internal static void Register() =>
            StatusReadout.Register("valkrigne.twitchconnector", Text, () => StateColor(TwitchChat.State), () => TwitchChat.Status);

        private static string Text()
        {
            TwitchConnectorSettings settings = TwitchConnectorMod.Settings;
            if (settings == null || !settings.enabled)
                return null;
            // From the settings rather than TwitchChat.Channel, which is only set while a session runs.
            string channel = TwitchChat.NormalizeChannel(settings.channel);
            if (channel.NullOrEmpty())
                return "TwitchConnector_ReadoutNoChannel".Translate();
            return (settings.mode == ConnectionMode.ReadOnly ? "TwitchConnector_ReadoutReadOnly" : "TwitchConnector_Readout").Translate(channel);
        }

        private static readonly Color Green = new Color(0.45f, 0.9f, 0.45f);
        private static readonly Color Yellow = new Color(1f, 0.85f, 0.35f);
        private static readonly Color Red = new Color(1f, 0.4f, 0.4f);

        private static Color StateColor(BotState state)
        {
            switch (state)
            {
                case BotState.Connected: return Green;
                case BotState.Connecting:
                case BotState.Reconnecting: return Yellow;
                default: return Red; // NotLoggedIn, LoginExpired (Off isn't drawn)
            }
        }
    }
}
