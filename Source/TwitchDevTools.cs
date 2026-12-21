using System.Collections.Generic;
using LudeonTK;
using UnityEngine;
using Verse;

namespace TwitchConnector
{
    /// <summary>Dev-mode tools in the debug actions menu, under "Twitch".</summary>
    internal static class TwitchDevTools
    {
        [DebugAction("Twitch", "[DEV] simulated twitch message", allowedGameStates = AllowedGameStates.Playing)]
        private static void SimulatedMessage() => Find.WindowStack.Add(new Dialog_SimulatedMessage());
    }

    /// <summary>
    /// Queues a made-up chat message (or notice) as if it came from Twitch, so mods' subscriptions and events get it
    /// next frame like real chat. Works with a real connection too: replies then go to the real channel.
    /// </summary>
    internal class Dialog_SimulatedMessage : Window
    {
        // Who the chatter is: Twitch's tags for each role, as Twitch sends them.
        private static readonly (string role, (string key, string value)[] tags)[] Roles =
        {
            ("viewer", new (string, string)[0]),
            ("subscriber", new[] { ("subscriber", "1"), ("badges", "subscriber/0") }),
            ("vip", new[] { ("vip", "1"), ("badges", "vip/1") }),
            ("moderator", new[] { ("mod", "1"), ("badges", "moderator/1") }),
            ("broadcaster", new[] { ("badges", "broadcaster/1") }),
            ("chat bot", new[] { ("mod", "1"), ("badges", "moderator/1,bot-badge/1") }),
        };

        // Kept between openings, so sending a few in a row is quick.
        private static string login = "testviewer", text = "", userId = "";
        private static int role;
        private static bool notice;
        private string result;

        public Dialog_SimulatedMessage()
        {
            doCloseX = true;
            closeOnClickedOutside = false;
            absorbInputAroundWindow = true;
        }

        public override Vector2 InitialSize => new Vector2(460f, 440f);

        public override void DoWindowContents(Rect inRect)
        {
            var list = new Listing_Standard();
            list.Begin(inRect);
            Text.Font = GameFont.Medium;
            list.Label("Simulated Twitch message");
            Text.Font = GameFont.Small;
            GUI.color = Color.gray;
            list.Label(TwitchChatTesting.Active
                ? "Simulated connection: replies are kept, not posted."
                : "Replies go to the real channel (" + (TwitchChat.Channel ?? "not connected") + ").");
            GUI.color = Color.white;

            login = list.TextEntryLabeled("Login", login).Replace(" ", "");
            text = list.TextEntryLabeled("Message", text).Replace("\n", " ").Replace("\r", " ");
            userId = list.TextEntryLabeled("User ID", userId).Trim();
            GUI.color = Color.gray;
            list.Label("Empty: " + TwitchChatTesting.UserIdFor(login) + " (what \"[DEV] add link to twitch account\" uses)");
            GUI.color = Color.white;
            if (list.ButtonTextLabeled("Linked chatter", "Choose..."))
            {
                var options = new List<FloatMenuOption>();
                foreach (TwitchChatTesting.KnownChatter chatter in TwitchChatTesting.KnownChatters())
                {
                    TwitchChatTesting.KnownChatter chosen = chatter;
                    options.Add(new FloatMenuOption(chatter.label, () =>
                    {
                        userId = chosen.userId ?? "";
                        if (!chosen.login.NullOrEmpty())
                            login = chosen.login;
                    }));
                }
                if (options.Count == 0)
                    options.Add(new FloatMenuOption("No linked chatters in this game", null));
                Find.WindowStack.Add(new FloatMenu(options));
            }
            if (list.ButtonTextLabeled("Role", Roles[role].role))
            {
                var options = new List<FloatMenuOption>();
                for (int i = 0; i < Roles.Length; i++)
                {
                    int chosen = i;
                    options.Add(new FloatMenuOption(Roles[i].role, () => role = chosen));
                }
                Find.WindowStack.Add(new FloatMenu(options));
            }
            list.CheckboxLabeled("Notice (USERNOTICE: sub, raid...)", ref notice);
            list.Gap();
            if (list.ButtonText("Queue message"))
                result = Queue();
            if (result != null)
                list.Label(result);
            list.End();
        }

        private static string Queue()
        {
            string name = login.Trim();
            if (name.Length == 0)
                return "A message needs a login.";
            var tags = new Dictionary<string, string>
            {
                ["user-id"] = userId.Length > 0 ? userId : TwitchChatTesting.UserIdFor(name),
                ["display-name"] = name,
            };
            foreach ((string key, string value) in Roles[role].tags)
                tags[key] = value;
            TwitchChat.Enqueue(new ChatMessage { login = name.ToLowerInvariant(), displayName = name, text = text, color = "", tags = tags }, notice);
            return "Queued " + (notice ? "notice" : "message") + " from " + name + " (" + Roles[role].role + ").";
        }
    }
}
