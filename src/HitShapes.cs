// Game Guards: shared helpers for the per-target hit guards.
// Copied from CompatShield.cs (HitShape) for the split (CompatShield issue #17). Keep the two copies in step until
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
    /// What DotTickGuard and BulletHitGuard look for in the game's code. One word per instruction, so the harness can run the same check over the real game DLL, which it can't JIT.
    /// </summary>
    internal static class HitShape
    {
        internal static string StepOf(CodeInstruction ci)
        {
            var m = ci.operand as MethodInfo;
            return StepOf(ci.opcode.Name, ci.opcode.FlowControl.ToString(), m?.Name, m != null && m.ReturnType == typeof(void));
        }

        internal static string StepOf(string opcode, string flow, string called, bool returnsVoid)
        {
            if (flow == "Branch" || flow == "Cond_Branch" || flow == "Return" || flow == "Throw") return "jump";
            if (opcode == "nop") return "nop";
            if (opcode == "ldarg.0") return "arg0";
            if (opcode == "stfld") return "store";
            if (opcode == "ldloc" || opcode.StartsWith("ldloc.")) return "local";
            if ((opcode == "call" || opcode == "callvirt") && called != null) return (returnsVoid ? "void:" : "value:") + called;
            return "other";
        }

        /// <summary>The index of the only step with this name, or -1 if it is missing or repeated.</summary>
        internal static int Only(IList<string> steps, string name)
        {
            int first = steps.IndexOf(name);
            return first >= 0 && steps.Count(s => s == name) == 1 ? first : -1;
        }

        /// <summary>The nearest step at or before this index that isn't a nop, or -1.</summary>
        internal static int Previous(IList<string> steps, int index)
        {
            while (index >= 0 && steps[index] == "nop") index--;
            return index;
        }
    }

    /// <summary>
    /// The count and the log lines DotTickGuard and BulletHitGuard share: one line per new kind of failure, naming the victim, the attacker and where it was thrown.
    /// </summary>
    internal sealed class FailedHitLog
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        internal const int MaxKinds = 30;   // a kind is one victim, attacker, inflictor, exception type and throw site
        internal const int MaxSites = 30;   // a site is one exception type and throw site, so a second bug still gets a line after one bug has filled the kinds
        const int StackFrames = 6;
        readonly string label, carriedOn;
        readonly HashSet<string> kinds = new HashSet<string>(), sites = new HashSet<string>();
        int total, nextMilestone = 10;
        bool describeFailed;
        internal Type BodyType;
        internal int Total => total;

        // Swappable, because the harness has no Unity objects to read.
        internal static Func<object, bool> Alive = o => o is UnityEngine.Object u ? u != null : o != null;
        internal static Func<object, string> NameOf = o => (o as UnityEngine.Object)?.name ?? o?.ToString();
        internal static Func<object, Type, object> BodyOf = (attacker, bodyType) => attacker is GameObject g && g != null && bodyType != null ? g.GetComponent(bodyType) : null;

        internal FailedHitLog(string label, string carriedOn)
        {
            this.label = label;
            this.carriedOn = carriedOn;
        }

        internal void Count() => total++;

        internal void CouldNotDescribe(Exception f)
        {
            if (describeFailed) return;
            describeFailed = true;
            try { Patcher.Log.LogWarning($"{label}: couldn't describe a failed hit (logged once): " + f); } catch { }
        }

        internal void Note(Exception ex, object victim, object attacker, object inflictor, string detail)
        {
            if (total >= nextMilestone)
            {
                nextMilestone *= 10;
                Patcher.Log.LogWarning($"{label}: {total} failed hits caught so far");
            }
            if (kinds.Count >= MaxKinds && sites.Count >= MaxSites) return;   // both limits full, so nothing more can be logged. Until then every failed hit still formats its stack trace, because its top frame is how a new site is told apart
            var frames = (ex.StackTrace ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Take(StackFrames).ToArray();
            string victimName = Name(victim), attackerName = Name(attacker), inflictorName = Name(inflictor), kindName = ex.GetType().Name;
            string site = kindName + "|" + (frames.Length > 0 ? frames[0] : "no stack trace");
            bool newSite = sites.Count < MaxSites && sites.Add(site);
            bool newKind = kinds.Count < MaxKinds && kinds.Add(victimName + "|" + attackerName + "|" + inflictorName + "|" + site);
            if (!newSite && !newKind) return;
            object body = Alive(victim) ? Read(victim, "body") : null;
            object attackerBody = Alive(attacker) ? BodyOf(attacker, BodyType) : null;
            Patcher.Log.LogWarning($"{label}: a hit failed and the {carriedOn} carried on ({kindName}: {ex.Message}). " +
                $"Victim {victimName}: body {Has(victim, "body")}, inventory {Has(body, "inventory")}, master {Has(body, "master")}, " +
                $"shield {Num(victim, "shield")}/{Num(victim, "fullShield")}, barrier {Num(victim, "barrier")}, health {Num(victim, "health")}/{Num(victim, "fullHealth")}. " +
                $"Attacker {attackerName}: body {(Alive(attackerBody) ? "ok" : Alive(attacker) ? "null" : "unknown")}, inventory {Has(attackerBody, "inventory")}, input bank {Has(attackerBody, "inputBank")}. " +
                $"Inflictor {inflictorName}. {detail}Failed hit {total} this session. " +
                (newKind && kinds.Count == MaxKinds ? $"That is {MaxKinds} kinds, so from here only a new throw site gets a line; the count carries on. " : "") +
                (newSite && sites.Count == MaxSites ? $"That is {MaxSites} throw sites, the last new one logged. " : "") +
                "Thrown at: " + (frames.Length > 0 ? string.Join(" | ", frames) : "no stack trace"));
        }

        static string Name(object o) => o == null ? "none" : Alive(o) ? NameOf(o) : "destroyed";

        // A field or a property by name; null when the owner or the member is missing.
        internal static object Read(object owner, string member)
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

        internal void ResetForTest()
        {
            total = 0;
            nextMilestone = 10;
            kinds.Clear();
            sites.Clear();
            describeFailed = false;
        }
    }
}
