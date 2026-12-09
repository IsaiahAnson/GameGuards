// Game Guards: a BepInEx 5 preloader patcher for Risk of Rain 2, split out of CompatShield (CompatShield issue #17).
// Guards for game code that repeats an error every physics tick, crashes at quit, or stops a mod loading after a game
// update. They aim at the game's own code, not at one mod. Every change is made in memory; nothing on disk is touched
// apart from this piece's settings file.
// It loads as a patcher, not a plugin, so each guard goes in at the moment CompatShield's copy did (the first plugin
// assembly load, before any plugin's Awake). That keeps the tested timing.
// AI disclosure: written with Claude (Anthropic) under the author's direction. See README.md.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using Mentalize.Shared;
using Mono.Cecil;
using MonoMod.RuntimeDetour.HookGen;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("ggtest")]

namespace GameGuards
{
    public static class Patcher
    {
        // BepInEx patcher contract. No game DLL is changed at preload, so the target list is empty and Patch never runs.
        public static IEnumerable<string> TargetDLLs { get; } = new string[0];
        public static void Patch(AssemblyDefinition assembly) { }

        public const string HarmonyId = "mentalize.gameguards";
        public const string CompatShieldHarmonyId = "local.compatshield";

        internal static ManualLogSource Log = BepInEx.Logging.Logger.CreateLogSource("GameGuards");
        internal static Settings Config = Settings.Defaults();
        static readonly LogOnce warned = new LogOnce();
        static Harmony harmony;
        static int gameDone, hooksDone;
        internal static int GameGuardRuns, HookGuardRuns;   // how often each dispatch fired (ggtest checks the once-only guards)

        // The harness swaps these.
        internal static Func<Assembly, bool> IsPlugin = PluginLoad.IsPlugin;
        internal static Func<Assembly> Game = PluginLoad.Game;
        internal static Func<CompatShieldCheck> ReadCompatShield = CompatShieldCheck.Read;
        internal static Func<bool> CompatShieldHookGuardOn = HookGuardPatchedBy(CompatShieldHarmonyId);
        internal static Action<Harmony> ApplyHookGuard = h => HookShield.Apply(h);

        /// <summary>One warning per key for the life of the game (the ported entries call this, as they called CompatShield's).</summary>
        internal static void WarnOnce(string key, string message)
        {
            if (warned.First(key)) Log.LogWarning(message + " (logged once)");
        }

        // Runs after the preloader and before any plugin loads.
        public static void Finish()
        {
            try { Config = Settings.Load(Paths.ConfigPath, Log.LogInfo, Log.LogWarning); }
            catch (Exception e) { Log.LogError("The settings file couldn't be read, so every guard uses its default: " + e.Message); }
            Log.LogInfo(Config.Summary());
            if (!Config.AnyOn)
            {
                Log.LogInfo("Every guard is off, so nothing is patched");
                return;
            }
            harmony = new Harmony(HarmonyId);
            // The hook guard is decided now, as CompatShield's went in at its Finish, so hooks added by later patchers are covered
            // too. BepInEx runs patchers' Finish in assembly-name order, so CompatShield's has already run and its own hook guard,
            // if on, is in place to be seen.
            var shield = ReadCompatShield();
            TryHookGuard(harmony, shield?.Present == true ? Plan.For(Config, shield, CompatShieldHookGuardOn()) : null);
            AppDomain.CurrentDomain.AssemblyLoad += (_, e) => OnAssemblyLoad(e.LoadedAssembly);
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                OnAssemblyLoad(asm);
        }

        // Everything from here runs while an assembly loads, which can be inside the engine's own assembly loading: Harmony
        // patches, reflection and event subscriptions only. Nothing on this path may create or call into Unity objects
        // (ggtest mode "loadpath" checks the built DLL for that).
        internal static void OnAssemblyLoad(Assembly asm)
        {
            try
            {
                if (PluginLoad.NameOf(asm) == null) return;
                // At the first plugin, the game's code is loaded and no plugin has run yet: the moment CompatShield used.
                if (Volatile.Read(ref gameDone) == 0 && IsPlugin(asm))
                {
                    var ror2 = Game();
                    if (ror2 != null && Interlocked.Exchange(ref gameDone, 1) == 0)
                    {
                        Interlocked.Increment(ref GameGuardRuns);
                        ApplyGameGuards(harmony, ror2, Plan.For(Config, ReadCompatShield(), false));
                    }
                }
            }
            catch (Exception e)
            {
                Log.LogError("Not applied: " + e);
            }
        }

        /// <summary>The outdated-hook guard, once, at Finish. plan is null when CompatShield isn't loaded.</summary>
        static void TryHookGuard(Harmony h, Plan plan)
        {
            if (!Config.OutdatedHookGuard || Volatile.Read(ref hooksDone) != 0) return;
            if (plan != null && plan.SteppedAside.TryGetValue("OutdatedHookGuard", out var line))
            {
                Log.LogInfo(line);
                return;
            }
            if (Interlocked.Exchange(ref hooksDone, 1) != 0) return;
            Interlocked.Increment(ref HookGuardRuns);
            Guarded("OutdatedHookGuard", () =>
            {
                ApplyHookGuard(h);
                Log.LogInfo("Outdated hooks: a hook a game update broke is skipped so its mod keeps loading (hooks an unofficial patch skips itself are left to it)");
            });
        }

        /// <summary>The guards CompatShield applied at the first plugin, in CompatShield's order.</summary>
        internal static void ApplyGameGuards(Harmony h, Assembly ror2, Plan plan)
        {
            foreach (var entry in Plan.GameEntries)
                if (plan.SteppedAside.TryGetValue(entry, out var line)) Log.LogInfo(line);
            if (plan.Run("OrphanSoundGuard")) Guarded("OrphanSoundGuard", () => SoundTracer.Apply(h, false, true));
            if (plan.Run("QuitCrashGuard"))
                Guarded("QuitCrashGuard", () =>
                {
                    var wwise = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => PluginLoad.NameOf(a) == "AK.Wwise.Unity.API");
                    if (wwise != null) QuitCrashGuard.Apply(h, wwise);
                    else Log.LogWarning("Quit crash guard not applied: the Wwise assembly isn't loaded");
                });
            if (plan.Run("HookReelGuard")) Guarded("HookReelGuard", () => HookReelGuard.Apply(h, ror2));
            if (plan.Run("MovedAssetRedirect")) Guarded("MovedAssetRedirect", () => AssetRedirect.Apply(h, AssetRedirect.FindEvaluateKey()));
            if (plan.Run("BlastTargetGuard")) Guarded("BlastTargetGuard", () => BlastTargetGuard.Apply(h, ror2));
            if (plan.Run("StatsRetryGuard")) Guarded("StatsRetryGuard", () => StatsRetryGuard.Apply(h, ror2));
            if (plan.Run("OverlapHitGuard")) Guarded("OverlapHitGuard", () => OverlapHitGuard.Apply(h, ror2));
            if (plan.Run("DotTickGuard")) Guarded("DotTickGuard", () => DotTickGuard.Apply(h, ror2));
            if (plan.Run("BulletHitGuard")) Guarded("BulletHitGuard", () => BulletHitGuard.Apply(h, ror2));
            if (plan.Run("TotemTetherGuard")) Guarded("TotemTetherGuard", () => TotemTetherGuard.Apply(h, ror2));
            if (plan.Run("RexFlowerRootFix")) Guarded("RexFlowerRootFix", () => FlowerRootFix.Apply(h, ror2));
            if (plan.Run("StunDurationFix")) Guarded("StunDurationFix", () => StunDurationFix.Apply(h, ror2));
            // New in Game Guards, so CompatShield has no copy to step aside for.
            if (Config.InvalidatorShotGuard) Guarded("InvalidatorShotGuard", () => InvalidatorShotGuard.Apply(h, ror2));
        }

        static void Guarded(string entry, Action apply)
        {
            try { apply(); }
            catch (Exception e) { Log.LogWarning(entry + " not applied: " + e.GetType().Name + ": " + e.Message); }
        }

        /// <summary>CompatShield's outdated-hook guard is a finalizer on HookEndpointManager.Add under its Harmony id (its setting
        /// is a local in its Finish, so there is no field to read).</summary>
        static Func<bool> HookGuardPatchedBy(string owner) => () =>
        {
            try
            {
                var add = typeof(HookEndpointManager).GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .FirstOrDefault(m => m.Name == "Add" && !m.IsGenericMethodDefinition && m.GetParameters().Length == 2);
                var info = add == null ? null : Harmony.GetPatchInfo(add);
                return info != null && info.Finalizers.Any(p => p.owner == owner);
            }
            catch { return false; }
        };

        internal static void ResetForTest()
        {
            gameDone = hooksDone = GameGuardRuns = HookGuardRuns = 0;
            warned.Clear();
            Config = Settings.Defaults();
            IsPlugin = PluginLoad.IsPlugin;
            Game = PluginLoad.Game;
            ReadCompatShield = CompatShieldCheck.Read;
            CompatShieldHookGuardOn = HookGuardPatchedBy(CompatShieldHarmonyId);
            ApplyHookGuard = h => HookShield.Apply(h);
        }
    }

    /// <summary>
    /// Which guards run once the settings and CompatShield's own copies are weighed. While CompatShield is installed with its
    /// copy of a guard on, that guard is left to CompatShield (the same rule as the other pieces), so no method is patched
    /// twice. Turning the setting off in CompatShield's file hands the guard over.
    /// </summary>
    internal sealed class Plan
    {
        /// <summary>Settings key, CompatShield class, CompatShield setting (field), CompatShield key to turn off to hand it over.</summary>
        public static readonly string[][] Entries =
        {
            new[] { "OrphanSoundGuard", "SoundTracer", "orphanLoopGuard", "StuckSoundFixes" },
            new[] { "QuitCrashGuard", "QuitCrashGuard", "quitCrashGuard", "QuitCrashGuard" },
            new[] { "HookReelGuard", "HookReelGuard", "errorLoopGuards", "ErrorLoopGuards" },
            new[] { "MovedAssetRedirect", "AssetRedirect", "assetRedirect", "MovedAssetRedirect" },
            new[] { "BlastTargetGuard", "BlastTargetGuard", "blastTargetGuard", "ErrorLoopGuards" },
            new[] { "StatsRetryGuard", "StatsRetryGuard", "statsRetryGuard", "ErrorLoopGuards" },
            new[] { "OverlapHitGuard", "OverlapHitGuard", "overlapHitGuard", "ErrorLoopGuards" },
            new[] { "DotTickGuard", "DotTickGuard", "dotTickGuard", "ErrorLoopGuards" },
            new[] { "BulletHitGuard", "BulletHitGuard", "bulletHitGuard", "ErrorLoopGuards" },
            new[] { "TotemTetherGuard", "TotemTetherGuard", "totemTetherGuard", "ErrorLoopGuards" },
            new[] { "RexFlowerRootFix", "FlowerRootFix", "flowerRootFix", "RexFlowerFixes" },
            new[] { "StunDurationFix", "StunDurationFix", "stunDurationFix", "StunDurationFix" },
        };

        public static readonly string[] GameEntries = Entries.Select(e => e[0]).ToArray();

        readonly HashSet<string> run = new HashSet<string>();
        public readonly Dictionary<string, string> SteppedAside = new Dictionary<string, string>();

        public bool Run(string entry) => run.Contains(entry);

        public static Plan For(Settings s, CompatShieldCheck cs, bool compatShieldHookGuardOn)
        {
            var p = new Plan();
            foreach (var e in Entries)
            {
                bool wanted = (bool)typeof(Settings).GetField(e[0]).GetValue(s);
                if (!wanted) continue;
                if (cs != null && cs.EntryOn(e[1], c => c.Bool(e[2]))) p.StepAside(e[0], e[3]);
                else p.run.Add(e[0]);
            }
            if (s.OutdatedHookGuard && compatShieldHookGuardOn) p.StepAside("OutdatedHookGuard", "OutdatedHookGuard");
            return p;
        }

        /// <summary>
        /// What else each shared CompatShield key turns off there, for entries no piece carries yet, so the hand-over line can say
        /// so (docs/split/PLAN.md lists where each of them is going).
        /// </summary>
        public static readonly Dictionary<string, string> AlsoTurnsOff = new Dictionary<string, string>
        {
            ["ErrorLoopGuards"] = "CompatShield's error-loop guards for single mods",
            ["StuckSoundFixes"] = "CompatShield's other stuck-sound entries",
            ["RexFlowerFixes"] = "CompatShield's Ancient Scepter flower entry",
            ["OutdatedHookGuard"] = "CompatShield's item-text entry that relies on it",
        };

        void StepAside(string entry, string compatShieldKey) =>
            SteppedAside[entry] = $"{entry}: CompatShield's copy is on, skipped (set {compatShieldKey} = false in {SettingsImport.OldFileName} to hand it to Game Guards" +
                (AlsoTurnsOff.TryGetValue(compatShieldKey, out var also) ? $"; that also turns off {also}" : "") + ")";
    }
}
