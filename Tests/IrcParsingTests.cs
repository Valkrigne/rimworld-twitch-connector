using Xunit;

namespace TwitchConnector.Tests
{
    /// <summary>Raw lines as Twitch sends them, through the parsing the connection uses.</summary>
    public class IrcParsingTests
    {
        private static ChatMessage Parse(string line, out string command)
        {
            command = TwitchChat.Command(line, out string args);
            return command == "PRIVMSG" || command == "USERNOTICE" ? TwitchChat.ParseMessage(line, args, command == "USERNOTICE") : null;
        }

        [Fact]
        public void ChatMessage_WithTags()
        {
            ChatMessage message = Parse(
                "@badge-info=subscriber/33;badges=moderator/1,subscriber/24,bot-badge/1;color=#7C7CE1;display-name=Nightbot;mod=1;" +
                "subscriber=1;user-id=19264788;user-type=mod :nightbot!nightbot@nightbot.tmi.twitch.tv PRIVMSG #somechannel :595. Hello! Can you please die quicker?",
                out string command);
            Assert.Equal("PRIVMSG", command);
            Assert.Equal("nightbot", message.login);
            Assert.Equal("Nightbot", message.displayName);
            Assert.Equal("#7C7CE1", message.color);
            Assert.Equal("595. Hello! Can you please die quicker?", message.text);
            Assert.Equal("19264788", message.tags["user-id"]);
            Assert.True(message.IsBot);
        }

        [Fact]
        public void TextKeepsColonsAndSpaces() =>
            Assert.Equal("time: 10:30 :) ok", Parse(":alice!alice@alice.tmi.twitch.tv PRIVMSG #chan :time: 10:30 :) ok", out _).text);

        [Fact]
        public void WithoutTags_TheLoginIsTheDisplayName()
        {
            ChatMessage message = Parse(":alice!alice@alice.tmi.twitch.tv PRIVMSG #chan :hi", out _);
            Assert.Equal("alice", message.login);
            Assert.Equal("alice", message.displayName);
            Assert.Equal("", message.color);
            Assert.Empty(message.tags);
        }

        [Fact]
        public void EmptyDisplayName_FallsBackToLogin() =>
            Assert.Equal("bob", Parse("@display-name=;color= :bob!bob@bob.tmi.twitch.tv PRIVMSG #chan :hi", out _).displayName);

        [Fact]
        public void TagValues_AreUnescaped()
        {
            ChatMessage message = Parse(@"@system-msg=5\sraiders\:\shello\\world;x=a\rb\nc :carol!carol@carol.tmi.twitch.tv PRIVMSG #chan :hi", out _);
            Assert.Equal(@"5 raiders; hello\world", message.tags["system-msg"]);
            Assert.Equal("a\rb\nc", message.tags["x"]);
        }

        [Fact]
        public void Cheer_KeepsItsBits() =>
            Assert.Equal("100", Parse("@bits=100;display-name=Dave :dave!dave@dave.tmi.twitch.tv PRIVMSG #chan :Cheer100 nice", out _).tags["bits"]);

        [Fact]
        public void SubNotice_TakesTheUserFromItsLoginTag()
        {
            ChatMessage message = Parse(
                "@display-name=Erin;login=erin;msg-id=resub;msg-param-cumulative-months=6;msg-param-sub-plan=1000;system-msg=Erin\\ssubscribed " +
                ":tmi.twitch.tv USERNOTICE #chan :Great stream!", out string command);
            Assert.Equal("USERNOTICE", command);
            Assert.Equal("erin", message.login);
            Assert.Equal("Erin", message.displayName);
            Assert.Equal("Great stream!", message.text);
            Assert.Equal("resub", message.tags["msg-id"]);
            Assert.Equal("1000", message.tags["msg-param-sub-plan"]);
        }

        [Fact]
        public void SubNotice_WithoutAMessage_HasNoText() =>
            Assert.Equal("", Parse("@login=finn;msg-id=sub :tmi.twitch.tv USERNOTICE #chan", out _).text);

        [Fact]
        public void SubNotice_WithoutALogin_IsDropped() =>
            Assert.Null(Parse("@msg-id=sub :tmi.twitch.tv USERNOTICE #chan", out _));

        [Theory]
        [InlineData("PING :tmi.twitch.tv", "PING", ":tmi.twitch.tv")]
        [InlineData(":tmi.twitch.tv RECONNECT", "RECONNECT", "")]
        [InlineData("@msg-id=msg_banned :tmi.twitch.tv NOTICE #chan :You are banned.", "NOTICE", "#chan :You are banned.")]
        [InlineData(":bot!bot@bot.tmi.twitch.tv JOIN #chan", "JOIN", "#chan")]
        [InlineData(":tmi.twitch.tv 001 bot :Welcome, GLHF!", "001", "bot :Welcome, GLHF!")]
        public void Command_SkipsTagsAndPrefix(string line, string command, string args)
        {
            Assert.Equal(command, TwitchChat.Command(line, out string actualArgs));
            Assert.Equal(args, actualArgs);
        }

        [Theory]
        [InlineData("SomeChannel", "somechannel")]
        [InlineData(" #SomeChannel ", "somechannel")]
        [InlineData("", "")]
        [InlineData(null, "")]
        public void NormalizeChannel(string input, string channel) => Assert.Equal(channel, TwitchChat.NormalizeChannel(input));
    }
}
