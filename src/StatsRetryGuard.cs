// Game Guards: a failed stat update backs off instead of retrying every tick.
// Copied from CompatShield.cs (StatsRetryGuard) for the split (CompatShield issue #17). Keep the two copies in step until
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
    /// A throw inside CharacterBody.RecalculateStats used to repeat every physics tick. The game clears statsDirty as the very last step of that method and
    /// CharacterBody.FixedUpdate calls it again whenever the flag is set, so one persistent null reran the whole method and threw again 60 times a second
    /// (1,293 errors on 2026-11-08, 69 fps down to 32 with no monsters alive). From the second failure in a row this clears the flag and sets it again after a
    /// growing wait, so a body that keeps failing costs a few calls a minute. The first failure keeps the next-tick retry, so a one-tick glitch heals as it always did.
    /// The finalizer returns void on purpose: the exception carries on exactly as before and keeps its stack trace. Swallowing it would let On. hooks that run
    /// after orig act on half-computed stats, and a bonus added to a stat the method never reached would stack on every retry.
    /// It does not cure whatever was null. Each new kind of failure logs one line naming the body, the throw site, which parts of the body are null and its items
    /// and buffs, so the real cause can be found. Every PC: each game runs this for its own copy of every body, so a PC with the guard protects only itself.
    /// An error thrown by an On. hook before it calls orig never reaches this finalizer, so that kind still repeats. All 1,293 were inside the method.
    /// Patched at the first run start, because Harmony.Patch on the load path can run a game type static constructor (two launch crashes so far).
    /// </summary>
    public static class StatsRetryGuard
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        internal const int MaxKinds = 30;   // a kind is one body name, exception type and throw site
        internal const int MaxSites = 30;   // a site is one exception type and throw site, so a second bug still gets a line after one bug has filled the kinds
        internal const int MaxListed = 60;  // items or buffs named on one line
        internal const double FirstWaitSeconds = 0.25, LongestWaitSeconds = 8;
        const int StackFrames = 6;
        static readonly string[] Parts = { "inventory", "master", "healthComponent", "skillLocator", "equipmentSlot", "characterMotor", "inputBank", "modelLocator", "teamComponent" };
        static readonly string[] StockSkills = { "primary", "secondary", "utility", "special" };

        sealed class Entry { public int failures; public bool waiting; public double dueAt; }
        static readonly Dictionary<object, Entry> failing = new Dictionary<object, Entry>();
        static readonly List<object> due = new List<object>();
        static readonly HashSet<string> kinds = new HashSet<string>(), sites = new HashSet<string>();
        static int total, early, nextMilestone = 10;
        static bool patched, complained;
        static Harmony patcher;
        static Assembly game;
        static FieldInfo dirtyField;
        static MethodInfo itemDefLookup, buffDefLookup;
        internal static int Total => total;
        internal static int Early => early;
        internal static int Failing => failing.Count;

        // Swappable, because the harness has no Unity objects or game catalogs to read.
        internal static Func<object, bool> Alive = o => o is UnityEngine.Object u ? u != null : o != null;
        internal static Func<object, string> NameOf = o => (o as UnityEngine.Object)?.name ?? o?.ToString();
        internal static Func<object, string> ItemName = i => CatalogName(itemDefLookup, i);
        internal static Func<object, string> BuffName = b => CatalogName(buffDefLookup, b);
        internal static Func<double> Clock = () => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;

        public static void Apply(Harmony h, Assembly ror2)
        {
            try
            {
                patcher = h;
                game = ror2;
                var ev = ror2.GetType("RoR2.Run")?.GetEvent("onRunStartGlobal", BindingFlags.Public | BindingFlags.Static);
                if (ev == null) throw new MissingMemberException("RoR2.Run.onRunStartGlobal not found");
                ev.AddEventHandler(null, Delegate.CreateDelegate(ev.EventHandlerType, typeof(StatsRetryGuard).GetMethod(nameof(OnRunStart), BindingFlags.NonPublic | BindingFlags.Static)));
            }
            catch (Exception e)
            {
                Patcher.Log.LogWarning("Stats guard: cannot watch run starts, not applied: " + e.Message);
            }
        }

        static void OnRunStart(object run)
        {
            if (patched) return;
            patched = true;
            try
            {
                const BindingFlags publicStatic = BindingFlags.Public | BindingFlags.Static;
                itemDefLookup = game.GetType("RoR2.ItemCatalog")?.GetMethods(publicStatic).FirstOrDefault(m => m.Name == "GetItemDef" && m.GetParameters().Length == 1);
                buffDefLookup = game.GetType("RoR2.BuffCatalog")?.GetMethods(publicStatic).FirstOrDefault(m => m.Name == "GetBuffDef" && m.GetParameters().Length == 1);
                PatchGuard(patcher, game.GetType("RoR2.CharacterBody"), game.GetType("RoR2.RoR2Application")?.GetEvent("onFixedUpdate", publicStatic));
            }
            catch (Exception e) { Patcher.Log.LogWarning("Stats guard: cannot patch CharacterBody, not applied: " + e.Message); }
        }

        internal static bool PatchGuard(Harmony h, Type body, EventInfo tick)
        {
            var recalc = body?.GetMethod("RecalculateStats", Any, null, Type.EmptyTypes, null);
            var dirty = body?.GetField("statsDirty", Any);
            if (recalc == null || recalc.IsStatic || recalc.ReturnType != typeof(void) || dirty == null || dirty.IsStatic || dirty.FieldType != typeof(bool))
            {
                Patcher.Log.LogWarning("Stats guard: CharacterBody.RecalculateStats or statsDirty is not the expected shape (game updated?), not applied");
                return false;
            }
            if (tick == null || tick.EventHandlerType != typeof(Action))
            {
                Patcher.Log.LogWarning("Stats guard: RoR2Application.onFixedUpdate not found (game updated?), so a waiting body would never retry, not applied");
                return false;
            }
            dirtyField = dirty;
            // The tick first: a patch without its tick would clear flags that nothing ever sets again, a tick without its patch has nothing to do.
            tick.AddEventHandler(null, new Action(Tick));
            h.Patch(recalc, finalizer: new HarmonyMethod(typeof(StatsRetryGuard).GetMethod(nameof(Finalizer), BindingFlags.NonPublic | BindingFlags.Static)));
            Patcher.Log.LogInfo($"Stats guard: a character whose stat update keeps failing now waits {FirstWaitSeconds} to {LongestWaitSeconds} seconds between tries instead of repeating it every physics tick");
            return true;
        }

        // Returns void on purpose: only a void finalizer leaves the exception and its stack trace alone. Never throws.
        static void Finalizer(object __instance, Exception __exception)
        {
            if (__exception == null)
            {
                if (failing.Count != 0) failing.Remove(__instance);
                return;
            }
            total++;
            try { Throttle(__instance); }
            catch (Exception e) { Complain("could not hold back a failing body", e); }
            try { Note(__exception, __instance); }
            catch (Exception e) { Complain("could not describe a failed stat update", e); }
        }

        static void Throttle(object body)
        {
            if (!failing.TryGetValue(body, out var entry)) failing[body] = entry = new Entry();
            entry.failures++;
            if (entry.failures < 2) return;   // a one-tick glitch still retries on the very next tick, as the game always did
            if (!entry.waiting && !(bool)dirtyField.GetValue(body)) return;   // the flag was already clear, so the game would not have retried this one and neither should the guard
            double now = Clock();
            if (entry.waiting && now < entry.dueAt) early++;   // something else marked the stats dirty during the wait, so this one was not a retry of ours
            dirtyField.SetValue(body, false);
            entry.waiting = true;
            entry.dueAt = now + WaitFor(entry.failures);
        }

        // Failure 2 waits 0.25 seconds, failure 3 waits 0.5, and so on up to the longest wait.
        internal static double WaitFor(int failures) => Math.Min(FirstWaitSeconds * (1L << Math.Min(failures - 2, 16)), LongestWaitSeconds);

        // Runs every physics tick, and almost always returns at the first line. Sets the flag directly because MarkAllStatsDirty is a method mods hook.
        static void Tick()
        {
            if (failing.Count == 0) return;
            try
            {
                double now = Clock();
                due.Clear();
                foreach (var pair in failing)
                    if (!Alive(pair.Key) || (pair.Value.waiting && now >= pair.Value.dueAt)) due.Add(pair.Key);
                foreach (var body in due)
                {
                    if (!Alive(body)) { failing.Remove(body); continue; }
                    failing[body].waiting = false;
                    dirtyField.SetValue(body, true);
                }
                due.Clear();
            }
            catch (Exception e) { Complain("could not run the retry tick", e); }
        }

        static void Note(Exception ex, object body)
        {
            if (total >= nextMilestone)
            {
                nextMilestone *= 10;
                Patcher.Log.LogWarning($"Stats guard: {total} failed stat updates so far, {failing.Count} bodies failing now, {early} of the failures came early because something marked the stats dirty during the wait");
            }
            if (kinds.Count >= MaxKinds && sites.Count >= MaxSites) return;   // nothing left to log, so stop paying for the stack trace
            var frames = (ex.StackTrace ?? "").Split((char)10).Select(l => l.Trim()).Where(l => l.Length > 0).Take(StackFrames).ToArray();
            string bodyName = Name(body), kindName = ex.GetType().Name;
            string site = kindName + "|" + (frames.Length > 0 ? frames[0] : "no stack trace");
            bool newSite = sites.Count < MaxSites && sites.Add(site);
            bool newKind = kinds.Count < MaxKinds && kinds.Add(bodyName + "|" + site);
            if (!newSite && !newKind) return;
            object skills = Safe(() => Read(body, "skillLocator"));
            int inRow = failing.TryGetValue(body, out var entry) ? entry.failures : 1;
            Patcher.Log.LogWarning($"Stats guard: a stat update failed on {bodyName} ({kindName}: {ex.Message}). " +
                $"Failure {inRow} in a row for this body, {total} this session. " +
                "Parts: " + string.Join(", ", Parts.Select(p => p + " " + Has(body, p))) + ". " +
                "Stock skills: " + string.Join(", ", StockSkills.Select(p => p + " " + Has(skills, p + "BonusStockSkill"))) + ". " +
                $"Level {Num(body, "level")}, player controlled {Text(body, "isPlayerControlled")}. " +
                $"Items: {Listing(() => Items(body))}. Buffs: {Listing(() => Buffs(body))}. " +
                (newKind && kinds.Count == MaxKinds ? $"That is {MaxKinds} kinds, so from here only a new throw site gets a line; the count carries on. " : "") +
                (newSite && sites.Count == MaxSites ? $"That is {MaxSites} throw sites, the last new one logged. " : "") +
                "Thrown at: " + (frames.Length > 0 ? string.Join(" | ", frames) : "no stack trace"));
        }

        static string Items(object body)
        {
            var order = Read(Read(body, "inventory"), "itemAcquisitionOrder") as System.Collections.IEnumerable;
            return order == null ? "unknown" : Named(order.Cast<object>(), ItemName);
        }

        static string Buffs(object body)
        {
            var list = Read(body, "activeBuffsList") as Array;
            if (list == null || !(Read(body, "activeBuffsListCount") is int count)) return "unknown";
            return Named(list.Cast<object>().Take(Math.Min(count, list.Length)), BuffName);
        }

        static string Named(IEnumerable<object> entries, Func<object, string> name)
        {
            var all = entries.ToList();
            if (all.Count == 0) return "none";
            return string.Join(", ", all.Take(MaxListed).Select(name)) + (all.Count > MaxListed ? $" and {all.Count - MaxListed} more" : "");
        }

        static string CatalogName(MethodInfo lookup, object index)
        {
            if (lookup == null) return index.ToString();
            return (lookup.Invoke(null, new[] { index }) as UnityEngine.Object)?.name ?? index.ToString();
        }

        static string Listing(Func<string> read) { try { return read(); } catch { return "unreadable"; } }
        static object Safe(Func<object> read) { try { return read(); } catch { return null; } }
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

        static string Text(object owner, string member)
        {
            try { return Read(owner, member)?.ToString() ?? "unknown"; }
            catch { return "unknown"; }
        }

        static void Complain(string what, Exception e)
        {
            if (complained) return;
            complained = true;
            try { Patcher.Log.LogWarning("Stats guard: " + what + " (logged once): " + e); } catch { }
        }

        internal static void ResetForTest()
        {
            total = early = 0;
            nextMilestone = 10;
            failing.Clear();
            due.Clear();
            kinds.Clear();
            sites.Clear();
            patched = complained = false;
        }
    }
}
