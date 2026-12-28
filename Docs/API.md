# Twitch Connector API

Reference for mods built on Twitch Connector. Everything is in the `TwitchConnector` namespace, in `TwitchConnector.dll`. The status readout line has its own small API, in `Valkrigne.StatusReadout.dll` (see [the end of this page](#statusreadout)).

## Setup

1. In your `About.xml`, depend on `valkrigne.twitchconnector` and load after it:

   ```xml
   <modDependencies>
     <li>
       <packageId>valkrigne.twitchconnector</packageId>
       <displayName>Twitch Connector</displayName>
     </li>
   </modDependencies>
   <loadAfter>
     <li>valkrigne.twitchconnector</li>
   </loadAfter>
   ```

2. Reference `TwitchConnector.dll` without copying it into your mod (`<Private>false</Private>`). Twitch Connector's own copy is the one that loads.

3. The player sets up the connection in **Options → Mod settings → Twitch Connector**. Your mod never handles channels, logins or tokens.

## Quick start

```csharp
using TwitchConnector;

// Post, if there's a bot account to post as.
if (TwitchChat.CanSend)
    TwitchChat.Send("A new colonist has landed!");

// React to a command. Subscribe once, e.g. from your Mod constructor.
TwitchChat.Subscribe(OnJoin, new ChatFilter { Keywords = new[] { "!join" } });

static void OnJoin(ChatMessage msg)
{
    if (!msg.text.Trim().StartsWith("!join", StringComparison.OrdinalIgnoreCase))
        return; // keywords match anywhere in the text, so check the command yourself
    if (string.Equals(msg.login, TwitchChat.BotLogin, StringComparison.OrdinalIgnoreCase))
        return; // the bot's own account
    // ...
}

// Subs, raids, announcements, ...
TwitchChat.UserNoticeReceived += notice =>
{
    if (notice.tags.TryGetValue("msg-id", out string kind) && kind == "raid")
        Log.Message(notice.displayName + " raided with " + notice.tags["msg-param-viewerCount"] + " viewers");
};
```

## Delivery and threading

- The connection runs on background threads. `MessageReceived`, `UserNoticeReceived` and subscription handlers are always called on **the main thread**, **only while a game is running**, in the order Twitch sent them. A message usually arrives on the next frame.
- Chat and notices are interleaved in arrival order.
- Outside a game (main menu, loading), messages wait in a queue, and are handed over once the game runs. A subscription with `ChatFilter.SkipBacklog` doesn't get them. Ordinary chat is trimmed to the newest 500 messages by default; players can set this from 50 to 1000 in the settings ("Waiting messages kept"). Notices and cheers (chat messages with a `bits` tag) are kept, up to 10,000 items in all, so subs and bits aren't lost while the player is at the menu.
- A handler that throws is logged, and the other handlers still run.
- Handlers can subscribe and unsubscribe from inside a handler.

## `TwitchChat`

`public static class TwitchChat`: the connection, and the API other mods use.

### Sending

| Member | Description |
|---|---|
| `static bool Send(string text)` | Queues a message for the channel. Returns `false`, sending nothing, if `text` is null or whitespace, if `CanSend` is false, or if 100 messages are already waiting. Line breaks become spaces, the text is trimmed, and anything past 500 characters is cut. Queued messages wait through reconnects. They're sent no faster than 20 per 30 seconds, Twitch's limit for a normal account. |
| `static bool CanSend` | `true` when `Send` can queue messages: `Mode` is `Authenticated`, and `State` is not `Off`, `NotLoggedIn` or `LoginExpired`. It's also true while connecting or reconnecting, because messages wait for the connection. |

Twitch can still reject a message that was queued, for example in followers-only or emote-only chat. The reason goes to `LastNotice`. `Send` doesn't report it.

IRC can't post slash commands such as `/announce`; Twitch stopped accepting those over IRC in 2023. To post as an action (`/me`), send `"\u0001ACTION " + text + "\u0001"`.

### Receiving

| Member | Description |
|---|---|
| `static event Action<ChatMessage> MessageReceived` | Every chat message from the channel, bots included (no filtering). |
| `static ChatSubscription Subscribe(Action<ChatMessage> handler, ChatFilter filter = null)` | Calls `handler` for chat messages that pass `filter`. With a null filter, that's every message except bots (`IgnoreBots` is on by default). The filter is copied, so changing it afterwards has no effect. Throws `ArgumentNullException` if `handler` is null. Returns a `ChatSubscription`: dispose it to stop. |
| `static event Action<ChatMessage> UserNoticeReceived` | Twitch's `USERNOTICE` events: subs, resubs, gift subs, raids, announcements and others. See [User notices](#user-notices). Works in read-only mode too. |

### Connection state

| Member | Description |
|---|---|
| `static BotState State` | Where the connection is. See `BotState`. |
| `static bool IsConnected` | `State == BotState.Connected`. |
| `static ConnectionMode Mode` | The running connection's mode, from the settings. |
| `static string Status` | Human-readable status for display, e.g. `"Connecting to #channel..."`. |
| `static string Channel` | The channel: lowercase, no `#`. `null` when stopped. |
| `static string BotLogin` | The bot account's login, once known. `null` in read-only mode. Compare it with `ChatMessage.login`, ignoring case, to skip the bot's own messages. |
| `static string LastNotice` | The last `NOTICE` Twitch sent, such as why a message was rejected, or `null`. |
| `static int Drops` | How many times an established connection dropped unexpectedly. Restarts from the settings and Twitch's own `RECONNECT` requests don't count. |
| `static int Connects` | How many times it joined the channel. |
| `static string NormalizeChannel(string channel)` | Trims, strips a leading `#` and lowercases a channel name. A null channel gives `""`. |

`Drops` and `Connects` only ever increase. Keep the values you last saw and compare them to tell that the connection went down and came back, for example to warn that events in between were missed.

## `ChatMessage`

`public class ChatMessage`: a chat message or user notice.

### Fields

| Field | Description |
|---|---|
| `string login` | The chatter's login name (lowercase). |
| `string displayName` | Their display name, or `login` if Twitch sent none. It may be in another script than `login` (localized names). |
| `string text` | The message. Empty for a user notice that has no message. |
| `string color` | Their name color as `#RRGGBB`, or empty if they never set one. |
| `IReadOnlyDictionary<string, string> tags` | Twitch's IRC tags, as sent: for example `user-id`, `badges`, `badge-info`, `mod`, `subscriber`, `bits`, `msg-id`, `msg-param-*`. Values are unescaped. |

Use `tags["user-id"]` to recognize a chatter: logins can be renamed, user IDs can't.

### Roles and badges

| Member | Description |
|---|---|
| `bool HasBadge(string badge)` | Whether the chatter shows that badge, e.g. `"moderator"`, `"subscriber"`, `"vip"`, `"bot-badge"`. Ignores case. |
| `bool IsBot` | Shows Twitch's Chat Bot badge (`bot-badge`), as Nightbot does. A bot without the badge can't be told apart from a person. |
| `bool IsBroadcaster` | The channel's owner. |
| `bool IsModerator` | A moderator. Not true for the broadcaster unless they also have the badge, so check `IsModerator \|\| IsBroadcaster` for "mod or above". |
| `bool IsVip` | A VIP. |
| `bool IsSubscriber` | Subscribed, founders included. |
| `int SubMonths` | Months subscribed, from the `badge-info` tag, or 0. |
| `int SubTier` | 0 if not subscribed, else 1, 2 or 3. It's a best guess from the subscriber badge's version, which Twitch doesn't document. Prime and founders count as 1. For the exact tier, read `msg-param-sub-plan` on a sub notice. |

These work on user notices too, for the user the notice is about.

## `ChatFilter`

`public sealed class ChatFilter`: which messages a subscription gets. It's copied when you subscribe.

| Field | Description |
|---|---|
| `IEnumerable<string> Keywords` | The text contains any of these, ignoring case, **also inside longer words** (`"!join"` matches `"!joining"` and `"hi !join"`). Null or empty: no restriction. |
| `IEnumerable<string> Users` | The chatter's login is one of these, ignoring case. A leading `@` or `#` is ignored. Null or empty: no restriction. |
| `bool IgnoreBots` | Leave out bot accounts (`ChatMessage.IsBot`). **On by default**. Set it to `false` to get them. |
| `bool SkipBacklog` | Leave out the backlog: chat that arrived before the running game started, at the main menu or while it loaded. Off by default. Use it for commands, which shouldn't answer chat sent before the game was there to hear it. Each new or loaded game has its own backlog. |

With both `Keywords` and `Users` set, a message needs a keyword **and** a listed user.

Because keywords match anywhere, a command handler should check that the message starts with the command itself:

```csharp
static bool IsCommand(string text, string command)
{
    text = text?.Trim() ?? "";
    return text.StartsWith(command, StringComparison.OrdinalIgnoreCase) &&
        (text.Length == command.Length || char.IsWhiteSpace(text[command.Length]));
}
```

## `ChatSubscription`

`public sealed class ChatSubscription : IDisposable`: returned by `TwitchChat.Subscribe`.

| Member | Description |
|---|---|
| `void Dispose()` | Stops the subscription. Safe from inside its own handler, and more than once. |
| `bool Disposed` | Whether it has been disposed. |

## Enums

### `ConnectionMode`

| Value | Meaning |
|---|---|
| `ReadOnly` | Joined anonymously (a `justinfan` login). Reads chat, can't post. No account needed. |
| `Authenticated` | Logged in as a bot account. Reads and posts. |

### `BotState`

| Value | Meaning |
|---|---|
| `Off` | Disabled in the settings. |
| `NotLoggedIn` | No bot account, or no channel, set up. |
| `Connecting` | Connecting or logging in. |
| `Connected` | In the channel. |
| `Reconnecting` | Lost the connection; retrying by itself. |
| `LoginExpired` | Twitch rejected the token and it couldn't be refreshed. The player has to log in again. |

## User notices

`UserNoticeReceived` gets Twitch's `USERNOTICE` events as `ChatMessage`s:

- `login`, `displayName` and `color` are the user's: the subscriber, the gifter, the raider, the announcer.
- `text` is the message they attached, or empty.
- `tags["msg-id"]` says which event it is. Common values: `sub`, `resub`, `subgift`, `submysterygift`, `giftpaidupgrade`, `raid`, `announcement`.
- The `msg-param-*` tags carry the details, for example `msg-param-sub-plan` (`Prime`, `1000`, `2000`, `3000`), `msg-param-cumulative-months`, `msg-param-recipient-user-name`, `msg-param-mass-gift-count`, `msg-param-viewerCount`, `msg-param-color` (an announcement's color).

Cheers are not notices. They're ordinary chat messages with a `bits` tag, and arrive through `MessageReceived` and subscriptions.

## `TwitchChatTesting`

`public static class TwitchChatTesting`: a simulated connection for automated tests, such as Pickle scenarios, of mods built on Twitch Connector. It only works in **dev mode**, so it can never take over a player's real chat.

| Member | Description |
|---|---|
| `static void Begin(string channel = "testchannel", string botLogin = "testbot")` | Stops the real connection, if any, and acts as a connected bot account: `State` is `Connected`, `CanSend` is true, `BotLogin` is `botLogin`, and nothing reaches Twitch. Chat already queued from the real connection is dropped. Calling it again starts afresh. Throws `InvalidOperationException` outside dev mode. |
| `static bool Active` | Whether a simulated connection is running. |
| `static void Inject(ChatMessage message)` | Queues a chat message as if it came from Twitch. It's delivered like real chat: on the main thread, during a game, normally the next frame. Put Twitch's tags in `tags` (`user-id`, `badges`, `mod`, ...); null means none. `login` is required; null `displayName`, `text`, `color` and `tags` are filled in. |
| `static void InjectNotice(ChatMessage notice)` | The same, for `UserNoticeReceived`. |
| `static IReadOnlyList<string> Sent` | What mods sent since `Begin` or `ClearSent`, oldest first, as it would have been posted (after `Send`'s cleanup). |
| `static void ClearSent()` | Empties `Sent`. |
| `static void End()` | Ends the simulation and restarts the real connection from the settings. |

`Inject` and `InjectNotice` throw `InvalidOperationException` before `Begin`, `ArgumentNullException` for a null message, and `ArgumentException` for a message without a `login`.

```csharp
TwitchChatTesting.Begin();
TwitchChatTesting.Inject(new ChatMessage
{
    login = "alice", displayName = "Alice", text = "!join",
    tags = new Dictionary<string, string> { ["user-id"] = "123", ["badges"] = "subscriber/6" },
});
// A frame later, MessageReceived and subscriptions have it.
// What mods sent in reply is in TwitchChatTesting.Sent.
TwitchChatTesting.End();
```

## `StatusReadout`

`Valkrigne.StatusReadout.StatusReadout`, in `Valkrigne.StatusReadout.dll`: one-line readouts under the date, at the bottom right of the map. It has no Twitch code in it. To use it in your own mod, ship the DLL in your `Assemblies` folder, reference it, and add Harmony as a dependency. Several mods can ship it: they all use whichever copy loads first, and their lines stack. Everything runs on the main thread.

| Member | Description |
|---|---|
| `static void Register(string id, Func<string> text, Func<Color> color = null, Func<string> tooltip = null)` | Adds a line, or replaces the one with the same `id` (use your packageId). `text` is read each frame; null or empty hides the line, and long text is cut with "...". `color` defaults to white. `tooltip` is built only on hover; null means none. Lines are drawn top to bottom in the order they were first registered. |
| `static void Unregister(string id)` | Removes a line. |
| `const float LineHeight` | `22`: the height of one line. |

```csharp
Valkrigne.StatusReadout.StatusReadout.Register("your.packageid",
    text: () => enabled ? "● My mod: running" : null,
    color: () => Color.green,
    tooltip: () => "Full status here");
```
