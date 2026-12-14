using System;
using System.IO;
using System.Linq;
using Rummy.Client;
using Rummy.Net;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Rummy.EditorTools
{
    public static class RummySceneSetup
    {
        const string ScenePath = "Assets/Scenes/RummyTestScene.unity";
        const string PrefabDir = "Assets/Prefabs/RummyTest";
        const string ServerHost = "localhost";
        const int ServerPort = 8080;
        const long DefaultBuyIn = 1000;
        const int UiLayer = 5;

        static readonly Color Felt = new Color(0.07f, 0.33f, 0.2f);
        static readonly Color PanelBg = new Color(0f, 0f, 0f, 0.45f);
        static readonly Color ButtonBg = new Color(0.95f, 0.95f, 0.95f);
        static readonly Color ButtonText = new Color(0.12f, 0.12f, 0.12f);
        static readonly Color Gold = new Color(1f, 0.82f, 0.3f);
        static readonly Color Muted = new Color(0.8f, 0.85f, 0.82f);

        static Sprite uiSprite, bgSprite, inputSprite, knobSprite;

        sealed class SeatRefs
        {
            public RectTransform root;
            public TMP_Text name, info, action, countdown;
            public Image ring;
            public GameObject highlight, offline;
            public CanvasGroup group;
        }

        [MenuItem("Rummy/Build Playable Test Scene")]
        public static void Build()
        {
            if (Resources.Load<TMP_Settings>("TMP Settings") == null)
            {
                EditorUtility.DisplayDialog("Rummy", "Import TMP Essential Resources first:\nWindow > TextMeshPro > Import TMP Essential Resources.", "OK");
                return;
            }
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            if (File.Exists(ScenePath) && !EditorUtility.DisplayDialog("Rummy", ScenePath + " already exists. Overwrite it?", "Overwrite", "Cancel")) return;

            LoadSprites();
            EnsureFolder("Assets/Scenes");
            EnsureFolder(PrefabDir);

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var cardPrefab = BuildCardPrefab();
            var groupPrefab = BuildGroupPrefab();
            var scoreRowPrefab = BuildScoreRowPrefab();

            BuildCamera();
            BuildEventSystem();
            var canvas = BuildCanvas();
            var root = (RectTransform)canvas.transform;
            Stretch(Img("Felt", root, Felt, null, false).rectTransform);

            // ---------------------------------------------------------------- systems
            var client = new GameObject("RummyNet").AddComponent<StompRummyClient>();
            var tableGo = new GameObject("RummyTable");
            var table = tableGo.AddComponent<TableController>();
            var hand = tableGo.AddComponent<HandManager>();
            var binder = tableGo.AddComponent<RummyTestSceneBinder>();

            // ---------------------------------------------------------------- top bar: user + join
            var row1 = Anchor(Rect("TopBar", root), 0f, 0.95f, 1f, 1f);
            row1.gameObject.AddComponent<Image>().color = PanelBg;
            HLG(row1, 10, 8, TextAnchor.MiddleLeft);
            LE(Txt("UserIdCaption", row1, "User ID", 22), 90);
            var userIdInput = MakeInput("UserIdInput", row1, "userId");
            LE(userIdInput, 160, 40);
            var applyUserId = LE(Btn("ApplyUserIdButton", row1, "Set ID", 22), 110, 40);
            var userIdLabel = LE(Txt("UserIdLabel", row1, "No userId", 22, TextAlignmentOptions.MidlineLeft, Gold), 170);
            var connectionLabel = LE(Txt("ConnectionLabel", row1, "Disconnected", 22, TextAlignmentOptions.MidlineLeft, Muted), 260);
            LE(Rect("Spacer", row1), -1, -1, 1);
            var join2 = LE(Btn("Join2SeatButton", row1, "Join 2-Seat Table", 22), 220, 42);
            var join6 = LE(Btn("Join6SeatButton", row1, "Join 6-Seat Table", 22), 220, 42);

            // ---------------------------------------------------------------- coin bar: balance + dev top-up
            var row2 = Anchor(Rect("DevStore", root), 0f, 0.9f, 1f, 0.95f);
            row2.gameObject.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0.3f);
            HLG(row2, 10, 8, TextAnchor.MiddleLeft);
            LE(Txt("BalanceCaption", row2, "Coin Balance", 22, TextAlignmentOptions.MidlineLeft, Muted), 150);
            var balanceLabel = LE(Txt("BalanceLabel", row2, "0", 26, TextAlignmentOptions.MidlineLeft, Gold), 170);
            balanceLabel.fontStyle = FontStyles.Bold;
            LE(Txt("TopUpCaption", row2, "Dev Top-Up", 22, TextAlignmentOptions.MidlineRight, Muted), 140);
            var pack10k = LE(Btn("TopUp10KButton", row2, "+10K", 22), 120, 38);
            var pack50k = LE(Btn("TopUp50KButton", row2, "+50K", 22), 120, 38);
            var pack200k = LE(Btn("TopUp200KButton", row2, "+200K", 22), 120, 38);
            var storeStatus = LE(Txt("StoreStatus", row2, "", 20, TextAlignmentOptions.MidlineLeft, Muted), -1, -1, 1);
            var store = row2.gameObject.AddComponent<DevCoinStoreUI>();

            // ---------------------------------------------------------------- seats (0 = local, clockwise)
            Vector2[] seatPos =
            {
                new Vector2(0.5f, 0.36f), new Vector2(0.12f, 0.42f), new Vector2(0.12f, 0.66f),
                new Vector2(0.5f, 0.8f), new Vector2(0.88f, 0.66f), new Vector2(0.88f, 0.42f)
            };
            var seats = new SeatRefs[6];
            for (int i = 0; i < seats.Length; i++) seats[i] = BuildSeat(root, i, seatPos[i]);

            // ---------------------------------------------------------------- piles + status
            var deckImg = Img("ClosedDeck", Place(Rect("ClosedDeckSlot", root), 0.43f, 0.58f, 110, 150), new Color(0.16f, 0.27f, 0.62f), uiSprite);
            Stretch(deckImg.rectTransform);
            var deckButton = deckImg.gameObject.AddComponent<Button>();
            deckButton.targetGraphic = deckImg;
            var deckCount = Stretch(Txt("DeckCount", deckImg.transform, "", 34, TextAlignmentOptions.Center, Color.white));
            deckCount.fontStyle = FontStyles.Bold;
            Caption(deckImg.transform, "Closed Deck");

            var discardImg = Img("OpenDiscard", Place(Rect("OpenDiscardSlot", root), 0.57f, 0.58f, 110, 150), new Color(0f, 0f, 0f, 0.35f), uiSprite);
            Stretch(discardImg.rectTransform);
            var discardButton = discardImg.gameObject.AddComponent<Button>();
            discardButton.targetGraphic = discardImg;
            var discardFace = Img("TopFace", discardImg.transform, Color.white, uiSprite, false);
            Inset(discardFace.rectTransform, 6);
            discardFace.enabled = false;
            var discardTop = Inset(Txt("TopCard", discardFace.transform, "", 40, TextAlignmentOptions.Center, Color.black), 4);
            discardTop.fontStyle = FontStyles.Bold;
            Caption(discardImg.transform, "Open Discard");

            var wildText = Place(Txt("WildText", root, "", 24, TextAlignmentOptions.Center, Gold), 0.5f, 0.68f, 420, 36);
            var statusText = Place(Txt("StatusText", root, "Set a userId, then join a table", 28), 0.5f, 0.47f, 760, 40);
            var timerText = Place(Txt("TimerText", root, "", 36, TextAlignmentOptions.Center), 0.72f, 0.465f, 90, 48);
            timerText.fontStyle = FontStyles.Bold;
            var timerBg = Img("TimerBarBg", Place(Rect("TimerBarSlot", root), 0.5f, 0.44f, 500, 10), new Color(1f, 1f, 1f, 0.15f), null, false);
            Stretch(timerBg.rectTransform);
            var timerBar = Img("TimerBar", timerBg.transform, Color.white, uiSprite, false);
            Stretch(timerBar.rectTransform);
            timerBar.type = Image.Type.Filled;
            timerBar.fillMethod = Image.FillMethod.Horizontal;
            timerBar.fillOrigin = (int)Image.OriginHorizontal.Left;
            timerBar.fillAmount = 0f;

            // ---------------------------------------------------------------- hand
            var summary = Anchor(Txt("SummaryText", root, "", 22, TextAlignmentOptions.MidlineLeft, Muted), 0.01f, 0.27f, 0.69f, 0.305f);
            var handArea = Img("HandArea", root, PanelBg, uiSprite, false).rectTransform;
            Anchor(handArea, 0.01f, 0.01f, 0.8f, 0.27f);
            var groupsRoot = Anchor(Rect("Groups", handArea), 0f, 0f, 0.86f, 1f);
            HLG(groupsRoot, 14, 10, TextAnchor.MiddleLeft);
            var newGroupZone = Img("NewGroupZone", handArea, new Color(1f, 1f, 1f, 0.08f), uiSprite, false).rectTransform;
            Anchor(newGroupZone, 0.87f, 0.06f, 0.99f, 0.94f);
            Stretch(Txt("Hint", newGroupZone, "+ New group\n(drop card)", 18, TextAlignmentOptions.Center, Muted));

            var controls = Anchor(Rect("HandControls", root), 0.81f, 0.01f, 0.99f, 0.3f);
            var vlg = controls.gameObject.AddComponent<VerticalLayoutGroup>();
            vlg.spacing = 8;
            vlg.childControlWidth = vlg.childControlHeight = true;
            vlg.childForceExpandWidth = vlg.childForceExpandHeight = true;
            var groupButton = Btn("GroupButton", controls, "Group", 24);
            var sortButton = Btn("SortButton", controls, "Sort", 24);
            var handDiscardButton = Btn("DiscardButton", controls, "Discard", 24);
            var dropButton = Btn("DropButton", controls, "Drop", 24);
            var declareButton = Btn("DeclareButton", controls, "Declare", 24);
            ((Image)declareButton.targetGraphic).color = Gold;

            var toast = Place(Txt("Toast", root, "", 26, TextAlignmentOptions.Center, Gold), 0.5f, 0.875f, 900, 40);
            toast.fontStyle = FontStyles.Bold;

            var dragLayer = Stretch(Rect("DragLayer", root));

            // ---------------------------------------------------------------- drop dialog
            var dropDialog = Img("DropDialog", root, new Color(0f, 0f, 0f, 0.6f)).rectTransform;
            Stretch(dropDialog);
            var dropPanel = Img("Panel", dropDialog, new Color(0.12f, 0.14f, 0.13f), uiSprite).rectTransform;
            Place(dropPanel, 0.5f, 0.5f, 640, 300);
            var dropText = Anchor(Txt("Text", dropPanel, "Drop this hand?", 28), 0f, 0.4f, 1f, 1f);
            dropText.margin = new Vector4(24, 16, 24, 8);
            var dropConfirm = Place(Btn("ConfirmButton", dropPanel, "Drop", 24), 0.3f, 0.2f, 220, 64);
            var dropCancel = Place(Btn("CancelButton", dropPanel, "Cancel", 24), 0.7f, 0.2f, 220, 64);
            dropDialog.gameObject.SetActive(false);

            // ---------------------------------------------------------------- scoreboard
            var scoreboard = Img("Scoreboard", root, new Color(0f, 0f, 0f, 0.7f)).rectTransform;
            Stretch(scoreboard);
            var scorePanel = Img("Panel", scoreboard, new Color(0.12f, 0.14f, 0.13f), uiSprite).rectTransform;
            Anchor(scorePanel, 0.12f, 0.1f, 0.88f, 0.9f);
            var scoreTitle = Anchor(Txt("Title", scorePanel, "Round result", 40, TextAlignmentOptions.Center, Gold), 0f, 0.86f, 1f, 1f);
            scoreTitle.fontStyle = FontStyles.Bold;
            var scoreRows = Anchor(Rect("Rows", scorePanel), 0f, 0.18f, 1f, 0.86f);
            scoreRows.offsetMin = new Vector2(20, 0);
            scoreRows.offsetMax = new Vector2(-20, 0);
            var rowsLayout = scoreRows.gameObject.AddComponent<VerticalLayoutGroup>();
            rowsLayout.spacing = 6;
            rowsLayout.childAlignment = TextAnchor.UpperCenter;
            rowsLayout.childControlWidth = rowsLayout.childControlHeight = true;
            rowsLayout.childForceExpandWidth = true;
            rowsLayout.childForceExpandHeight = false;
            var scoreClose = Place(Btn("CloseButton", scorePanel, "Close", 24), 0.35f, 0.08f, 240, 64);
            var playAgain = Place(Btn("PlayAgainButton", scorePanel, "Play Again", 24), 0.65f, 0.08f, 240, 64);
            scoreboard.gameObject.SetActive(false);

            // ---------------------------------------------------------------- wiring
            Wire(client,
                ("serverUrl", $"ws://{ServerHost}:{ServerPort}/ws"),
                ("stompHost", "/"),
                ("heartbeatMs", 10000),
                ("reconnectMinDelay", 1f),
                ("reconnectMaxDelay", 30f),
                ("connectOnStart", false),
                ("autoRejoin", true));

            Wire(store,
                ("apiBaseUrl", $"http://{ServerHost}:{ServerPort}"),
                ("devUserIdOverride", 0L),
                ("timeoutSec", 10),
                ("pack10kButton", pack10k),
                ("pack50kButton", pack50k),
                ("pack200kButton", pack200k),
                ("balanceLabel", balanceLabel),
                ("statusLabel", storeStatus));

            Wire(hand,
                ("client", client),
                ("canvas", canvas),
                ("groupsRoot", groupsRoot),
                ("newGroupZone", newGroupZone),
                ("dragLayer", dragLayer),
                ("groupPrefab", groupPrefab),
                ("cardPrefab", cardPrefab),
                ("summaryText", summary),
                ("declareButton", declareButton),
                ("discardButton", handDiscardButton),
                ("sortButton", sortButton),
                ("groupJokersOnSort", true),
                ("allowInvalidDeclare", false));

            Wire(table,
                ("client", client),
                ("hand", hand),
                ("turnSeconds", 30f),
                ("fillWaitSeconds", 20f),
                ("warnSeconds", 10f),
                ("timerText", timerText),
                ("timerBar", timerBar),
                ("statusText", statusText),
                ("deckButton", deckButton),
                ("deckCountText", deckCount),
                ("discardPileButton", discardButton),
                ("discardTopText", discardTop),
                ("discardTopFace", discardFace),
                ("wildText", wildText),
                ("dropButton", dropButton),
                ("dropDialog", dropDialog.gameObject),
                ("dropDialogText", dropText),
                ("dropConfirmButton", dropConfirm),
                ("dropCancelButton", dropCancel),
                ("firstDropPoints", 20),
                ("middleDropPoints", 40),
                ("scoreboardPanel", scoreboard.gameObject),
                ("scoreboardTitle", scoreTitle),
                ("scoreRowsRoot", scoreRows),
                ("scoreRowPrefab", scoreRowPrefab),
                ("scoreboardCloseButton", scoreClose),
                ("playAgainButton", playAgain),
                ("toastText", toast),
                ("toastSeconds", 2.5f),
                ("actionLabelSeconds", 2f));
            var tableSo = new SerializedObject(table);
            WireSeats(tableSo.FindProperty("twoSeatSlots"), new[] { seats[0], seats[3] });
            WireSeats(tableSo.FindProperty("sixSeatSlots"), seats);
            tableSo.ApplyModifiedPropertiesWithoutUndo();

            Wire(binder,
                ("client", client),
                ("table", table),
                ("hand", hand),
                ("userIdInput", userIdInput),
                ("applyUserIdButton", applyUserId),
                ("userIdLabel", userIdLabel),
                ("connectionLabel", connectionLabel),
                ("join2Button", join2),
                ("join6Button", join6),
                ("buyIn", DefaultBuyIn),
                ("groupButton", groupButton),
                ("sourceTimerText", timerText));
            var binderSo = new SerializedObject(binder);
            SetArray(binderSo.FindProperty("seatHighlights"), seats.Select(s => (Object)s.highlight).ToArray());
            SetArray(binderSo.FindProperty("seatCountdownTexts"), seats.Select(s => (Object)s.countdown).ToArray());
            binderSo.ApplyModifiedPropertiesWithoutUndo();

            int unwired = Audit(client) + Audit(store) + Audit(hand) + Audit(table) + Audit(binder);

#if UNITY_2022_1_OR_NEWER
            if (PlayerSettings.insecureHttpOption == InsecureHttpOption.NotAllowed)
                PlayerSettings.insecureHttpOption = InsecureHttpOption.DevelopmentOnly;
#endif

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene, ScenePath);
            AddToBuildSettings();
            Selection.activeGameObject = tableGo;
            Debug.Log($"[RummySceneSetup] {ScenePath} built; unwired references: {unwired}");
        }

        // -------------------------------------------------------------------- prefabs

        static RectTransform BuildCardPrefab()
        {
            var img = Img("Card", null, Color.white, uiSprite);
            img.rectTransform.sizeDelta = new Vector2(80, 116);
            LE(img, 80, 116);
            img.gameObject.AddComponent<Shadow>().effectDistance = new Vector2(2, -2);
            var label = Inset(Txt("Label", img.transform, "A♠", 28, TextAlignmentOptions.TopLeft, Color.black), 6);
            label.fontStyle = FontStyles.Bold;
            return SavePrefab(img.gameObject, "HandCard");
        }

        static RectTransform BuildGroupPrefab()
        {
            var bg = Img("Group", null, new Color(1f, 1f, 1f, 0.12f), uiSprite, false);
            var v = bg.gameObject.AddComponent<VerticalLayoutGroup>();
            v.padding = new RectOffset(6, 6, 4, 6);
            v.spacing = 4;
            v.childAlignment = TextAnchor.UpperCenter;
            v.childControlWidth = v.childControlHeight = true;
            v.childForceExpandWidth = true;
            v.childForceExpandHeight = false;

            var badge = Img("Badge", bg.transform, new Color(0.85f, 0.25f, 0.25f), uiSprite, false);
            var badgeLe = LE(badge, -1, 24).GetComponent<LayoutElement>();
            badgeLe.minWidth = 80;
            var badgeText = Stretch(Txt("Text", badge.transform, "Invalid", 16));
            badgeText.enableAutoSizing = true;
            badgeText.fontSizeMin = 10;
            badgeText.fontSizeMax = 16;

            var cards = Rect("Cards", bg.transform);
            HLG(cards, -30, 0, TextAnchor.MiddleLeft);
            LE(cards, -1, 116);
            return SavePrefab(bg.gameObject, "HandGroup");
        }

        static RectTransform BuildScoreRowPrefab()
        {
            var bg = Img("ScoreRow", null, new Color(1f, 1f, 1f, 0.08f), uiSprite, false);
            LE(bg, -1, 48);
            HLG(bg.rectTransform, 12, 8, TextAnchor.MiddleLeft);
            LE(Txt("Name", bg.transform, "", 22, TextAlignmentOptions.MidlineLeft), 220);
            LE(Txt("Status", bg.transform, "", 20, TextAlignmentOptions.MidlineLeft, Muted), 160);
            var groups = LE(Txt("Groups", bg.transform, "", 20, TextAlignmentOptions.MidlineLeft), -1, -1, 1);
            groups.richText = true;
            LE(Txt("Points", bg.transform, "", 24, TextAlignmentOptions.MidlineRight, Gold), 100);
            return SavePrefab(bg.gameObject, "ScoreRow");
        }

        static RectTransform SavePrefab(GameObject go, string name)
        {
            var asset = PrefabUtility.SaveAsPrefabAsset(go, $"{PrefabDir}/{name}.prefab");
            Object.DestroyImmediate(go);
            return asset.GetComponent<RectTransform>();
        }

        // -------------------------------------------------------------------- scene pieces

        static void BuildCamera()
        {
            var go = new GameObject("Main Camera", typeof(Camera), typeof(AudioListener)) { tag = "MainCamera" };
            go.transform.position = new Vector3(0f, 0f, -10f);
            var cam = go.GetComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Felt;
            cam.orthographic = true;
        }

        static void BuildEventSystem()
        {
            var go = new GameObject("EventSystem", typeof(EventSystem));
            var inputSystemModule = Type.GetType("UnityEngine.InputSystem.UI.InputSystemUIInputModule, Unity.InputSystem");
            bool useInputSystem = false;
#if ENABLE_INPUT_SYSTEM
            useInputSystem = inputSystemModule != null;
#endif
            if (useInputSystem) go.AddComponent(inputSystemModule);
            else go.AddComponent<StandaloneInputModule>();
        }

        static Canvas BuildCanvas()
        {
            var go = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster)) { layer = UiLayer };
            var canvas = go.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            var scaler = go.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;
            return canvas;
        }

        static SeatRefs BuildSeat(RectTransform parent, int index, Vector2 pos)
        {
            var s = new SeatRefs { root = Place(Rect($"Seat{index}", parent), pos.x, pos.y, 270, 110) };
            s.group = s.root.gameObject.AddComponent<CanvasGroup>();

            var hl = Img("TurnHighlight", s.root, Gold, uiSprite, false).rectTransform;
            Stretch(hl);
            hl.offsetMin = new Vector2(-6, -6);
            hl.offsetMax = new Vector2(6, 6);
            s.highlight = hl.gameObject;
            s.highlight.SetActive(false);

            Stretch(Img("Bg", s.root, new Color(0f, 0f, 0f, 0.65f), uiSprite, false).rectTransform);

            var ringBg = Img("TimerRingBg", s.root, new Color(1f, 1f, 1f, 0.15f), knobSprite, false);
            ringBg.type = Image.Type.Simple;
            LeftSquare(ringBg.rectTransform, 10, 84);
            s.ring = Img("TimerRing", s.root, Color.white, knobSprite, false);
            s.ring.type = Image.Type.Filled;
            s.ring.fillMethod = Image.FillMethod.Radial360;
            s.ring.fillOrigin = (int)Image.Origin360.Top;
            s.ring.fillClockwise = false;
            s.ring.fillAmount = 0f;
            LeftSquare(s.ring.rectTransform, 10, 84);
            var hole = Img("RingHole", s.root, new Color(0.08f, 0.1f, 0.09f), knobSprite, false);
            hole.type = Image.Type.Simple;
            LeftSquare(hole.rectTransform, 19, 66);
            s.countdown = Txt("Countdown", hole.transform, "", 30, TextAlignmentOptions.Center);
            Stretch(s.countdown);
            ((TextMeshProUGUI)s.countdown).fontStyle = FontStyles.Bold;

            s.name = SeatLine(s.root, "Name", 0.62f, 1f, 24, index == 0 ? "You" : $"Seat {index}", Color.white);
            s.info = SeatLine(s.root, "Info", 0.34f, 0.62f, 20, "", Muted);
            s.action = SeatLine(s.root, "Action", 0f, 0.34f, 20, "", Gold);
            ((TextMeshProUGUI)s.action).fontStyle = FontStyles.Italic;

            var offline = Img("OfflineBadge", s.root, new Color(0.75f, 0.2f, 0.2f), uiSprite, false).rectTransform;
            offline.anchorMin = offline.anchorMax = offline.pivot = new Vector2(1f, 1f);
            offline.sizeDelta = new Vector2(84, 24);
            offline.anchoredPosition = new Vector2(-6, -6);
            Stretch(Txt("Text", offline, "Offline", 16));
            s.offline = offline.gameObject;
            s.offline.SetActive(false);
            return s;
        }

        static TMP_Text SeatLine(RectTransform seat, string name, float y0, float y1, float size, string value, Color color)
        {
            var t = Txt(name, seat, value, size, TextAlignmentOptions.MidlineLeft, color);
            Anchor(t, 0f, y0, 1f, y1);
            t.rectTransform.offsetMin = new Vector2(104, 0);
            t.rectTransform.offsetMax = new Vector2(-8, 0);
            t.overflowMode = TextOverflowModes.Ellipsis;
            return t;
        }

        static void Caption(Transform pile, string text)
        {
            var t = Txt("Caption", pile, text, 20, TextAlignmentOptions.Center, Muted);
            var rt = t.rectTransform;
            rt.anchorMin = new Vector2(0f, 0f);
            rt.anchorMax = new Vector2(1f, 0f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.sizeDelta = new Vector2(60, 28);
            rt.anchoredPosition = new Vector2(0f, -4f);
        }

        // -------------------------------------------------------------------- wiring

        static void Wire(Object target, params (string prop, object value)[] pairs)
        {
            var so = new SerializedObject(target);
            foreach (var (prop, value) in pairs)
            {
                var sp = so.FindProperty(prop);
                if (sp == null)
                {
                    Debug.LogError($"[RummySceneSetup] {target.GetType().Name}.{prop} not found", target);
                    continue;
                }
                switch (value)
                {
                    case Object o: sp.objectReferenceValue = o; break;
                    case string s: sp.stringValue = s; break;
                    case bool b: sp.boolValue = b; break;
                    case int i: sp.intValue = i; break;
                    case long l: sp.longValue = l; break;
                    case float f: sp.floatValue = f; break;
                    case Color c: sp.colorValue = c; break;
                    default: Debug.LogError($"[RummySceneSetup] {target.GetType().Name}.{prop}: unsupported value", target); break;
                }
            }
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        static void WireSeats(SerializedProperty array, SeatRefs[] seats)
        {
            array.arraySize = seats.Length;
            for (int i = 0; i < seats.Length; i++)
            {
                var e = array.GetArrayElementAtIndex(i);
                e.FindPropertyRelative("root").objectReferenceValue = seats[i].root;
                e.FindPropertyRelative("nameText").objectReferenceValue = seats[i].name;
                e.FindPropertyRelative("infoText").objectReferenceValue = seats[i].info;
                e.FindPropertyRelative("actionText").objectReferenceValue = seats[i].action;
                e.FindPropertyRelative("timerRing").objectReferenceValue = seats[i].ring;
                e.FindPropertyRelative("turnHighlight").objectReferenceValue = seats[i].highlight;
                e.FindPropertyRelative("offlineBadge").objectReferenceValue = seats[i].offline;
                e.FindPropertyRelative("group").objectReferenceValue = seats[i].group;
            }
        }

        static void SetArray(SerializedProperty array, Object[] values)
        {
            array.arraySize = values.Length;
            for (int i = 0; i < values.Length; i++) array.GetArrayElementAtIndex(i).objectReferenceValue = values[i];
        }

        static int Audit(Object target)
        {
            int missing = 0;
            var it = new SerializedObject(target).GetIterator();
            while (it.NextVisible(true))
            {
                if (it.propertyType != SerializedPropertyType.ObjectReference || it.name == "m_Script" || it.objectReferenceValue != null) continue;
                Debug.LogWarning($"[RummySceneSetup] {target.GetType().Name}.{it.propertyPath} is not wired", target);
                missing++;
            }
            return missing;
        }

        // -------------------------------------------------------------------- project

        static void LoadSprites()
        {
            uiSprite = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd");
            bgSprite = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/Background.psd");
            inputSprite = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/InputFieldBackground.psd");
            knobSprite = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/Knob.psd");
        }

        static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            string parent = Path.GetDirectoryName(path)?.Replace('\\', '/');
            if (!string.IsNullOrEmpty(parent)) EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
        }

        static void AddToBuildSettings()
        {
            var scenes = EditorBuildSettings.scenes.ToList();
            if (scenes.Any(s => s.path == ScenePath)) return;
            var entry = new EditorBuildSettingsScene(ScenePath, true);
            if (scenes.Count == 0) scenes.Add(entry);
            else scenes.Insert(0, entry);
            EditorBuildSettings.scenes = scenes.ToArray();
        }

        // -------------------------------------------------------------------- UI helpers

        static RectTransform Rect(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform)) { layer = UiLayer };
            if (parent != null) go.transform.SetParent(parent, false);
            return (RectTransform)go.transform;
        }

        static RectTransform Anchor(RectTransform rt, float x0, float y0, float x1, float y1)
        {
            rt.anchorMin = new Vector2(x0, y0);
            rt.anchorMax = new Vector2(x1, y1);
            rt.offsetMin = rt.offsetMax = Vector2.zero;
            return rt;
        }

        static T Anchor<T>(T c, float x0, float y0, float x1, float y1) where T : Component
        {
            Anchor((RectTransform)c.transform, x0, y0, x1, y1);
            return c;
        }

        static RectTransform Stretch(RectTransform rt) => Anchor(rt, 0f, 0f, 1f, 1f);

        static T Stretch<T>(T c) where T : Component
        {
            Stretch((RectTransform)c.transform);
            return c;
        }

        static T Inset<T>(T c, float px) where T : Component
        {
            var rt = Stretch((RectTransform)c.transform);
            rt.offsetMin = new Vector2(px, px);
            rt.offsetMax = new Vector2(-px, -px);
            return c;
        }

        static RectTransform Place(RectTransform rt, float x, float y, float w, float h)
        {
            rt.anchorMin = rt.anchorMax = new Vector2(x, y);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(w, h);
            rt.anchoredPosition = Vector2.zero;
            return rt;
        }

        static T Place<T>(T c, float x, float y, float w, float h) where T : Component
        {
            Place((RectTransform)c.transform, x, y, w, h);
            return c;
        }

        static void LeftSquare(RectTransform rt, float left, float size)
        {
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 0.5f);
            rt.pivot = new Vector2(0f, 0.5f);
            rt.sizeDelta = new Vector2(size, size);
            rt.anchoredPosition = new Vector2(left, 0f);
        }

        static Image Img(string name, Transform parent, Color color, Sprite sprite = null, bool raycast = true)
        {
            var img = Rect(name, parent).gameObject.AddComponent<Image>();
            img.sprite = sprite;
            if (sprite != null) img.type = Image.Type.Sliced;
            img.color = color;
            img.raycastTarget = raycast;
            return img;
        }

        static TextMeshProUGUI Txt(string name, Transform parent, string value, float size,
            TextAlignmentOptions align = TextAlignmentOptions.Center, Color? color = null)
        {
            var t = Rect(name, parent).gameObject.AddComponent<TextMeshProUGUI>();
            t.text = value;
            t.fontSize = size;
            t.alignment = align;
            t.color = color ?? Color.white;
            t.raycastTarget = false;
            return t;
        }

        static Button Btn(string name, Transform parent, string label, float size)
        {
            var img = Img(name, parent, ButtonBg, uiSprite);
            var b = img.gameObject.AddComponent<Button>();
            b.targetGraphic = img;
            Stretch(Txt("Label", img.transform, label, size, TextAlignmentOptions.Center, ButtonText));
            return b;
        }

        static TMP_InputField MakeInput(string name, Transform parent, string placeholder)
        {
            var go = TMP_DefaultControls.CreateInputField(new TMP_DefaultControls.Resources
            {
                standard = uiSprite,
                background = bgSprite,
                inputField = inputSprite
            });
            go.name = name;
            go.transform.SetParent(parent, false);
            foreach (var t in go.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = UiLayer;
            var input = go.GetComponent<TMP_InputField>();
            input.contentType = TMP_InputField.ContentType.IntegerNumber;
            input.characterLimit = 12;
            input.textComponent.fontSize = 22;
            if (input.placeholder is TMP_Text ph)
            {
                ph.text = placeholder;
                ph.fontSize = 22;
            }
            return input;
        }

        static void HLG(RectTransform rt, float spacing, int pad, TextAnchor align)
        {
            var h = rt.gameObject.AddComponent<HorizontalLayoutGroup>();
            h.spacing = spacing;
            h.padding = new RectOffset(pad, pad, pad / 2, pad / 2);
            h.childAlignment = align;
            h.childControlWidth = h.childControlHeight = true;
            h.childForceExpandWidth = h.childForceExpandHeight = false;
        }

        static T LE<T>(T c, float w = -1, float h = -1, float flexW = -1) where T : Component
        {
            var le = c.GetComponent<LayoutElement>();
            if (le == null) le = c.gameObject.AddComponent<LayoutElement>();
            if (w >= 0) le.preferredWidth = w;
            if (h >= 0) le.preferredHeight = h;
            if (flexW >= 0) le.flexibleWidth = flexW;
            return c;
        }
    }
}
