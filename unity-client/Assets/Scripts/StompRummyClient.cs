using System;
using System.Collections.Generic;
using System.Text;
using NativeWebSocket;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Rummy.Net
{
    [JsonConverter(typeof(StringEnumConverter))]
    public enum ClientType { JOIN_TABLE, DRAW_DECK, DRAW_DISCARD, DISCARD, DROP, DECLARE }

    public sealed class ClientAction
    {
        public ClientType t;
        public int? seats;
        public long? buyIn;
        public string card;
        public List<List<string>> groups;
    }

    public abstract class ServerEvent
    {
        public string t;
    }

    public sealed class SeatView
    {
        public int s;
        public long uid;
        public string st;
        public bool on;
        public int n;
    }

    public sealed class Score
    {
        public long uid;
        public int seat;
        public string st;
        public int pts;
        public List<List<string>> groups;
    }

    public sealed class RoomJoined : ServerEvent
    {
        public string room;
        public int seat;
        public int cap;
        public long buyIn;
        public string phase;
        public long? deadline;
        public List<SeatView> seats;
    }

    public sealed class DealHand : ServerEvent
    {
        public string room;
        public int seat;
        public List<string> hand;
        public string wild;
        public string wildRank;
        public string top;
        public List<SeatView> seats;
    }

    public sealed class TurnUpdate : ServerEvent
    {
        public string room;
        public long seq;
        public string phase;
        public int? seat;
        public long? uid;
        public long? deadline;
        public string top;
        public int? deck;
        public string wild;
        public List<SeatView> seats;
    }

    public sealed class PlayerAction : ServerEvent
    {
        public string room;
        public long seq;
        public long uid;
        public ClientType a;
        public string card;
        public int? pts;
        public bool? auto;
    }

    public sealed class RoundResult : ServerEvent
    {
        public string room;
        public long winner;
        public string wild;
        public long? payout;
        public List<Score> scores;
    }

    public sealed class ServerError : ServerEvent
    {
        public string code;
        public string msg;
    }

    public enum StompState { Disconnected, Connecting, Connected }

    public class StompRummyClient : MonoBehaviour
    {
        public const string ClientDest = "/app/rummy";
        public const string TableTopic = "/topic/rummy.";
        public const string UserQueue = "/user/queue/rummy";
        const string UserSubId = "sub-user";
        const string RoomSubId = "sub-room";

        [SerializeField] string serverUrl = "ws://localhost:8080/ws";
        [SerializeField] string stompHost = "/";
        [SerializeField] int heartbeatMs = 10000;
        [SerializeField] float reconnectMinDelay = 1f;
        [SerializeField] float reconnectMaxDelay = 30f;
        [SerializeField] bool connectOnStart;
        [SerializeField] bool autoRejoin = true;

        public string ServerUrl { get => serverUrl; set => serverUrl = value; }
        public string AuthToken { get; set; }
        public readonly Dictionary<string, string> ExtraConnectHeaders = new Dictionary<string, string>();

        public StompState State { get; private set; } = StompState.Disconnected;
        public bool IsConnected => State == StompState.Connected;
        public string RoomId { get; private set; }

        public event Action OnConnected;
        public event Action<string> OnDisconnected;
        public event Action<string> OnStompError;
        public event Action<RoomJoined> OnRoomJoined;
        public event Action<DealHand> OnDealHand;
        public event Action<TurnUpdate> OnTurnUpdate;
        /// <summary>bool = arrived on the private user queue (DRAW_DECK private copy carries the card).</summary>
        public event Action<PlayerAction, bool> OnPlayerAction;
        public event Action<RoundResult> OnRoundResult;
        public event Action<ServerError> OnServerError;

        static readonly JsonSerializerSettings JsonSettings = new JsonSerializerSettings
        {
            NullValueHandling = NullValueHandling.Ignore,
            MissingMemberHandling = MissingMemberHandling.Ignore,
            Converters = { new StringEnumConverter() }
        };

        WebSocket ws;
        int socketGen;
        bool wantConnected;
        bool roomSubscribed;
        bool roundActive;
        ClientAction lastJoin;
        bool rejoinOnConnect;
        readonly StringBuilder rx = new StringBuilder();
        float sendIntervalSec, recvTimeoutSec, lastTx, lastRx;
        int reconnectAttempt;
        float reconnectAt = -1f;

        void Start()
        {
            if (connectOnStart) Connect();
        }

        void Update()
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            ws?.DispatchMessageQueue();
#endif
            float now = Time.realtimeSinceStartup;
            if (State == StompState.Connected)
            {
                if (sendIntervalSec > 0 && now - lastTx >= sendIntervalSec) SendRaw("\n");
                if (recvTimeoutSec > 0 && now - lastRx > recvTimeoutSec) DropSocket("heartbeat timeout");
            }
            if (reconnectAt >= 0 && now >= reconnectAt && wantConnected && State == StompState.Disconnected)
            {
                reconnectAt = -1f;
                OpenSocket();
            }
        }

        void OnApplicationQuit() => Disconnect();

        void OnDestroy() => Disconnect();

        // ------------------------------------------------------------ public API

        public void Connect()
        {
            wantConnected = true;
            reconnectAttempt = 0;
            if (State == StompState.Disconnected) OpenSocket();
        }

        public void Disconnect()
        {
            wantConnected = false;
            reconnectAt = -1f;
            if (ws == null) return;
            if (State == StompState.Connected) SendFrame("DISCONNECT", null, null);
            DropSocket("client disconnect");
        }

        public bool JoinTable(int seats, long buyIn)
        {
            lastJoin = new ClientAction { t = ClientType.JOIN_TABLE, seats = seats, buyIn = buyIn };
            roundActive = true;
            if (!IsConnected)
            {
                rejoinOnConnect = true;
                Connect();
                return true;
            }
            return Send(lastJoin);
        }

        public bool DrawDeck() => Send(new ClientAction { t = ClientType.DRAW_DECK });

        public bool DrawDiscard() => Send(new ClientAction { t = ClientType.DRAW_DISCARD });

        public bool Discard(string card, List<List<string>> layout = null) =>
            Send(new ClientAction { t = ClientType.DISCARD, card = card, groups = layout });

        public bool Drop() => Send(new ClientAction { t = ClientType.DROP });

        public bool Declare(string finishCard, List<List<string>> groups) =>
            Send(new ClientAction { t = ClientType.DECLARE, card = finishCard, groups = groups });

        public bool Send(ClientAction action)
        {
            if (!IsConnected) return false;
            string body = JsonConvert.SerializeObject(action, JsonSettings);
            SendFrame("SEND", new Dictionary<string, string>
            {
                ["destination"] = ClientDest,
                ["content-type"] = "application/json"
            }, body);
            return true;
        }

        public void SubscribeRoom(string roomId)
        {
            if (string.IsNullOrEmpty(roomId)) return;
            if (roomId == RoomId && roomSubscribed) return;
            if (roomSubscribed && IsConnected)
                SendFrame("UNSUBSCRIBE", new Dictionary<string, string> { ["id"] = RoomSubId }, null);
            RoomId = roomId;
            roomSubscribed = false;
            if (IsConnected) SubscribeRoomFrame();
        }

        // ------------------------------------------------------------ socket

        async void OpenSocket()
        {
            int gen = ++socketGen;
            State = StompState.Connecting;
            rx.Clear();

            var headers = new Dictionary<string, string>();
            if (!string.IsNullOrEmpty(AuthToken)) headers["Authorization"] = "Bearer " + AuthToken;
            var socket = new WebSocket(serverUrl, new List<string> { "v12.stomp", "v11.stomp", "v10.stomp" }, headers);
            ws = socket;

            socket.OnOpen += () =>
            {
                if (gen != socketGen) return;
                lastRx = lastTx = Time.realtimeSinceStartup;
                var h = new Dictionary<string, string>
                {
                    ["accept-version"] = "1.2",
                    ["host"] = stompHost,
                    ["heart-beat"] = heartbeatMs + "," + heartbeatMs
                };
                if (!string.IsNullOrEmpty(AuthToken)) h["Authorization"] = "Bearer " + AuthToken;
                // Server maps this header to the STOMP Principal (/user/queue/rummy routing).
                if (PlayerSession.HasUserId) h["userId"] = PlayerSession.UserId.ToString();
                else Debug.LogWarning("[STOMP] PlayerSession.UserId not set; server will reject CONNECT");
                foreach (var kv in ExtraConnectHeaders) h[kv.Key] = kv.Value;
                SendFrame("CONNECT", h, null, escape: false);
            };
            socket.OnMessage += bytes =>
            {
                if (gen != socketGen) return;
                lastRx = Time.realtimeSinceStartup;
                rx.Append(Encoding.UTF8.GetString(bytes));
                DrainFrames();
            };
            socket.OnError += err =>
            {
                if (gen != socketGen) return;
                Debug.LogWarning("[STOMP] socket error: " + err);
            };
            socket.OnClose += code =>
            {
                if (gen != socketGen) return;
                HandleClosed("closed " + code);
            };

            try
            {
                await socket.Connect();
            }
            catch (Exception e)
            {
                if (gen == socketGen) HandleClosed("connect failed: " + e.Message);
            }
        }

        void DropSocket(string reason)
        {
            var socket = ws;
            socketGen++;
            ws = null;
            if (socket != null)
            {
                try { _ = socket.Close(); } catch (Exception) { }
            }
            HandleClosed(reason);
        }

        void HandleClosed(string reason)
        {
            bool wasOpen = State != StompState.Disconnected;
            State = StompState.Disconnected;
            roomSubscribed = false;
            sendIntervalSec = recvTimeoutSec = 0;
            if (wasOpen) OnDisconnected?.Invoke(reason);
            if (!wantConnected) return;
            if (autoRejoin && roundActive && lastJoin != null) rejoinOnConnect = true;
            float delay = Mathf.Min(reconnectMaxDelay, reconnectMinDelay * Mathf.Pow(2f, reconnectAttempt++));
            reconnectAt = Time.realtimeSinceStartup + delay * UnityEngine.Random.Range(0.8f, 1.2f);
        }

        // ------------------------------------------------------------ STOMP framing

        void DrainFrames()
        {
            while (true)
            {
                int start = 0;
                while (start < rx.Length && (rx[start] == '\n' || rx[start] == '\r')) start++;
                if (start > 0) rx.Remove(0, start);
                if (rx.Length == 0) return;

                string buf = rx.ToString();
                int nul = buf.IndexOf('\0');
                if (nul < 0) return;
                rx.Remove(0, nul + 1);
                HandleFrame(buf.Substring(0, nul));
            }
        }

        void HandleFrame(string raw)
        {
            int headerEnd = raw.IndexOf("\n\n", StringComparison.Ordinal);
            int bodyStart = headerEnd + 2;
            int crlf = raw.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (crlf >= 0 && (headerEnd < 0 || crlf < headerEnd)) { headerEnd = crlf; bodyStart = crlf + 4; }
            string head = headerEnd < 0 ? raw : raw.Substring(0, headerEnd);
            string body = headerEnd < 0 ? "" : raw.Substring(bodyStart);

            string[] lines = head.Replace("\r", "").Split('\n');
            string command = lines[0];
            var headers = new Dictionary<string, string>();
            bool unescape = command != "CONNECTED";
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon <= 0) continue;
                string k = lines[i].Substring(0, colon), v = lines[i].Substring(colon + 1);
                if (unescape) { k = Unescape(k); v = Unescape(v); }
                if (!headers.ContainsKey(k)) headers[k] = v; // STOMP 1.2: first occurrence wins
            }

            switch (command)
            {
                case "CONNECTED": OnStompConnected(headers); break;
                case "MESSAGE": OnStompMessage(headers, body); break;
                case "ERROR":
                    headers.TryGetValue("message", out var msg);
                    OnStompError?.Invoke(string.IsNullOrEmpty(body) ? msg : msg + ": " + body);
                    DropSocket("stomp error: " + msg);
                    break;
            }
        }

        void OnStompConnected(Dictionary<string, string> headers)
        {
            State = StompState.Connected;
            reconnectAttempt = 0;
            sendIntervalSec = recvTimeoutSec = 0;
            if (headers.TryGetValue("heart-beat", out var hb))
            {
                var parts = hb.Split(',');
                if (parts.Length == 2 && int.TryParse(parts[0], out int sx) && int.TryParse(parts[1], out int sy))
                {
                    if (heartbeatMs > 0 && sy > 0) sendIntervalSec = Mathf.Max(heartbeatMs, sy) / 1000f;
                    if (heartbeatMs > 0 && sx > 0) recvTimeoutSec = Mathf.Max(heartbeatMs, sx) * 2.5f / 1000f;
                }
            }

            SendFrame("SUBSCRIBE", new Dictionary<string, string> { ["id"] = UserSubId, ["destination"] = UserQueue, ["ack"] = "auto" }, null);
            if (!string.IsNullOrEmpty(RoomId)) SubscribeRoomFrame();
            OnConnected?.Invoke();

            if (rejoinOnConnect && lastJoin != null)
            {
                rejoinOnConnect = false;
                // Server treats JOIN_TABLE from a seated user as a reconnect and re-sends DEAL_HAND.
                Send(lastJoin);
            }
        }

        void SubscribeRoomFrame()
        {
            SendFrame("SUBSCRIBE", new Dictionary<string, string>
            {
                ["id"] = RoomSubId, ["destination"] = TableTopic + RoomId, ["ack"] = "auto"
            }, null);
            roomSubscribed = true;
        }

        void OnStompMessage(Dictionary<string, string> headers, string body)
        {
            headers.TryGetValue("subscription", out var sub);
            bool isPrivate = sub == UserSubId;
            JObject o;
            try { o = JObject.Parse(body); }
            catch (Exception e)
            {
                Debug.LogWarning("[STOMP] bad json: " + e.Message);
                return;
            }

            var serializer = JsonSerializer.Create(JsonSettings);
            switch ((string)o["t"])
            {
                case "ROOM_JOINED":
                    var j = o.ToObject<RoomJoined>(serializer);
                    roundActive = true;
                    SubscribeRoom(j.room);
                    OnRoomJoined?.Invoke(j);
                    break;
                case "DEAL_HAND":
                    var d = o.ToObject<DealHand>(serializer);
                    roundActive = true;
                    SubscribeRoom(d.room);
                    OnDealHand?.Invoke(d);
                    break;
                case "TURN_UPDATE":
                    var u = o.ToObject<TurnUpdate>(serializer);
                    if (isPrivate) SubscribeRoom(u.room);
                    roundActive = u.phase != "FINISHED";
                    OnTurnUpdate?.Invoke(u);
                    break;
                case "PLAYER_ACTION":
                    var a = o.ToObject<PlayerAction>(serializer);
                    if (isPrivate) SubscribeRoom(a.room);
                    OnPlayerAction?.Invoke(a, isPrivate);
                    break;
                case "ROUND_RESULT":
                    roundActive = false;
                    OnRoundResult?.Invoke(o.ToObject<RoundResult>(serializer));
                    break;
                case "ERROR":
                    OnServerError?.Invoke(o.ToObject<ServerError>(serializer));
                    break;
                default:
                    Debug.LogWarning("[STOMP] unknown event " + o["t"]);
                    break;
            }
        }

        void SendFrame(string command, Dictionary<string, string> headers, string body, bool escape = true)
        {
            var sb = new StringBuilder(command).Append('\n');
            if (headers != null)
                foreach (var kv in headers)
                    sb.Append(escape ? Escape(kv.Key) : kv.Key).Append(':').Append(escape ? Escape(kv.Value) : kv.Value).Append('\n');
            if (body != null) sb.Append("content-length:").Append(Encoding.UTF8.GetByteCount(body)).Append('\n');
            sb.Append('\n');
            if (body != null) sb.Append(body);
            sb.Append('\0');
            SendRaw(sb.ToString());
        }

        void SendRaw(string data)
        {
            if (ws == null || ws.State != WebSocketState.Open) return;
            lastTx = Time.realtimeSinceStartup;
            _ = ws.SendText(data);
        }

        static string Escape(string s) =>
            s.Replace("\\", "\\\\").Replace("\r", "\\r").Replace("\n", "\\n").Replace(":", "\\c");

        static string Unescape(string s)
        {
            if (s.IndexOf('\\') < 0) return s;
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c != '\\' || i + 1 >= s.Length) { sb.Append(c); continue; }
                char n = s[++i];
                sb.Append(n == 'n' ? '\n' : n == 'r' ? '\r' : n == 'c' ? ':' : n);
            }
            return sb.ToString();
        }
    }
}
