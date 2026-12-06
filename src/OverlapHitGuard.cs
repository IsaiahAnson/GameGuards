// Game Guards: a damage zone that hits an error keeps its timer and still expires.
// Copied from CompatShield.cs (OverlapHitGuard) for the split (CompatShield issue #17). Keep the two copies in step until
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
    /// Melee swings and ground damage zones both land their hits through OverlapAttack. OverlapAttack.Fire clears its hit list only after the damage is dealt, and
    /// ProjectileDotZone.FixedUpdate takes the interval off its stopwatch and checks its lifetime only after Fire returns. So a throw from one target's damage skipped the later
    /// targets, left the list full, and made the zone fire again on the next physics tick, hitting the earlier targets again, and it could not expire while the throw lasted:
    /// 228 null errors in 4 seconds on 2026-11-08, all from zones. One more error at that throw site came through a damage-over-time tick, which does not pass through here. This catches the exception around one target's damage, so the attack finishes.
    /// It does not cure whatever was null. The target that failed loses the rest of that hit, and each new kind of failure gets one line naming the victim, the attacker, the
    /// inflictor and the throw site so the real cause can be found. An error outside target damage (the hit search, an effect, a hook on Fire) would still repeat, but none of
    /// the 228 did. Host only: hits are dealt on the server.
    /// Patched at the first run start, because Harmony.Patch on the load path can run a game type's static constructor (two launch crashes so far).
    /// </summary>
    public static class OverlapHitGuard
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        internal const int MaxKinds = 30;   // a kind is one victim, attacker, inflictor, exception type and throw site
        internal const int MaxSites = 30;   // a site is one exception type and throw site, so a second bug still gets a line after one bug has filled the kinds
        const int StackFrames = 6;
        static int total, nextMilestone = 10;
        static readonly HashSet<string> kinds = new HashSet<string>(), sites = new HashSet<string>();
        static bool patched, describeFailed;
        static Harmony patcher;
        static Assembly game;
        static FieldInfo attackerField, inflictorField;
        static Type bodyType;
        static string why;
        internal static int Total => total;

        // Swappable, because the harness has no Unity objects to read.
        internal static Func<object, bool> Alive = o => o is UnityEngine.Object u ? u != null : o != null;
        internal static Func<object, string> NameOf = o => (o as UnityEngine.Object)?.name ?? o?.ToString();
        internal static Func<object, object> BodyOf = attacker => attacker is GameObject g && g != null && bodyType != null ? g.GetComponent(bodyType) : null;

        public static void Apply(Harmony h, Assembly ror2)
        {
            try
            {
                patcher = h;
                game = ror2;
                var ev = ror2.GetType("RoR2.Run")?.GetEvent("onRunStartGlobal", BindingFlags.Public | BindingFlags.Static);
                if (ev == null) throw new MissingMemberException("RoR2.Run.onRunStartGlobal not found");
                ev.AddEventHandler(null, Delegate.CreateDelegate(ev.EventHandlerType, typeof(OverlapHitGuard).GetMethod(nameof(OnRunStart), BindingFlags.NonPublic | BindingFlags.Static)));
            }
            catch (Exception e)
            {
                Patcher.Log.LogWarning("Overlap guard: can't watch run starts, not applied: " + e.Message);
            }
        }

        static void OnRunStart(object run)
        {
            if (patched) return;
            patched = true;
            try { PatchGuard(patcher, game.GetType("RoR2.OverlapAttack")); }
            catch (Exception e) { Patcher.Log.LogWarning("Overlap guard: can't patch OverlapAttack, not applied: " + e.Message); }
        }

        internal static bool PatchGuard(Harmony h, Type overlap)
        {
            var message = overlap?.GetNestedType("OverlapAttackMessage", Any);
            var info = overlap?.GetNestedType("OverlapInfo", Any);
            var perform = message == null || info == null ? null : overlap.GetMethod("PerformDamageServer", Any, null, new[] { message, typeof(List<>).MakeGenericType(info) }, null);
            if (perform == null || !perform.IsStatic || perform.ReturnType != typeof(void))
            {
                Patcher.Log.LogWarning("Overlap guard: OverlapAttack.PerformDamageServer(OverlapAttackMessage, List<OverlapInfo>) not found (game updated?), not applied");
                return false;
            }
            attackerField = message.GetField("attacker", Any);
            inflictorField = message.GetField("inflictor", Any);
            bodyType = overlap.Assembly.GetType("RoR2.CharacterBody");
            why = "the transpiler did not run";
            h.Patch(perform, transpiler: new HarmonyMethod(typeof(OverlapHitGuard).GetMethod(nameof(Transpiler), BindingFlags.NonPublic | BindingFlags.Static)));
            if (why != null)
            {
                Patcher.Log.LogWarning($"Overlap guard: {why} in OverlapAttack.PerformDamageServer (game updated?), not applied");
                return false;
            }
            Patcher.Log.LogInfo("Overlap guard: one target's error no longer ends a melee hit or a damage zone tick, so a failed target can't make a zone fire again every tick");
            return true;
        }

        // The catch goes around only the three calls that deal one target's damage, inside the loop, so the later targets still get theirs. A Harmony finalizer can't do that:
        // it runs after the loop has already been abandoned.
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var code = instructions.ToList();
            why = FindRange(code.Select(StepOf).ToList(), out int start, out int end);
            if (why == null)
                why = CatchWrap.WrapRange(code, start, end, generator, typeof(Exception),
                    new[] { new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(code[start].opcode, code[start].operand) },   // the attack, then the target
                    typeof(OverlapHitGuard).GetMethod(nameof(Caught), BindingFlags.Public | BindingFlags.Static));
            return code;   // both checks run before anything changes, so a refusal leaves the method as it was
        }

        static string StepOf(CodeInstruction ci)
        {
            var m = ci.operand as MethodInfo;
            return StepOf(ci.opcode.Name, ci.opcode.FlowControl.ToString(), m?.Name, m != null && m.ReturnType == typeof(void));
        }

        // One word per instruction, so the harness can run the same shape check over the real game DLL, which it can't JIT.
        internal static string StepOf(string opcode, string flow, string called, bool returnsVoid)
        {
            if (flow == "Branch" || flow == "Cond_Branch" || flow == "Return" || flow == "Throw") return "jump";
            if (opcode == "nop") return "nop";
            if (opcode == "ldloc" || opcode.StartsWith("ldloc.")) return "local";
            if ((opcode == "call" || opcode == "callvirt") && called != null) return (returnsVoid ? "void:" : "value:") + called;
            return "other";
        }

        // Finds health.TakeDamage(info) through OnHitAll(...). Each call must appear exactly once and in that order, and the stretch must start right after a finished statement,
        // because a try block has to open on an empty stack. Returns why not, or null.
        internal static string FindRange(IList<string> steps, out int start, out int end)
        {
            start = end = -1;
            int Only(string name) { int first = steps.IndexOf(name); return first >= 0 && steps.Count(s => s == name) == 1 ? first : -1; }
            int take = Only("void:TakeDamage"), enemy = Only("void:OnHitEnemy"), all = Only("void:OnHitAll");
            if (take < 0 || enemy < take || all < enemy) return "the damage calls aren't the expected shape";
            if (take < 3 || steps[take - 1] != "local" || steps[take - 2] != "local") return "the TakeDamage arguments aren't the expected shape";
            int before = take - 3;
            while (before >= 0 && steps[before] == "nop") before--;
            if (before < 0 || !steps[before].StartsWith("void:")) return "the code before TakeDamage isn't the expected shape";
            for (int i = take - 2; i <= all; i++) if (steps[i] == "jump") return "a jump in the middle of the damage calls";
            if (all + 1 >= steps.Count) return "nothing after the damage calls";
            start = take - 2;
            end = all;
            return null;
        }

        /// <summary>The catch block around one target's damage. Never throws.</summary>
        public static void Caught(Exception e, object attackData, object victim)
        {
            total++;
            try
            {
                Note(e, attackData, victim);
            }
            catch (Exception f)
            {
                if (!describeFailed)
                {
                    describeFailed = true;
                    try { Patcher.Log.LogWarning("Overlap guard: couldn't describe a failed hit (logged once): " + f); } catch { }
                }
            }
        }

        static void Note(Exception ex, object attackData, object victim)
        {
            if (total >= nextMilestone)
            {
                nextMilestone *= 10;
                Patcher.Log.LogWarning($"Overlap guard: {total} failed hits caught so far");
            }
            if (kinds.Count >= MaxKinds && sites.Count >= MaxSites) return;   // both limits full, so nothing more can be logged. Until then every failed hit still formats its stack trace, because its top frame is how a new site is told apart
            object attacker = attackData == null ? null : attackerField?.GetValue(attackData);
            object inflictor = attackData == null ? null : inflictorField?.GetValue(attackData);
            var frames = (ex.StackTrace ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Take(StackFrames).ToArray();
            string victimName = Name(victim), attackerName = Name(attacker), inflictorName = Name(inflictor), kindName = ex.GetType().Name;
            string site = kindName + "|" + (frames.Length > 0 ? frames[0] : "no stack trace");
            bool newSite = sites.Count < MaxSites && sites.Add(site);
            bool newKind = kinds.Count < MaxKinds && kinds.Add(victimName + "|" + attackerName + "|" + inflictorName + "|" + site);
            if (!newSite && !newKind) return;
            object body = Alive(victim) ? Read(victim, "body") : null;
            object attackerBody = Alive(attacker) ? BodyOf(attacker) : null;
            Patcher.Log.LogWarning($"Overlap guard: a hit failed and the attack carried on ({kindName}: {ex.Message}). " +
                $"Victim {victimName}: body {Has(victim, "body")}, inventory {Has(body, "inventory")}, master {Has(body, "master")}, " +
                $"shield {Num(victim, "shield")}/{Num(victim, "fullShield")}, barrier {Num(victim, "barrier")}, health {Num(victim, "health")}/{Num(victim, "fullHealth")}. " +
                $"Attacker {attackerName}: body {(Alive(attackerBody) ? "ok" : Alive(attacker) ? "null" : "unknown")}, inventory {Has(attackerBody, "inventory")}, input bank {Has(attackerBody, "inputBank")}. " +
                $"Inflictor {inflictorName}. Failed hit {total} this session. " +
                (newKind && kinds.Count == MaxKinds ? $"That is {MaxKinds} kinds, so from here only a new throw site gets a line; the count carries on. " : "") +
                (newSite && sites.Count == MaxSites ? $"That is {MaxSites} throw sites, the last new one logged. " : "") +
                "Thrown at: " + (frames.Length > 0 ? string.Join(" | ", frames) : "no stack trace"));
        }

        static string Name(object o) => o == null ? "none" : Alive(o) ? NameOf(o) : "destroyed";

        // A field or a property by name; null when the owner or the member is missing.
        static object Read(object owner, string member)
        {
            if (!Alive(owner)) return null;
            var t = owner.GetType();
            var f = t.GetField(member, Any);
            return f != null ? f.GetValue(owner) : t.GetProperty(member, Any)?.GetValue(owner, null);
        }

        static string Has(object owner, string member)
        {
            if (!Alive(owner)) return "unknown";
            try { return Alive(Read(owner, member)) ? "ok" : "null"; }
            catch { return "unreadable"; }
        }

        static string Num(object owner, string member)
        {
            try { return Read(owner, member) is float f ? f.ToString("0.#") : "unknown"; }
            catch { return "unknown"; }
        }

        internal static void ResetForTest()
        {
            total = 0;
            nextMilestone = 10;
            kinds.Clear();
            sites.Clear();
            patched = describeFailed = false;
        }
    }
}
