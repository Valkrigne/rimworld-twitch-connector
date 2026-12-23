using System.Collections.Generic;
using Xunit;

namespace TwitchConnector.Tests
{
    public class ChatMessageTests
    {
        internal static ChatMessage With(params (string key, string value)[] tags)
        {
            var all = new Dictionary<string, string>();
            foreach (var (key, value) in tags)
                all[key] = value;
            return new ChatMessage { login = "someone", displayName = "Someone", text = "", tags = all };
        }

        private static ChatMessage Badges(string badges) => With(("badges", badges));

        [Fact]
        public void HasBadge_FindsAnyBadgeInTheList()
        {
            ChatMessage message = Badges("moderator/1,subscriber/24,glhf-pledge/1");
            Assert.True(message.HasBadge("moderator"));
            Assert.True(message.HasBadge("SUBSCRIBER"));
            Assert.True(message.HasBadge("glhf-pledge"));
            Assert.False(message.HasBadge("vip"));
            Assert.False(message.HasBadge("sub")); // whole names only
        }

        [Fact]
        public void ChangedBadges_AreReadAgain()
        {
            ChatMessage message = Badges("subscriber/0");
            Assert.True(message.IsSubscriber);
            Assert.False(message.IsModerator);
            message.tags = new Dictionary<string, string> { ["badges"] = "moderator/1" };
            Assert.True(message.IsModerator);
            Assert.False(message.HasBadge("subscriber"));
        }

        [Fact]
        public void NoTags_NoBadges()
        {
            var message = new ChatMessage { login = "x" };
            Assert.False(message.HasBadge("moderator"));
            Assert.False(message.IsModerator);
            Assert.Equal(0, message.SubTier);
            Assert.Equal(0, message.SubMonths);
        }

        [Fact]
        public void Nightbot_IsABot() // the tags Nightbot really sends
        {
            ChatMessage message = With(("badges", "moderator/1,subscriber/24,bot-badge/1"), ("badge-info", "subscriber/33"), ("mod", "1"));
            Assert.True(message.IsBot);
            Assert.True(message.IsModerator);
            Assert.True(message.IsSubscriber);
            Assert.Equal(33, message.SubMonths);
        }

        [Theory]
        [InlineData("chat-bot/1")] // not a Twitch badge
        [InlineData("moderator/1")]
        [InlineData("")]
        public void WithoutTheBotBadge_IsNotABot(string badges) => Assert.False(Badges(badges).IsBot);

        [Fact]
        public void Broadcaster_ByBadge()
        {
            Assert.True(Badges("broadcaster/1").IsBroadcaster);
            Assert.False(Badges("moderator/1").IsBroadcaster);
        }

        [Fact]
        public void Moderator_ByTagOrBadge()
        {
            Assert.True(With(("mod", "1")).IsModerator);
            Assert.True(Badges("moderator/1").IsModerator);
            Assert.False(With(("mod", "0")).IsModerator);
        }

        [Fact]
        public void Vip_ByTagOrBadge()
        {
            Assert.True(With(("vip", "1")).IsVip);
            Assert.True(Badges("vip/1").IsVip);
            Assert.False(Badges("moderator/1").IsVip);
        }

        [Fact]
        public void Subscriber_ByTagBadgeOrFounder()
        {
            Assert.True(With(("subscriber", "1")).IsSubscriber);
            Assert.True(Badges("subscriber/0").IsSubscriber);
            Assert.True(Badges("founder/0").IsSubscriber);
            Assert.False(With(("subscriber", "0")).IsSubscriber);
        }

        [Fact]
        public void FounderMonths_ComeFromTheFounderBadgeInfo() =>
            Assert.Equal(14, With(("badges", "founder/0"), ("badge-info", "founder/14")).SubMonths);

        [Theory]
        [InlineData("subscriber/0", 1)]
        [InlineData("subscriber/12", 1)]
        [InlineData("subscriber/2000", 2)]
        [InlineData("subscriber/2024", 2)]
        [InlineData("subscriber/3006", 3)]
        [InlineData("founder/0", 1)]
        [InlineData("moderator/1", 0)]
        public void SubTier_FromTheBadgeVersion(string badges, int tier) => Assert.Equal(tier, Badges(badges).SubTier);
    }
}
