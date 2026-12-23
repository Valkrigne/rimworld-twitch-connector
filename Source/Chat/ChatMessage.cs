using System;
using System.Collections.Generic;

namespace TwitchConnector
{
    /// <summary>A chat message from the channel. Tags are Twitch's IRC tags (badges, bits, color, ...).</summary>
    public class ChatMessage
    {
        public string login;
        public string displayName;
        public string text;
        public string color; // "#RRGGBB", or empty
        public IReadOnlyDictionary<string, string> tags;

        /// <summary>Whether the chatter shows this badge, e.g. "moderator", "subscriber" or "bot-badge" (a chat bot).</summary>
        public bool HasBadge(string badge) => BadgeVersion("badges", badge) != null;

        /// <summary>
        /// A bot account: Twitch's Chat Bot badge ("bot-badge"), as Nightbot shows. A bot without the badge can't be
        /// told apart from a person.
        /// </summary>
        public bool IsBot => HasBadge("bot-badge");

        /// <summary>The channel's broadcaster.</summary>
        public bool IsBroadcaster => HasBadge("broadcaster");

        /// <summary>A moderator of the channel (not the broadcaster, unless they're also given the badge).</summary>
        public bool IsModerator => Tag("mod") == "1" || HasBadge("moderator");

        public bool IsVip => Tag("vip") == "1" || HasBadge("vip");

        /// <summary>Subscribed to the channel, including founders (whose founder badge replaces the subscriber badge).</summary>
        public bool IsSubscriber => Tag("subscriber") == "1" || HasBadge("subscriber") || HasBadge("founder");

        /// <summary>How many months they've been subscribed (from the badge-info tag), or 0.</summary>
        public int SubMonths =>
            int.TryParse(BadgeVersion("badge-info", "subscriber") ?? BadgeVersion("badge-info", "founder"), out int months) ? months : 0;

        /// <summary>
        /// Best guess at the sub tier: 0 when not subscribed, else 1, 2 or 3. Read from the subscriber badge's version
        /// (2xxx is Tier 2, 3xxx is Tier 3), which Twitch doesn't document. Prime counts as 1, and so does a founder,
        /// whose badge doesn't tell. For the exact tier, use a sub event's msg-param-sub-plan (UserNoticeReceived).
        /// </summary>
        public int SubTier
        {
            get
            {
                if (!IsSubscriber)
                    return 0;
                int.TryParse(BadgeVersion("badges", "subscriber"), out int version);
                return version >= 3000 ? 3 : version >= 2000 ? 2 : 1;
            }
        }

        private string Tag(string key) => tags != null && tags.TryGetValue(key, out string value) ? value : null;

        /// <summary>The version of a badge in a "name/version,name/version" tag (badges, badge-info), or null if it's not there.</summary>
        private string BadgeVersion(string tag, string badge)
        {
            string list = Tag(tag);
            if (string.IsNullOrEmpty(list))
                return null;
            // Each tag is parsed once and reused: every subscription's filter asks IsBot, and mods ask the rest.
            // Kept with the text it came from, so a changed tag is parsed again.
            ref Badges parsed = ref tag == "badges" ? ref badges : ref badgeInfo;
            if (parsed == null || !ReferenceEquals(parsed.source, list))
                parsed = new Badges(list);
            return parsed.versions.TryGetValue(badge, out string version) ? version : null;
        }

        private Badges badges, badgeInfo;

        /// <summary>A badge tag's badges by name, ignoring case; the first of a name wins. "" for a badge without a version.</summary>
        private sealed class Badges
        {
            public readonly string source;
            public readonly Dictionary<string, string> versions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public Badges(string list)
            {
                source = list;
                foreach (string entry in list.Split(','))
                {
                    int slash = entry.IndexOf('/');
                    string name = slash < 0 ? entry : entry.Substring(0, slash);
                    if (!versions.ContainsKey(name))
                        versions[name] = slash < 0 ? "" : entry.Substring(slash + 1);
                }
            }
        }
    }
}
