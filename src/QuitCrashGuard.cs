// Game Guards: skips draining sound callbacks after the sound engine has shut down, at quit.
// Copied from CompatShield.cs (QuitCrashGuard) for the split (CompatShield issue #17). Keep the two copies in step until
// CompatShield drops this entry. AI disclosure: written with Claude (Anthropic) under the author's direction.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using MonoMod.RuntimeDetour.HookGen;
using UnityEngine;

namespace GameGuards
{
    public static class QuitCrashGuard
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        static bool shutdownAfterNativeTerm;
        static void Rollback(Harmony h, IEnumerable<MethodBase> attempted) { foreach (var target in attempted.Reverse()) try { h.Unpatch(target, HarmonyPatchType.All, h.Id); } catch { } }

        public static void Apply(Harmony h, Assembly wwise)
        {
            var attempted = new List<MethodBase>();
            try
            {
                var engine = wwise.GetType("AkSoundEngine");
                var callbacks = wwise.GetType("AkCallbackManager");
                if (engine == null || callbacks == null) throw new MissingMemberException("Wwise callback types not found");
                var term = engine.GetMethod("Term", Any, null, Type.EmptyTypes, null);
                var drain = callbacks.GetMethod("PostCallbacks", Any, null, Type.EmptyTypes, null);
                var init = callbacks.GetMethods(Any).FirstOrDefault(m => m.Name == "Init");
                if (term == null || drain == null) throw new MissingMethodException("AkSoundEngine.Term or AkCallbackManager.PostCallbacks not found");
                attempted.Add(term); h.Patch(term, postfix: new HarmonyMethod(typeof(QuitCrashGuard).GetMethod(nameof(Terminated), Any)));
                attempted.Add(drain); h.Patch(drain, prefix: new HarmonyMethod(typeof(QuitCrashGuard).GetMethod(nameof(PostCallbacksPrefix), Any)));
                if (init != null) { attempted.Add(init); h.Patch(init, postfix: new HarmonyMethod(typeof(QuitCrashGuard).GetMethod(nameof(Initialized), Any))); }
                Patcher.Log.LogInfo("Quit crash guard: skips Wwise callback drain after native sound-engine termination; normal drains continue");
            }
            catch (Exception e) { Rollback(h, attempted); Patcher.Log.LogWarning("Quit crash guard not applied: " + e.Message); }
        }

        // The state flips only after the original native Term call returns. This leaves ordinary LateUpdate drains alone.
        static void Terminated() { shutdownAfterNativeTerm = true; }
        static void Initialized() { shutdownAfterNativeTerm = false; }
        static bool PostCallbacksPrefix(ref int __result)
        {
            if (!shutdownAfterNativeTerm) return true;
            __result = 0;
            return false;
        }
    }
}
