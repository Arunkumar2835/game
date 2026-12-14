using System;
using System.Collections;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using TMPro;
using Rummy.Net;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.Serialization;
using UnityEngine.UI;

namespace Rummy.Client
{
    public enum DevCoinBundle { PACK_10K, PACK_50K, PACK_200K }

    public sealed class DevAddCoinsRequest
    {
        public long userId;
        public DevCoinBundle bundleId;
        public string requestId;
    }

    public sealed class DevAddCoinsResponse
    {
        public long userId;
        public DevCoinBundle bundleId;
        public long credited;
        public long balance;
        public long ledgerId;
    }

    sealed class DevStoreError
    {
        public string error;
    }

    public class DevCoinStoreUI : MonoBehaviour
    {
        const string AddPath = "/api/dev/coins/add";

        [SerializeField] string apiBaseUrl = "http://localhost:8080";
        [Tooltip("Dev only: if > 0, written to PlayerSession.UserId on Awake so every script uses this test player.")]
        [FormerlySerializedAs("userId")]
        [SerializeField] long devUserIdOverride;
        [SerializeField] int timeoutSec = 10;

        [Header("UI")]
        [SerializeField] Button pack10kButton;
        [SerializeField] Button pack50kButton;
        [SerializeField] Button pack200kButton;
        [SerializeField] TMP_Text balanceLabel;
        [SerializeField] TMP_Text statusLabel;

        static readonly JsonSerializerSettings JsonSettings = new JsonSerializerSettings
        {
            NullValueHandling = NullValueHandling.Ignore,
            MissingMemberHandling = MissingMemberHandling.Ignore,
            Converters = { new StringEnumConverter() }
        };

        public long UserId { get => PlayerSession.UserId; set => PlayerSession.UserId = value; }
        public string AuthToken { get; set; }
        public long Balance { get; private set; }
        public event Action<long> OnBalanceChanged;

        bool busy;

        void Awake()
        {
            if (!Debug.isDebugBuild && !Application.isEditor)
            {
                gameObject.SetActive(false);
                return;
            }
            if (devUserIdOverride > 0) PlayerSession.UserId = devUserIdOverride;
            Bind(pack10kButton, DevCoinBundle.PACK_10K);
            Bind(pack50kButton, DevCoinBundle.PACK_50K);
            Bind(pack200kButton, DevCoinBundle.PACK_200K);
            RenderBalance();
        }

        void Bind(Button button, DevCoinBundle bundle)
        {
            if (button != null) button.onClick.AddListener(() => Buy(bundle));
        }

        public void SetBalance(long balance)
        {
            Balance = balance;
            RenderBalance();
            OnBalanceChanged?.Invoke(balance);
        }

        public void Buy(DevCoinBundle bundle)
        {
            if (busy) return;
            if (!PlayerSession.HasUserId)
            {
                SetStatus("No userId set");
                return;
            }
            StartCoroutine(AddCoins(bundle));
        }

        IEnumerator AddCoins(DevCoinBundle bundle)
        {
            busy = true;
            SetButtonsInteractable(false);
            SetStatus("Adding coins...");

            var body = JsonConvert.SerializeObject(new DevAddCoinsRequest
            {
                userId = PlayerSession.UserId,
                bundleId = bundle,
                requestId = Guid.NewGuid().ToString("N")
            }, JsonSettings);

            using (var req = new UnityWebRequest(apiBaseUrl.TrimEnd('/') + AddPath, UnityWebRequest.kHttpVerbPOST))
            {
                req.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body));
                req.downloadHandler = new DownloadHandlerBuffer();
                req.timeout = timeoutSec;
                req.SetRequestHeader("Content-Type", "application/json");
                req.SetRequestHeader("Accept", "application/json");
                if (!string.IsNullOrEmpty(AuthToken)) req.SetRequestHeader("Authorization", "Bearer " + AuthToken);

                yield return req.SendWebRequest();

                if (req.result == UnityWebRequest.Result.Success)
                {
                    var res = Deserialize<DevAddCoinsResponse>(req.downloadHandler.text);
                    if (res != null)
                    {
                        SetBalance(res.balance);
                        SetStatus($"+{res.credited:N0} coins");
                    }
                    else SetStatus("Bad response");
                }
                else
                {
                    var err = Deserialize<DevStoreError>(req.downloadHandler?.text);
                    SetStatus(err?.error ?? $"Error {req.responseCode}: {req.error}");
                }
            }

            SetButtonsInteractable(true);
            busy = false;
        }

        static T Deserialize<T>(string json) where T : class
        {
            if (string.IsNullOrEmpty(json)) return null;
            try { return JsonConvert.DeserializeObject<T>(json, JsonSettings); }
            catch (JsonException) { return null; }
        }

        void RenderBalance()
        {
            if (balanceLabel != null) balanceLabel.text = Balance.ToString("N0");
        }

        void SetStatus(string msg)
        {
            if (statusLabel != null) statusLabel.text = msg;
        }

        void SetButtonsInteractable(bool on)
        {
            if (pack10kButton != null) pack10kButton.interactable = on;
            if (pack50kButton != null) pack50kButton.interactable = on;
            if (pack200kButton != null) pack200kButton.interactable = on;
        }
    }
}
