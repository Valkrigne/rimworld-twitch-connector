# Twitch Connector

A RimWorld framework mod that connects the game to your Twitch channel's chat, so other mods can read chat and post to it. No server or separate program: the mod talks to Twitch directly. On its own it does nothing but show the connection status.

## Setup

In **Options → Mod settings → Twitch Connector**, tick **Connect to Twitch chat**, enter your channel name and pick a mode:

- **Read-only (no login)**: joins chat anonymously (a `justinfan` login). Mods can read chat but can't post. Nothing else to set up.
- **Bot account (reads and posts)**: logs in as a Twitch bot account and posts over the chat connection (IRC).
- **Bot account with announcements**: the same, but posts through Twitch's API (Helix), and mods can post chosen messages as Twitch announcements (highlighted in the channel's accent colour). Twitch only takes announcements from the broadcaster and moderators, and the login must allow them (`user:write:chat` and `moderator:manage:announcements`; log in again after choosing this mode). Otherwise they're posted as ordinary chat messages (over IRC if the login lacks `user:write:chat`). The settings show which applies. Because Twitch answers each API message, "Last notice from Twitch" says why when the channel's chat settings refuse one (e.g. `followers_only`); it doesn't get past those settings, making the bot a moderator does.
  1. **Twitch app** (only for "Log in with Twitch"): register an app at [dev.twitch.tv/console](https://dev.twitch.tv/console) with category *Chat Bot*, client type *Public* and OAuth redirect URL `http://localhost`, and paste its client ID into the settings. (If a build ships with a client ID baked in, this field is hidden.)
  2. Log in, either way:
     - **Log in with Twitch**: the settings show a code. Open twitch.tv/activate in a browser where you're logged in **as the bot account** and enter it.
     - **Use a token instead**: paste a user access token for the bot account with the `chat:read` and `chat:edit` scopes (for announcements, also `user:write:chat` and `moderator:manage:announcements`). Pasted tokens can't be renewed by the mod; paste a new one when it expires.
  3. Use **Send test message** to check it can post.

While enabled, a line under the date (bottom right of the map) shows the state at a glance: green when connected, yellow while connecting, red when it needs attention (no channel, not logged in, login expired). Hover it for the full status.

The tokens are saved in RimWorld's mod settings file, encrypted for the current user with `ProtectedData` (Windows' DPAPI; on macOS and Linux, Mono's equivalent with its key in `~/.config/.mono/keypairs`). They are never shown on screen or written to the log. If they can't be decrypted (e.g. a settings file copied from another PC), the mod treats it as logged out. If they can't be encrypted, they aren't saved at all rather than saved in plain text. **Log out** also asks Twitch to revoke the token. Logging in with Twitch also stores a refresh token; the mod renews the login with it when Twitch expires the token. If Twitch won't renew it (or you revoke access), the status says the login expired and you log in again.

Twitch lets a normal account post 20 messages per 30 seconds in a channel; the mod queues messages and sends them no faster than that. If Twitch rejects a message (e.g. followers-only chat), the reason shows as "Last notice from Twitch" in the settings: always in the announcements mode (which posts through Twitch's API), and in the bot account mode only when Twitch sends a notice.

## For mod authors

Add Twitch Connector as a dependency (`valkrigne.twitchconnector`, and load after it), reference `TwitchConnector.dll` without copying it, and use `TwitchConnector.TwitchChat`:

```csharp
using TwitchConnector;

if (TwitchChat.CanSend)
    TwitchChat.Send("A new colonist has landed!");

// Highlighted as an announcement where the settings and the bot's role allow it, else an ordinary chat message:
TwitchChat.Announce("A raid is coming!");

// Every message:
TwitchChat.MessageReceived += msg =>
    Log.Message(msg.displayName + ": " + msg.text); // msg.tags has Twitch's IRC tags (badges, bits, ...)

// Only some messages: text containing a keyword (any case, also inside words) and/or from given users.
ChatSubscription sub = TwitchChat.Subscribe(msg => Join(msg.login),
    new ChatFilter { Keywords = new[] { "!join" }, Users = new[] { "somechatter" } });
sub.Dispose(); // stop
```

- `ChatMessage`: `login`, `displayName`, `text`, `color` (`#RRGGBB` or empty), `tags`.
- `ChatMessage` roles: `IsBroadcaster`, `IsModerator`, `IsVip`, `IsSubscriber` (founders too), `SubMonths` (0 if not subscribed), `SubTier` (0 if not subscribed, else 1–3: a best guess from the subscriber badge; Prime and founders count as 1; the exact tier only comes with sub events, in `msg-param-sub-plan`). They also work on `UserNoticeReceived` events.
- `ChatMessage.HasBadge("bot-badge")` (or `"moderator"`, `"subscriber"`, ...): whether the chatter shows that badge, for `MessageReceived` handlers.
- `ChatFilter`: `Keywords` (any of them), `Users` (logins, any case, `@` ignored). Empty or null means no restriction; with both set, a message needs a keyword **and** a listed user. Bot accounts (`ChatMessage.IsBot`: Twitch's Chat Bot badge, `bot-badge`, as Nightbot shows) are left out by default, also with no filter; set `IgnoreBots = false` to get them. `SkipBacklog = true` leaves out chat that arrived before the running game started (at the main menu or while it loaded), for commands that should only answer live chat. It's copied when subscribing.
- `Subscribe` returns a `ChatSubscription`; `Dispose()` it to stop. Safe from inside the handler, and more than once.
- `Send(text)` queues a message and returns false if `CanSend` is false (read-only mode, disabled, not logged in, login expired) or 100 messages are already waiting. Messages wait through reconnects. Line breaks become spaces; text is cut at 500 characters.
- `Mode` (`ReadOnly`, `Authenticated`, `AuthenticatedWithAnnouncements`; `Mode.IsBotAccount()` is true for both bot account modes), `CanSend`, `CanAnnounce`, `IsConnected`, `State` (`Off`, `NotLoggedIn`, `Connecting`, `Connected`, `Reconnecting`, `LoginExpired`), `Status`, `Channel`, `BotLogin` (null in read-only mode), `LastNotice`.
- `UserNoticeReceived` gets Twitch's USERNOTICE events (subs, resubs, gift subs, raids, announcements, ...) as `ChatMessage`s: `login`/`displayName`/`color` are the user's, `text` their message (or empty), `tags["msg-id"]` the kind of event and the `msg-param-*` tags its details. Works in read-only mode.
- `Drops` and `Connects` count unexpected drops of an established connection and joins of the channel; compare with values you saw earlier to tell when it went down and came back.
- `MessageReceived`, `UserNoticeReceived` and subscriptions are called on the main thread while a game is running, in arrival order. Outside a game, ordinary chat is trimmed to the newest 500 messages (50–1000 in the settings); notices and cheers (messages with a `bits` tag) are kept until a game is running. A handler that throws is logged and doesn't stop the others.

## Status readout (reusable)

The line under the date is drawn by `Valkrigne.StatusReadout.dll` (source in `Source/StatusReadout/`), which has no Twitch code in it. To use it in another mod, ship the DLL in that mod's `Assemblies` folder, reference it, add Harmony as a dependency, and register a line from your `Mod` constructor:

```csharp
Valkrigne.StatusReadout.StatusReadout.Register("your.packageid",
    text: () => enabled ? "● My mod: running" : null, // null hides the line
    color: () => Color.green,
    tooltip: () => "Full status here");
```

Several mods can ship the same DLL: they all use whichever copy loads first, and their lines stack in the order they registered. Only add to its API, never change it, so mods built against an older copy keep working.

## Building

Targets .NET Framework 4.7.2 and references RimWorld's own DLLs. Tell the build where your RimWorld `Managed` folder is, in one of these ways:

1. Copy `Source/RimWorldPath.props.example` to `Source/RimWorldPath.props` and set the path in it. That file isn't committed, so each machine keeps its own.
2. Set the `RIMWORLD_MANAGED` environment variable, or pass `-p:RimWorldManaged=<path>` to `dotnet build`.
3. Do nothing, if RimWorld is in the default Steam location on Windows, Linux or macOS.

Then run `dotnet build -c Release` from `Source/`. It builds `TwitchConnector.dll` and `Valkrigne.StatusReadout.dll` into `1.6/Assemblies/`, which `loadFolders.xml` loads for both 1.6 and 1.7.

To bake in a client ID, set `TwitchAuth.BakedClientId` in `Source/Api/TwitchAuth.cs`. A public app's client ID isn't a secret.

- Supports RimWorld 1.6 and 1.7
- Requires [Harmony](https://steamcommunity.com/sharedfiles/filedetails/?id=2009463077)

## Tests

- Unit tests (IRC line parsing, badges, subscription filters, the incoming queue, sending): `dotnet test Tests` from the repo root. They load RimWorld's DLLs from the same path as the build.
- In-game tests with the Pickle mod (delivery to mods on the main thread, order, filters, sending through the simulated connection): see [Pickle/README.md](Pickle/README.md).

## License

MIT, see [LICENSE](LICENSE).
