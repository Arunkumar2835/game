using System;
using UnityEngine;

namespace Rummy.Net
{
    /// <summary>
    /// Single source of the local player's id for every Unity script (STOMP CONNECT header, dev store, table UI).
    /// Persisted in PlayerPrefs; a "-userId=N" command-line arg wins (useful for several editor/standalone instances).
    /// TODO(auth): DEV ONLY. Replace with the id from a verified login token before release.
    /// </summary>
    public static class PlayerSession
    {
        const string PrefsKey = "rummy.userId";
        const string ArgPrefix = "-userId=";

        static long userId = -1;

        public static event Action<long> OnUserIdChanged;

        public static long UserId
        {
            get
            {
                if (userId < 0) userId = Load();
                return userId;
            }
            set
            {
                long v = Math.Max(0, value);
                if (v == UserId) return;
                userId = v;
                PlayerPrefs.SetString(PrefsKey, v.ToString());
                PlayerPrefs.Save();
                OnUserIdChanged?.Invoke(v);
            }
        }

        public static bool HasUserId => UserId > 0;

        static long Load()
        {
            foreach (var arg in Environment.GetCommandLineArgs())
                if (arg.StartsWith(ArgPrefix, StringComparison.OrdinalIgnoreCase) &&
                    long.TryParse(arg.Substring(ArgPrefix.Length), out long fromArg) && fromArg > 0)
                    return fromArg;
            return long.TryParse(PlayerPrefs.GetString(PrefsKey, "0"), out long saved) && saved > 0 ? saved : 0;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            // Domain reload may be disabled in the editor; re-read on every play.
            userId = -1;
            OnUserIdChanged = null;
        }
    }
}
