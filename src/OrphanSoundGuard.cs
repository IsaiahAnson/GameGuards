// Game Guards: a looping sound stops with its object instead of playing on (CompatShield's SoundTracer, guard part used).
// Copied from CompatShield.cs (SoundTracer) for the split (CompatShield issue #17). Keep the two copies in step until
// CompatShield drops this entry. AI disclosure: written with Claude (Anthropic) under the author's direction.

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using HarmonyLib;
using MonoMod.RuntimeDetour.HookGen;
using UnityEngine;

namespace GameGuards
{
    /// <summary>
    /// Diagnostic, not a fix: an audio loop that follows the player into the lobby (2026-10-18 23:05 after a Moon wipe, again
    /// 2026-10-19 00:49 after a death, gone at the next run start) can't be named from the game's log, because Wwise sound
    /// events are never logged. This records every AkSoundEngine.PostEvent that names a GameObject (by event name; numeric IDs
    /// are resolved through the game's SoundbanksInfo.xml), pairs each "Stop_x" with the "Play_x" loops on the same object,
    /// and when a run ends logs the loop-type sounds that were started on objects that no longer exist and never got their
    /// stop, plus the last sounds posted before the run ended. Also logs who calls AkSoundEngine.StopAll (something at run
    /// start kills the stray loop). A few log lines per run end; the entries are pruned there. [8. Diagnostics] SoundTracer=false
    /// turns the reports off.
    /// The fix built on the same bookkeeping, OrphanLoopGuard (2026-10-19 01:10, after "flamethrower hiss" was confirmed as
    /// the Solus Amalgamator Flamethrower Cannon's Play_GG_Boss_SolusAmalgamator_Flame_Loop, left behind when Multitudes
    /// spawned the cannon into a stage that had already ended): when an object is destroyed (HG.AkGameObjManager.UnregisterDelayed,
    /// the game's path from AkGameObj.OnDestroy), every loop-type sound it started that was never stopped is stopped by its
    /// playing ID with a short fade. Loops that got their Stop are already forgotten, one-shots are not loop-type, and a
    /// StopPlayingID on a finished sound is a no-op, so the guard can only end sounds whose emitter is gone.
    /// </summary>
    public static class SoundTracer
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        internal class Entry { public string name; public string objectName; public int instanceId; public object target; public float lastTime; public int count; public uint playingId; }
        static readonly object sync = new object();
        static readonly Dictionary<string, Entry> plays = new Dictionary<string, Entry>();           // key: instanceId ":" event name
        static readonly List<Entry> recent = new List<Entry>();                                      // ring of the last 40 posts
        static Dictionary<uint, string> idToName = new Dictionary<uint, string>();                  // Wwise ShortID -> event name
        internal static Func<object, bool> IsGone = o => !(o is UnityEngine.Object u) || u == null;  // Unity's destroyed check; the harness swaps in a stub
        internal static Func<float> Now = () => Time.unscaledTime;                                   // the harness swaps in a clock
        internal static Action<uint> StopPlaying;                                                    // AkSoundEngine.StopPlayingID(id, 250 ms); the harness swaps in a recorder
        internal static bool Report = true, Guard;
        internal static int Tracked => plays.Count;
        internal static int GuardStopped;                                                            // read by the test harness
        static readonly HashSet<string> guardLogged = new HashSet<string>();
        static float runEndTime = -1f, dumpAt = -1f;
        static int stopAllLogged;
        static bool runHooked;

        public static void Apply(Harmony h, bool report, bool guard)
        {
            Report = report;
            Guard = guard;
            try
            {
                var ak = Type.GetType("AkSoundEngine, AK.Wwise.Unity.API");
                if (ak == null)
                {
                    Patcher.Log.LogWarning("Sound tracer: AkSoundEngine not found, not applied");
                    return;
                }
                int patched = 0;
                foreach (var m in ak.GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    var p = m.GetParameters();
                    if (m.Name != "PostEvent" || p.Length < 2 || p[1].ParameterType != typeof(GameObject)) continue;
                    if (p[0].ParameterType != typeof(string) && p[0].ParameterType != typeof(uint)) continue;
                    h.Patch(m, postfix: M(nameof(PostEventPostfix)));
                    patched++;
                }
                foreach (var m in ak.GetMethods(BindingFlags.Public | BindingFlags.Static))
                    if (m.Name == "StopAll" && m.GetParameters().Length == 0) h.Patch(m, postfix: M(nameof(StopAllPostfix)));
                var xml = SoundbanksXmlPath();   // from BepInEx's paths, not Application.streamingAssetsPath: no engine calls on the load path
                if (xml != null) System.Threading.ThreadPool.QueueUserWorkItem(_ => { var t = BuildNameTable(xml); if (t != null) idToName = t; });
                HookRun();
                // No Unity objects here. This runs from the AssemblyLoad event while MonoManager is still loading the game's
                // assemblies ("Begin MonoManager ReloadAssembly"), and a GameObject + AddComponent at that point crashes Mono
                // (mono_class_get_field_from_name, access violation): 1.4.8-1.4.10 died at the "modded" click, 2026-10-19.
                // The delayed run-end report is driven from PostEventPostfix instead (see Tick).
                if (report)
                    Patcher.Log.LogInfo($"Sound tracer: watching {patched} PostEvent overloads; at each run end it names loop sounds left on objects that are gone");
                if (guard) ApplyGuard(h, ak);
            }
            catch (Exception e)
            {
                Patcher.Log.LogError("Sound tracer failed to apply: " + e);
            }
        }

        static void ApplyGuard(Harmony h, Type ak)
        {
            try
            {
                var stop = ak.GetMethod("StopPlayingID", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(uint), typeof(int) }, null);
                var unregister = Type.GetType("HG.AkGameObjManager, HGUnityUtils")?.GetMethod("UnregisterDelayed", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(GameObject) }, null);
                if (stop == null || unregister == null)
                {
                    Guard = false;
                    Patcher.Log.LogWarning("Orphan loop guard: AkSoundEngine.StopPlayingID(uint, int) or HG.AkGameObjManager.UnregisterDelayed(GameObject) not found (game updated?), not applied");
                    return;
                }
                StopPlaying = id => stop.Invoke(null, new object[] { id, 250 });
                h.Patch(unregister, prefix: M(nameof(UnregisterPrefix)));
                Patcher.Log.LogInfo("Orphan loop guard: a looping sound whose object is destroyed before it was stopped (a flamethrower mid-attack when the " +
                    "run ends) now stops with its object instead of playing on into the lobby");
            }
            catch (Exception e)
            {
                Guard = false;
                Patcher.Log.LogError("Orphan loop guard failed to apply: " + e);
            }
        }

        // Prefix on HG.AkGameObjManager.UnregisterDelayed (AkGameObj.OnDestroy): the object is going away. Never throws.
        static void UnregisterPrefix(GameObject gameObject)
        {
            try
            {
                if (!Guard || gameObject == null) return;
                OnObjectGone(gameObject.GetInstanceID(), gameObject.name);
            }
            catch { }
        }

        /// <summary>Stops the loop-type sounds the object started and never stopped. Returns how many it stopped.</summary>
        internal static int OnObjectGone(int instanceId, string objectName)
        {
            int stopped = 0;
            var toLog = new List<string>();
            lock (sync)
            {
                var dead = new List<string>();
                foreach (var kv in plays)
                {
                    var p = kv.Value;
                    if (p.instanceId != instanceId || !IsLoopName(p.name)) continue;
                    dead.Add(kv.Key);
                    if (p.playingId == 0 || StopPlaying == null) continue;
                    try { StopPlaying(p.playingId); stopped++; } catch { }
                    if (guardLogged.Count < 8 && guardLogged.Add(p.name)) toLog.Add(p.name);
                }
                foreach (var k in dead) plays.Remove(k);
                GuardStopped += stopped;
            }
            foreach (var n in toLog)
                Patcher.Log.LogInfo($"Orphan loop guard: stopped {n}, which '{objectName}' left playing as it was destroyed (shown once per sound)");
            return stopped;
        }

        static HarmonyMethod M(string name) => new HarmonyMethod(typeof(SoundTracer).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static));

        /// <summary>&lt;game&gt;\Risk of Rain 2_Data\StreamingAssets\Audio\GeneratedSoundBanks\Windows\SoundbanksInfo.xml, from BepInEx's Managed path. Null if unknown.</summary>
        internal static string SoundbanksXmlPath()
        {
            try
            {
                var data = Path.GetDirectoryName(Paths.ManagedPath);
                return data == null ? null : Path.Combine(data, "StreamingAssets", "Audio", "GeneratedSoundBanks", "Windows", "SoundbanksInfo.xml");
            }
            catch { return null; }
        }

        /// <summary>Event names by Wwise ShortID from SoundbanksInfo.xml (3,318 events in game 1.5.0). Null if unreadable.</summary>
        internal static Dictionary<uint, string> BuildNameTable(string xmlPath)
        {
            try
            {
                if (!File.Exists(xmlPath)) return null;
                var table = new Dictionary<uint, string>();
                var rx = new System.Text.RegularExpressions.Regex("<Event Id=\"(\\d+)\" Name=\"([^\"]+)\"");
                foreach (System.Text.RegularExpressions.Match m in rx.Matches(File.ReadAllText(xmlPath)))
                    table[uint.Parse(m.Groups[1].Value)] = m.Groups[2].Value;
                return table;
            }
            catch { return null; }
        }

        static void HookRun()
        {
            if (runHooked) return;
            runHooked = true;
            try
            {
                var run = Type.GetType("RoR2.Run, RoR2");
                foreach (var pair in new[] { ("onRunDestroyGlobal", nameof(OnRunDestroy)), ("onRunStartGlobal", nameof(OnRunStart)) })
                {
                    var ev = run?.GetEvent(pair.Item1, BindingFlags.Public | BindingFlags.Static);
                    if (ev == null) throw new MissingMemberException("RoR2.Run." + pair.Item1 + " not found");
                    ev.AddEventHandler(null, Delegate.CreateDelegate(ev.EventHandlerType, typeof(SoundTracer).GetMethod(pair.Item2, BindingFlags.NonPublic | BindingFlags.Static)));
                }
            }
            catch (Exception e)
            {
                Patcher.Log.LogWarning("Sound tracer: can't watch run ends, so it logs nothing: " + e.Message);
            }
        }

        // Postfix on every AkSoundEngine.PostEvent(string|uint, GameObject, ...). Never throws. Also drives the delayed run-end
        // report: sounds keep posting in the lobby (UI, music), so the report lands moments after its 2.5 s settle without a
        // MonoBehaviour of our own (a patcher can't create Unity objects at load time; see Apply).
        static void PostEventPostfix(object[] __args, uint __result)
        {
            try
            {
                Tick(Now());
                if (__args == null || __args.Length < 2) return;
                string name = __args[0] as string;
                if (name == null && __args[0] is uint id) name = idToName.TryGetValue(id, out var n) ? n : "0x" + id.ToString("x8");
                var go = __args[1] as GameObject;
                Record(name, go, go != null ? go.name : "(no object)", go != null ? go.GetInstanceID() : 0, __result);
            }
            catch { }
        }

        /// <summary>The bookkeeping, separated from Unity so the harness can drive it.</summary>
        internal static void Record(string name, object target, string objectName, int instanceId, uint playingId)
        {
            if (string.IsNullOrEmpty(name)) return;
            float now = Now();
            lock (sync)
            {
                var e = new Entry { name = name, objectName = objectName, instanceId = instanceId, target = target, lastTime = now, count = 1, playingId = playingId };
                recent.Add(e);
                if (recent.Count > 40) recent.RemoveAt(0);
                if (name.StartsWith("Play_", StringComparison.OrdinalIgnoreCase))
                {
                    string key = instanceId + ":" + name;
                    if (plays.TryGetValue(key, out var old)) { old.lastTime = now; old.count++; old.target = target; if (playingId != 0) old.playingId = playingId; }
                    else plays[key] = e;
                    if (plays.Count > 4000) Prune(true);
                }
                else if (name.StartsWith("Stop_", StringComparison.OrdinalIgnoreCase))
                {
                    // "Stop_x" ends "Play_x" on this object; a stop whose name differs in its last word (Flame_Stop vs Flame_Loop)
                    // ends the loops sharing the words before it.
                    string suffix = name.Substring(5);
                    int cut = suffix.LastIndexOf('_');
                    string family = cut > 0 ? suffix.Substring(0, cut) : suffix;
                    var dead = new List<string>();
                    foreach (var kv in plays)
                    {
                        var p = kv.Value;
                        if (p.instanceId != instanceId) continue;
                        string ps = p.name.Substring(5);
                        if (string.Equals(ps, suffix, StringComparison.OrdinalIgnoreCase)
                            || (IsLoopName(p.name) && ps.StartsWith(family + "_", StringComparison.OrdinalIgnoreCase)))
                            dead.Add(kv.Key);
                    }
                    foreach (var k in dead) plays.Remove(k);
                }
            }
        }

        internal static bool IsLoopName(string name) =>
            name.IndexOf("loop", StringComparison.OrdinalIgnoreCase) >= 0 || name.EndsWith("_LP", StringComparison.OrdinalIgnoreCase)
            || name.IndexOf("_LP_", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("Idle", StringComparison.Ordinal) >= 0;

        static void OnRunDestroy(object run) { runEndTime = Now(); dumpAt = runEndTime + 2.5f; }

        static void OnRunStart(object run)
        {
            try
            {
                int alive;
                lock (sync) { Prune(false); alive = plays.Count; }
                if (Report) Patcher.Log.LogInfo($"Sound tracer: run start, {alive} started sound(s) from before this run still on live objects");
            }
            catch { }
        }

        internal static void Tick(float now)
        {
            if (dumpAt < 0f || now < dumpAt) return;
            dumpAt = -1f;
            try
            {
                if (Report) Dump();
                else lock (sync) Prune(true);
            }
            catch (Exception e) { Patcher.Log.LogError("Sound tracer: dump failed: " + e); }
        }

        /// <summary>The run-end report. Returns the lines it logged (the harness reads them).</summary>
        internal static List<string> Dump()
        {
            var lines = new List<string>();
            lock (sync)
            {
                var gone = new List<Entry>();
                foreach (var p in plays.Values)
                    if (IsLoopName(p.name) && IsGone(p.target)) gone.Add(p);
                gone.Sort((a, b) => b.lastTime.CompareTo(a.lastTime));
                lines.Add($"Sound tracer: run ended; {gone.Count} loop-type sound(s) were started on objects that are now gone and never got a Stop on that object" +
                    (gone.Count > 0 ? ":" : "."));
                foreach (var p in gone.Take(25))
                    lines.Add($"  {p.name} on '{p.objectName}' (last started {runEndTime - p.lastTime:0.0} s before the run ended, {p.count}x)");
                var last = recent.Where(r => r.lastTime >= runEndTime - 3f).ToList();
                if (last.Count > 0)
                    lines.Add("  last sounds around the run end: " + string.Join(", ", last.Select(r => $"{r.name}@'{r.objectName}'({r.lastTime - runEndTime:+0.0;-0.0}s)")));
                Prune(true);
            }
            foreach (var l in lines) Patcher.Log.LogInfo(l);
            return lines;
        }

        // Drops entries whose object is gone (and, when asked, everything but the newest 500).
        static void Prune(bool hard)
        {
            var dead = plays.Where(kv => IsGone(kv.Value.target)).Select(kv => kv.Key).ToList();
            foreach (var k in dead) plays.Remove(k);
            if (hard && plays.Count > 500)
                foreach (var k in plays.OrderBy(kv => kv.Value.lastTime).Take(plays.Count - 500).Select(kv => kv.Key).ToList()) plays.Remove(k);
        }

        static void StopAllPostfix()
        {
            try
            {
                if (stopAllLogged++ >= 3) return;
                Patcher.Log.LogInfo("Sound tracer: AkSoundEngine.StopAll() was called (shown 3x), from: " +
                    string.Join(" <- ", new System.Diagnostics.StackTrace(2, false).GetFrames().Take(4).Select(f => f.GetMethod()?.DeclaringType?.Name + "." + f.GetMethod()?.Name)));
            }
            catch { }
        }

        internal static void ResetForTest() { lock (sync) { plays.Clear(); recent.Clear(); guardLogged.Clear(); GuardStopped = 0; runEndTime = -1f; dumpAt = -1f; } }
        internal static void SetNames(Dictionary<uint, string> table) { idToName = table ?? new Dictionary<uint, string>(); }
    }
}
