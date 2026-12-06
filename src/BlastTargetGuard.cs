// Game Guards: a blast whose target throws an error no longer goes off again every tick.
// Copied from CompatShield.cs (BlastTargetGuard) for the split (CompatShield issue #17). Keep the two copies in step until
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
    /// One target's exception used to end a whole blast. BlastAttack.HandleHits calls PerformDamageServer for each target with no try/catch, and
    /// DelayBlast.Detonate and ProjectileExplosion.Detonate destroy their object only after the blast returns. So a throw skipped the later targets and the
    /// Destroy, and the object detonated again next physics tick, hitting the earlier targets again, until the throw stopped: 549 of the 560 null errors on
    /// 2026-11-08 came from blasts, 159 of them inside 3 seconds. This catches the exception per target, so the blast finishes and its object goes away.
    /// It does not cure whatever was null. The target that failed loses the rest of that hit, and each new kind of failure gets one line naming the victim, the
    /// attacker and the throw site so the real cause can be found. An error outside target damage (the hit search, an effect, a hook on Fire) would still skip
    /// the Destroy, but none of the 549 did. Host only: blast damage runs on the server.
    /// Patched at the first run start, because Harmony.Patch on the load path can run a game type's static constructor (two launch crashes so far).
    /// </summary>
    public static class BlastTargetGuard
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        internal const int MaxKinds = 30;   // a kind is one victim, attacker, exception type and throw site
        internal const int MaxSites = 30;   // a site is one exception type and throw site, so a second bug still gets a line after one bug has filled the kinds
        const int StackFrames = 6;
        static int total, nextMilestone = 10;
        static readonly HashSet<string> kinds = new HashSet<string>(), sites = new HashSet<string>();
        static bool patched, describeFailed;
        static Harmony patcher;
        static Assembly game;
        static FieldInfo victimField, attackerField, inflictorField;
        static Type bodyType;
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
                ev.AddEventHandler(null, Delegate.CreateDelegate(ev.EventHandlerType, typeof(BlastTargetGuard).GetMethod(nameof(OnRunStart), BindingFlags.NonPublic | BindingFlags.Static)));
            }
            catch (Exception e)
            {
                Patcher.Log.LogWarning("Blast guard: can't watch run starts, not applied: " + e.Message);
            }
        }

        static void OnRunStart(object run)
        {
            if (patched) return;
            patched = true;
            try { PatchGuard(patcher, game.GetType("RoR2.BlastAttack")); }
            catch (Exception e) { Patcher.Log.LogWarning("Blast guard: can't patch BlastAttack, not applied: " + e.Message); }
        }

        internal static bool PatchGuard(Harmony h, Type blast)
        {
            var info = blast?.GetNestedType("BlastAttackDamageInfo", Any);
            var perform = info == null ? null : blast.GetMethod("PerformDamageServer", Any, null, new[] { info.MakeByRefType() }, null);
            if (perform == null || !perform.IsStatic || perform.ReturnType != typeof(void))
            {
                Patcher.Log.LogWarning("Blast guard: BlastAttack.PerformDamageServer(in BlastAttackDamageInfo) not found (game updated?), not applied");
                return false;
            }
            victimField = info.GetField("hitHealthComponent", Any);
            attackerField = info.GetField("attacker", Any);
            inflictorField = info.GetField("inflictor", Any);
            bodyType = blast.Assembly.GetType("RoR2.CharacterBody");
            h.Patch(perform, finalizer: new HarmonyMethod(typeof(BlastTargetGuard).GetMethod(nameof(Finalizer), BindingFlags.NonPublic | BindingFlags.Static)));
            Patcher.Log.LogInfo("Blast guard: one target's error no longer ends a blast, so a failed target can't make it detonate again every tick");
            return true;
        }

        // Returns Exception, not void, because only a returned null stops an exception, and stopping it is the whole fix. Never throws.
        // __args copies the hit info on every call: one small allocation next to the DamageInfo and hook work of the hit itself.
        static Exception Finalizer(Exception __exception, object[] __args)
        {
            if (__exception == null) return null;
            total++;
            try
            {
                Note(__exception, __args != null && __args.Length > 0 ? __args[0] : null);
            }
            catch (Exception e)
            {
                if (!describeFailed)
                {
                    describeFailed = true;
                    try { Patcher.Log.LogWarning("Blast guard: couldn't describe a failed hit (logged once): " + e); } catch { }
                }
            }
            return null;
        }

        static void Note(Exception ex, object info)
        {
            if (total >= nextMilestone)
            {
                nextMilestone *= 10;
                Patcher.Log.LogWarning($"Blast guard: {total} failed hits caught so far");
            }
            if (kinds.Count >= MaxKinds && sites.Count >= MaxSites) return;   // nothing left to log, so stop paying for the stack trace
            object victim = info == null ? null : victimField?.GetValue(info);
            object attacker = info == null ? null : attackerField?.GetValue(info);
            object inflictor = info == null ? null : inflictorField?.GetValue(info);
            var frames = (ex.StackTrace ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Take(StackFrames).ToArray();
            string victimName = Name(victim), attackerName = Name(attacker), kindName = ex.GetType().Name;
            string site = kindName + "|" + (frames.Length > 0 ? frames[0] : "no stack trace");
            bool newSite = sites.Count < MaxSites && sites.Add(site);
            bool newKind = kinds.Count < MaxKinds && kinds.Add(victimName + "|" + attackerName + "|" + site);
            if (!newSite && !newKind) return;
            object body = Alive(victim) ? Read(victim, "body") : null;
            object attackerBody = Alive(attacker) ? BodyOf(attacker) : null;
            Patcher.Log.LogWarning($"Blast guard: a hit failed and the blast carried on ({kindName}: {ex.Message}). " +
                $"Victim {victimName}: body {Has(victim, "body")}, inventory {Has(body, "inventory")}, master {Has(body, "master")}, " +
                $"shield {Num(victim, "shield")}/{Num(victim, "fullShield")}, barrier {Num(victim, "barrier")}, health {Num(victim, "health")}/{Num(victim, "fullHealth")}. " +
                $"Attacker {attackerName}: body {(Alive(attackerBody) ? "ok" : Alive(attacker) ? "null" : "unknown")}, inventory {Has(attackerBody, "inventory")}, input bank {Has(attackerBody, "inputBank")}. " +
                $"Inflictor {Name(inflictor)}. Failed hit {total} this session. " +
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
