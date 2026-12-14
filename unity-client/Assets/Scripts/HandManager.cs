using System;
using System.Collections.Generic;
using System.Linq;
using Rummy.Net;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Rummy.Client
{
    public readonly struct LocalCard
    {
        const string Ranks = "A23456789TJQK";
        const string Suits = "SHDC";

        public readonly string Code;
        public readonly int Rank; // 1..13, 0 for printed joker
        public readonly int Suit; // 0..3 (S,H,D,C), -1 for printed joker
        public bool Printed => Rank == 0;

        LocalCard(string code, int rank, int suit) { Code = code; Rank = rank; Suit = suit; }

        public static LocalCard Parse(string code)
        {
            if (string.IsNullOrEmpty(code) || code.Length < 3) throw new ArgumentException("bad card " + code);
            if (code.StartsWith("PJ", StringComparison.Ordinal)) return new LocalCard(code, 0, -1);
            int r = Ranks.IndexOf(code[0]), s = Suits.IndexOf(code[1]);
            if (r < 0 || s < 0) throw new ArgumentException("bad card " + code);
            return new LocalCard(code, r + 1, s);
        }

        public bool IsJoker(int wildRank) => Printed || Rank == wildRank;

        public int Penalty(int wildRank) => IsJoker(wildRank) ? 0 : (Rank == 1 || Rank >= 10 ? 10 : Rank);

        public string Label()
        {
            if (Printed) return "JKR";
            string r = Rank == 1 ? "A" : Rank == 10 ? "10" : Rank == 11 ? "J" : Rank == 12 ? "Q" : Rank == 13 ? "K" : Rank.ToString();
            return r + "♠♥♦♣"[Suit];
        }

        public bool IsRed => Suit == 1 || Suit == 2;

        /// <summary>Accepts Rank enum names ("ACE") or compact codes ("TH1"); "PJ*" indicator => Aces wild.</summary>
        public static int WildRankOf(string wildRankName, string wildCode)
        {
            if (!string.IsNullOrEmpty(wildRankName))
            {
                int i = Array.IndexOf(RankNames, wildRankName);
                if (i >= 0) return i + 1;
            }
            if (string.IsNullOrEmpty(wildCode)) return 0;
            var c = Parse(wildCode);
            return c.Printed ? 1 : c.Rank;
        }

        static readonly string[] RankNames =
            { "ACE", "TWO", "THREE", "FOUR", "FIVE", "SIX", "SEVEN", "EIGHT", "NINE", "TEN", "JACK", "QUEEN", "KING" };
    }

    public enum MeldType { PURE_SEQUENCE, IMPURE_SEQUENCE, SET, INVALID }

    public sealed class GroupPreview
    {
        public List<string> Cards;
        public MeldType Type;
        public int Points;
    }

    public sealed class DeclarePreview
    {
        public bool Valid;
        public int Points;
        public int PureCount;
        public int SequenceCount;
        public int CardCount;
        public List<GroupPreview> Groups = new List<GroupPreview>();
    }

    /// <summary>Mirror of com.rummy.engine.MeldValidator for client-side preview only; server stays authoritative.</summary>
    public static class LocalMeldValidator
    {
        public const int MaxPoints = 80;
        public const int HandSize = 13;

        public static MeldType Classify(IList<LocalCard> g, int wildRank)
        {
            if (g == null || g.Count < 3) return MeldType.INVALID;
            if (IsPureSequence(g)) return MeldType.PURE_SEQUENCE;
            if (IsImpureSequence(g, wildRank)) return MeldType.IMPURE_SEQUENCE;
            if (IsSet(g, wildRank)) return MeldType.SET;
            return MeldType.INVALID;
        }

        public static bool IsPureSequence(IList<LocalCard> g)
        {
            if (g.Count < 3) return false;
            int suit = -2;
            var values = new List<int>();
            foreach (var c in g)
            {
                if (c.Printed) return false;
                if (suit == -2) suit = c.Suit;
                else if (c.Suit != suit) return false;
                values.Add(c.Rank);
            }
            return FitsRun(values, 0) || FitsRun(AceHigh(values), 0);
        }

        public static bool IsImpureSequence(IList<LocalCard> g, int wildRank)
        {
            if (g.Count < 3) return false;
            int suit = -2, jokers = 0;
            var values = new List<int>();
            foreach (var c in g)
            {
                if (c.IsJoker(wildRank)) { jokers++; continue; }
                if (suit == -2) suit = c.Suit;
                else if (c.Suit != suit) return false;
                values.Add(c.Rank);
            }
            // All-joker groups are a SET, not a sequence.
            if (jokers == 0 || values.Count == 0) return false;
            return FitsRun(values, jokers) || FitsRun(AceHigh(values), jokers);
        }

        public static bool IsSet(IList<LocalCard> g, int wildRank)
        {
            if (g.Count < 3 || g.Count > 4) return false;
            int rank = -1;
            var suits = new HashSet<int>();
            foreach (var c in g)
            {
                if (c.IsJoker(wildRank)) continue;
                if (rank == -1) rank = c.Rank;
                else if (c.Rank != rank) return false;
                if (!suits.Add(c.Suit)) return false;
            }
            return true;
        }

        public static DeclarePreview Evaluate(List<List<string>> groups, int wildRank)
        {
            var parsed = groups.Select(g => g.Select(LocalCard.Parse).ToList()).ToList();
            var p = new DeclarePreview { CardCount = parsed.Sum(g => g.Count) };
            var types = new List<MeldType>();
            foreach (var g in parsed)
            {
                var t = Classify(g, wildRank);
                types.Add(t);
                if (t == MeldType.PURE_SEQUENCE) p.PureCount++;
                if (t == MeldType.PURE_SEQUENCE || t == MeldType.IMPURE_SEQUENCE) p.SequenceCount++;
            }

            int total = 0;
            for (int i = 0; i < parsed.Count; i++)
            {
                var t = types[i];
                bool counts = p.PureCount == 0 ? true
                    : p.SequenceCount < 2 ? t != MeldType.PURE_SEQUENCE
                    : t == MeldType.INVALID;
                int pts = counts ? parsed[i].Sum(c => c.Penalty(wildRank)) : 0;
                total += pts;
                p.Groups.Add(new GroupPreview { Cards = groups[i], Type = t, Points = pts });
            }
            p.Points = Math.Min(total, MaxPoints);
            bool unique = groups.SelectMany(g => g).Distinct().Count() == p.CardCount;
            p.Valid = p.PureCount >= 1 && p.SequenceCount >= 2 && p.Points == 0
                      && types.All(t => t != MeldType.INVALID) && p.CardCount == HandSize && unique;
            return p;
        }

        static bool FitsRun(List<int> values, int jokers)
        {
            if (values.Distinct().Count() != values.Count) return false;
            int min = values.Min(), max = values.Max();
            if (min < 1 || max > 14) return false;
            if ((max - min + 1) - values.Count > jokers) return false;
            return values.Count + jokers <= 14;
        }

        // Ace -> 14 so Q-K-A runs; K-A-2 fits neither mapping.
        static List<int> AceHigh(List<int> v) => v.Select(x => x == 1 ? 14 : x).ToList();
    }

    public class HandManager : MonoBehaviour
    {
        public const int MaxGroups = 6;

        [Header("Network")]
        [SerializeField] StompRummyClient client;

        [Header("Layout")]
        [SerializeField] Canvas canvas;
        [SerializeField] RectTransform groupsRoot;
        [SerializeField] RectTransform newGroupZone;
        [SerializeField] RectTransform dragLayer;
        [Tooltip("Root with HorizontalLayoutGroup; child 'Cards' holds cards, child 'Badge' (TMP_Text) shows meld type.")]
        [SerializeField] RectTransform groupPrefab;
        [Tooltip("Root with Image; a TMP_Text child shows the card label.")]
        [SerializeField] RectTransform cardPrefab;

        [Header("Controls (optional)")]
        [SerializeField] TMP_Text summaryText;
        [SerializeField] Button declareButton;
        [SerializeField] Button discardButton;
        [SerializeField] Button sortButton;
        [SerializeField] bool groupJokersOnSort = true;
        [SerializeField] bool allowInvalidDeclare;

        [Header("Colors")]
        [SerializeField] Color pureColor = new Color(0.20f, 0.70f, 0.30f);
        [SerializeField] Color impureColor = new Color(0.15f, 0.60f, 0.65f);
        [SerializeField] Color setColor = new Color(0.25f, 0.45f, 0.85f);
        [SerializeField] Color invalidColor = new Color(0.85f, 0.25f, 0.25f);
        [SerializeField] Color selectedTint = new Color(1f, 0.92f, 0.5f);
        [SerializeField] Color jokerTint = new Color(0.85f, 0.8f, 1f);

        public event Action<DeclarePreview> OnPreviewChanged;

        public IReadOnlyList<IReadOnlyList<string>> Groups => groups;
        public int CardCount => groups.Sum(g => g.Count);
        public string Selected { get; private set; }
        public long MyUid { get; private set; }
        public string RoomId { get; private set; }
        public int WildRank { get; private set; }
        public string Phase { get; private set; }
        public bool IsMyTurn { get; private set; }
        public DeclarePreview Preview { get; private set; }

        readonly List<List<string>> groups = new List<List<string>>();
        readonly Dictionary<string, HandCardView> cardViews = new Dictionary<string, HandCardView>();
        readonly List<HandGroupView> groupViews = new List<HandGroupView>();
        bool outOfRound;

        void OnEnable()
        {
            if (client == null) return;
            client.OnDealHand += HandleDeal;
            client.OnTurnUpdate += HandleTurn;
            client.OnPlayerAction += HandleAction;
            client.OnRoundResult += HandleResult;
            if (declareButton) declareButton.onClick.AddListener(DeclareSelected);
            if (discardButton) discardButton.onClick.AddListener(DiscardSelected);
            if (sortButton) sortButton.onClick.AddListener(SortBySuit);
        }

        void OnDisable()
        {
            if (client == null) return;
            client.OnDealHand -= HandleDeal;
            client.OnTurnUpdate -= HandleTurn;
            client.OnPlayerAction -= HandleAction;
            client.OnRoundResult -= HandleResult;
            if (declareButton) declareButton.onClick.RemoveListener(DeclareSelected);
            if (discardButton) discardButton.onClick.RemoveListener(DiscardSelected);
            if (sortButton) sortButton.onClick.RemoveListener(SortBySuit);
        }

        // ------------------------------------------------------------ server events

        void HandleDeal(DealHand d)
        {
            var me = d.seats?.FirstOrDefault(s => s.s == d.seat);
            if (me != null) MyUid = me.uid;
            bool sameRoom = d.room == RoomId && groups.Count > 0;
            RoomId = d.room;
            WildRank = LocalCard.WildRankOf(d.wildRank, d.wild);
            outOfRound = false;
            SetHand(d.hand, keepLayout: sameRoom);
        }

        void HandleTurn(TurnUpdate u)
        {
            if (u.room != RoomId) return;
            Phase = u.phase;
            IsMyTurn = u.uid.HasValue && u.uid.Value == MyUid;
            if (WildRank == 0) WildRank = LocalCard.WildRankOf(null, u.wild);
            var mine = u.seats?.FirstOrDefault(s => s.uid == MyUid);
            if (mine != null && mine.st != "ACTIVE") outOfRound = true;
            Refresh();
        }

        void HandleAction(PlayerAction a, bool isPrivate)
        {
            if (a.uid != MyUid || a.room != RoomId) return;
            switch (a.a)
            {
                case ClientType.DRAW_DECK:
                    if (isPrivate && a.card != null) AddCard(a.card);
                    break;
                case ClientType.DRAW_DISCARD:
                    if (a.card != null) AddCard(a.card);
                    break;
                case ClientType.DISCARD:
                case ClientType.DECLARE:
                    if (a.card != null) RemoveCard(a.card);
                    if (a.a == ClientType.DECLARE && a.pts.GetValueOrDefault() > 0) outOfRound = true;
                    break;
                case ClientType.DROP:
                    outOfRound = true;
                    Refresh();
                    break;
            }
        }

        void HandleResult(RoundResult r)
        {
            if (r.room != RoomId) return;
            outOfRound = true;
            IsMyTurn = false;
            Phase = "FINISHED";
            Refresh();
        }

        // ------------------------------------------------------------ hand model

        public void SetHand(IEnumerable<string> cards, bool keepLayout)
        {
            var incoming = new List<string>(cards ?? Enumerable.Empty<string>());
            if (!keepLayout)
            {
                groups.Clear();
                groups.Add(incoming);
                Selected = null;
                SortBySuit();
                return;
            }
            var set = new HashSet<string>(incoming);
            foreach (var g in groups) g.RemoveAll(c => !set.Contains(c));
            var have = new HashSet<string>(groups.SelectMany(g => g));
            var missing = incoming.Where(c => !have.Contains(c)).ToList();
            groups.RemoveAll(g => g.Count == 0);
            if (missing.Count > 0) AppendAsGroup(missing);
            if (Selected != null && !set.Contains(Selected)) Selected = null;
            Rebuild();
        }

        public void AddCard(string code)
        {
            if (groups.Any(g => g.Contains(code))) return;
            AppendAsGroup(new List<string> { code });
            Rebuild();
        }

        public void RemoveCard(string code)
        {
            foreach (var g in groups) g.Remove(code);
            groups.RemoveAll(g => g.Count == 0);
            if (Selected == code) Selected = null;
            Rebuild();
        }

        void AppendAsGroup(List<string> cards)
        {
            if (groups.Count < MaxGroups) groups.Add(cards);
            else groups[groups.Count - 1].AddRange(cards);
        }

        public void SortBySuit()
        {
            var all = groups.SelectMany(g => g).Select(LocalCard.Parse).ToList();
            groups.Clear();
            var jokers = groupJokersOnSort ? all.Where(c => c.IsJoker(WildRank)).ToList() : all.Where(c => c.Printed).ToList();
            var rest = all.Except(jokers);
            foreach (var suit in rest.GroupBy(c => c.Suit).OrderBy(x => x.Key))
                groups.Add(suit.OrderBy(c => c.Rank).Select(c => c.Code).ToList());
            if (jokers.Count > 0) groups.Add(jokers.Select(c => c.Code).ToList());
            while (groups.Count > MaxGroups)
            {
                groups[groups.Count - 2].AddRange(groups[groups.Count - 1]);
                groups.RemoveAt(groups.Count - 1);
            }
            Rebuild();
        }

        /// <summary>Move a card to group index (== Groups.Count creates a new group) at slot.</summary>
        public bool MoveCard(string code, int toGroup, int slot)
        {
            int from = groups.FindIndex(g => g.Contains(code));
            if (from < 0) return false;
            bool newGroup = toGroup >= groups.Count;
            if (newGroup && groups.Count >= MaxGroups && groups[from].Count > 1) return false;

            int oldSlot = groups[from].IndexOf(code);
            groups[from].RemoveAt(oldSlot);
            if (newGroup)
            {
                groups.Add(new List<string> { code });
            }
            else
            {
                if (from == toGroup && slot > oldSlot) slot--;
                groups[toGroup].Insert(Mathf.Clamp(slot, 0, groups[toGroup].Count), code);
            }
            groups.RemoveAll(g => g.Count == 0);
            Rebuild();
            return true;
        }

        public void Select(string code)
        {
            Selected = Selected == code ? null : code;
            Rebuild();
        }

        public List<List<string>> LayoutExcluding(string code) =>
            groups.Select(g => g.Where(c => c != code).ToList()).Where(g => g.Count > 0).ToList();

        // ------------------------------------------------------------ actions

        bool CanAct => client != null && IsMyTurn && !outOfRound;

        public bool CanDiscard => CanAct && Phase == "AWAIT_DISCARD" && Selected != null && CardCount == LocalMeldValidator.HandSize + 1;

        public bool CanDeclare => CanDiscard && (allowInvalidDeclare || (Preview != null && Preview.Valid));

        public void DrawFromDeck() { if (CanAct && Phase == "AWAIT_DRAW") client.DrawDeck(); }

        public void DrawFromDiscard() { if (CanAct && Phase == "AWAIT_DRAW") client.DrawDiscard(); }

        public void DropHand() { if (CanAct && Phase == "AWAIT_DRAW") client.Drop(); }

        public void DiscardSelected()
        {
            if (CanDiscard) client.Discard(Selected, LayoutExcluding(Selected));
        }

        public void DeclareSelected()
        {
            if (CanDeclare) client.Declare(Selected, LayoutExcluding(Selected));
        }

        // ------------------------------------------------------------ preview

        void Refresh()
        {
            // With 14 cards the selected card is the finishing discard, so preview the other 13.
            var layout = CardCount > LocalMeldValidator.HandSize && Selected != null
                ? LayoutExcluding(Selected)
                : groups.Select(g => g.ToList()).ToList();
            Preview = LocalMeldValidator.Evaluate(layout, WildRank);

            for (int i = 0; i < groupViews.Count && i < groups.Count; i++)
            {
                var gp = Preview.Groups.FirstOrDefault(p => p.Cards.Count > 0 && groups[i].Contains(p.Cards[0]));
                groupViews[i].SetBadge(gp, BadgeColor(gp?.Type ?? MeldType.INVALID));
            }

            if (summaryText)
            {
                summaryText.text = Preview.Valid ? "Ready to declare"
                    : Preview.PureCount == 0 ? $"Need a pure sequence · {Preview.Points} pts"
                    : Preview.SequenceCount < 2 ? $"Need a second sequence · {Preview.Points} pts"
                    : $"{Preview.Points} pts";
            }
            if (declareButton) declareButton.interactable = CanDeclare;
            if (discardButton) discardButton.interactable = CanDiscard;
            OnPreviewChanged?.Invoke(Preview);
        }

        Color BadgeColor(MeldType t) => t switch
        {
            MeldType.PURE_SEQUENCE => pureColor,
            MeldType.IMPURE_SEQUENCE => impureColor,
            MeldType.SET => setColor,
            _ => invalidColor
        };

        // ------------------------------------------------------------ view

        void Rebuild()
        {
            while (groupViews.Count < groups.Count)
            {
                var gv = Instantiate(groupPrefab, groupsRoot).gameObject.AddComponent<HandGroupView>();
                gv.Init();
                groupViews.Add(gv);
            }
            while (groupViews.Count > groups.Count)
            {
                var gv = groupViews[groupViews.Count - 1];
                groupViews.RemoveAt(groupViews.Count - 1);
                foreach (var cv in gv.CardsRoot.GetComponentsInChildren<HandCardView>(true)) cv.transform.SetParent(groupsRoot, false);
                Destroy(gv.gameObject);
            }

            var live = new HashSet<string>(groups.SelectMany(g => g));
            foreach (var code in cardViews.Keys.Where(k => !live.Contains(k)).ToList())
            {
                Destroy(cardViews[code].gameObject);
                cardViews.Remove(code);
            }

            for (int gi = 0; gi < groups.Count; gi++)
            {
                var gv = groupViews[gi];
                gv.Index = gi;
                gv.transform.SetSiblingIndex(gi);
                for (int ci = 0; ci < groups[gi].Count; ci++)
                {
                    string code = groups[gi][ci];
                    if (!cardViews.TryGetValue(code, out var cv))
                    {
                        cv = Instantiate(cardPrefab, gv.CardsRoot).gameObject.AddComponent<HandCardView>();
                        cv.Init(this, code);
                        cardViews[code] = cv;
                    }
                    if (cv.transform.parent != gv.CardsRoot) cv.transform.SetParent(gv.CardsRoot, false);
                    cv.transform.SetSiblingIndex(ci);
                    var card = LocalCard.Parse(code);
                    cv.Paint(card, code == Selected ? selectedTint : card.IsJoker(WildRank) ? jokerTint : Color.white);
                }
            }
            if (newGroupZone) newGroupZone.gameObject.SetActive(groups.Count < MaxGroups);
            Refresh();
        }

        // ------------------------------------------------------------ drag & drop

        Camera EventCamera => canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;

        internal void BeginDrag(HandCardView cv)
        {
            var layer = dragLayer != null ? dragLayer : (RectTransform)canvas.transform;
            cv.transform.SetParent(layer, true);
            cv.transform.SetAsLastSibling();
        }

        internal void Drag(HandCardView cv, PointerEventData e)
        {
            var parent = (RectTransform)cv.transform.parent;
            if (RectTransformUtility.ScreenPointToWorldPointInRectangle(parent, e.position, EventCamera, out var world))
                cv.transform.position = world;
        }

        internal void EndDrag(HandCardView cv, PointerEventData e)
        {
            var cam = EventCamera;
            if (newGroupZone && newGroupZone.gameObject.activeInHierarchy
                && RectTransformUtility.RectangleContainsScreenPoint(newGroupZone, e.position, cam)
                && MoveCard(cv.Code, groups.Count, 0)) return;

            foreach (var gv in groupViews)
            {
                if (!RectTransformUtility.RectangleContainsScreenPoint((RectTransform)gv.transform, e.position, cam)) continue;
                int slot = 0;
                foreach (Transform child in gv.CardsRoot)
                {
                    if (child == cv.transform) continue;
                    var sp = RectTransformUtility.WorldToScreenPoint(cam, child.position);
                    if (sp.x < e.position.x) slot++;
                }
                if (MoveCard(cv.Code, gv.Index, slot)) return;
            }

            // Dropped elsewhere inside the hand area: new group if room, else snap back.
            if (groupsRoot && RectTransformUtility.RectangleContainsScreenPoint(groupsRoot, e.position, cam)
                && groups.Count < MaxGroups && MoveCard(cv.Code, groups.Count, 0)) return;
            Rebuild();
        }
    }

    public class HandGroupView : MonoBehaviour
    {
        public int Index;
        public RectTransform CardsRoot { get; private set; }
        TMP_Text badge;
        Graphic badgeBg;

        public void Init()
        {
            var cards = transform.Find("Cards");
            CardsRoot = cards != null ? (RectTransform)cards : (RectTransform)transform;
            var b = transform.Find("Badge");
            if (b != null)
            {
                badge = b.GetComponentInChildren<TMP_Text>(true);
                badgeBg = b.GetComponent<Image>();
            }
        }

        public void SetBadge(GroupPreview gp, Color color)
        {
            if (badge == null) return;
            string label = gp == null ? "Invalid" : gp.Type switch
            {
                MeldType.PURE_SEQUENCE => "Pure Sequence",
                MeldType.IMPURE_SEQUENCE => "Sequence",
                MeldType.SET => "Set",
                _ => "Invalid"
            };
            if (gp != null && gp.Points > 0) label += " · " + gp.Points;
            badge.text = label;
            if (badgeBg != null) badgeBg.color = color;
            else badge.color = color;
        }
    }

    [RequireComponent(typeof(RectTransform))]
    public class HandCardView : MonoBehaviour, IPointerClickHandler, IBeginDragHandler, IDragHandler, IEndDragHandler
    {
        public string Code { get; private set; }
        HandManager owner;
        Image bg;
        TMP_Text label;
        CanvasGroup group;
        bool dragging;

        public void Init(HandManager manager, string code)
        {
            owner = manager;
            Code = code;
            name = code;
            bg = GetComponent<Image>();
            label = GetComponentInChildren<TMP_Text>(true);
            group = GetComponent<CanvasGroup>();
            if (group == null) group = gameObject.AddComponent<CanvasGroup>();
        }

        public void Paint(LocalCard card, Color tint)
        {
            if (bg != null) bg.color = tint;
            if (label != null)
            {
                label.text = card.Label();
                label.color = card.Printed ? new Color(0.45f, 0.2f, 0.7f) : card.IsRed ? new Color(0.8f, 0.1f, 0.1f) : Color.black;
            }
        }

        public void OnPointerClick(PointerEventData e)
        {
            if (!dragging) owner.Select(Code);
        }

        public void OnBeginDrag(PointerEventData e)
        {
            dragging = true;
            group.blocksRaycasts = false;
            owner.BeginDrag(this);
        }

        public void OnDrag(PointerEventData e) => owner.Drag(this, e);

        public void OnEndDrag(PointerEventData e)
        {
            group.blocksRaycasts = true;
            owner.EndDrag(this, e);
            dragging = false;
        }
    }
}
