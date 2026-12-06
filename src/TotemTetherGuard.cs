// Game Guards: a Sacrifice totem whose first pick is gone no longer throws every tick.
// Copied from CompatShield.cs (TotemTetherGuard) for the split (CompatShield issue #17). Keep the two copies in step until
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
    /// <summary>
    /// The game's sacrifice totem (EntityStates.Totem.SacrificeSuccess) moves its tether to its first pick every tick, before its own
    /// timer check. When that pick is already gone (the server clears picks that died during the windup, and a client may not find
    /// one), that line throws every tick, so the totem neither sacrifices nor leaves the state until something knocks it out of it:
    /// 534 errors in about 11 seconds on Helminth Hatchery on 2026-11-09. This points the tether at the next living pick, or puts the
    /// tether away when none is left, so the rest of FixedUpdate runs as the game wrote it. Every PC: each one moves its own tether.
    /// </summary>
    public static class TotemTetherGuard
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        internal const string StateName = "EntityStates.Totem.SacrificeSuccess", PoolName = "RoR2.EffectManager";

        static Harmony patcher;
        static Assembly game;
        static bool tried, loggedMoved, loggedPutAway, warned;
        static FieldInfo killedField, picksField, rootField, effectField, endField, helperField;
        static MethodInfo release;

        // Swappable, because the harness has no Unity objects.
        internal static Func<object, bool> Alive = o => o is UnityEngine.Object u && u != null;
        internal static Action<object> PutAway = RealPutAway;

        public static void Apply(Harmony h, Assembly ror2)
        {
            try
            {
                patcher = h;
                game = ror2;
                var ev = ror2.GetType("RoR2.Run")?.GetEvent("onRunStartGlobal", BindingFlags.Public | BindingFlags.Static);
                if (ev == null) throw new MissingMemberException("RoR2.Run.onRunStartGlobal not found");
                ev.AddEventHandler(null, Delegate.CreateDelegate(ev.EventHandlerType, typeof(TotemTetherGuard).GetMethod(nameof(OnRunStart), BindingFlags.NonPublic | BindingFlags.Static)));
            }
            catch (Exception e) { Patcher.Log.LogWarning("Totem tether guard: can't watch run starts, not applied: " + e.Message); }
        }

        // At a run start, like the other entity state fixes, so nothing here runs inside an assembly load.
        static void OnRunStart(object run)
        {
            if (tried) return;
            tried = true;
            try
            {
                var state = game.GetType(StateName);
                var tick = state?.GetMethod("FixedUpdate", Any | BindingFlags.DeclaredOnly);
                if (tick == null || !Bind(state))
                {
                    Patcher.Log.LogWarning("Totem tether guard: the sacrifice totem's state has changed (game updated?), not applied");
                    return;
                }
                release = game.GetType(PoolName)?.GetMethod("ReturnToPoolOrDestroyInstance", Any, null,
                    new[] { helperField.FieldType, typeof(UnityEngine.GameObject).MakeByRefType() }, null);
                if (release == null)
                {
                    Patcher.Log.LogWarning("Totem tether guard: the effect pool's release method has changed (game updated?), not applied");
                    return;
                }
                patcher.Patch(tick, prefix: new HarmonyMethod(typeof(TotemTetherGuard).GetMethod(nameof(Prefix), Any)));
                Patcher.Log.LogInfo("Game: a sacrifice totem whose first pick is gone now moves its tether on instead of throwing every tick");
            }
            catch (Exception e) { Patcher.Log.LogWarning("Totem tether guard: failed to apply: " + e.Message); }
        }

        internal static bool Bind(Type state)
        {
            killedField = state.GetField("_hasKilledAllies", Any);
            picksField = state.GetField("alliesToRapture", Any);
            rootField = state.GetField("tetherRootTransform", Any);
            effectField = state.GetField("tetherEffectInstance", Any);
            endField = state.GetField("tetherEffectEndTransform", Any);
            helperField = state.GetField("tetherEffectInstance_efh", Any);
            return killedField != null && killedField.FieldType == typeof(bool) && picksField != null && picksField.FieldType.IsArray
                && rootField != null && effectField != null && endField != null && helperField != null;
        }

        internal static void Prefix(object __instance)
        {
            try { Tidy(__instance); }
            catch (Exception e)
            {
                if (warned) return;
                warned = true;
                Patcher.Log.LogWarning("Totem tether guard: couldn't check a sacrifice totem's tether, so the game's code ran unchanged (shown once): " + e.Message);
            }
        }

        // 0: nothing to do. 1: the tether now follows the next living pick. 2: no living pick or tether end left, so it was put away.
        internal static int Tidy(object state)
        {
            if ((bool)killedField.GetValue(state) || !Alive(effectField.GetValue(state))) return 0;
            var picks = picksField.GetValue(state) as Array;
            bool ends = Alive(rootField.GetValue(state)) && Alive(endField.GetValue(state));
            if (ends && picks != null && picks.Length > 0 && Alive(picks.GetValue(0))) return 0;
            if (ends && picks != null)
            {
                for (int i = 1; i < picks.Length; i++)
                {
                    if (!Alive(picks.GetValue(i))) continue;
                    // A swap keeps every pick in the list, so the sacrifice at the end still reaches all of them.
                    object gone = picks.GetValue(0);
                    picks.SetValue(picks.GetValue(i), 0);
                    picks.SetValue(gone, i);
                    if (!loggedMoved)
                    {
                        loggedMoved = true;
                        Patcher.Log.LogInfo("Totem tether guard: a sacrifice totem's first pick was gone, so its tether now follows the next one (first time this launch)");
                    }
                    return 1;
                }
            }
            PutAway(state);
            if (!loggedPutAway)
            {
                loggedPutAway = true;
                Patcher.Log.LogInfo("Totem tether guard: a sacrifice totem had nothing left to tether, so its tether was put away (first time this launch)");
            }
            return 2;
        }

        // The same release the game makes when the sacrifice goes off. With the tether gone, the state's own check skips those lines.
        static void RealPutAway(object state)
        {
            release.Invoke(null, new object[] { helperField.GetValue(state), effectField.GetValue(state) });
            effectField.SetValue(state, null);
            helperField.SetValue(state, null);
            endField.SetValue(state, null);
        }

        internal static void ResetForTest()
        {
            loggedMoved = loggedPutAway = warned = false;
        }
    }
}
