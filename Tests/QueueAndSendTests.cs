using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace TwitchConnector.Tests
{
    /// <summary>
    /// The queue between the connection and the game, and sending. Uses TwitchChat's static state, so these run one
    /// at a time; each starts from an empty queue and a stopped connection.
    /// </summary>
    [Collection("TwitchChat")]
    public class QueueAndSendTests : IDisposable
    {
        private readonly List<string> received = new List<string>();
        private readonly List<IDisposable> cleanup = new List<IDisposable>();

        public QueueAndSendTests()
        {
            TwitchChat.BeginSimulation("chan", "bot"); // empties the queue
            TwitchChat.Stop();
            TwitchChat.MessageReceived += OnMessage;
            TwitchChat.UserNoticeReceived += OnNotice;
        }

        public void Dispose()
        {
            TwitchChat.MessageReceived -= OnMessage;
            TwitchChat.UserNoticeReceived -= OnNotice;
            foreach (IDisposable item in cleanup)
                item.Dispose();
            TwitchChat.Stop();
            TwitchChat.DispatchIncoming(); // nothing left for the next test
            TwitchChat.SetMaxIncoming(TwitchChat.DefaultMaxIncoming);
        }

        private void OnMessage(ChatMessage m) => received.Add("chat:" + m.text);
        private void OnNotice(ChatMessage m) => received.Add("notice:" + m.text);

        private static ChatMessage Chat(string text, string login = "alice", string bits = null)
        {
            var tags = new Dictionary<string, string>();
            if (bits != null)
                tags["bits"] = bits;
            return new ChatMessage { login = login, displayName = login, text = text, color = "", tags = tags };
        }

        private ChatSubscription Subscribe(Action<ChatMessage> handler, ChatFilter filter = null)
        {
            ChatSubscription subscription = TwitchChat.Subscribe(handler, filter);
            cleanup.Add(subscription);
            return subscription;
        }

        // ---- Delivery ----

        [Fact]
        public void ChatAndNotices_AreDeliveredInOrder_ToTheirEvents()
        {
            TwitchChat.Enqueue(Chat("one"), notice: false);
            TwitchChat.Enqueue(Chat("sub"), notice: true);
            TwitchChat.Enqueue(Chat("two"), notice: false);
            Assert.Empty(received); // nothing until the main thread dispatches
            TwitchChat.DispatchIncoming();
            Assert.Equal(new[] { "chat:one", "notice:sub", "chat:two" }, received);
        }

        [Fact]
        public void RecentMessages_AreListedNewestFirst_WithoutTakingThemFromTheQueue()
        {
            TwitchChat.Enqueue(Chat("older"), notice: false);
            TwitchChat.Enqueue(Chat("newer"), notice: true);
            List<TwitchChat.Received> recent = TwitchChat.Recent();
            Assert.Equal(new[] { "newer", "older" }, recent.Take(2).Select(r => r.message.text));
            Assert.True(recent[0].notice);
            Assert.Equal(2, TwitchChat.WaitingCount);
            TwitchChat.DispatchIncoming();
            Assert.Equal(new[] { "chat:older", "notice:newer" }, received); // still delivered
            Assert.Equal("newer", TwitchChat.Recent()[0].message.text); // and still listed
        }

        [Fact]
        public void RecentMessages_KeepOnlyTheLatest()
        {
            for (int i = 0; i < TwitchChat.RecentCount + 5; i++)
                TwitchChat.Enqueue(Chat("m" + i), notice: false);
            List<TwitchChat.Received> recent = TwitchChat.Recent();
            Assert.Equal(TwitchChat.RecentCount, recent.Count);
            Assert.Equal("m" + (TwitchChat.RecentCount + 4), recent[0].message.text);
        }

        [Fact]
        public void Subscriptions_GetChatButNotNotices()
        {
            var got = new List<string>();
            Subscribe(m => got.Add(m.text));
            TwitchChat.Enqueue(Chat("hello"), notice: false);
            TwitchChat.Enqueue(Chat("a sub"), notice: true);
            TwitchChat.DispatchIncoming();
            Assert.Equal(new[] { "hello" }, got);
        }

        [Fact]
        public void Subscriptions_GetOnlyWhatTheirFilterMatches()
        {
            var got = new List<string>();
            Subscribe(m => got.Add(m.text), new ChatFilter { Keywords = new[] { "!join" } });
            TwitchChat.Enqueue(Chat("hi"), notice: false);
            TwitchChat.Enqueue(Chat("!join"), notice: false);
            TwitchChat.DispatchIncoming();
            Assert.Equal(new[] { "!join" }, got);
        }

        [Fact]
        public void SkipBacklog_LeavesOutWhatWaitedForTheGame_ForThatSubscriptionOnly()
        {
            var live = new List<string>();
            var all = new List<string>();
            Subscribe(m => live.Add(m.text), new ChatFilter { SkipBacklog = true });
            Subscribe(m => all.Add(m.text));
            TwitchChat.Enqueue(Chat("at the menu"), notice: false);
            TwitchChat.GameStarted();
            TwitchChat.Enqueue(Chat("in game"), notice: false);
            TwitchChat.DispatchIncoming();
            Assert.Equal(new[] { "in game" }, live);
            Assert.Equal(new[] { "at the menu", "in game" }, all);
            Assert.Equal(new[] { "chat:at the menu", "chat:in game" }, received); // the event gets everything
        }

        [Fact]
        public void SkipBacklog_NextGame_HasItsOwnBacklog()
        {
            var live = new List<string>();
            Subscribe(m => live.Add(m.text), new ChatFilter { SkipBacklog = true });
            TwitchChat.GameStarted();
            TwitchChat.Enqueue(Chat("first game"), notice: false);
            TwitchChat.DispatchIncoming();
            TwitchChat.Enqueue(Chat("while loading"), notice: false);
            TwitchChat.GameStarted();
            TwitchChat.DispatchIncoming();
            Assert.Equal(new[] { "first game" }, live);
        }

        [Fact]
        public void Dispose_StopsASubscription_EvenFromItsOwnHandler()
        {
            var got = new List<string>();
            ChatSubscription subscription = null;
            subscription = Subscribe(m => { got.Add(m.text); subscription.Dispose(); });
            TwitchChat.Enqueue(Chat("first"), notice: false);
            TwitchChat.Enqueue(Chat("second"), notice: false);
            TwitchChat.DispatchIncoming();
            Assert.Equal(new[] { "first" }, got);
            Assert.True(subscription.Disposed);
            subscription.Dispose(); // more than once is fine
        }

        [Fact]
        public void SubscribingFromAHandler_TakesEffectAfterwards()
        {
            var late = new List<string>();
            bool added = false;
            Subscribe(m =>
            {
                if (!added)
                {
                    added = true;
                    Subscribe(x => late.Add(x.text));
                }
            });
            TwitchChat.Enqueue(Chat("first"), notice: false);
            TwitchChat.DispatchIncoming();
            TwitchChat.Enqueue(Chat("second"), notice: false);
            TwitchChat.DispatchIncoming();
            Assert.Equal(new[] { "second" }, late);
        }

        [Fact]
        public void SubscribingFromAHandler_GetsTheRestOfTheSameBatch()
        {
            var late = new List<string>();
            bool added = false;
            Subscribe(m =>
            {
                if (!added)
                {
                    added = true;
                    Subscribe(x => late.Add(x.text));
                }
            });
            TwitchChat.Enqueue(Chat("first"), notice: false);
            TwitchChat.Enqueue(Chat("second"), notice: false);
            TwitchChat.DispatchIncoming(); // one call: the new subscription still gets "second"
            Assert.Equal(new[] { "second" }, late);
        }

        [Fact]
        public void Dispatch_StopsAtItsTimeBudget_AndLeavesTheRestForLater()
        {
            for (int i = 0; i < 3; i++)
                TwitchChat.Enqueue(Chat("m" + i), notice: i == 1);
            TwitchChat.DispatchIncoming(budgetMs: 0); // always at least one message
            Assert.Equal(new[] { "chat:m0" }, received);
            Assert.Equal(2, TwitchChat.WaitingCount);
            TwitchChat.DispatchIncoming();
            Assert.Equal(new[] { "chat:m0", "notice:m1", "chat:m2" }, received);
        }

        [Fact]
        public void EventHandlers_AddAndRemoveLikeAPlainEvent()
        {
            var calls = new List<string>();
            Action<ChatMessage> a = m => calls.Add("a"), b = m => calls.Add("b");
            TwitchChat.MessageReceived += a;
            TwitchChat.MessageReceived += b;
            TwitchChat.MessageReceived += a;
            TwitchChat.MessageReceived -= a; // the last one added goes
            TwitchChat.Enqueue(Chat("x"), notice: false);
            TwitchChat.DispatchIncoming();
            TwitchChat.MessageReceived -= a;
            TwitchChat.MessageReceived -= b;
            TwitchChat.MessageReceived -= b; // not there any more: does nothing
            TwitchChat.Enqueue(Chat("y"), notice: false);
            TwitchChat.DispatchIncoming();
            Assert.Equal(new[] { "a", "b" }, calls);
        }

        [Fact]
        public void Subscribe_NeedsAHandler() => Assert.Throws<ArgumentNullException>(() => TwitchChat.Subscribe(null));

        // ---- Waiting outside a game ----

        [Fact]
        public void OverflowingQueue_DropsTheOldestChat()
        {
            for (int i = 0; i < 600; i++)
                TwitchChat.Enqueue(Chat("m" + i), notice: false);
            TwitchChat.DispatchIncoming();
            Assert.Equal(500, received.Count);
            Assert.Equal("chat:m100", received[0]);
            Assert.Equal("chat:m599", received.Last());
        }

        [Fact]
        public void QueueSize_IsASetting()
        {
            TwitchChat.SetMaxIncoming(100);
            for (int i = 0; i < 150; i++)
                TwitchChat.Enqueue(Chat("m" + i), notice: false);
            TwitchChat.DispatchIncoming();
            Assert.Equal(100, received.Count);
            Assert.Equal("chat:m50", received[0]);
            Assert.Equal("chat:m149", received.Last());
        }

        [Fact]
        public void LoweringTheQueueSize_TrimsWhatsWaiting_KeepingNotices()
        {
            TwitchChat.Enqueue(Chat("sub"), notice: true);
            for (int i = 0; i < 299; i++)
                TwitchChat.Enqueue(Chat("m" + i), notice: false);
            TwitchChat.SetMaxIncoming(50);
            TwitchChat.DispatchIncoming();
            Assert.Equal(50, received.Count);
            Assert.Equal(new[] { "notice:sub", "chat:m250" }, received.Take(2));
            Assert.Equal("chat:m298", received.Last());
        }

        [Theory]
        [InlineData(10, 50)]
        [InlineData(5000, 1000)]
        public void QueueSize_IsClamped(int setting, int expected)
        {
            TwitchChat.SetMaxIncoming(setting);
            for (int i = 0; i < 1200; i++)
                TwitchChat.Enqueue(Chat("m" + i), notice: false);
            TwitchChat.DispatchIncoming();
            Assert.Equal(expected, received.Count);
        }

        [Fact]
        public void Dispatch_StopsAfterMaxMessages()
        {
            for (int i = 0; i < 25; i++)
                TwitchChat.Enqueue(Chat("m" + i), notice: false);
            TwitchChat.DispatchIncoming(maxMessages: 10);
            Assert.Equal(10, received.Count);
            TwitchChat.DispatchIncoming(maxMessages: 10);
            Assert.Equal(20, received.Count);
            TwitchChat.DispatchIncoming(maxMessages: 10);
            Assert.Equal(25, received.Count);
            Assert.Equal("chat:m24", received.Last());
        }

        [Fact]
        public void Dispatch_WithNoMessageLimit_HandsOutEverything()
        {
            for (int i = 0; i < 25; i++)
                TwitchChat.Enqueue(Chat("m" + i), notice: false);
            TwitchChat.DispatchIncoming(maxMessages: 0);
            Assert.Equal(25, received.Count);
        }

        [Fact]
        public void OverflowingQueue_KeepsNoticesAndCheers()
        {
            TwitchChat.Enqueue(Chat("sub"), notice: true);
            TwitchChat.Enqueue(Chat("Cheer100", bits: "100"), notice: false);
            for (int i = 0; i < 600; i++)
                TwitchChat.Enqueue(Chat("m" + i), notice: false);
            TwitchChat.DispatchIncoming();
            Assert.Equal(500, received.Count);
            Assert.Equal(new[] { "notice:sub", "chat:Cheer100", "chat:m102" }, received.Take(3));
        }

        [Fact]
        public void OverflowingQueue_DropsTheOldestNotice_PastTheHardLimit()
        {
            for (int i = 0; i < 10001; i++)
                TwitchChat.Enqueue(Chat("s" + i), notice: true);
            Assert.Equal(10000, TwitchChat.WaitingCount);
            TwitchChat.DispatchIncoming();
            Assert.Equal("notice:s1", received[0]);
        }

        // ---- Sending ----

        [Fact]
        public void Stopped_CantSend()
        {
            Assert.False(TwitchChat.CanSend);
            Assert.False(TwitchChat.Send("hello"));
        }

        [Fact]
        public void Simulated_SendsAndKeepsWhatWasSent()
        {
            TwitchChat.BeginSimulation("#SomeChannel", "TheBot");
            Assert.True(TwitchChat.CanSend);
            Assert.True(TwitchChat.IsConnected);
            Assert.Equal("somechannel", TwitchChat.Channel);
            Assert.Equal("thebot", TwitchChat.BotLogin);
            Assert.True(TwitchChat.Send("hello"));
            Assert.Equal(new[] { "hello" }, TwitchChat.simulatedSent);
        }

        [Fact]
        public void Simulated_AnnounceIsSentAndMarked()
        {
            TwitchChat.BeginSimulation("chan", "bot");
            Assert.True(TwitchChat.Send("plain"));
            Assert.True(TwitchChat.Announce("  big\nnews  "));
            Assert.Equal(new[] { "plain", "big news" }, TwitchChat.simulatedSent);
            Assert.Equal(new[] { "big news" }, TwitchChat.simulatedAnnounced);
            Assert.False(TwitchChat.CanAnnounce); // no login allowing them: announcements go out as chat messages
        }

        [Fact]
        public void Announce_FailsWhenNotConnected()
        {
            Assert.False(TwitchChat.Announce("hello"));
        }

        [Fact]
        public void IsBotAccount_CoversBothBotModes()
        {
            Assert.False(ConnectionMode.ReadOnly.IsBotAccount());
            Assert.True(ConnectionMode.Authenticated.IsBotAccount());
            Assert.True(ConnectionMode.AuthenticatedWithAnnouncements.IsBotAccount());
        }

        [Fact]
        public void LoginScopes_AskForAnnouncementsOnlyInThatMode()
        {
            Assert.DoesNotContain("moderator:manage:announcements", TwitchAuth.ScopesFor(ConnectionMode.Authenticated));
            Assert.Contains("moderator:manage:announcements", TwitchAuth.ScopesFor(ConnectionMode.AuthenticatedWithAnnouncements));
            Assert.Contains("chat:edit", TwitchAuth.ScopesFor(ConnectionMode.AuthenticatedWithAnnouncements));
            Assert.Contains("user:write:chat", TwitchAuth.ScopesFor(ConnectionMode.AuthenticatedWithAnnouncements));
            Assert.DoesNotContain("user:write:chat", TwitchAuth.ScopesFor(ConnectionMode.Authenticated));
        }

        [Fact]
        public void Send_PutsLineBreaksOnOneLine()
        {
            TwitchChat.BeginSimulation("chan", "bot");
            TwitchChat.Send("  one\r\ntwo\nthree  ");
            Assert.Equal("one  two three", TwitchChat.simulatedSent.Single());
        }

        [Fact]
        public void Send_CutsLongMessagesAt500()
        {
            TwitchChat.BeginSimulation("chan", "bot");
            TwitchChat.Send(new string('x', 600));
            Assert.Equal(500, TwitchChat.simulatedSent.Single().Length);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void Send_RefusesBlankMessages(string text)
        {
            TwitchChat.BeginSimulation("chan", "bot");
            Assert.False(TwitchChat.Send(text));
            Assert.Empty(TwitchChat.simulatedSent);
        }

        [Fact]
        public void Stop_EndsTheSimulation()
        {
            TwitchChat.BeginSimulation("chan", "bot");
            TwitchChat.Stop();
            Assert.Null(TwitchChat.simulatedSent);
            Assert.Equal(BotState.Off, TwitchChat.State);
            Assert.False(TwitchChat.CanSend);
            Assert.Null(TwitchChat.Channel);
        }

        [Fact]
        public void BeginSimulation_DropsChatAlreadyWaiting()
        {
            TwitchChat.Enqueue(Chat("from the real channel"), notice: false);
            TwitchChat.BeginSimulation("chan", "bot");
            TwitchChat.DispatchIncoming();
            Assert.Empty(received);
        }
    }
}
