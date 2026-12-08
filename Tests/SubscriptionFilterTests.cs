using System;
using Xunit;

namespace TwitchConnector.Tests
{
    public class SubscriptionFilterTests
    {
        private static readonly Action<ChatMessage> Nothing = _ => { };

        private static ChatMessage Message(string login, string text, string badges = "") =>
            new ChatMessage { login = login, displayName = login, text = text, tags = ChatMessageTests.With(("badges", badges)).tags };

        private static bool Matches(ChatFilter filter, ChatMessage message) => new ChatSubscription(Nothing, filter).Matches(message);

        [Fact]
        public void NoFilter_MatchesEveryone() => Assert.True(Matches(null, Message("alice", "anything")));

        [Fact]
        public void NoFilter_StillIgnoresBots() => Assert.False(Matches(null, Message("nightbot", "hi", "bot-badge/1")));

        [Fact]
        public void IgnoreBotsOff_LetsBotsThrough() =>
            Assert.True(Matches(new ChatFilter { IgnoreBots = false }, Message("nightbot", "hi", "bot-badge/1")));

        [Theory]
        [InlineData("!join", true)]
        [InlineData("I want to !JOIN please", true)] // anywhere, ignoring case
        [InlineData("!joining", true)]                // also inside longer words
        [InlineData("join", false)]
        [InlineData("", false)]
        public void Keywords(string text, bool matches) =>
            Assert.Equal(matches, Matches(new ChatFilter { Keywords = new[] { "!join" } }, Message("alice", text)));

        [Fact]
        public void AnyKeyword_Matches() =>
            Assert.True(Matches(new ChatFilter { Keywords = new[] { "!a", "!b" } }, Message("alice", "!b")));

        [Fact]
        public void NoText_MatchesNoKeyword() =>
            Assert.False(Matches(new ChatFilter { Keywords = new[] { "!join" } }, Message("alice", null)));

        [Fact]
        public void EmptyKeywords_DontRestrict()
        {
            Assert.True(Matches(new ChatFilter { Keywords = new string[0] }, Message("alice", "hi")));
            Assert.True(Matches(new ChatFilter { Keywords = new[] { "", null } }, Message("alice", "hi")));
        }

        [Theory]
        [InlineData("alice", true)]
        [InlineData("ALICE", true)]
        [InlineData("bob", true)]
        [InlineData("carol", false)]
        public void Users_IgnoreCaseAndLeadingMarks(string login, bool matches) =>
            Assert.Equal(matches, Matches(new ChatFilter { Users = new[] { "@Alice", " #bob " } }, Message(login, "hi")));

        [Fact]
        public void KeywordsAndUsers_BothMustMatch()
        {
            var filter = new ChatFilter { Keywords = new[] { "!go" }, Users = new[] { "alice" } };
            Assert.True(Matches(filter, Message("alice", "!go")));
            Assert.False(Matches(filter, Message("alice", "hi")));
            Assert.False(Matches(filter, Message("bob", "!go")));
        }

        [Fact]
        public void ListedBot_IsStillIgnoredByDefault() =>
            Assert.False(Matches(new ChatFilter { Users = new[] { "nightbot" } }, Message("nightbot", "hi", "bot-badge/1")));

        [Fact]
        public void Filter_IsCopied()
        {
            var keywords = new[] { "!join" };
            var subscription = new ChatSubscription(Nothing, new ChatFilter { Keywords = keywords });
            keywords[0] = "!other";
            Assert.True(subscription.Matches(Message("alice", "!join")));
        }
    }
}
