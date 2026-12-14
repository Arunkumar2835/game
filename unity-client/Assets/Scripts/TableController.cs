using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Rummy.Net;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Rummy.Client
{
    [Serializable]
    public sealed class SeatSlot
    {
        public RectTransform root;
        public TMP_Text nameText;
        public TMP_Text infoText;
        public TMP_Text actionText;
        [Tooltip("Image Type = Filled (Radial 360).")]
        public Image timerRing;
        public GameObject turnHighlight;
        public GameObject offlineBadge;
        public CanvasGroup group;
    }

    public class TableController : MonoBehaviour
    {
        [Header("Network")]
        [SerializeField] StompRummyClient client;
        [SerializeField] HandManager hand;

        [Header("Seats (index 0 = local player, clockwise)")]
        [SerializeField] SeatSlot[] twoSeatSlots = new SeatSlot[2];
        [SerializeField] SeatSlot[] sixSeatSlots = new SeatSlot[6];

        [Header("Turn timer")]
        [SerializeField] float turnSeconds = 30f;
        [SerializeField] float fillWaitSeconds = 20f;
        [SerializeField] float warnSeconds = 10f;
        [SerializeField] TMP_Text timerText;
        [SerializeField] Image timerBar;
        [SerializeField] TMP_Text statusText;
        [SerializeField] Color timerColor = Color.white;
        [SerializeField] Color warnColor = new Color(0.95f, 0.3f, 0.25f);

        [Header("Piles")]
        [SerializeField] Button deckButton;
        [SerializeField] TMP_Text deckCountText;
        [SerializeField] Button discardPileButton;
        [SerializeField] TMP_Text discardTopText;
        [SerializeField] Image discardTopFace;
        [SerializeField] TMP_Text wildText;
        [SerializeField] Color redSuit = new Color(0.85f, 0.15f, 0.15f);
        [SerializeField] Color blackSuit = new Color(0.1f, 0.1f, 0.1f);
        [SerializeField] Color jokerFace = new Color(0.85f, 0.8f, 1f);
        [SerializeField] Color plainFace = Color.white;

        [Header("Drop")]
        [SerializeField] Button dropButton;
        [SerializeField] GameObject dropDialog;
        [SerializeField] TMP_Text dropDialogText;
        [SerializeField] Button dropConfirmButton;
        [SerializeField] Button dropCancelButton;
        [SerializeField] int firstDropPoints = 20;
        [SerializeField] int middleDropPoints = 40;

        [Header("Scoreboard (ROUND_RESULT)")]
        [SerializeField] GameObject scoreboardPanel;
        [SerializeField] TMP_Text scoreboardTitle;
        [SerializeField] RectTransform scoreRowsRoot;
        [Tooltip("Row with TMP_Text children named Name, Status, Groups, Points.")]
        [SerializeField] RectTransform scoreRowPrefab;
        [SerializeField] Button scoreboardCloseButton;
        [SerializeField] Button playAgainButton;

        [Header("Toast")]
        [SerializeField] TMP_Text toastText;
        [SerializeField] float toastSeconds = 2.5f;
        [SerializeField] float actionLabelSeconds = 2f;

        /// <summary>Optional display-name lookup; defaults to "You" / "Player {uid}".</summary>
        public Func<long, string> NameResolver { get; set; }

        string roomId;
        int mySeat = -1;
        int capacity;
        long myUid;
        string phase;
        long seq = -1;
        int? currentSeat;
        long? currentUid;
        string top;
        int? deckCount;
        string wildCode;
        int wildRank;
        bool hasDrawn;
        bool roundOver;
        List<SeatView> seats = new List<SeatView>();
        readonly Dictionary<long, int> seatPoints = new Dictionary<long, int>();
        readonly Dictionary<long, float> actionUntil = new Dictionary<long, float>();
        readonly Dictionary<long, string> actionLabel = new Dictionary<long, string>();
        float timerEndsAt = -1f, timerDuration = 1f, toastUntil = -1f;
        int lastJoinSeats;
        long lastJoinBuyIn;

        // ------------------------------------------------------------ lifecycle

        void OnEnable()
        {
            if (myUid == 0) myUid = PlayerSession.UserId;
            PlayerSession.OnUserIdChanged += HandleUserIdChanged;
            if (client != null)
            {
                client.OnRoomJoined += HandleJoined;
                client.OnDealHand += HandleDeal;
                client.OnTurnUpdate += HandleTurn;
                client.OnPlayerAction += HandleAction;
                client.OnRoundResult += HandleResult;
                client.OnServerError += HandleError;
                client.OnDisconnected += HandleDisconnected;
                client.OnConnected += HandleConnected;
            }
            Bind(deckButton, OnDeckTapped);
            Bind(discardPileButton, OnDiscardPileTapped);
            Bind(dropButton, OpenDropDialog);
            Bind(dropConfirmButton, ConfirmDrop);
            Bind(dropCancelButton, CloseDropDialog);
            Bind(scoreboardCloseButton, CloseScoreboard);
            Bind(playAgainButton, PlayAgain);
            if (dropDialog) dropDialog.SetActive(false);
            if (scoreboardPanel) scoreboardPanel.SetActive(false);
            if (toastText) toastText.gameObject.SetActive(false);
            Render();
        }

        void OnDisable()
        {
            PlayerSession.OnUserIdChanged -= HandleUserIdChanged;
            if (client != null)
            {
                client.OnRoomJoined -= HandleJoined;
                client.OnDealHand -= HandleDeal;
                client.OnTurnUpdate -= HandleTurn;
                client.OnPlayerAction -= HandleAction;
                client.OnRoundResult -= HandleResult;
                client.OnServerError -= HandleError;
                client.OnDisconnected -= HandleDisconnected;
                client.OnConnected -= HandleConnected;
            }
            Unbind(deckButton, OnDeckTapped);
            Unbind(discardPileButton, OnDiscardPileTapped);
            Unbind(dropButton, OpenDropDialog);
            Unbind(dropConfirmButton, ConfirmDrop);
            Unbind(dropCancelButton, CloseDropDialog);
            Unbind(scoreboardCloseButton, CloseScoreboard);
            Unbind(playAgainButton, PlayAgain);
        }

        void Update()
        {
            float now = Time.realtimeSinceStartup;
            TickTimer(now);
            if (toastText && toastUntil >= 0 && now >= toastUntil)
            {
                toastUntil = -1f;
                toastText.gameObject.SetActive(false);
            }
            if (actionUntil.Count == 0) return;
            foreach (var uid in actionUntil.Where(kv => now >= kv.Value).Select(kv => kv.Key).ToList())
            {
                actionUntil.Remove(uid);
                actionLabel.Remove(uid);
                RenderSeats();
            }
        }

        // ------------------------------------------------------------ public API

        public bool JoinTable(int seatCount, long buyIn)
        {
            lastJoinSeats = seatCount;
            lastJoinBuyIn = buyIn;
            ResetTable();
            SetStatus("Finding a table…");
            return client != null && client.JoinTable(seatCount, buyIn);
        }

        // ------------------------------------------------------------ server events

        void HandleUserIdChanged(long uid)
        {
            if (roomId == null) myUid = uid;
        }

        void HandleJoined(RoomJoined j)
        {
            if (j.room != roomId) ResetTable();
            roomId = j.room;
            mySeat = j.seat;
            capacity = j.cap;
            var me = j.seats?.FirstOrDefault(s => s.s == j.seat);
            if (me != null) myUid = me.uid;
            seats = j.seats ?? new List<SeatView>();
            bool newPhase = phase != j.phase;
            phase = j.phase;
            roundOver = false;
            CloseScoreboard();
            SyncTimer(j.deadline, newPhase);
            Render();
        }

        void HandleDeal(DealHand d)
        {
            if (d.room != roomId) ResetTable();
            roomId = d.room;
            mySeat = d.seat;
            var me = d.seats?.FirstOrDefault(s => s.s == d.seat);
            if (me != null) myUid = me.uid;
            seats = d.seats ?? new List<SeatView>();
            top = d.top;
            wildCode = d.wild;
            wildRank = LocalCard.WildRankOf(d.wildRank, d.wild);
            roundOver = false;
            CloseScoreboard();
            Render();
        }

        void HandleTurn(TurnUpdate u)
        {
            if (roomId == null) roomId = u.room;
            if (u.room != roomId) return;

            bool newTurn = u.seq != seq || u.phase != phase;
            seq = u.seq;
            phase = u.phase;
            currentSeat = u.seat;
            currentUid = u.uid;
            if (u.seats != null) seats = u.seats;
            top = u.top;
            deckCount = u.deck;
            if (!string.IsNullOrEmpty(u.wild))
            {
                wildCode = u.wild;
                if (wildRank == 0) wildRank = LocalCard.WildRankOf(null, u.wild);
            }
            if (phase == "FINISHED") roundOver = true;
            SyncTimer(u.deadline, newTurn);
            if (!IsMyTurn || phase != "AWAIT_DRAW") CloseDropDialog();
            Render();
        }

        void HandleAction(PlayerAction a, bool isPrivate)
        {
            if (a.room != roomId) return;
            // Private DRAW_DECK copy duplicates the broadcast; label once.
            if (isPrivate && a.a == ClientType.DRAW_DECK) return;

            if (a.uid == myUid && (a.a == ClientType.DRAW_DECK || a.a == ClientType.DRAW_DISCARD)) hasDrawn = true;
            switch (a.a)
            {
                case ClientType.DRAW_DECK:
                    ShowAction(a.uid, a.auto == true ? "Auto draw" : "Drew from deck");
                    break;
                case ClientType.DRAW_DISCARD:
                    ShowAction(a.uid, "Picked " + Label(a.card));
                    break;
                case ClientType.DISCARD:
                    if (a.card != null) top = a.card;
                    ShowAction(a.uid, (a.auto == true ? "Auto discard " : "Discarded ") + Label(a.card));
                    break;
                case ClientType.DROP:
                    if (a.pts.HasValue) seatPoints[a.uid] = a.pts.Value;
                    ShowAction(a.uid, $"Dropped ({a.pts.GetValueOrDefault()})");
                    break;
                case ClientType.DECLARE:
                    if (a.card != null) top = a.card;
                    int pts = a.pts.GetValueOrDefault();
                    if (pts > 0) seatPoints[a.uid] = pts;
                    ShowAction(a.uid, pts == 0 ? "Declared!" : $"Wrong show ({pts})");
                    break;
            }
            Render();
        }

        void HandleResult(RoundResult r)
        {
            if (r.room != roomId) return;
            roundOver = true;
            phase = "FINISHED";
            currentSeat = null;
            currentUid = null;
            timerEndsAt = -1f;
            CloseDropDialog();
            foreach (var s in r.scores) seatPoints[s.uid] = s.pts;
            Render();
            ShowScoreboard(r);
        }

        void HandleError(ServerError e)
        {
            Toast(string.IsNullOrEmpty(e.msg) ? e.code : e.msg);
        }

        void HandleDisconnected(string reason)
        {
            SetStatus("Reconnecting…");
        }

        void HandleConnected()
        {
            if (string.IsNullOrEmpty(phase)) SetStatus(roomId == null ? "" : "Connected");
            else Render();
        }

        // ------------------------------------------------------------ timer

        void SyncTimer(long? deadlineMs, bool newTurn)
        {
            bool inPlay = phase == "AWAIT_DRAW" || phase == "AWAIT_DISCARD";
            bool waiting = phase == "WAITING";
            if (!deadlineMs.HasValue || (!inPlay && !waiting))
            {
                timerEndsAt = -1f;
                return;
            }
            float max = waiting ? fillWaitSeconds : turnSeconds;
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            float remaining = (deadlineMs.Value - nowMs) / 1000f;
            // Device clock skew: if the server deadline is implausible, fall back to a full local countdown.
            if (remaining <= 0f || remaining > max + 1f)
            {
                if (!newTurn && timerEndsAt >= 0) return;
                remaining = max;
            }
            // Same turn re-sent: only accept a shorter deadline (e.g. disconnect grace).
            float endsAt = Time.realtimeSinceStartup + Mathf.Min(remaining, max);
            if (!newTurn && timerEndsAt >= 0 && endsAt > timerEndsAt) return;
            timerEndsAt = endsAt;
            timerDuration = max;
        }

        void TickTimer(float now)
        {
            float left = timerEndsAt < 0 ? 0f : Mathf.Max(0f, timerEndsAt - now);
            float frac = timerEndsAt < 0 ? 0f : Mathf.Clamp01(left / timerDuration);
            bool warn = timerEndsAt >= 0 && phase != "WAITING" && left <= warnSeconds;

            if (timerText)
            {
                timerText.text = timerEndsAt < 0 ? "" : Mathf.CeilToInt(left).ToString();
                timerText.color = warn ? warnColor : timerColor;
            }
            if (timerBar)
            {
                timerBar.fillAmount = frac;
                timerBar.color = warn ? warnColor : timerColor;
            }

            var slots = ActiveSlots();
            for (int i = 0; i < slots.Length; i++)
            {
                var slot = slots[i];
                if (slot?.timerRing == null) continue;
                bool isCurrent = currentSeat.HasValue && SlotIndexFor(currentSeat.Value) == i && timerEndsAt >= 0 && phase != "WAITING";
                slot.timerRing.fillAmount = isCurrent ? frac : 0f;
                slot.timerRing.color = warn ? warnColor : timerColor;
            }
        }

        // ------------------------------------------------------------ rendering

        void Render()
        {
            RenderSeats();
            RenderPiles();
            RenderStatus();
        }

        // While WAITING the table is laid out for its full size; after the deal the server shrinks it to the players seated.
        int TableSize => phase == "WAITING" && capacity > 0 ? capacity : Mathf.Max(seats.Count, 1);

        SeatSlot[] ActiveSlots() => TableSize <= 2 ? twoSeatSlots : sixSeatSlots;

        int SlotIndexFor(int seat)
        {
            int n = TableSize;
            int rel = ((seat - Mathf.Max(0, mySeat)) % n + n) % n;
            if (n <= 2) return rel;
            // Spread 3–5 players evenly over the 6 slots, local player stays at slot 0.
            return Mathf.RoundToInt(rel * 6f / n) % 6;
        }

        void RenderSeats()
        {
            foreach (var s in twoSeatSlots) SetSlotActive(s, false);
            foreach (var s in sixSeatSlots) SetSlotActive(s, false);
            var slots = ActiveSlots();
            if (slots == null) return;

            foreach (var v in seats)
            {
                int idx = SlotIndexFor(v.s);
                if (idx < 0 || idx >= slots.Length || slots[idx] == null) continue;
                var slot = slots[idx];
                SetSlotActive(slot, true);

                bool isCurrent = currentSeat.HasValue && currentSeat.Value == v.s && !roundOver;
                bool active = v.st == "ACTIVE" || v.st == "WON";
                if (slot.nameText) slot.nameText.text = NameOf(v.uid);
                if (slot.infoText) slot.infoText.text = SeatInfo(v);
                if (slot.actionText) slot.actionText.text = actionLabel.TryGetValue(v.uid, out var lbl) ? lbl : "";
                if (slot.turnHighlight) slot.turnHighlight.SetActive(isCurrent);
                if (slot.offlineBadge) slot.offlineBadge.SetActive(!v.on);
                if (slot.group) slot.group.alpha = active ? 1f : 0.45f;
            }
        }

        string SeatInfo(SeatView v)
        {
            switch (v.st)
            {
                case "DROPPED": return seatPoints.TryGetValue(v.uid, out var d) ? $"Dropped · {d}" : "Dropped";
                case "WRONG_SHOW": return seatPoints.TryGetValue(v.uid, out var w) ? $"Wrong show · {w}" : "Wrong show";
                case "WON": return "Winner";
                default:
                    if (roundOver && seatPoints.TryGetValue(v.uid, out var p)) return $"{p} pts";
                    return phase == "WAITING" || v.n == 0 ? "Seated" : $"{v.n} cards";
            }
        }

        void RenderPiles()
        {
            bool canDraw = CanDraw;
            if (deckCountText) deckCountText.text = deckCount.HasValue ? deckCount.Value.ToString() : "";
            if (deckButton) deckButton.interactable = canDraw;

            bool topIsJoker = false;
            if (!string.IsNullOrEmpty(top))
            {
                var c = LocalCard.Parse(top);
                topIsJoker = c.IsJoker(wildRank);
                if (discardTopText)
                {
                    discardTopText.text = c.Label();
                    discardTopText.color = c.Printed ? blackSuit : c.IsRed ? redSuit : blackSuit;
                }
                if (discardTopFace)
                {
                    discardTopFace.enabled = true;
                    discardTopFace.color = topIsJoker ? jokerFace : plainFace;
                }
            }
            else
            {
                if (discardTopText) discardTopText.text = "";
                if (discardTopFace) discardTopFace.enabled = false;
            }
            // Server rejects picking a joker from the open pile.
            if (discardPileButton) discardPileButton.interactable = canDraw && !string.IsNullOrEmpty(top) && !topIsJoker;
            if (dropButton) dropButton.interactable = canDraw;

            if (wildText)
            {
                if (string.IsNullOrEmpty(wildCode)) wildText.text = "";
                else
                {
                    var w = LocalCard.Parse(wildCode);
                    wildText.text = w.Printed ? "Wild: A (joker cut)" : "Wild: " + RankLabel(wildRank);
                }
            }
        }

        void RenderStatus()
        {
            if (roundOver) { SetStatus("Round over"); return; }
            switch (phase)
            {
                case "WAITING":
                    SetStatus(capacity > 0 ? $"Waiting for players ({seats.Count}/{capacity})…" : $"Waiting for players ({seats.Count})…");
                    break;
                case "AWAIT_DRAW":
                    SetStatus(IsMyTurn ? "Your turn: draw a card" : $"{NameOf(currentUid ?? 0)} is drawing");
                    break;
                case "AWAIT_DISCARD":
                    SetStatus(IsMyTurn ? "Discard or declare" : $"{NameOf(currentUid ?? 0)} is discarding");
                    break;
                default:
                    if (!string.IsNullOrEmpty(phase)) SetStatus("");
                    break;
            }
        }

        // ------------------------------------------------------------ input

        bool MeActive => seats.Any(s => s.uid == myUid && s.st == "ACTIVE");

        bool IsMyTurn => !roundOver && currentUid.HasValue && currentUid.Value == myUid && MeActive;

        bool CanDraw => IsMyTurn && phase == "AWAIT_DRAW" && client != null && client.IsConnected;

        void OnDeckTapped()
        {
            if (!CanDraw) return;
            if (hand) hand.DrawFromDeck();
            else client.DrawDeck();
        }

        void OnDiscardPileTapped()
        {
            if (!CanDraw || string.IsNullOrEmpty(top)) return;
            if (LocalCard.Parse(top).IsJoker(wildRank)) { Toast("Jokers can't be picked from the discard pile"); return; }
            if (hand) hand.DrawFromDiscard();
            else client.DrawDiscard();
        }

        void OpenDropDialog()
        {
            if (!CanDraw || !dropDialog) return;
            int pts = hasDrawn ? middleDropPoints : firstDropPoints;
            if (dropDialogText)
                dropDialogText.text = $"{(hasDrawn ? "Middle" : "First")} drop costs {pts} points. Leave this round?";
            dropDialog.SetActive(true);
        }

        void ConfirmDrop()
        {
            CloseDropDialog();
            if (!CanDraw) return;
            if (hand) hand.DropHand();
            else client.Drop();
        }

        void CloseDropDialog()
        {
            if (dropDialog && dropDialog.activeSelf) dropDialog.SetActive(false);
        }

        void PlayAgain()
        {
            CloseScoreboard();
            if (lastJoinSeats > 0 && lastJoinBuyIn > 0) JoinTable(lastJoinSeats, lastJoinBuyIn);
        }

        // ------------------------------------------------------------ scoreboard

        void ShowScoreboard(RoundResult r)
        {
            if (!scoreboardPanel) return;
            if (scoreboardTitle)
            {
                string who = r.winner == myUid ? "You won!" : NameOf(r.winner) + " wins";
                string pay = r.payout.HasValue && r.winner == myUid ? $" +{r.payout.Value:N0} coins" : "";
                scoreboardTitle.text = who + pay;
            }
            if (scoreRowsRoot && scoreRowPrefab)
            {
                for (int i = scoreRowsRoot.childCount - 1; i >= 0; i--) Destroy(scoreRowsRoot.GetChild(i).gameObject);
                int wr = r.wild != null ? LocalCard.WildRankOf(null, r.wild) : wildRank;
                foreach (var s in r.scores.OrderBy(s => s.uid == r.winner ? 0 : 1).ThenBy(s => s.pts))
                {
                    var row = Instantiate(scoreRowPrefab, scoreRowsRoot);
                    row.gameObject.SetActive(true);
                    SetChildText(row, "Name", NameOf(s.uid));
                    SetChildText(row, "Status", StatusLabel(s.st));
                    SetChildText(row, "Groups", GroupsLabel(s.groups, wr));
                    SetChildText(row, "Points", s.st == "WON" ? "0" : s.pts.ToString());
                }
            }
            if (playAgainButton) playAgainButton.gameObject.SetActive(lastJoinSeats > 0);
            scoreboardPanel.SetActive(true);
        }

        void CloseScoreboard()
        {
            if (scoreboardPanel && scoreboardPanel.activeSelf) scoreboardPanel.SetActive(false);
        }

        static string StatusLabel(string st) => st switch
        {
            "WON" => "Winner",
            "DROPPED" => "Dropped",
            "WRONG_SHOW" => "Wrong show",
            _ => "Lost"
        };

        string GroupsLabel(List<List<string>> groups, int wr)
        {
            if (groups == null) return "—";
            var sb = new StringBuilder();
            foreach (var g in groups)
            {
                if (g == null || g.Count == 0) continue;
                if (sb.Length > 0) sb.Append("  |  ");
                for (int i = 0; i < g.Count; i++)
                {
                    if (i > 0) sb.Append(' ');
                    var c = LocalCard.Parse(g[i]);
                    string hex = ColorUtility.ToHtmlStringRGB(c.IsJoker(wr) ? new Color(0.5f, 0.3f, 0.85f) : c.IsRed ? redSuit : blackSuit);
                    sb.Append("<color=#").Append(hex).Append('>').Append(c.Label()).Append("</color>");
                }
            }
            return sb.ToString();
        }

        static void SetChildText(Transform row, string child, string value)
        {
            var t = row.Find(child);
            var text = t ? t.GetComponent<TMP_Text>() : null;
            if (text == null && child == "Name") text = row.GetComponentInChildren<TMP_Text>();
            if (text) text.text = value;
        }

        // ------------------------------------------------------------ helpers

        void ResetTable()
        {
            roomId = null;
            mySeat = -1;
            capacity = 0;
            myUid = PlayerSession.UserId;
            phase = null;
            seq = -1;
            currentSeat = null;
            currentUid = null;
            top = null;
            deckCount = null;
            wildCode = null;
            wildRank = 0;
            hasDrawn = false;
            roundOver = false;
            seats = new List<SeatView>();
            seatPoints.Clear();
            actionUntil.Clear();
            actionLabel.Clear();
            timerEndsAt = -1f;
            CloseDropDialog();
            Render();
        }

        void ShowAction(long uid, string label)
        {
            actionLabel[uid] = label;
            actionUntil[uid] = Time.realtimeSinceStartup + actionLabelSeconds;
        }

        void Toast(string msg)
        {
            if (!toastText) { Debug.Log("[Table] " + msg); return; }
            toastText.text = msg;
            toastText.gameObject.SetActive(true);
            toastUntil = Time.realtimeSinceStartup + toastSeconds;
        }

        void SetStatus(string s)
        {
            if (statusText) statusText.text = s;
        }

        string NameOf(long uid)
        {
            if (uid == myUid && myUid != 0) return "You";
            var n = NameResolver?.Invoke(uid);
            return string.IsNullOrEmpty(n) ? $"Player {uid}" : n;
        }

        static string Label(string code) => string.IsNullOrEmpty(code) ? "" : LocalCard.Parse(code).Label();

        static string RankLabel(int r) =>
            r == 1 ? "A" : r == 11 ? "J" : r == 12 ? "Q" : r == 13 ? "K" : r.ToString();

        static void SetSlotActive(SeatSlot s, bool on)
        {
            if (s?.root && s.root.gameObject.activeSelf != on) s.root.gameObject.SetActive(on);
        }

        static void Bind(Button b, UnityEngine.Events.UnityAction a)
        {
            if (b) b.onClick.AddListener(a);
        }

        static void Unbind(Button b, UnityEngine.Events.UnityAction a)
        {
            if (b) b.onClick.RemoveListener(a);
        }
    }
}
