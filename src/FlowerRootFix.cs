// Game Guards: an expiring REX root flower unroots every enemy, even when one of them is already gone.
// Copied from CompatShield.cs (FlowerRootFix) for the split (CompatShield issue #17). Keep the two copies in step until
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
    /// REX's Tangling Growth flower (EntityStates.Treebot.TreebotFlower.TreebotFlower2Projectile, also used by Ancient
    /// Scepter's Chaotic Growth) roots each enemy it pulls in with Entangle and keeps it in rootedBodies. Its OnExit (run
    /// from EntityStateMachine.OnDestroy when the flower expires) removes Entangle from all of them in one foreach. An
    /// enemy that died and was destroyed while rooted stays in that list; RemoveBuff on it still runs SetBuffCount and, on
    /// a host, OnClientBuffsChanged, where EliteReworks2 2.1.1 (Overloading.cs:183, Celestine.cs:62) and
    /// ClassicItemsReturns 3.7.0 (HitList.cs:91) call GetComponent on the destroyed body after orig and throw. OnExit stops
    /// there: every enemy after it keeps Entangle (rooted until it dies) and the exit sound and effect are skipped.
    /// Run OnExit's loop in a prefix instead: skip bodies that are gone (nothing left to unroot), remove Entangle from each
    /// living one on its own so one failure can't skip the rest, and clear the list first so the game's own loop has
    /// nothing left to do. The game's OnExit then plays the exit sound and effect and finishes as usual.
    /// </summary>
    public static class FlowerRootFix
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        static FieldInfo rootedBodies, entangle;
        static MethodInfo removeBuff;
        static int skippedGone;
        static readonly Dictionary<string, int> failures = new Dictionary<string, int>();
        static readonly HashSet<string> errors = new HashSet<string>();
        internal static Func<object, bool> IsGone = UnityGone;   // swapped out by the test harness

        public static void Apply(Harmony h, Assembly ror2)
        {
            try
            {
                var flower = ror2?.GetType("EntityStates.Treebot.TreebotFlower.TreebotFlower2Projectile");
                var buffDef = ror2?.GetType("RoR2.BuffDef");
                var onExit = flower?.GetMethod("OnExit", Any, null, Type.EmptyTypes, null);
                rootedBodies = flower?.GetField("rootedBodies", Any);
                entangle = ror2?.GetType("RoR2.RoR2Content+Buffs")?.GetField("Entangle", Any);
                removeBuff = buffDef == null ? null
                    : ror2.GetType("RoR2.CharacterBody")?.GetMethod("RemoveBuff", Any, null, new[] { buffDef }, null);
                if (onExit == null || rootedBodies == null || entangle == null || removeBuff == null
                    || !typeof(System.Collections.IList).IsAssignableFrom(rootedBodies.FieldType))
                {
                    Patcher.Log.LogWarning("REX flower fix: expected game members not found, not applied");
                    return;
                }
                var original = PatchProcessor.ReadMethodBody(onExit);
                if (original == null || !LoopMatches(original))
                {
                    Patcher.Log.LogWarning("REX flower fix: unexpected IL in TreebotFlower2Projectile.OnExit (game updated?), left unchanged");
                    return;
                }
                h.Patch(onExit, prefix: new HarmonyMethod(typeof(FlowerRootFix).GetMethod(nameof(Prefix), BindingFlags.NonPublic | BindingFlags.Static)));
                Patcher.Log.LogInfo("REX flower: an expiring flower now unroots every enemy it caught, even when one of them is already gone");
            }
            catch (Exception e)
            {
                Patcher.Log.LogError("REX flower fix failed to apply: " + e);
            }
        }

        // The prefix redoes OnExit's loop, so it only takes over the loop it was written for (game 1.5.0): rootedBodies
        // read twice (null check, then the foreach) and set to null once, and between the foreach read and that store
        // nothing but the List enumerator calls and exactly one RemoveBuff(Entangle). Code after the loop (exit sound,
        // effect, base.OnExit) may change freely: the game still runs it. A changed loop is left to the game.
        internal static bool LoopMatches(IEnumerable<KeyValuePair<OpCode, object>> body)
        {
            var code = body.Where(ci => ci.Key != OpCodes.Nop).ToList();
            int reads = 0, clears = 0, removes = 0, loopStart = -1, loopEnd = -1;
            for (int i = 0; i < code.Count; i++)
            {
                if (!(code[i].Value is FieldInfo f) || f.Name != "rootedBodies") continue;
                if (code[i].Key == OpCodes.Ldfld) { reads++; loopStart = i; }
                else if (code[i].Key == OpCodes.Stfld && i > 0 && code[i - 1].Key == OpCodes.Ldnull) { clears++; loopEnd = i; }
                else return false;
            }
            if (reads != 2 || clears != 1 || loopStart < 0 || loopEnd < loopStart) return false;
            for (int i = loopStart + 1; i < loopEnd; i++)
            {
                var op = code[i].Key;
                if (op != OpCodes.Call && op != OpCodes.Callvirt && op != OpCodes.Calli && op != OpCodes.Newobj) continue;
                if (!(code[i].Value is MethodInfo m)) return false;
                if (m.Name == "RemoveBuff" && m.DeclaringType?.FullName == "RoR2.CharacterBody"
                    && code[i - 1].Key == OpCodes.Ldsfld && code[i - 1].Value is FieldInfo buff && buff.Name == "Entangle")
                {
                    removes++;
                    continue;
                }
                bool enumerator = (m.Name == "GetEnumerator" || m.Name == "get_Current" || m.Name == "MoveNext" || m.Name == "Dispose")
                    && (m.DeclaringType == typeof(IDisposable) || m.DeclaringType?.Namespace == "System.Collections.Generic");
                if (!enumerator) return false;
            }
            return removes == 1;
        }

        // Does OnExit's unroot loop, then lets the game's OnExit run (it finds the list cleared and skips its own loop).
        // Never throws: anything unexpected leaves the loop to the game, as before.
        static void Prefix(object __instance)
        {
            object[] bodies;
            object buff;
            try
            {
                var list = rootedBodies.GetValue(__instance) as System.Collections.IList;
                if (list == null || list.Count == 0) return;   // a client's flower (the list is server-only), or nothing caught
                buff = entangle.GetValue(null);
                bodies = new object[list.Count];
                list.CopyTo(bodies, 0);
                rootedBodies.SetValue(__instance, null);       // before unrooting, so no body ever loses Entangle twice
            }
            catch (Exception e)
            {
                Once("read", "REX flower fix: couldn't take over the unroot loop, leaving it to the game: " + e);
                return;
            }
            foreach (var body in bodies)
                Unroot(body, buff);
        }

        static void Unroot(object body, object buff)
        {
            try
            {
                if (IsGone(body))
                {
                    if (skippedGone++ == 0)
                        Patcher.Log.LogInfo("REX flower: skipped unrooting an enemy that was already gone (shown once)");
                    return;
                }
                removeBuff.Invoke(body, new[] { buff });   // RemoveBuff(BuffDef), as OnExit calls it; mods' RemoveBuff hooks still run
            }
            catch (Exception e)
            {
                var inner = e is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : e;
                var key = inner.GetType().FullName + " @ " + (inner.TargetSite?.DeclaringType?.FullName ?? "?") + "." + inner.TargetSite?.Name;
                failures.TryGetValue(key, out var n);
                failures[key] = n + 1;
                if (n < 3)
                    Patcher.Log.LogWarning($"REX flower: unrooting one enemy threw, the others were still unrooted (#{n + 1} of this error; first 3 shown): {inner}");
            }
        }

        static void Once(string key, string message)
        {
            if (errors.Add(key)) Patcher.Log.LogError(message + " (logged once)");
        }

        // A destroyed Unity object compares equal to null; kept out of line so the test harness (no Unity) can run Unroot.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static bool UnityGone(object body) => body == null || (body is UnityEngine.Object o && !o);
    }
}
