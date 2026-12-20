// Game Guards: a mod asking for a game asset by its pre-update path gets it from the new path.
// Originally split out of CompatShield (AssetRedirect). AI disclosure: written with Claude (Anthropic) under the author's direction.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using MonoMod.RuntimeDetour.HookGen;
using UnityEngine;
using UnityEngine.AddressableAssets;

namespace GameGuards
{
    /// <summary>
    /// The October 2026 update moved hundreds of game assets to new Addressables paths (RoR2/Base/Beetle/BeetleGuardBody.prefab
    /// is now RoR2/Base/BeetleGuard/BeetleGuardBody.prefab, cloud textures moved to Common/TiledTextures, ...), so mods
    /// loading an old path get an InvalidKeyException and lose that asset. Every key-based Addressables load passes
    /// through AddressablesImpl.EvaluateKey: when it returns a RoR2/... or Assets/RoR2/... path the catalogs don't have, swap in the asset's
    /// new path, but only when exactly one RoR2/... key with that file name exists. Everything else passes through.
    /// </summary>
    public static class AssetRedirect
    {
        static HashSet<string> known;
        static Dictionary<string, string> byFile;   // lowercased file name -> its only RoR2/ key, null when several
        static readonly Dictionary<string, string> decided = new Dictionary<string, string>();
        static readonly object gate = new object();
        static int logged;
        static bool failed;

        public static void Apply(Harmony h, MethodInfo evaluateKey)
        {
            try
            {
                if (evaluateKey == null)
                {
                    Patcher.Log.LogWarning("Asset redirect: AddressablesImpl.EvaluateKey not found, not applied");
                    return;
                }
                h.Patch(evaluateKey, postfix: new HarmonyMethod(typeof(AssetRedirect).GetMethod(nameof(Postfix), BindingFlags.NonPublic | BindingFlags.Static)));
                Patcher.Log.LogInfo("Assets: moved game asset paths now load from their new location");
            }
            catch (Exception e)
            {
                Patcher.Log.LogError("Asset redirect failed to apply: " + e);
            }
        }

        public static MethodInfo FindEvaluateKey() =>
            typeof(Addressables).Assembly.GetType("UnityEngine.AddressableAssets.AddressablesImpl")?.GetMethod("EvaluateKey",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(object) }, null);

        /// <summary>Index the catalog keys; the game builds it from its loaded catalogs, the test harness passes real ones.</summary>
        public static void BuildIndex(IEnumerable<object> keys)
        {
            var set = new HashSet<string>();
            var files = new Dictionary<string, string>();
            foreach (var k in keys)
            {
                if (!(k is string s)) continue;
                set.Add(s);
                if (!s.StartsWith("RoR2/", StringComparison.Ordinal)) continue;
                var file = s.Substring(s.LastIndexOf('/') + 1).ToLowerInvariant();
                files[file] = files.ContainsKey(file) ? null : s;
            }
            byFile = files;
            known = set;
            decided.Clear();
        }

        // Mods may use a Unity internal asset path instead of an Addressables key.
        // Only consider game roots. A registered key always wins, including Assets/RoR2/.
        static bool IsGamePath(string key) =>
            key.StartsWith("RoR2/", StringComparison.Ordinal) || key.StartsWith("Assets/RoR2/", StringComparison.Ordinal);

        /// <summary>The single matching game key, or null to leave the request alone.</summary>
        public static string Redirect(string key)
        {
            if (!IsGamePath(key) || known.Contains(key)) return null;
            if (decided.TryGetValue(key, out var cached)) return cached;
            byFile.TryGetValue(key.Substring(key.LastIndexOf('/') + 1).ToLowerInvariant(), out var target);
            decided[key] = target;
            if (target != null && logged++ < 25)
                Patcher.Log.LogInfo($"Assets: '{key}' moved to '{target}'" + (logged == 25 ? " (further moves not logged)" : ""));
            return target;
        }

        static void Postfix(ref object __result)
        {
            if (failed || !(__result is string key) || !IsGamePath(key)) return;
            try
            {
                lock (gate)
                {
                    if (known == null)
                    {
                        var keys = CatalogKeys();
                        if (keys.Count == 0) return;   // catalogs not loaded yet; a later load builds the index
                        BuildIndex(keys);
                        Patcher.Log.LogInfo($"Assets: indexed {known.Count} catalog keys for the moved-asset redirect");
                    }
                    var target = Redirect(key);
                    if (target != null) __result = target;
                }
            }
            catch (Exception e)
            {
                failed = true;
                Patcher.Log.LogError("Asset redirect stopped after an error: " + e);
            }
        }

        // Separate and never inlined: touching Addressables runs Unity code, which the test harness (outside Unity) can't.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static List<object> CatalogKeys()
        {
            var keys = new List<object>();
            foreach (var locator in Addressables.ResourceLocators)
                keys.AddRange(locator.Keys);
            return keys;
        }
    }
}
