using LudeonTK;
using Verse;

namespace TwitchConnector
{
    /// <summary>Dev-mode tools in the debug actions menu, under "Twitch".</summary>
    internal static class TwitchDevTools
    {
        [DebugAction("Twitch", "[DEV] simulated twitch message", allowedGameStates = AllowedGameStates.Playing)]
        private static void SimulatedMessage() => Find.WindowStack.Add(new Dialog_SimulatedMessage());
    }
}
