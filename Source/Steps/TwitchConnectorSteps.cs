using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using RimWorks.Pickle;
using Verse;

namespace TwitchConnector.Steps
{
    /// <summary>
    /// Steps for the connector's own behavior in a running game: chat and notices from the simulated connection
    /// (TwitchChatTesting) reaching MessageReceived, UserNoticeReceived and subscriptions on the main thread, and what
    /// Send posts. Subscriptions are made by the steps and named, so a scenario can check what each one got.
    /// </summary>
    [PickleSteps]
    public class TwitchConnectorSteps
    {
        /// <summary>What a listener got, in order: "chat:alice:text" or "notice:alice:msg-id".</summary>
        private class Listener
        {
            public readonly List<string> got = new List<string>();
            public bool offMainThread;
            public ChatSubscription subscription;

            public void Record(string entry)
            {
                if (!UnityData.IsInMainThread)
                    offMainThread = true;
                got.Add(entry);
            }
        }

        private readonly Listener events = new Listener(); // MessageReceived and UserNoticeReceived together
        private readonly Dictionary<string, Listener> subscriptions = new Dictionary<string, Listener>();
        private bool hooked;

        // ---- The simulated connection ----

        [Given("the Twitch connection is simulated")]
        public void Simulate(PickleContext ctx)
        {
            ctx.Require(Prefs.DevMode, "the simulated Twitch connection needs dev mode");
            TwitchChatTesting.Begin();
            if (!hooked)
            {
                TwitchChat.MessageReceived += OnMessage;
                TwitchChat.UserNoticeReceived += OnNotice;
                hooked = true;
            }
        }

        [When("the simulated connection ends")]
        public void EndSimulation(PickleContext ctx) => TwitchChatTesting.End();

        [Then("the connection is simulated as {string} in {string}")]
        public void IsSimulated(PickleContext ctx, string bot, string channel) =>
            ctx.Assert(TwitchChatTesting.Active && TwitchChat.IsConnected && TwitchChat.CanSend &&
                       TwitchChat.BotLogin == bot && TwitchChat.Channel == channel,
                $"the connection should be simulated as {bot} in #{channel}; {Connection()}");

        /// <summary>Back to what the player's settings say: off if the connection is disabled, else (re)connecting.</summary>
        [Then("the connection follows the settings again")]
        public void FollowsSettings(PickleContext ctx)
        {
            ctx.Assert(!TwitchChatTesting.Active && TwitchChat.Status != "Connected (simulated)", $"the simulation should have ended; {Connection()}");
            TwitchConnectorSettings settings = TwitchConnectorMod.Settings;
            if (!settings.enabled)
                ctx.Assert(TwitchChat.State == BotState.Off, $"the connection is disabled in the settings, so it should be off; {Connection()}");
        }

        [AfterScenario]
        public void Restore()
        {
            if (hooked)
            {
                TwitchChat.MessageReceived -= OnMessage;
                TwitchChat.UserNoticeReceived -= OnNotice;
                hooked = false;
            }
            foreach (Listener listener in subscriptions.Values)
                listener.subscription?.Dispose();
            subscriptions.Clear();
            events.got.Clear();
            events.offMainThread = false;
            TwitchChatTesting.End();
        }

        private void OnMessage(ChatMessage m) => events.Record("chat:" + m.login + ":" + m.text);
        private void OnNotice(ChatMessage m) => events.Record("notice:" + m.login + ":" + (m.tags.TryGetValue("msg-id", out string id) ? id : ""));

        private static string Connection() =>
            $"state: {TwitchChat.State}, status: {TwitchChat.Status}, can send: {TwitchChat.CanSend}, bot: {TwitchChat.BotLogin ?? "none"}, channel: {TwitchChat.Channel ?? "none"}";

        // ---- Subscriptions ----

        [Given("a subscription {string} to all chat")]
        public void SubscribeAll(PickleContext ctx, string name) => Subscribe(ctx, name, null);

        [Given("a subscription {string} to messages containing {string}")]
        public void SubscribeKeyword(PickleContext ctx, string name, string keyword) =>
            Subscribe(ctx, name, new ChatFilter { Keywords = new[] { keyword } });

        [Given("a subscription {string} to messages from {string}")]
        public void SubscribeUser(PickleContext ctx, string name, string user) =>
            Subscribe(ctx, name, new ChatFilter { Users = new[] { user } });

        [Given("a subscription {string} to all chat, bots included")]
        public void SubscribeWithBots(PickleContext ctx, string name) => Subscribe(ctx, name, new ChatFilter { IgnoreBots = false });

        /// <summary>Disposes itself from inside its handler, after its first message.</summary>
        [Given("a subscription {string} that stops after one message")]
        public void SubscribeOnce(PickleContext ctx, string name)
        {
            Subscribe(ctx, name, null);
            Listener listener = subscriptions[name];
            listener.subscription.Dispose();
            listener.subscription = TwitchChat.Subscribe(m =>
            {
                listener.Record("chat:" + m.login + ":" + m.text);
                listener.subscription.Dispose();
            });
        }

        [When("subscription {string} is stopped")]
        public void Stop(PickleContext ctx, string name) => RequireSubscription(ctx, name).subscription.Dispose();

        private void Subscribe(PickleContext ctx, string name, ChatFilter filter)
        {
            ctx.Require(!subscriptions.ContainsKey(name), $"there is already a subscription '{name}'");
            var listener = new Listener();
            listener.subscription = TwitchChat.Subscribe(m => listener.Record("chat:" + m.login + ":" + m.text), filter);
            subscriptions[name] = listener;
        }

        private Listener RequireSubscription(PickleContext ctx, string name)
        {
            ctx.Require(subscriptions.TryGetValue(name, out Listener listener), $"no subscription '{name}'");
            return listener;
        }

        // ---- Chat in ----

        [When("{string} posts {string} in chat")]
        public Task Types(PickleContext ctx, string login, string text) => Inject(ctx, login, text, notice: false);

        /// <summary>Twitch's Chat Bot badge, with the badges Nightbot sends.</summary>
        [When("the chat bot {string} posts {string} in chat")]
        public Task BotTypes(PickleContext ctx, string login, string text) =>
            Inject(ctx, login, text, notice: false, ("badges", "moderator/1,subscriber/24,bot-badge/1"), ("mod", "1"));

        [When("{string} cheers {int} bits in chat")]
        public Task Cheers(PickleContext ctx, string login, int bits) =>
            Inject(ctx, login, "Cheer" + bits, notice: false, ("bits", bits.ToString()));

        /// <summary>A USERNOTICE: sub, resub, subgift, raid, ...</summary>
        [When("{string} sends a {word} notice")]
        public Task Notice(PickleContext ctx, string login, string msgId) =>
            Inject(ctx, login, "", notice: true, ("msg-id", msgId));

        /// <summary>Several lines queued in the same frame, so they're delivered together: "alice: hi | bob sub | carol: yo".</summary>
        [When("this arrives at once: {string}")]
        public async Task Burst(PickleContext ctx, string lines)
        {
            foreach (string line in lines.Split('|').Select(l => l.Trim()).Where(l => l.Length > 0))
            {
                int colon = line.IndexOf(':');
                if (colon > 0)
                    Queue(ctx, line.Substring(0, colon).Trim(), line.Substring(colon + 1).Trim(), notice: false);
                else
                {
                    string[] parts = line.Split(' ');
                    ctx.Require(parts.Length == 2, $"'{line}' should be 'login: text' or 'login msg-id'");
                    Queue(ctx, parts[0], "", notice: true, ("msg-id", parts[1]));
                }
            }
            await ctx.WaitFrames(2);
        }

        private async Task Inject(PickleContext ctx, string login, string text, bool notice, params (string key, string value)[] tags)
        {
            Queue(ctx, login, text, notice, tags);
            await ctx.WaitFrames(2); // delivered on the next frame, like real chat
        }

        private static void Queue(PickleContext ctx, string login, string text, bool notice, params (string key, string value)[] tags)
        {
            ctx.Require(TwitchChatTesting.Active, "chat needs the step 'the Twitch connection is simulated' first");
            var all = new Dictionary<string, string> { ["user-id"] = "test-" + login, ["display-name"] = login };
            foreach ((string key, string value) in tags)
                all[key] = value;
            var message = new ChatMessage { login = login, displayName = login, text = text, tags = all };
            if (notice)
                TwitchChatTesting.InjectNotice(message);
            else
                TwitchChatTesting.Inject(message);
        }

        // ---- What arrived ----

        /// <summary>Everything MessageReceived and UserNoticeReceived raised, in order: "chat:alice:hi, notice:bob:sub".</summary>
        [Then("the events raised were {string}")]
        public void EventsWere(PickleContext ctx, string expected) => AssertGot(ctx, "the events", events, expected);

        [Then("subscription {string} got {string}")]
        public void SubscriptionGot(PickleContext ctx, string name, string expected) =>
            AssertGot(ctx, $"subscription '{name}'", RequireSubscription(ctx, name), expected);

        [Then("subscription {string} got nothing")]
        public void SubscriptionGotNothing(PickleContext ctx, string name) =>
            AssertGot(ctx, $"subscription '{name}'", RequireSubscription(ctx, name), "");

        [Then("everything was delivered on the main thread")]
        public void MainThread(PickleContext ctx) =>
            ctx.Assert(!events.offMainThread && subscriptions.Values.All(l => !l.offMainThread),
                "a handler was called off the main thread");

        private static void AssertGot(PickleContext ctx, string who, Listener listener, string expected)
        {
            string[] want = expected.Split(',').Select(e => e.Trim()).Where(e => e.Length > 0).ToArray();
            string got = listener.got.Count == 0 ? "nothing" : string.Join(", ", listener.got);
            ctx.Assert(listener.got.SequenceEqual(want), $"{who} should have got {(want.Length == 0 ? "nothing" : string.Join(", ", want))}; got {got}");
        }

        // ---- Chat out ----

        [When("a mod sends {string}")]
        public void ModSends(PickleContext ctx, string text) =>
            ctx.Assert(TwitchChat.Send(text.Replace("\\n", "\n")), $"Send should accept '{text}'; {Connection()}");

        [When("a mod sends a {int}-character message")]
        public void ModSendsLong(PickleContext ctx, int length) =>
            ctx.Assert(TwitchChat.Send(new string('x', length)), $"Send should accept a {length}-character message; {Connection()}");

        [Then("sending {string} is refused")]
        public void SendRefused(PickleContext ctx, string text) =>
            ctx.Assert(!TwitchChat.Send(text), $"Send should refuse '{text}'; {Connection()}");

        [Then("the channel got {string}")]
        public void ChannelGot(PickleContext ctx, string text) =>
            ctx.Assert(TwitchChatTesting.Sent.LastOrDefault() == text, $"the last message sent should be '{text}'; sent: {SentLog()}");

        [Then("the channel got a {int}-character message")]
        public void ChannelGotLength(PickleContext ctx, int length) =>
            ctx.Assert(TwitchChatTesting.Sent.LastOrDefault()?.Length == length, $"the last message sent should be {length} characters; sent: {SentLog()}");

        [Then("nothing was sent")]
        public void NothingSent(PickleContext ctx) => ctx.Assert(TwitchChatTesting.Sent.Count == 0, $"nothing should have been sent; sent: {SentLog()}");

        private static string SentLog()
        {
            IReadOnlyList<string> sent = TwitchChatTesting.Sent;
            return sent.Count == 0 ? "(nothing)" : string.Join(" | ", sent.Select(s => s.Length > 60 ? s.Substring(0, 60) + "..." : s));
        }

        [PickleStateDump]
        public string State() =>
            $"{Connection()}\nevents: {string.Join(", ", events.got)}\n" +
            string.Join("\n", subscriptions.Select(p => $"subscription '{p.Key}': {string.Join(", ", p.Value.got)}")) +
            $"\nsent: {SentLog()}";
    }
}
