// Game Guards: one error in a damage-over-time tick no longer loses the other attackers' damage.
// Copied from CompatShield.cs (DotTickGuard) for the split (CompatShield issue #17). Keep the two copies in step until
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
    /// DotController.EvaluateDotStacksForType deals one damage-over-time tick per attacker in a loop, and FixedUpdate stores the DoT's timer only after that returns. One attacker's
    /// damage throwing therefore ended the loop (later attackers lost their damage and the rented lists never went back to their pools) and skipped the timer store, so the same tick
    /// ran again every physics tick for as long as the error lasted. 933 of the 1,107 damage errors on 2026-11-08 were DoT ticks, 402 of them in one minute. Host only: DoTs tick on the server.
    /// The null itself isn't cured: this stops it repeating and names it in the log.
    /// </summary>
    public static class DotTickGuard
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        static bool patched;
        static Harmony patcher;
        static Assembly game;
        static Type dotIndexType;
        static string why;
        internal static readonly FailedHitLog Failures = new FailedHitLog("DoT guard", "tick");
        internal static int Total => Failures.Total;

        public static void Apply(Harmony h, Assembly ror2)
        {
            try
            {
                patcher = h;
                game = ror2;
                var ev = ror2.GetType("RoR2.Run")?.GetEvent("onRunStartGlobal", BindingFlags.Public | BindingFlags.Static);
                if (ev == null) throw new MissingMemberException("RoR2.Run.onRunStartGlobal not found");
                ev.AddEventHandler(null, Delegate.CreateDelegate(ev.EventHandlerType, typeof(DotTickGuard).GetMethod(nameof(OnRunStart), BindingFlags.NonPublic | BindingFlags.Static)));
            }
            catch (Exception e)
            {
                Patcher.Log.LogWarning("DoT guard: can't watch run starts, not applied: " + e.Message);
            }
        }

        static void OnRunStart(object run)
        {
            if (patched) return;
            patched = true;
            try { PatchGuard(patcher, game.GetType("RoR2.DotController")); }
            catch (Exception e) { Patcher.Log.LogWarning("DoT guard: can't patch DotController, not applied: " + e.Message); }
        }

        internal static bool PatchGuard(Harmony h, Type controller)
        {
            var index = controller?.GetNestedType("DotIndex", Any);
            var evaluate = index == null ? null : controller.GetMethod("EvaluateDotStacksForType", Any, null, new[] { index, typeof(float), typeof(int).MakeByRefType() }, null);
            if (evaluate == null || evaluate.IsStatic || evaluate.ReturnType != typeof(void))
            {
                Patcher.Log.LogWarning("DoT guard: DotController.EvaluateDotStacksForType(DotIndex, float, out int) not found (game updated?), not applied");
                return false;
            }
            dotIndexType = index;
            Failures.BodyType = controller.Assembly.GetType("RoR2.CharacterBody");
            why = "the transpiler did not run";
            h.Patch(evaluate, transpiler: new HarmonyMethod(typeof(DotTickGuard).GetMethod(nameof(Transpiler), BindingFlags.NonPublic | BindingFlags.Static)));
            if (why != null)
            {
                Patcher.Log.LogWarning($"DoT guard: {why} in DotController.EvaluateDotStacksForType (game updated?), not applied");
                return false;
            }
            Patcher.Log.LogInfo("DoT guard: one attacker's error no longer ends a damage-over-time tick, so a failing tick can't repeat every physics tick");
            return true;
        }

        // The catch goes around the one call that deals one attacker's damage, inside the loop. A Harmony finalizer can't do that: it runs after the loop has been abandoned.
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var code = instructions.ToList();
            why = FindRange(code.Select(c => HitShape.StepOf(c)).ToList(), out int start, out int end);
            if (why == null)
                why = CatchWrap.WrapRange(code, start, end, generator, typeof(Exception),
                    new[] { new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Ldarg_1), new CodeInstruction(code[start + 2].opcode, code[start + 2].operand) },   // the controller, the DoT type, then the damage info
                    typeof(DotTickGuard).GetMethod(nameof(Caught), BindingFlags.Public | BindingFlags.Static));
            return code;   // both checks run before anything changes, so a refusal leaves the method as it was
        }

        // Finds this.victimHealthComponent.TakeDamage(damageInfo). A try block has to open on an empty stack, so the stretch must start right after a finished statement: in the game's own
        // code that is the last field set on the damage info, and once R2API.Dot has hooked the method it is the jump that sends DoTs with their own damage code past this call.
        internal static string FindRange(IList<string> steps, out int start, out int end)
        {
            start = end = -1;
            int take = HitShape.Only(steps, "void:TakeDamage");
            if (take < 0) return "the damage call isn't the expected shape";
            if (take < 3 || steps[take - 1] != "local" || steps[take - 2] != "value:get_victimHealthComponent" || steps[take - 3] != "arg0") return "the TakeDamage arguments aren't the expected shape";
            int before = HitShape.Previous(steps, take - 4);
            if (before < 0 || (steps[before] != "store" && steps[before] != "jump")) return "the code before TakeDamage isn't the expected shape";
            if (take + 1 >= steps.Count) return "nothing after the damage call";
            start = take - 3;
            end = take;
            return null;
        }

        /// <summary>The catch block around one attacker's tick. Never throws.</summary>
        public static void Caught(Exception e, object controller, int dotIndex, object damageInfo)
        {
            Failures.Count();
            try
            {
                Failures.Note(e, FailedHitLog.Read(controller, "victimHealthComponent"), FailedHitLog.Read(damageInfo, "attacker"), FailedHitLog.Read(damageInfo, "inflictor"), $"DoT {DotName(dotIndex)}. ");
            }
            catch (Exception f)
            {
                Failures.CouldNotDescribe(f);
            }
        }

        static string DotName(int index)
        {
            if (dotIndexType == null) return index.ToString();
            object named = Enum.ToObject(dotIndexType, index);
            return Enum.IsDefined(dotIndexType, named) ? named.ToString() : index.ToString();
        }

        internal static void ResetForTest()
        {
            Failures.ResetForTest();
            patched = false;
        }
    }
}
