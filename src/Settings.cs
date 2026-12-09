// Game Guards settings: BepInEx\config\Mentalize.GameGuards.cfg. AI disclosure: written with Claude (Anthropic) under the
// author's direction.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Configuration;
using Mentalize.Shared;

namespace GameGuards
{
    /// <summary>
    /// The piece's settings, one per guard. CompatShield had one switch for several of them (ErrorLoopGuards, StuckSoundFixes,
    /// RexFlowerFixes), so each entry names the CompatShield key its first launch copies from. Sections are numbered because
    /// BepInEx sorts them by name.
    /// </summary>
    public sealed class Settings
    {
        public const string FileName = "Mentalize.GameGuards.cfg";
        public const string Loops = "1. Error loops", Loading = "2. Loading", Sound = "3. Sound", Combat = "4. Combat";

        public bool BlastTargetGuard = true, StatsRetryGuard = true, OverlapHitGuard = true, DotTickGuard = true, BulletHitGuard = true,
            TotemTetherGuard = true, HookReelGuard = true, InvalidatorShotGuard = true;
        public bool OutdatedHookGuard = true, MovedAssetRedirect = true;
        public bool QuitCrashGuard = true, OrphanSoundGuard = true;
        public bool StunDurationFix = true, RexFlowerRootFix = true;

        public sealed class Entry
        {
            public string Section, Key, OldKey, Description;
            public bool Default = true;
        }

        static Entry E(string section, string key, string oldKey, string description) =>
            new Entry { Section = section, Key = key, OldKey = oldKey, Description = description };

        /// <summary>Every setting, in file order. The harness checks the file, the import and the summary against this list.</summary>
        public static readonly Entry[] All =
        {
            E(Loops, "BlastTargetGuard", "ErrorLoopGuards",
                "A blast whose target throws an error used to skip its other targets and go off again every physics tick. The error is " +
                "caught for that one target, so the blast finishes and goes away. Host only."),
            E(Loops, "StatsRetryGuard", "ErrorLoopGuards",
                "A stat update that throws used to run again every physics tick. From the second failure in a row it waits longer " +
                "between tries. The error itself still shows in the log. Each PC, for the characters it runs."),
            E(Loops, "OverlapHitGuard", "ErrorLoopGuards",
                "A melee swing or damage zone whose target throws an error used to skip its other targets, fire again every physics " +
                "tick and never expire. The error is caught for that one target. Host only."),
            E(Loops, "DotTickGuard", "ErrorLoopGuards",
                "One error in a damage-over-time tick used to lose the other attackers' damage and repeat every physics tick. The " +
                "error is caught for that one attacker. Host only."),
            E(Loops, "BulletHitGuard", "ErrorLoopGuards",
                "A bullet whose target throws an error used to end the attack, and an item firing on a timer fired again every " +
                "physics tick. The error is caught for that one target. Host only."),
            E(Loops, "TotemTetherGuard", "ErrorLoopGuards",
                "A Sacrifice totem whose first pick is gone used to throw every tick. Its tether moves to the next pick instead. Every PC."),
            E(Loops, "HookReelGuard", "ErrorLoopGuards",
                "A grapple whose owner or target is gone used to throw every tick while it reeled. Every PC."),
            E(Loops, "InvalidatorShotGuard", null,
                "A Solus Invalidator with no character motor used to fire its lobbed shot again every physics tick (a looping explosion " +
                "sound in one spot). Its shot now ends after one throw. New in Game Guards, so there is nothing to copy. Every PC."),
            E(Loading, "OutdatedHookGuard", "OutdatedHookGuard",
                "A hook a game update broke is skipped, so the rest of that mod keeps loading, and removing a hook that was never " +
                "added is ignored. Hooks an unofficial patch handles itself are left to it. Every PC."),
            E(Loading, "MovedAssetRedirect", "MovedAssetRedirect",
                "When a mod asks for a game asset by a path the October 2026 update moved, it gets the asset from its new path. Every PC."),
            E(Sound, "QuitCrashGuard", "QuitCrashGuard",
                "At quit, sound callbacks still queued after the sound engine has shut down are skipped instead of run. Every PC."),
            E(Sound, "OrphanSoundGuard", "StuckSoundFixes",
                "A looping sound whose object is destroyed before the sound was stopped now stops with its object, instead of " +
                "playing until the game restarts. Every PC."),
            E(Combat, "StunDurationFix", "StunDurationFix",
                "A freeze, stun or shock on an enemy that is still spawning used to throw and drop the rest of the hit, including " +
                "the gold and XP on a kill. Host only."),
            E(Combat, "RexFlowerRootFix", "RexFlowerFixes",
                "When REX's root flower expires with one of its rooted enemies already gone, every other enemy is still unrooted. Host only."),
        };

        public static Settings Defaults() => new Settings();

        bool On(Entry e) => (bool)typeof(Settings).GetField(e.Key).GetValue(this);
        public bool AnyOn => All.Any(On);

        /// <summary>
        /// Reads the settings file, creating it with the defaults if it's missing. On that first launch each value comes from
        /// its CompatShield key in local.compatshield.cfg where that file has it; later launches never read that file again.
        /// Says what happened through <paramref name="log"/>, and anything the player should look at through
        /// <paramref name="warn"/> (default: log).
        /// </summary>
        public static Settings Load(string configDir, Action<string> log, Action<string> warn = null)
        {
            warn = warn ?? log;
            var path = Path.Combine(configDir, FileName);
            bool firstLaunch = !File.Exists(path);
            var oldPath = Path.Combine(configDir, SettingsImport.OldFileName);
            var oldKeys = All.Where(e => e.OldKey != null).Select(e => e.OldKey).Distinct().ToList();   // a guard new in Game Guards has none
            var imported = new Dictionary<string, string>();
            if (firstLaunch)
            {
                imported = SettingsImport.Read(oldPath, oldKeys, out bool oldUnreadable);
                if (oldUnreadable)
                {
                    // Write nothing, so the next launch is a first launch again and tries the copy again.
                    warn($"First launch: {SettingsImport.OldFileName} is there but couldn't be read, so every guard starts on " +
                         $"this time. {FileName} isn't written yet; the copy is tried again next launch");
                    return Defaults();
                }
            }

            var file = new ConfigFile(path, true);
            var s = new Settings();
            int copied = 0;
            var copiedRaw = new Dictionary<string, string>();   // old key -> value, for the log line (read values only)
            var unreadable = new List<string>();
            foreach (var e in All)
            {
                var entry = file.Bind(e.Section, e.Key, e.Default, e.Description);
                if (e.OldKey != null && imported.TryGetValue(e.OldKey, out var raw))
                {
                    object value = null;
                    try { value = TomlTypeConverter.ConvertToValue(raw, typeof(bool)); }
                    catch (Exception) { }
                    if (value is bool b)
                    {
                        entry.Value = b;
                        copied++;
                        copiedRaw[e.OldKey] = raw;
                    }
                    else if (!unreadable.Contains(e.OldKey + " = " + raw)) unreadable.Add(e.OldKey + " = " + raw);
                }
                typeof(Settings).GetField(e.Key).SetValue(s, entry.Value);
            }
            file.Save();

            if (firstLaunch)
            {
                if (copied > 0)
                    log($"First launch: copied {copied} of {All.Length} settings from {SettingsImport.OldFileName} " +
                        $"({SettingsImport.Describe(copiedRaw, oldKeys)})");
                else if (!File.Exists(oldPath))
                    log($"First launch: no {SettingsImport.OldFileName} to copy from, so every guard starts on");
                else if (unreadable.Count == 0)
                    log($"First launch: {SettingsImport.OldFileName} has none of these settings, so every guard starts on");
                if (unreadable.Count > 0)
                    warn($"First launch: {unreadable.Count} value(s) in {SettingsImport.OldFileName} couldn't be read, so the guards they " +
                         "set stay on: " + string.Join(", ", unreadable));
                // Every guard is on by default, so one that is off now came over off. Turning a guard off in CompatShield's file
                // before this first launch, to hand it over, would leave it off in both.
                var off = s.OffGuards();
                if (off.Count > 0)
                    warn($"First launch: {string.Join(", ", off)} came over off from {SettingsImport.OldFileName}. If that was to hand " +
                         $"{(off.Count == 1 ? "it" : "them")} to Game Guards, turn {(off.Count == 1 ? "it" : "them")} back on in {FileName}");
            }
            return s;
        }

        /// <summary>The guards that are off, by setting name, in file order.</summary>
        public List<string> OffGuards() => All.Where(e => !On(e)).Select(e => e.Key).ToList();

        /// <summary>The one line the log gets at launch.</summary>
        public string Summary()
        {
            var on = All.Where(On).Select(e => e.Key).ToList();
            var off = All.Where(e => !On(e)).Select(e => e.Key).ToList();
            if (on.Count == 0) return "Settings: every guard is off.";
            return "Settings: on: " + string.Join(", ", on) + (off.Count > 0 ? "; off: " + string.Join(", ", off) : "") + ".";
        }
    }
}
