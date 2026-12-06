// Game Guards: a freeze, stun or shock on a still-spawning enemy no longer drops the rest of the hit.
// Copied from CompatShield.cs (StunDurationFix) for the split (CompatShield issue #17). Keep the two copies in step until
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
    /// Vanilla bug (game 1.5.0): SetStateOnHurt fills buffDurationControllers (the body's AlterBuffDuration list) only in
    /// Start(), but HealthComponent.Awake already lists it as a damage receiver, so a body can be hit before its Start has
    /// run: one spawned earlier in the same frame (with lag Unity runs several physics steps per frame, and Start only
    /// runs at the next frame), or one whose SetStateOnHurt is disabled (Start never runs then). A freeze, stun or shock
    /// on it throws a NullReferenceException at GetModifiedDuration's loop head, inside TakeDamageProcess's
    /// OnTakeDamageServer loop, so the rest of that hit is skipped: damage numbers, on-hit handlers and, on a killing
    /// blow, OnKilledServer and HandleCharacterDeath (no gold, XP or on-kill procs). When the list is still empty, fill
    /// it exactly as Start does (GetComponents&lt;AlterBuffDuration&gt;()); if that can't be done, use the unmodified
    /// duration. SetStun/OverrideStun/SetFrozen/SetMidasTouchFrozen/SetShockInternal all start with GetModifiedDuration,
    /// so this one prefix covers every caller. The stun state itself is only queued (EntityStateMachine.nextState); on a
    /// body that hasn't started, its EntityStateMachine.Start decides whether it enters that state or its spawn state.
    /// </summary>
    public static class StunDurationFix
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        static FieldInfo controllers;
        static MethodInfo getComponents;   // Component.GetComponents<AlterBuffDuration>(), the call Start() makes
        static int filled, unmodified, lookupErrors;
        internal static Func<object, Array> FindControllers = ComponentsOf;   // swapped out by the test harness

        public static void Apply(Harmony h, Assembly ror2)
        {
            try
            {
                var soh = ror2?.GetType("RoR2.SetStateOnHurt");
                var alter = ror2?.GetType("RoR2.AlterBuffDuration");
                controllers = soh?.GetField("buffDurationControllers", Any);
                var target = soh?.GetMethod("GetModifiedDuration", Any, null, new[] { typeof(float), typeof(Type) }, null);
                getComponents = alter == null ? null : typeof(Component).GetMethods(BindingFlags.Public | BindingFlags.Instance)
                    .FirstOrDefault(m => m.Name == "GetComponents" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0)
                    ?.MakeGenericMethod(alter);
                if (controllers == null || alter == null || controllers.FieldType != alter.MakeArrayType() || target == null
                    || target.ReturnType != typeof(float) || getComponents == null)
                {
                    Patcher.Log.LogWarning("Stun duration fix: expected game members not found, not applied");
                    return;
                }
                h.Patch(target, prefix: new HarmonyMethod(typeof(StunDurationFix).GetMethod(nameof(Prefix), BindingFlags.NonPublic | BindingFlags.Static)));
                Patcher.Log.LogInfo("Freeze/stun: hits on a body that has only just spawned no longer crash (and lose the kill)");
            }
            catch (Exception e)
            {
                Patcher.Log.LogError("Stun duration fix failed to apply: " + e);
            }
        }

        // Runs before every freeze/stun/shock duration lookup; once Start has run it only compares one field with null.
        // Never throws: anything unexpected falls back to the unmodified duration, and a failed log line changes nothing.
        static bool Prefix(object __instance, object ___buffDurationControllers, float duration, ref float __result)
        {
            if (___buffDurationControllers != null) return true;
            bool stored = false;
            try
            {
                var found = FindControllers(__instance);
                if (found != null && controllers.FieldType.IsInstanceOfType(found))
                {
                    controllers.SetValue(__instance, found);   // what Start() stores; Start later stores the same list again
                    stored = true;
                }
            }
            catch (Exception e)
            {
                try
                {
                    if (lookupErrors++ == 0)
                        Patcher.Log.LogError("Freeze/stun: couldn't look up a body's duration modifiers, used the unmodified duration (logged once): " + e);
                }
                catch { }
            }
            if (stored)
            {
                try
                {
                    if (filled++ == 0)
                        Patcher.Log.LogInfo("Freeze/stun: set up a just-spawned body's duration modifiers early so the hit could finish (shown once)");
                }
                catch { }
                return true;   // vanilla runs with the body's own modifiers
            }
            __result = duration;   // what vanilla returns for a body with no AlterBuffDuration
            try
            {
                if (unmodified++ == 0)
                    Patcher.Log.LogInfo("Freeze/stun: used the unmodified duration for a body that wasn't set up yet (shown once)");
            }
            catch { }
            return false;
        }

        // Unity calls kept separate and never inlined: the test harness runs outside Unity. A destroyed body is Unity-null.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static Array ComponentsOf(object setStateOnHurt) =>
            setStateOnHurt is Component c && c ? (Array)getComponents.Invoke(c, null) : null;
    }
}
