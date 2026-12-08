# In-game tests (Pickle)

Scenarios in `Features/` check the connector inside a running game, using the
[Pickle](https://github.com/RimWorks/Rimworld-Pickle) mod: chat and notices reaching `MessageReceived`,
`UserNoticeReceived` and subscriptions on the main thread, in order; subscription filters; and what `Send` posts.
Chat goes through the simulated connection (`TwitchChatTesting`), so nothing reaches Twitch and no login is needed.
The unit tests in `../Tests` cover the parsing, filters, queue and sending that don't need a game. The real network
connection and the Twitch login aren't tested by either.

## Setup

1. Subscribe to Pickle and RimLogging on the Workshop. Enable them with Harmony and this mod, and turn on dev mode.
2. Build the steps: `dotnet build Source/Steps -c Release` (writes `Pickle/Assemblies/TwitchConnector.Steps.dll`).
   Its Pickle reference is version 7: keep it in step with the installed Pickle's major version.
3. Record the fixture once. A fixture is the saved game every scenario starts from
   (`Given the save "twitch-connector-colony" is loaded`). Any colony will do:
   1. Start a small colony and unpause for a moment once you're on the map.
   2. Open Pickle's runner from the debug actions menu, choose **Save fixture**, pick this mod and name it
      `twitch-connector-colony`.
   3. Pickle writes it into the copy of the mod the game loaded (your game's `Mods` folder, not this repo):
      `Mods/rimworld-twitch-connector/Pickle/Fixtures/twitch-connector-colony.rws`. If that folder isn't writable it
      uses `PickleFixtures/` in the RimWorld save data folder and logs where. Copy the file into this repo's
      `Pickle/Fixtures/` and commit it.

   Re-record it if a game update stops the old save loading.

## Running

- In game: the Pickle runner in the debug actions menu.
- Unattended: start RimWorld with `-pickle-run="Twitch Connector"`; reports go to `-pickle-report-dir`.

Other mods built on the connector (Name Giveaway, Twitch Colonists) also react to the simulated chat if they're
enabled; that's harmless here, but a run is quickest with only this mod.

A subscription handler that throws is logged as an error and doesn't stop the others; that isn't tested in game,
because Pickle fails any scenario that logs an error.
