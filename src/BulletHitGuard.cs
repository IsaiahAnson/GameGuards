// Game Guards: a bullet error no longer makes an item fire again every tick.
// Copied from CompatShield.cs (BulletHitGuard) for the split (CompatShield issue #17). Keep the two copies in step until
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
    /// BulletAttack.DefaultHitCallbackImplementation lands a bullet's damage inside the code that fires the bullet, so one target's error ended the whole attack and went on up to whoever
    /// fired it. Tinker's Satchel's Motion Tracker fires on a timer it only stores after firing, so the error made it fire again every physics tick (138 errors in one minute on 2026-11-08).
    /// Host only, and only the host's own bullets: a client's bullet reaches the host through HandleBulletDamage, which this doesn't wrap (it has no timer to get stuck, and the 2026-11-08 log has none).
    /// The null itself isn't cured: this stops it repeating and names it in the log.
    /// </summary>
    public static class BulletHitGuard
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        static bool patched;
        static Harmony patcher;
        static Assembly game;
        static string why;
        internal static readonly FailedHitLog Failures = new FailedHitLog("Bullet guard", "bullet");
        internal static int Total => Failures.Total;

        public static void Apply(Harmony h, Assembly ror2)
        {
            try
            {
                patcher = h;
                game = ror2;
                var ev = ror2.GetType("RoR2.Run")?.GetEvent("onRunStartGlobal", BindingFlags.Public | BindingFlags.Static);
                if (ev == null) throw new MissingMemberException("RoR2.Run.onRunStartGlobal not found");
                ev.AddEventHandler(null, Delegate.CreateDelegate(ev.EventHandlerType, typeof(BulletHitGuard).GetMethod(nameof(OnRunStart), BindingFlags.NonPublic | BindingFlags.Static)));
            }
            catch (Exception e)
            {
                Patcher.Log.LogWarning("Bullet guard: can't watch run starts, not applied: " + e.Message);
            }
        }

        static void OnRunStart(object run)
        {
            if (patched) return;
            patched = true;
            try { PatchGuard(patcher, game.GetType("RoR2.BulletAttack")); }
            catch (Exception e) { Patcher.Log.LogWarning("Bullet guard: can't patch BulletAttack, not applied: " + e.Message); }
        }

        internal static bool PatchGuard(Harmony h, Type bullet)
        {
            var hit = bullet?.GetNestedType("BulletHit", Any);
            var callback = hit == null ? null : bullet.GetMethod("DefaultHitCallbackImplementation", Any, null, new[] { bullet, hit.MakeByRefType() }, null);
            if (callback == null || !callback.IsStatic || callback.ReturnType != typeof(bool))
            {
                Patcher.Log.LogWarning("Bullet guard: BulletAttack.DefaultHitCallbackImplementation(BulletAttack, ref BulletHit) not found (game updated?), not applied");
                return false;
            }
            Failures.BodyType = bullet.Assembly.GetType("RoR2.CharacterBody");
            why = "the transpiler did not run";
            h.Patch(callback, transpiler: new HarmonyMethod(typeof(BulletHitGuard).GetMethod(nameof(Transpiler), BindingFlags.NonPublic | BindingFlags.Static)));
            if (why != null)
            {
                Patcher.Log.LogWarning($"Bullet guard: {why} in BulletAttack.DefaultHitCallbackImplementation (game updated?), not applied");
                return false;
            }
            Patcher.Log.LogInfo("Bullet guard: one target's error no longer ends a bullet, so an item that fires on a timer can't fire again every physics tick");
            return true;
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var code = instructions.ToList();
            why = FindRange(code.Select(c => HitShape.StepOf(c)).ToList(), out int start, out int end);
            if (why == null)
                why = CatchWrap.WrapRange(code, start, end, generator, typeof(Exception),
                    new[] { new CodeInstruction(code[start].opcode, code[start].operand), new CodeInstruction(code[start + 1].opcode, code[start + 1].operand) },   // the target, then the damage info
                    typeof(BulletHitGuard).GetMethod(nameof(Caught), BindingFlags.Public | BindingFlags.Static));
            return code;   // both checks run before anything changes, so a refusal leaves the method as it was
        }

        // Finds health.TakeDamage(info) through OnHitEnemy(...). OnHitAll comes after a jump target, so it can't share the try block. The stretch must start right after the jump
        // that skips it for a bullet that hit nothing it can damage, because a try block has to open on an empty stack.
        internal static string FindRange(IList<string> steps, out int start, out int end)
        {
            start = end = -1;
            int take = HitShape.Only(steps, "void:TakeDamage"), enemy = HitShape.Only(steps, "void:OnHitEnemy");
            if (take < 0 || enemy < take) return "the damage calls aren't the expected shape";
            if (take < 3 || steps[take - 1] != "local" || steps[take - 2] != "local") return "the TakeDamage arguments aren't the expected shape";
            int before = HitShape.Previous(steps, take - 3);
            if (before < 0 || steps[before] != "jump") return "the code before TakeDamage isn't the expected shape";
            for (int i = take - 2; i <= enemy; i++) if (steps[i] == "jump") return "a jump in the middle of the damage calls";
            if (enemy + 1 >= steps.Count) return "nothing after the damage calls";
            start = take - 2;
            end = enemy;
            return null;
        }

        /// <summary>The catch block around one target's bullet damage. Never throws.</summary>
        public static void Caught(Exception e, object victim, object damageInfo)
        {
            Failures.Count();
            try
            {
                Failures.Note(e, victim, FailedHitLog.Read(damageInfo, "attacker"), FailedHitLog.Read(damageInfo, "inflictor"), "");
            }
            catch (Exception f)
            {
                Failures.CouldNotDescribe(f);
            }
        }

        internal static void ResetForTest()
        {
            Failures.ResetForTest();
            patched = false;
        }
    }
}
