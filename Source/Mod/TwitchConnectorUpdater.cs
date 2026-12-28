using UnityEngine;
using Verse;

namespace TwitchConnector
{
    /// <summary>
    /// Runs every frame on the main thread, at the main menu too: saves refreshed tokens at once, and during a game
    /// hands chat messages to <see cref="TwitchChat.MessageReceived"/> and subscriptions. A Unity object of its own
    /// rather than a patch on the game's update, so nothing in the game can skip it.
    /// </summary>
    internal sealed class TwitchConnectorUpdater : MonoBehaviour
    {
        internal static void Create()
        {
            var host = new GameObject("TwitchConnector");
            DontDestroyOnLoad(host); // survives scene changes (main menu <-> game)
            host.AddComponent<TwitchConnectorUpdater>();
        }

        private static Game dispatchingFor; // the game chat was last handed to
        private const int DispatchBudgetMs = 4; // of each frame, at most, for handing chat to mods

        private void Update()
        {
            try
            {
                TwitchConnectorMod.SaveRefreshedTokens();
                if (Current.ProgramState == ProgramState.Playing)
                {
                    if (Current.Game != dispatchingFor) // a new or loaded game: what's waiting is its backlog
                    {
                        dispatchingFor = Current.Game;
                        TwitchChat.GameStarted();
                    }
                    TwitchChat.DispatchIncoming(DispatchBudgetMs, TwitchConnectorMod.Settings.maxPerFrame); // a big backlog goes out over several frames
                }
            }
            catch (System.Exception e)
            {
                Log.ErrorOnce("[Twitch Connector] Update failed: " + e, 0x5D1C0A7);
            }
        }
    }
}
