using Rummy.Net;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Rummy.Client
{
    /// <summary>Test-scene glue for controls the core scripts don't own: userId entry, join buttons, Group, per-seat countdown.</summary>
    public class RummyTestSceneBinder : MonoBehaviour
    {
        [SerializeField] StompRummyClient client;
        [SerializeField] TableController table;
        [SerializeField] HandManager hand;

        [Header("User")]
        [SerializeField] TMP_InputField userIdInput;
        [SerializeField] Button applyUserIdButton;
        [SerializeField] TMP_Text userIdLabel;
        [SerializeField] TMP_Text connectionLabel;

        [Header("Join")]
        [SerializeField] Button join2Button;
        [SerializeField] Button join6Button;
        [SerializeField] long buyIn = 1000;

        [Header("Hand")]
        [SerializeField] Button groupButton;

        [Header("Seat countdown (mirrors TableController timer on the seat whose turn highlight is on)")]
        [SerializeField] TMP_Text sourceTimerText;
        [SerializeField] GameObject[] seatHighlights = new GameObject[6];
        [SerializeField] TMP_Text[] seatCountdownTexts = new TMP_Text[6];

        int lastState = -1;
        string notice;

        void OnEnable()
        {
            PlayerSession.OnUserIdChanged += RenderUserId;
            Bind(applyUserIdButton, ApplyUserId);
            Bind(join2Button, Join2);
            Bind(join6Button, Join6);
            Bind(groupButton, GroupSelected);
            if (userIdInput) userIdInput.onSubmit.AddListener(OnSubmit);
        }

        void OnDisable()
        {
            PlayerSession.OnUserIdChanged -= RenderUserId;
            Unbind(applyUserIdButton, ApplyUserId);
            Unbind(join2Button, Join2);
            Unbind(join6Button, Join6);
            Unbind(groupButton, GroupSelected);
            if (userIdInput) userIdInput.onSubmit.RemoveListener(OnSubmit);
        }

        void Start()
        {
            if (userIdInput && PlayerSession.HasUserId) userIdInput.SetTextWithoutNotify(PlayerSession.UserId.ToString());
            RenderUserId(PlayerSession.UserId);
        }

        void Update()
        {
            int state = client ? (int)client.State : -1;
            if (state != lastState)
            {
                lastState = state;
                notice = null;
                RenderConnection();
            }
            if (groupButton) groupButton.interactable = hand && hand.Selected != null && hand.Groups.Count < HandManager.MaxGroups;
            RenderSeatCountdowns();
        }

        void OnSubmit(string _) => ApplyUserId();

        void ApplyUserId()
        {
            if (!userIdInput || !long.TryParse(userIdInput.text.Trim(), out long v) || v <= 0)
            {
                notice = "Enter a numeric userId > 0";
                RenderConnection();
                return;
            }
            bool changed = v != PlayerSession.UserId;
            PlayerSession.UserId = v;
            // CONNECT carries the userId header; force a fresh CONNECT on the next join.
            if (changed && client && client.State != StompState.Disconnected) client.Disconnect();
            notice = null;
            RenderUserId(v);
            RenderConnection();
        }

        void Join2() => Join(2);

        void Join6() => Join(6);

        void Join(int seats)
        {
            if (!PlayerSession.HasUserId)
            {
                notice = "Set userId first";
                RenderConnection();
                return;
            }
            if (table) table.JoinTable(seats, buyIn);
        }

        void GroupSelected()
        {
            if (hand && hand.Selected != null) hand.MoveCard(hand.Selected, hand.Groups.Count, 0);
        }

        void RenderUserId(long uid)
        {
            if (userIdLabel) userIdLabel.text = uid > 0 ? $"Player {uid}" : "No userId";
        }

        void RenderConnection()
        {
            if (!connectionLabel) return;
            if (notice != null)
            {
                connectionLabel.text = notice;
                connectionLabel.color = new Color(1f, 0.55f, 0.3f);
                return;
            }
            var s = client ? client.State : StompState.Disconnected;
            connectionLabel.text = s.ToString();
            connectionLabel.color = s == StompState.Connected ? new Color(0.45f, 0.9f, 0.45f)
                : s == StompState.Connecting ? new Color(1f, 0.85f, 0.35f) : new Color(0.8f, 0.8f, 0.8f);
        }

        void RenderSeatCountdowns()
        {
            string t = sourceTimerText ? sourceTimerText.text : "";
            Color c = sourceTimerText ? sourceTimerText.color : Color.white;
            int n = Mathf.Min(seatHighlights.Length, seatCountdownTexts.Length);
            for (int i = 0; i < n; i++)
            {
                var label = seatCountdownTexts[i];
                if (!label) continue;
                bool current = seatHighlights[i] && seatHighlights[i].activeInHierarchy;
                string want = current ? t : "";
                if (label.text != want) label.text = want;
                label.color = c;
            }
        }

        static void Bind(Button b, UnityAction a)
        {
            if (b) b.onClick.AddListener(a);
        }

        static void Unbind(Button b, UnityAction a)
        {
            if (b) b.onClick.RemoveListener(a);
        }
    }
}
