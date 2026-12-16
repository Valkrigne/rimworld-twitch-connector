using System;
using System.IO;
using UnityEngine;

namespace TwitchConnector
{
    /// <summary>
    /// Sending chat through Twitch's API (Helix): chat messages instead of IRC when the settings choose it, and
    /// announcements (highlighted in the channel's accent colour; only the broadcaster and moderators may send them).
    /// Unlike IRC, Twitch answers each message with whether it reached the chat and, if not, why. Every call blocks on the network, so it's only
    /// used from the connection's background threads. Tokens are never logged.
    /// </summary>
    internal static class TwitchHelix
    {
        private const string Api = "https://api.twitch.tv/helix/";

        /// <summary>How a message fared.</summary>
        internal enum SendResult
        {
            Sent,         // in the chat
            Dropped,      // Twitch refused it for good (chat settings, AutoMod, a bad request): see the problem
            Unauthorized, // the token stopped working: log in again or refresh, then try again
            RetryLater,   // rate limited or Twitch is having trouble
        }

        /// <summary>
        /// The channel's user ID, or null if Twitch has no channel by that name. Throws <see cref="IOException"/> or
        /// <see cref="System.Net.WebException"/> for trouble worth retrying.
        /// </summary>
        internal static string ChannelId(string accessToken, string clientId, string channel)
        {
            int status = TwitchAuth.Request("GET", Api + "users?login=" + Uri.EscapeDataString(channel), null, "Bearer " + accessToken,
                out string body, clientId: clientId);
            if (status != 200)
                throw new IOException(TwitchAuth.ErrorText(body, status));
            UsersResponse response = JsonUtility.FromJson<UsersResponse>(body);
            return response.data != null && response.data.Length > 0 && !string.IsNullOrEmpty(response.data[0].id) ? response.data[0].id : null;
        }

        /// <summary>
        /// Posts a message as the bot, or as an announcement if <paramref name="announce"/>. <paramref name="problem"/>
        /// says why it didn't arrive, for anything but Sent. Network errors come back as RetryLater.
        /// </summary>
        internal static SendResult Send(string accessToken, string clientId, string broadcasterId, string senderId, string text,
            bool announce, out string problem)
        {
            problem = null;
            // An announcement without a colour uses the channel's accent colour.
            string url = announce
                ? Api + "chat/announcements?broadcaster_id=" + Uri.EscapeDataString(broadcasterId) + "&moderator_id=" + Uri.EscapeDataString(senderId)
                : Api + "chat/messages";
            string json = announce
                ? JsonUtility.ToJson(new AnnouncementRequest { message = text })
                : JsonUtility.ToJson(new SendRequest { broadcaster_id = broadcasterId, sender_id = senderId, message = text });
            int status;
            string body;
            try
            {
                status = TwitchAuth.Request("POST", url, json, "Bearer " + accessToken, out body, json: true, clientId: clientId);
            }
            catch (Exception e)
            {
                problem = "Couldn't reach Twitch (" + e.Message + ").";
                return SendResult.RetryLater;
            }
            if (announce && (status == 204 || status == 200))
                return SendResult.Sent; // Twitch answers an announcement with no content
            if (status == 200)
            {
                SendResponse response = JsonUtility.FromJson<SendResponse>(body);
                Sent sent = response.data != null && response.data.Length > 0 ? response.data[0] : null;
                if (sent == null || sent.is_sent)
                    return SendResult.Sent;
                string code = sent.drop_reason?.code;
                string message = sent.drop_reason?.message;
                problem = "Message not sent: " + (string.IsNullOrEmpty(message) ? "Twitch dropped it" : message) +
                    (string.IsNullOrEmpty(code) ? "" : " (" + code + ")");
                return SendResult.Dropped;
            }
            problem = (announce ? "Announcement not sent. " : "Message not sent. ") + TwitchAuth.ErrorText(body, status);
            if (status == 401)
                return SendResult.Unauthorized;
            if (status == 429 || status >= 500)
                return SendResult.RetryLater;
            return SendResult.Dropped; // 400, 403, 422: sending it again won't help
        }

        // ---- Requests and responses (JsonUtility maps public fields by name) ----
#pragma warning disable 0649 // fields are set by JsonUtility through reflection

        [Serializable]
        private class SendRequest
        {
            public string broadcaster_id;
            public string sender_id;
            public string message;
        }

        [Serializable]
        private class AnnouncementRequest
        {
            public string message;
        }

        [Serializable]
        private class SendResponse
        {
            public Sent[] data;
        }

        [Serializable]
        private class Sent
        {
            public string message_id;
            public bool is_sent;
            public DropReason drop_reason;
        }

        [Serializable]
        private class DropReason
        {
            public string code;
            public string message;
        }

        [Serializable]
        private class UsersResponse
        {
            public User[] data;
        }

        [Serializable]
        private class User
        {
            public string id;
        }
#pragma warning restore 0649
    }
}
