using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Verse;

namespace TwitchConnector
{
    /// <summary>
    /// The connection to Twitch chat, set up in Twitch Connector's mod settings, and the API other mods use.
    /// <code>
    /// if (TwitchChat.CanSend)
    ///     TwitchChat.Send("A new colonist has landed!");
    /// TwitchChat.MessageReceived += msg => Log.Message(msg.displayName + ": " + msg.text);
    /// var sub = TwitchChat.Subscribe(msg => ..., new ChatFilter { Keywords = new[] { "!join" } });
    /// sub.Dispose(); // stop
    /// </code>
    /// The connection runs on background threads; <see cref="MessageReceived"/> and subscriptions are called on
    /// the main thread while a game is running.
    /// </summary>
    public static partial class TwitchChat
    {
        private const string Host = "irc.chat.twitch.tv";
        private const int Port = 6697;

        // Message Variables

        // Twitch only permits 500 char so cap it at that, mostly as a guard
        private const int MaxMessageLength = 500;

        // Max to queue for sending at once
        private const int MaxQueued = 100;
        

        // Max incoming chat messages (ie not cheers/subs etc) to store in mem at any one time
        public const int DefaultMaxIncoming = 500;
        public const int MinMaxIncoming = 50;
        public const int MaxMaxIncoming = 1000;

        private static volatile int maxIncoming = DefaultMaxIncoming;

        // Max of any type to store, more so we dont miss bits/subs, Twitch caps gift bombs at 1000 atm
        private const int MaxKept = 10000;
        // Twitch allows a normal (non-moderator) account 20 messages per 30 seconds in a channel.

        // API Rate limiting
        private const int RateLimitCount = 20;
        private static readonly TimeSpan RateLimitWindow = TimeSpan.FromSeconds(30);
        // Twitch asks apps to validate tokens at least hourly.

        private static readonly TimeSpan ValidateEvery = TimeSpan.FromHours(1);

        private static volatile BotState state = BotState.Off;
        private static volatile string status = "Off";

        public static BotState State => state;
        public static bool IsConnected => state == BotState.Connected;
        /// <summary>The mode of the running connection (from the settings).</summary>
        public static ConnectionMode Mode => mode;
        private static volatile ConnectionMode mode = ConnectionMode.ReadOnly;
        /// <summary>True when <see cref="Send"/> can queue messages: a bot account mode, enabled, logged in and a channel set.</summary>
        public static bool CanSend
        {
            get
            {
                BotState now = state;
                return mode.IsBotAccount() &&
                    now != BotState.Off && now != BotState.NotLoggedIn && now != BotState.LoginExpired;
            }
        }

        /// <summary>
        /// Whether <see cref="Announce"/> posts announcements for now: the announcements mode, a login that allows them
        /// and, so far, Twitch not refusing them in this channel. When false, announcements go out as chat messages.
        /// </summary>
        public static bool CanAnnounce => CanSend && canAnnounce;
        private static volatile bool canAnnounce;
        /// <summary>Human-readable connection status, for display.</summary>
        public static string Status => status;
        /// <summary>The channel the bot is in (lowercase, no "#"), or null when stopped.</summary>
        public static volatile string Channel;
        /// <summary>The bot account's login, once known; null in read-only mode.</summary>
        public static volatile string BotLogin;
        /// <summary>The last NOTICE Twitch sent (e.g. why a message was rejected), or null.</summary>
        public static volatile string LastNotice;

        /// <summary>Every chat message from the channel, raised on the main thread while a game is running.</summary>
        public static event Action<ChatMessage> MessageReceived
        {
            add { lock (handlersLock) messageHandlers = With(messageHandlers, value); }
            remove { lock (handlersLock) messageHandlers = Without(messageHandlers, value); }
        }

        /// <summary>
        /// Twitch's USERNOTICE events: subs, resubs, gift subs, raids, announcements, ... Raised on the main thread while
        /// a game is running, in order with chat messages. <c>login</c>, <c>displayName</c> and <c>color</c> are the
        /// user's; <c>text</c> is their message, or empty; <c>tags["msg-id"]</c> says which event it is, and the
        /// <c>msg-param-*</c> tags carry its details. Unlike ordinary chat, notices (and cheers: chat messages with a
        /// "bits" tag) are kept while no game is running, and delivered once one is.
        /// </summary>
        public static event Action<ChatMessage> UserNoticeReceived
        {
            add { lock (handlersLock) noticeHandlers = With(noticeHandlers, value); }
            remove { lock (handlersLock) noticeHandlers = Without(noticeHandlers, value); }
        }

        // Each event's handlers, replaced (never changed) when one is added or removed, so raising needs no copy. Locked by handlersLock.
        private static volatile Action<ChatMessage>[] messageHandlers = new Action<ChatMessage>[0];
        private static volatile Action<ChatMessage>[] noticeHandlers = new Action<ChatMessage>[0];
        private static readonly object handlersLock = new object();

        private static Action<ChatMessage>[] With(Action<ChatMessage>[] handlers, Action<ChatMessage> handler) =>
            handler == null ? handlers : handlers.Concat(handler.GetInvocationList().Cast<Action<ChatMessage>>()).ToArray();

        /// <summary>Without the last match of <paramref name="handler"/>, as removing from a plain event does.</summary>
        private static Action<ChatMessage>[] Without(Action<ChatMessage>[] handlers, Action<ChatMessage> handler)
        {
            Delegate remaining = Delegate.Remove(handlers.Length == 0 ? null : Delegate.Combine(handlers), handler);
            return remaining == null ? new Action<ChatMessage>[0] : remaining.GetInvocationList().Cast<Action<ChatMessage>>().ToArray();
        }

        /// <summary>
        /// Times an established connection dropped unexpectedly (not a restart from the settings, nor Twitch's own
        /// RECONNECT request), and times it joined the channel. Compare with earlier values to tell when it went down
        /// and came back.
        /// </summary>
        public static int Drops => drops;
        public static int Connects => connects;
        private static volatile int drops, connects;

        // For the settings: chat lines read from Twitch, and handed to mods (during a game).
        internal static int ReceivedCount => received;
        internal static int DeliveredCount => delivered;
        private static int received, delivered;

        /// <summary>
        /// Calls <paramref name="handler"/> for chat messages that pass <paramref name="filter"/> (all messages if null),
        /// on the main thread while a game is running. The filter is copied, so changing it later has no effect.
        /// Dispose the result to stop; that's safe from inside the handler, and more than once.
        /// </summary>
        public static ChatSubscription Subscribe(Action<ChatMessage> handler, ChatFilter filter = null)
        {
            if (handler == null)
                throw new ArgumentNullException(nameof(handler));
            var subscription = new ChatSubscription(handler, filter);
            lock (subscriptions)
            {
                subscriptions.Add(subscription);
                subscriptionsVersion++;
            }
            return subscription;
        }

        internal static void Unsubscribe(ChatSubscription subscription)
        {
            lock (subscriptions)
                if (subscriptions.Remove(subscription))
                    subscriptionsVersion++;
        }

        private static readonly List<ChatSubscription> subscriptions = new List<ChatSubscription>();
        private static volatile int subscriptionsVersion; // changes with the list, so dispatch knows to copy it again. Written under its lock.

        /// <summary>
        /// Queues a message for the channel. Returns false if it can't be sent (<see cref="CanSend"/> is false:
        /// read-only mode, disabled, not logged in or login expired) or too many messages are waiting. Messages wait
        /// while the bot reconnects, and are sent no faster than Twitch allows. Line breaks become spaces; longer than
        /// 500 characters is cut.
        /// </summary>
        public static bool Send(string text) => Queue(text, announce: false);

        /// <summary>
        /// Like <see cref="Send"/>, but posted as a Twitch announcement (highlighted in the channel's accent colour) when
        /// it can be: in the "bot account with announcements" mode, with a login that allows them, where the bot is the
        /// broadcaster or a moderator. Otherwise it goes out as an ordinary chat message (see <see cref="CanAnnounce"/>).
        /// </summary>
        public static bool Announce(string text) => Queue(text, announce: true);

        private static bool Queue(string text, bool announce)
        {
            if (string.IsNullOrWhiteSpace(text) || !CanSend)
                return false;
            text = text.Replace("\r", " ").Replace("\n", " ").Trim();
            if (text.Length > MaxMessageLength)
                text = text.Substring(0, MaxMessageLength);
            List<string> simulated = simulatedSent;
            if (simulated != null)
            {
                lock (simulated)
                    simulated.Add(text); // a simulated connection keeps it instead (TwitchChatTesting)
                if (announce)
                    lock (simulatedAnnounced)
                        simulatedAnnounced.Add(text);
                return true;
            }
            lock (outgoing) // the limit is checked and kept together, whatever thread sends
            {
                if (outgoing.Count >= MaxQueued)
                    return false;
                outgoing.Enqueue(new Outgoing { text = text, announce = announce });
            }
            return true;
        }

        // ---- Internals ----

        private class Outgoing
        {
            public string text;
            public bool announce; // asked to be an announcement
        }

        private static readonly ConcurrentQueue<Outgoing> outgoing = new ConcurrentQueue<Outgoing>();
        // Chat messages and notices waiting for the main thread. Ordinary chat and kept messages (notices and cheers)
        // wait apart, so trimming drops the oldest ordinary one at once; dispatch takes whichever arrived first. Locked by incomingLock.
        private struct Incoming
        {
            public ChatMessage message;
            public bool notice;
            public long seq; // arrival number, to tell the backlog (see GameStarted)
            public bool Kept => notice || message.tags.ContainsKey("bits");
        }
        private static readonly Queue<Incoming> ordinary = new Queue<Incoming>();
        private static readonly Queue<Incoming> kept = new Queue<Incoming>();
        private static readonly object incomingLock = new object();
        // Arrival numbers: the next message's, and the first one the running game didn't find waiting. Locked by incomingLock.
        private static long nextSeq, liveFrom;

        /// <summary>
        /// A new game is running: everything still waiting is its backlog, which subscriptions with
        /// <see cref="ChatFilter.SkipBacklog"/> don't get. Main thread, before that game's first dispatch.
        /// </summary>
        internal static void GameStarted()
        {
            lock (incomingLock)
                liveFrom = nextSeq;
        }

        /// <summary>A received chat message or notice, as the settings' debug view lists it.</summary>
        internal struct Received
        {
            public DateTime at;
            public ChatMessage message;
            public bool notice;
        }

        /// <summary>How many recent messages the debug view keeps.</summary>
        internal const int RecentCount = 50;
        // The last RecentCount messages received, oldest first: a copy kept apart from the queue, so viewing it takes nothing from it. Locked.
        private static readonly Queue<Received> recent = new Queue<Received>();

        /// <summary>The most recently received messages, newest first, whether or not they've been handed to mods yet.</summary>
        internal static List<Received> Recent()
        {
            lock (recent)
                return recent.Reverse().ToList();
        }

        /// <summary>Messages received and not yet handed to mods (they wait for a game to be running).</summary>
        internal static int WaitingCount
        {
            get { lock (incomingLock) return ordinary.Count + kept.Count; }
        }

        private static volatile Session current;

        /// <summary>
        /// Tokens the running session refreshed, for the main thread to save (<see cref="TakeRefreshedTokens"/>).
        /// Kept with their session so a stopped one (e.g. after logging out) can't bring its tokens back.
        /// </summary>
        private static volatile Session refreshedBy;

        /// <summary>One connection attempt chain. Its own stop flag means a restart can't revive an old thread.</summary>
        private class Session
        {
            public volatile bool stopped;
            public volatile TcpClient tcp;
            public string channel;
            public volatile string access; // read and cleared by the reader, sender and validation threads
            public string refresh;
            public string login;
            public bool readOnly;
            public ChatSender chat = Irc;           // posts chat messages: Helix in the announcements mode, if the login allows, else IRC
            public bool announcements;              // the announcements mode
            public bool loginCanAnnounce;           // the token has moderator:manage:announcements
            public volatile bool announcementsRefused; // Twitch refused one in this channel (e.g. the bot isn't a moderator)
            public bool CanAnnounce => announcements && loginCanAnnounce && !announcementsRefused;
            public string userId, clientId;         // the bot's, from validating its token: what Helix calls name
            public string broadcasterId;            // the channel's user ID, for Helix
            public bool joined, reconnectRequested; // this connection, for counting drops
            public volatile TwitchAuth.Tokens refreshed;
            /// <summary>
            /// A message held back when its token stopped working, so this session's next connection sends it after
            /// refreshing the token (Twitch's tokens expire every few hours). Kept with the session, so a stopped one's
            /// message can never go out on the connection that replaced it.
            /// </summary>
            public volatile Outgoing heldBack;
            public volatile bool heldBackFailedOnce; // a second 401 for it means the token isn't the problem
        }

        /// <summary>Tokens the running session refreshed and nobody saved yet, or null. Main thread.</summary>
        internal static TwitchAuth.Tokens TakeRefreshedTokens()
        {
            Session session = refreshedBy;
            if (session == null)
                return null;
            refreshedBy = null;
            TwitchAuth.Tokens tokens = session.refreshed;
            return session == current && !session.stopped ? tokens : null;
        }

        public static string NormalizeChannel(string channel) =>
            (channel ?? "").Trim().TrimStart('#').ToLowerInvariant();

        /// <summary>(Re)starts the connection from the settings.</summary>
        internal static void Start(TwitchConnectorSettings settings)
        {
            Stop();
            mode = settings.mode;
            string channel = NormalizeChannel(settings.channel);
            if (!settings.enabled)
            {
                SetState(BotState.Off, "Off");
                return;
            }
            if (!settings.mode.IsBotAccount())
            {
                if (channel.Length == 0)
                {
                    SetState(BotState.NotLoggedIn, "No channel set");
                    return;
                }
                // Twitch lets anonymous "justinfan" logins read chat with any password.
                StartSession(new Session { channel = channel, readOnly = true, login = "justinfan" + new Random().Next(10000, 99999), access = "SCHMOOPIIE" });
                BotLogin = null;
                return;
            }
            if (string.IsNullOrEmpty(settings.accessToken))
            {
                SetState(BotState.NotLoggedIn, "Not logged in");
                return;
            }
            if (channel.Length == 0)
            {
                SetState(BotState.NotLoggedIn, "No channel set");
                return;
            }
            BotLogin = settings.botLogin;
            StartSession(new Session
            {
                channel = channel,
                access = settings.accessToken,
                refresh = settings.refreshToken,
                login = settings.botLogin,
                announcements = settings.mode == ConnectionMode.AuthenticatedWithAnnouncements,
            });
        }

        private static void StartSession(Session session)
        {
            current = session;
            Channel = session.channel;
            new Thread(() => Run(session)) { IsBackground = true, Name = "TwitchConnector" }.Start();
        }

        internal static void Stop()
        {
            if (simulatedSent != null)
            {
                simulatedSent = null;
                SetState(BotState.Off, "Off");
            }
            Session session = current;
            current = null;
            refreshedBy = null;
            canAnnounce = false;
            Channel = null;
            if (session == null)
                return;
            lock (stateLock)
                session.stopped = true;
            try { session.tcp?.Close(); } catch { /* closing unblocks the reader; errors don't matter */ }
            SetState(BotState.Off, "Off");
        }

        // ---- Simulated connection (TwitchChatTesting) ----

        /// <summary>Messages sent while a simulated connection runs, instead of posting them; null when not simulating.</summary>
        internal static volatile List<string> simulatedSent;
        /// <summary>The ones of <see cref="simulatedSent"/> that were sent with <see cref="Announce"/>. Locked.</summary>
        internal static readonly List<string> simulatedAnnounced = new List<string>();

        /// <summary>Stops any real connection and acts as a connected bot account. Main thread.</summary>
        internal static void BeginSimulation(string channel, string botLogin)
        {
            Stop();
            lock (outgoing)
                while (outgoing.TryDequeue(out _)) { } // nothing queued for the real channel goes out later
            lock (incomingLock)
            {
                ordinary.Clear();                    // tests see only the chat they inject
                kept.Clear();
            }
            mode = ConnectionMode.Authenticated;
            Channel = NormalizeChannel(channel);
            BotLogin = NormalizeChannel(botLogin);
            simulatedSent = new List<string>();
            lock (simulatedAnnounced)
                simulatedAnnounced.Clear();
            SetState(BotState.Connected, "Connected (simulated)");
        }

        // Guards state, status and BotLogin against a stopped session's thread: see SetState(Session, ...).
        private static readonly object stateLock = new object();

        private static void SetState(BotState newState, string newStatus)
        {
            lock (stateLock)
            {
                state = newState;
                status = newStatus;
            }
        }

        /// <summary>
        /// A session's own state change, dropped once the session is stopped: its thread can be mid-way through a
        /// network call when the connection is restarted or turned off, and must not overwrite what replaced it.
        /// <see cref="Stop"/> sets the stop flag under the same lock, so the check and the write can't straddle it.
        /// </summary>
        private static void SetState(Session session, BotState newState, string newStatus)
        {
            lock (stateLock)
            {
                if (session.stopped)
                    return;
                state = newState;
                status = newStatus;
            }
        }

        /// <summary>
        /// Raises <see cref="MessageReceived"/> and matching subscriptions for queued chat messages, and
        /// <see cref="UserNoticeReceived"/> for notices, in arrival order. Stops once <paramref name="budgetMs"/> has
        /// passed, or after <paramref name="maxMessages"/> messages when that's above 0 (the per-frame setting),
        /// always after at least one message. The rest waits for the next call, so a big backlog can't freeze a
        /// frame. Main thread only.
        /// </summary>
        internal static void DispatchIncoming(int budgetMs = int.MaxValue, int maxMessages = 0)
        {
            int handed = 0;
            List<ChatSubscription> snapshot = null;
            int snapshotVersion = 0;
            long stopAt = budgetMs == int.MaxValue ? long.MaxValue // no budget; else in Stopwatch ticks, without allocating a timer each frame
                : System.Diagnostics.Stopwatch.GetTimestamp() + budgetMs * System.Diagnostics.Stopwatch.Frequency / 1000;
            while (true)
            {
                Incoming next;
                bool backlog;
                lock (incomingLock)
                {
                    Queue<Incoming> from = ordinary.Count == 0 ? kept
                        : kept.Count == 0 || ordinary.Peek().seq < kept.Peek().seq ? ordinary : kept;
                    if (from.Count == 0)
                        return;
                    next = from.Dequeue();
                    backlog = next.seq < liveFrom;
                }
                ChatMessage message = next.message;
                delivered++;
                if (next.notice)
                    Raise(noticeHandlers, message, "UserNoticeReceived");
                else
                {
                    Raise(messageHandlers, message, "MessageReceived");
                    int version = subscriptionsVersion;
                    if (snapshot == null || version != snapshotVersion) // handlers may (un)subscribe
                        lock (subscriptions)
                        {
                            snapshot = new List<ChatSubscription>(subscriptions);
                            snapshotVersion = subscriptionsVersion;
                        }
                    foreach (ChatSubscription subscription in snapshot)
                    {
                        if (subscription.Disposed || (backlog && subscription.SkipsBacklog) || !subscription.Matches(message))
                            continue;
                        try { subscription.handler(message); }
                        catch (Exception e) { Log.Error("[Twitch Connector] A chat subscription handler threw: " + e); }
                    }
                }
                if (++handed == maxMessages || System.Diagnostics.Stopwatch.GetTimestamp() >= stopAt)
                    return;
            }
        }

        private static void Raise(Action<ChatMessage>[] handlers, ChatMessage message, string name)
        {
            // One broken subscriber mustn't stop the others.
            foreach (Action<ChatMessage> handler in handlers)
            {
                try { handler(message); }
                catch (Exception e) { Log.Error("[Twitch Connector] A " + name + " handler threw: " + e); }
            }
        }

        private static void Run(Session session)
        {
            int delayMs = 2000;
            while (!session.stopped)
            {
                // 1. A working token (refreshed if needed), and the bot's login name. Read-only needs none.
                try
                {
                    if (!session.readOnly && !EnsureValidToken(session))
                    {
                        ExpireLogin(session);
                        return;
                    }
                    if (!session.chat.Prepare(session) || (session.CanAnnounce && !Announcements.Prepare(session)))
                    {
                        SetState(session, BotState.NotLoggedIn, "Twitch has no channel named #" + session.channel);
                        return;
                    }
                }
                catch (TwitchAuth.AuthException e)
                {
                    // e.g. the token lacks the chat scopes: retrying won't help.
                    SetState(session, BotState.LoginExpired, e.Message + " Log in again in the Twitch Connector settings.");
                    return;
                }
                catch (Exception e)
                {
                    SetState(session, BotState.Reconnecting, "Can't reach Twitch (" + e.Message + "), retrying...");
                    Wait(session, ref delayMs);
                    continue;
                }

                // 2. Chat.
                bool authFailed = false;
                session.joined = session.reconnectRequested = false;
                try
                {
                    authFailed = Connect(session, ref delayMs);
                }
                catch (Exception e)
                {
                    SetState(session, BotState.Reconnecting, "Disconnected (" + e.Message + "), retrying...");
                }
                if (session.stopped)
                    return;
                if (session.joined && !session.reconnectRequested)
                    drops++; // only the reader thread writes it
                if (authFailed && !session.readOnly)
                {
                    // Token was rejected mid-way: the next pass validates and refreshes it.
                    session.access = null;
                    continue;
                }
                if (state != BotState.Reconnecting)
                    SetState(session, BotState.Reconnecting, "Disconnected, reconnecting...");
                Wait(session, ref delayMs);
            }
        }

        /// <summary>False when the token is invalid and can't be refreshed.</summary>
        private static bool EnsureValidToken(Session session)
        {
            SetState(session, BotState.Connecting, "Checking the bot's login...");
            TwitchAuth.Account account = TwitchAuth.Validate(session.access);
            if (account == null)
            {
                TwitchAuth.Tokens tokens = TwitchAuth.Refresh(session.refresh);
                if (tokens == null)
                    return false;
                // The old refresh token is used up: keep and publish the new pair before anything else can fail.
                // A refresh keeps the account, so the login so far goes with it.
                tokens.login = session.login;
                session.access = tokens.access;
                session.refresh = tokens.refresh;
                session.refreshed = tokens;
                if (!session.stopped)
                    refreshedBy = session;
                account = TwitchAuth.Validate(tokens.access);
                if (account == null)
                    return false;
            }
            // The announcements mode posts everything through Helix, which says why a message was refused. A login
            // without the scope for it (made in another mode, or before this one existed) posts chat over IRC instead.
            session.chat = session.announcements && account.canSendViaHelix ? HelixChat : Irc;
            string login = account.login;
            session.login = login;
            session.userId = account.userId;
            session.clientId = account.clientId;
            session.loginCanAnnounce = account.canAnnounce;
            lock (stateLock)
                if (!session.stopped)
                    canAnnounce = session.CanAnnounce;
            lock (stateLock)
                if (!session.stopped)
                    BotLogin = login; // a stopped session mustn't name its account over the one that replaced it
            return true;
        }

        private static void ExpireLogin(Session session)
        {
            SetState(session, BotState.LoginExpired, "Login expired or was revoked. Log in again in the Twitch Connector settings.");
        }

        private static void Wait(Session session, ref int delayMs)
        {
            for (int waited = 0; waited < delayMs && !session.stopped; waited += 250)
                Thread.Sleep(250);
            delayMs = Math.Min(delayMs * 2, 60000);
        }

        /// <summary>One IRC connection until it drops. Returns true if Twitch rejected the login.</summary>
        private static bool Connect(Session session, ref int delayMs)
        {
            SetState(session, BotState.Connecting, "Connecting to #" + session.channel + "...");
            using (var tcp = new TcpClient())
            {
                session.tcp = tcp;
                tcp.Connect(Host, Port);
                // Twitch pings about every 5 minutes; a longer silence means the connection is dead.
                tcp.ReceiveTimeout = 6 * 60 * 1000;
                using (var ssl = new SslStream(tcp.GetStream()))
                {
                    ssl.AuthenticateAsClient(Host);
                    // Stopped while connecting (Stop may have run before session.tcp was set, so nothing closed
                    // this one): don't log in.
                    if (session.stopped)
                        return false;
                    var utf8 = new UTF8Encoding(false);
                    var reader = new StreamReader(ssl, utf8);
                    var writer = new StreamWriter(ssl, utf8) { NewLine = "\r\n", AutoFlush = true };
                    object writeLock = new object();
                    void Write(string line)
                    {
                        lock (writeLock)
                            writer.WriteLine(line);
                    }

                    Write("CAP REQ :twitch.tv/tags twitch.tv/commands");
                    Write("PASS oauth:" + session.access);
                    Write("NICK " + session.login);
                    Write("JOIN #" + session.channel);

                    // Sending runs beside the reader: outgoing messages, rate limit and hourly validation.
                    // Read-only sends nothing and has no token to validate.
                    var connection = new Connection { write = Write };
                    if (!session.readOnly)
                        new Thread(() => SendLoop(session, connection)) { IsBackground = true, Name = "TwitchConnector send" }.Start();
                    try
                    {
                        string line;
                        while (!session.stopped && (line = reader.ReadLine()) != null)
                        {
                            string command = Command(line, out string args);
                            switch (command)
                            {
                                case "PING":
                                    Write("PONG " + args);
                                    break;
                                case "JOIN" when args == "#" + session.channel && PrefixNick(line) == session.login:
                                    SetState(session, BotState.Connected, session.readOnly
                                        ? "Connected (read-only) to #" + session.channel
                                        : "Connected as " + session.login + " to #" + session.channel);
                                    delayMs = 2000;
                                    session.joined = true;
                                    connects++;
                                    break;
                                case "RECONNECT":
                                    session.reconnectRequested = true;
                                    return false; // Twitch maintenance: reconnect
                                case "NOTICE":
                                    string notice = Trailing(args);
                                    if (notice.IndexOf("Login authentication failed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                        notice.IndexOf("Improperly formatted auth", StringComparison.OrdinalIgnoreCase) >= 0)
                                        return true;
                                    LastNotice = notice;
                                    break;
                                case "PRIVMSG":
                                    QueueIncoming(line, args, notice: false);
                                    break;
                                case "USERNOTICE":
                                    QueueIncoming(line, args, notice: true);
                                    break;
                            }
                        }
                    }
                    finally
                    {
                        connection.closed = true;
                    }
                }
            }
            return false;
        }

        /// <summary>One IRC connection, as the send thread sees it: a way to write lines, and whether it has dropped.</summary>
        private class Connection
        {
            public volatile bool closed;
            public Action<string> write;
        }

        private static void SendLoop(Session session, Connection connection)
        {
            var sent = new Queue<DateTime>();
            DateTime lastValidated = DateTime.UtcNow;
            Outgoing pending = null; // taken from the queue, not sent yet
            try
            {
                while (!session.stopped && !connection.closed)
                {
                    DateTime now = DateTime.UtcNow;
                    while (sent.Count > 0 && now - sent.Peek() > RateLimitWindow)
                        sent.Dequeue();
                    if (pending == null && session.heldBack != null)
                    {
                        pending = session.heldBack;
                        session.heldBack = null;
                    }
                    if (state == BotState.Connected && sent.Count < RateLimitCount && (pending != null || TakeOutgoing(out pending)))
                    {
                        if (!SendOne(session, connection, pending))
                        {
                            pending = null; // held back for the next connection
                            return;
                        }
                        pending = null;
                        sent.Enqueue(now);
                        continue;
                    }
                    if (now - lastValidated > ValidateEvery)
                    {
                        lastValidated = now;
                        // Revoked or expired: drop the connection; the reconnect refreshes or expires the login.
                        // A network error here just means checking again in an hour.
                        string login = null;
                        bool checkedOk = false;
                        try
                        {
                            login = TwitchAuth.Validate(session.access)?.login;
                            checkedOk = true;
                        }
                        catch { }
                        if (checkedOk && login == null)
                        {
                            session.access = null;
                            session.tcp?.Close();
                            return;
                        }
                    }
                    Thread.Sleep(100);
                }
            }
            catch
            {
                // Write failures mean the connection is going down; the reader notices and reconnects.
            }
            finally
            {
                if (pending != null)
                    session.heldBack = pending; // taken from the queue but not sent: this session's next connection sends it
            }
        }

        private static bool TakeOutgoing(out Outgoing message)
        {
            lock (outgoing)
                return outgoing.TryDequeue(out message);
        }

        /// <summary>
        /// Posts one message: as an announcement if it asks to be one and the bot may (else, or if Twitch refuses it,
        /// as an ordinary chat message through the session's chat sender). False when it's held back for the next connection.
        /// </summary>
        private static bool SendOne(Session session, Connection connection, Outgoing message)
        {
            if (message.announce && session.CanAnnounce)
            {
                switch (Announcements.Send(session, connection, message, out string problem))
                {
                    case SendOutcome.Sent:
                        return true;
                    case SendOutcome.HeldBack:
                        return false;
                    default: // Refused, e.g. the bot isn't a moderator here: stop trying for this session
                        session.announcementsRefused = true;
                        lock (stateLock)
                            if (!session.stopped)
                                canAnnounce = false;
                        LastNotice = "Announcements refused, so sent as chat messages. " + problem;
                        break;
                }
            }
            switch (session.chat.Send(session, connection, message, out string refused))
            {
                case SendOutcome.HeldBack:
                    return false;
                case SendOutcome.Refused:
                    LastNotice = refused;
                    return true;
                default:
                    return true;
            }
        }

        /// <summary>A PRIVMSG (chat message) or USERNOTICE line, for the main thread.</summary>
        private static void QueueIncoming(string line, string args, bool notice)
        {
            ChatMessage message = ParseMessage(line, args, notice);
            if (message != null)
                Enqueue(message, notice);
        }

        /// <summary>The chat message in a PRIVMSG or USERNOTICE line (<paramref name="args"/> from <see cref="Command"/>), or null without a user.</summary>
        internal static ChatMessage ParseMessage(string line, string args, bool notice)
        {
            int space = line.IndexOf(' ');
            Dictionary<string, string> tags = line.StartsWith("@") && space > 0 ? ParseTags(line.Substring(1, space - 1)) : new Dictionary<string, string>();
            // A notice comes from the server (":tmi.twitch.tv"); the user is in its "login" tag.
            string login = notice ? (tags.TryGetValue("login", out string user) ? user : "") : PrefixNick(line);
            if (login.Length == 0)
                return null;
            tags.TryGetValue("display-name", out string displayName);
            tags.TryGetValue("color", out string color);
            return new ChatMessage
            {
                login = login,
                displayName = string.IsNullOrEmpty(displayName) ? login : displayName,
                // A notice's message is optional: "#channel" alone has none.
                text = notice && args.IndexOf(" :", StringComparison.Ordinal) < 0 ? "" : Trailing(args),
                color = color ?? "",
                tags = tags,
            };
        }

        /// <summary>Queues a chat message or notice for the main thread, as if it came from Twitch.</summary>
        internal static void Enqueue(ChatMessage message, bool notice)
        {
            Interlocked.Increment(ref received);
            lock (recent)
            {
                recent.Enqueue(new Received { at = DateTime.Now, message = message, notice = notice });
                if (recent.Count > RecentCount)
                    recent.Dequeue();
            }
            var item = new Incoming { message = message, notice = notice };
            lock (incomingLock)
            {
                item.seq = nextSeq++;
                (item.Kept ? kept : ordinary).Enqueue(item);
                Trim();
            }
        }

        /// <summary>
        /// Nobody drains the queue outside a game. Past <see cref="maxIncoming"/> the oldest ordinary chat messages go;
        /// notices and cheers stay (so subs and bits aren't lost at the main menu) up to <see cref="MaxKept"/>. Locked.
        /// Usually drops one message at most; more only right after the limit was lowered.
        /// </summary>
        private static void Trim()
        {
            int limit = maxIncoming;
            while (ordinary.Count + kept.Count > limit)
            {
                if (ordinary.Count > 0)
                    ordinary.Dequeue();
                else if (kept.Count > MaxKept)
                    kept.Dequeue();
                else
                    return;
            }
        }

        /// <summary>
        /// How many chat messages may wait (the queue size setting), clamped to <see cref="MinMaxIncoming"/>..<see
        /// cref="MaxMaxIncoming"/>. A lower limit trims what's waiting straight away.
        /// </summary>
        internal static void SetMaxIncoming(int value)
        {
            maxIncoming = Math.Max(MinMaxIncoming, Math.Min(MaxMaxIncoming, value));
            lock (incomingLock)
                Trim();
        }

        // ---- IRC parsing ----

        /// <summary>The IRC command of a line ("PING", "PRIVMSG", ...), skipping "@tags" and ":prefix"; args is the rest.</summary>
        internal static string Command(string line, out string args)
        {
            int i = 0;
            if (line.StartsWith("@"))
                i = SkipToken(line, i);
            if (i < line.Length && line[i] == ':')
                i = SkipToken(line, i);
            int end = line.IndexOf(' ', i);
            if (end < 0)
            {
                args = "";
                return line.Substring(i);
            }
            args = line.Substring(end + 1);
            return line.Substring(i, end - i);
        }

        private static int SkipToken(string line, int i)
        {
            int space = line.IndexOf(' ', i);
            return space < 0 ? line.Length : space + 1;
        }

        /// <summary>"text" from "#channel :text".</summary>
        private static string Trailing(string args)
        {
            int colon = args.IndexOf(" :", StringComparison.Ordinal);
            return colon >= 0 ? args.Substring(colon + 2) : args.StartsWith(":") ? args.Substring(1) : args;
        }

        /// <summary>"login" from a line's ":login!login@login.tmi.twitch.tv" prefix, or "".</summary>
        private static string PrefixNick(string line)
        {
            int i = line.StartsWith("@") ? SkipToken(line, 0) : 0;
            if (i >= line.Length || line[i] != ':')
                return "";
            int end = line.IndexOf(' ', i);
            string prefix = end < 0 ? line.Substring(i + 1) : line.Substring(i + 1, end - i - 1);
            int bang = prefix.IndexOf('!');
            return bang > 0 ? prefix.Substring(0, bang) : prefix;
        }

        private static Dictionary<string, string> ParseTags(string raw)
        {
            var tags = new Dictionary<string, string>();
            foreach (string pair in raw.Split(';'))
            {
                int eq = pair.IndexOf('=');
                if (eq > 0)
                    tags[pair.Substring(0, eq)] = Unescape(pair.Substring(eq + 1));
            }
            return tags;
        }

        /// <summary>IRCv3 tag value unescaping.</summary>
        private static string Unescape(string value)
        {
            if (value.IndexOf('\\') < 0)
                return value;
            var sb = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c != '\\' || i + 1 >= value.Length)
                {
                    if (c != '\\')
                        sb.Append(c);
                    continue;
                }
                char next = value[++i];
                switch (next)
                {
                    case ':': sb.Append(';'); break;
                    case 's': sb.Append(' '); break;
                    case 'r': sb.Append('\r'); break;
                    case 'n': sb.Append('\n'); break;
                    default: sb.Append(next); break;
                }
            }
            return sb.ToString();
        }
    }
}
