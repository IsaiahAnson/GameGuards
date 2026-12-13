// ggtest: offline checks for the Game Guards piece. Run tools\run_tests.ps1.
// Most modes are CompatShield's shieldtest checks for the same guards (Ported.cs, copied by a script). settings, stepaside,
// dispatch, hookdefer and loadpath cover what is new in this piece, and dispatchguard is shieldtest's check of the same name
// pointed at this piece's Patcher. .NET Framework can't run Unity or RoR2 code, so checks that need the real game print SKIP.
// AI disclosure: written with Claude (Anthropic) under the author's direction.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.RegularExpressions;
using BepInEx.Logging;
using HarmonyLib;
using GameGuards;
using Mentalize.Shared;
using MonoMod.RuntimeDetour.HookGen;
using Cecil = Mono.Cecil;
using Cil = Mono.Cecil.Cil;

public static partial class Program {
    static readonly string[] Modes = { "blastguard", "statsguard", "overlapguard", "dotguard", "bulletguard", "totem", "hookreel", "invalidator", "quitcrash",
        "flower", "soh", "sohcall", "tracer", "outdatedhook", "assetredirect", "rexflower", "stun", "dispatchguard",
        "settings", "stepaside", "dispatch", "hookdefer", "loadpath" };
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    static int failures;
    static void Check(string name, bool ok) { Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}"); if (!ok) failures++; }
    static void Skip(string name) => Console.WriteLine("SKIP  " + name);

    // The 14 settings in file order, and the CompatShield key each one's first launch copies from.
    static readonly string[] Keys = { "BlastTargetGuard", "StatsRetryGuard", "OverlapHitGuard", "DotTickGuard", "BulletHitGuard", "TotemTetherGuard",
        "HookReelGuard", "InvalidatorShotGuard", "OutdatedHookGuard", "MovedAssetRedirect", "QuitCrashGuard", "OrphanSoundGuard", "StunDurationFix", "RexFlowerRootFix" };
    static string OldKeyOf(string key) => key == "InvalidatorShotGuard" ? null : key == "OrphanSoundGuard" ? "StuckSoundFixes" : key == "RexFlowerRootFix" ? "RexFlowerFixes"
        : Array.IndexOf(Keys, key) < 7 ? "ErrorLoopGuards" : key;
    // The 13 settings that copy from a CompatShield key (all but InvalidatorShotGuard, new in Game Guards).
    static readonly string[] Imported = Keys.Where(k => OldKeyOf(k) != null).ToArray();
    static readonly string[] OldKeys = { "ErrorLoopGuards", "OutdatedHookGuard", "MovedAssetRedirect", "QuitCrashGuard", "StuckSoundFixes", "StunDurationFix", "RexFlowerFixes" };

    static int Main(string[] argv) {
        var profile = Environment.GetEnvironmentVariable("GGTEST_PROFILE") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Thunderstore Mod Manager\DataFolder\RiskOfRain2\profiles\Default\BepInEx");
        var core = Path.Combine(profile, "core");
        var managed = Managed();
        // Like BepInEx: serve BepInEx's own Mono.Cecil for any version MonoMod/Harmony ask for.
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {
            var name = new AssemblyName(e.Name).Name;
            if (name == "Mono.Cecil") return Assembly.LoadFrom(Path.Combine(core, "Mono.Cecil.dll"));
            foreach (var dir in new[] { managed, core, Path.Combine(profile, "plugins") }) {
                if (!Directory.Exists(dir)) continue;
                var hit = Directory.GetFiles(dir, name + ".dll", SearchOption.AllDirectories);
                if (hit.Length > 0) return Assembly.LoadFrom(hit[0]);
            }
            return null;
        };
        var mode = argv.Length > 0 ? argv[0] : Environment.GetEnvironmentVariable("GGTEST_MODE");
        if (mode == "modes") { Console.WriteLine(string.Join(" ", Modes)); return 0; }   // tools\run_tests.ps1 reads this
        Console.WriteLine("== " + mode);
        try {
            switch (mode) {
                case "blastguard": BlastGuardCheck(profile); break;
                case "statsguard": StatsGuardCheck(profile); break;
                case "overlapguard": OverlapGuardCheck(profile); break;
                case "dotguard": DotGuardCheck(profile); break;
                case "bulletguard": BulletGuardCheck(profile); break;
                case "totem": TotemCheck(managed); break;
                case "hookreel": failures += HookReelCheck(managed); break;
                case "invalidator": failures += InvalidatorCheck(managed); break;
                case "quitcrash": failures += QuitCrashCheck(managed, profile); break;
                case "flower": FlowerPatchCheck(managed); break;
                case "soh": SohPatchCheck(managed); break;
                case "sohcall": SohCallCheck(managed); break;
                case "tracer": TracerCheck(profile); break;
                case "outdatedhook": OutdatedHookCheck(); break;
                case "assetredirect": AssetRedirectCheck(); break;
                case "rexflower": RexFlowerCheck(); break;
                case "stun": StunCheck(); break;
                case "dispatchguard": failures += DispatchGuardCheck(); break;
                case "settings": SettingsCheck(profile); break;
                case "stepaside": StepAsideCheck(); break;
                case "dispatch": DispatchCheck(); break;
                case "hookdefer": HookDeferCheck(profile); break;
                case "loadpath": LoadPathCheck(); break;
                default: Console.WriteLine("unknown mode; pick one of: " + string.Join(" ", Modes)); return 2;
            }
        } catch (Exception e) {
            Check("mode finished without an unexpected exception: " + e, false);
        }
        Console.WriteLine($"RESULT {mode}: {failures} failed");
        return failures == 0 ? 0 : 1;
    }

    class Listener : ILogListener {
        readonly List<string> sink;
        public Listener(List<string> s) { sink = s; }
        public void LogEvent(object sender, LogEventArgs e) { sink.Add($"[{e.Level}:{e.Source.SourceName}] {e.Data}"); }
        public void Dispose() { }
    }

    static string RepoRoot() => Environment.GetEnvironmentVariable("GGTEST_REPO")
        ?? Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\..\..\.."));

    // CompatShield, the patcher these came from, for the checks that compare with it. A checkout next to this one
    // is used when there is one; without it those checks are skipped.
    static string CompatShieldRepo() => Environment.GetEnvironmentVariable("GGTEST_COMPATSHIELD_REPO")
        ?? Path.GetFullPath(Path.Combine(RepoRoot(), "..", "CompatShield"));
    static string Managed() => Environment.GetEnvironmentVariable("GGTEST_MANAGED")
        ?? @"C:\Program Files (x86)\Steam\steamapps\common\Risk of Rain 2\Risk of Rain 2_Data\Managed";
    static string GameExe() => Path.GetFullPath(Path.Combine(Managed(), @"..\..\Risk of Rain 2.exe"));
    // CompatShield's real catalog keys for the asset redirect (3.4 MB), read in place rather than copied.
    static string ShieldData() => Environment.GetEnvironmentVariable("GGTEST_DATA") ?? Path.Combine(RepoRoot(), "tests", "shielddata");
    static string GuardSource(string file) => Path.Combine(Environment.GetEnvironmentVariable("GGTEST_SOURCE") ?? Path.Combine(RepoRoot(), "src"), file);

    static string TempDir(string what) {
        var dir = Path.Combine(Path.GetTempPath(), "ggtest-" + what + "-" + System.Diagnostics.Process.GetCurrentProcess().Id);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        // ConfigFile's static constructor opens BepInEx.cfg, so point BepInEx there first.
        typeof(BepInEx.Paths).GetProperty("BepInExConfigPath").SetValue(null, Path.Combine(dir, "BepInEx.cfg"));
        return dir;
    }

    static bool[] Values(Settings s) => Keys.Select(k => (bool)typeof(Settings).GetField(k).GetValue(s)).ToArray();
    static List<string> OffIn(Settings s) => Keys.Where(k => !(bool)typeof(Settings).GetField(k).GetValue(s)).ToList();

    // ---------- settings: the file, the first-launch copy from local.compatshield.cfg, the summary ----------

    static void SettingsCheck(string profile) {
        var keys = Settings.All.Select(e => e.Key).ToArray();
        var fields = typeof(Settings).GetFields(BindingFlags.Public | BindingFlags.Instance).Select(f => f.Name).ToArray();
        Check("settings: the 14 guards, in file order, each a bool field of the same name, and every field is a setting",
            keys.SequenceEqual(Keys) && keys.OrderBy(k => k).SequenceEqual(fields.OrderBy(f => f)) && keys.All(k => typeof(Settings).GetField(k).FieldType == typeof(bool)));
        var d = Settings.Defaults();
        Check("settings: every guard defaults to on, as in CompatShield", Settings.All.All(e => e.Default) && Values(d).All(v => v) && d.AnyOn && d.OffGuards().Count == 0);
        Check("settings: each copies from its CompatShield key (ErrorLoopGuards to the 7 loop guards, StuckSoundFixes to OrphanSoundGuard, RexFlowerFixes to RexFlowerRootFix, the other 4 by name)",
            Settings.All.All(e => e.OldKey == OldKeyOf(e.Key)) && Settings.All.Count(e => e.OldKey == "ErrorLoopGuards") == 7
            && Settings.All.Where(e => e.OldKey != null).Select(e => e.OldKey).Distinct().SequenceEqual(OldKeys) && Settings.All.Count(e => e.OldKey == null) == 1);
        Check("settings: each description says who needs it",
            Settings.All.All(e => e.Description.EndsWith("Host only.") || e.Description.EndsWith("Every PC.") || e.Description.EndsWith("Each PC, for the characters it runs.")));
        Check("settings: the sections are numbered so BepInEx keeps them in order",
            Settings.All.Select(e => e.Section).Distinct().SequenceEqual(new[] { "1. Error loops", "2. Loading", "3. Sound", "4. Combat" }));

        var root = TempDir("settings");
        var info = new List<string>(); var warns = new List<string>(); var both = new List<string>();
        Settings Load(string dir) {
            info.Clear(); warns.Clear(); both.Clear();
            return Settings.Load(dir, s => { info.Add(s); both.Add("I " + s); }, s => { warns.Add(s); both.Add("W " + s); });
        }
        void Show() { foreach (var l in both) Console.WriteLine("    " + l); }
        string OffLine(IList<string> off) => $"First launch: {string.Join(", ", off)} came over off from local.compatshield.cfg. If that was to hand " +
            $"{(off.Count == 1 ? "it" : "them")} to Game Guards, turn {(off.Count == 1 ? "it" : "them")} back on in Mentalize.GameGuards.cfg";
        try {
            // First launch with every old key off: each value copied from any section; comments and other keys ignored.
            var a = Directory.CreateDirectory(Path.Combine(root, "a")).FullName;
            var old = Path.Combine(a, SettingsImport.OldFileName);
            File.WriteAllText(old, string.Join("\n", new[] {
                "[1. Spawns and Enemies]", "MonsterLimit = 20", "# ErrorLoopGuards = true", "",
                "[2. Errors and Crashes]", "ErrorLoopGuards = false", "QuitCrashGuard = false", "OutdatedHookGuard = false", "MovedAssetRedirect = false",
                "StunDurationFix = false", "StuckSoundFixes = false", "OrphanLoopGuard = true", "HookChurnFixes = true", "",
                "[6. Enemies]", "RexFlowerFixes = false", "" }));
            var oldBefore = File.ReadAllBytes(old);
            var s = Load(a);
            Show();
            Check("settings import: all 13 copied values come over from the 7 keys; InvalidatorShotGuard (no CompatShield key) stays on", OffIn(s).SequenceEqual(Imported) && s.InvalidatorShotGuard);
            Check("settings import: one info line says what was copied, in key order",
                info.Count == 1 && info[0] == "First launch: copied 13 of 14 settings from local.compatshield.cfg (ErrorLoopGuards = false, OutdatedHookGuard = false, " +
                "MovedAssetRedirect = false, QuitCrashGuard = false, StuckSoundFixes = false, StunDurationFix = false, RexFlowerFixes = false)");
            Check("settings import: then one warning names every guard that came over off, in file order", warns.Count == 1 && warns[0] == OffLine(Imported)
                && both.Count == 2 && both[0].StartsWith("I ") && both[1].StartsWith("W "));
            Check("settings import: the old file is left as it was", File.ReadAllBytes(old).SequenceEqual(oldBefore));
            var written = File.ReadAllText(Path.Combine(a, Settings.FileName));
            Check("settings import: the new file has the four sections and the copied values",
                new[] { "[1. Error loops]", "[2. Loading]", "[3. Sound]", "[4. Combat]" }.All(written.Contains)
                && Imported.All(k => Regex.IsMatch(written, "^" + k + @" = false\s*$", RegexOptions.Multiline)) && Regex.IsMatch(written, @"^InvalidatorShotGuard = true\s*$", RegexOptions.Multiline));
            Check("settings import: CompatShield's keys are not written to the new file",
                !Regex.IsMatch(written, @"^(ErrorLoopGuards|StuckSoundFixes|RexFlowerFixes|MonsterLimit|OrphanLoopGuard|HookChurnFixes)\s*=", RegexOptions.Multiline));

            // Second launch: the piece's own file wins; the old file is not read again.
            File.WriteAllText(old, File.ReadAllText(old).Replace("= false", "= true"));
            var again = Load(a);
            Check("settings import: later launches keep the piece's own values and log nothing", OffIn(again).SequenceEqual(Imported) && both.Count == 0);

            // Each old key alone: exactly its guards change, and the lines name them.
            bool each = true;
            foreach (var oldKey in OldKeys) {
                var dir = Directory.CreateDirectory(Path.Combine(root, "k-" + oldKey)).FullName;
                File.WriteAllText(Path.Combine(dir, SettingsImport.OldFileName), "[x]\n" + oldKey + " = false\n");
                var one = Load(dir);
                var want = Keys.Where(k => OldKeyOf(k) == oldKey).ToList();
                bool ok = OffIn(one).SequenceEqual(want) && one.OffGuards().SequenceEqual(want)
                    && info.Count == 1 && info[0] == $"First launch: copied {want.Count} of 14 settings from local.compatshield.cfg ({oldKey} = false)"
                    && warns.Count == 1 && warns[0] == OffLine(want);
                if (!ok) { Console.WriteLine("    " + oldKey + ": off " + string.Join(",", OffIn(one))); Show(); }
                each &= ok;
            }
            Check("settings import: each CompatShield key alone sets exactly its guards (7, then 1 each), with the it/them wording", each);

            // Everything on in the old file: copied, nothing to warn about.
            var t = Directory.CreateDirectory(Path.Combine(root, "t")).FullName;
            File.WriteAllText(Path.Combine(t, SettingsImport.OldFileName), string.Join("\n", OldKeys.Select(k => k + " = true")) + "\n");
            var allOn = Load(t);
            Check("settings import: values that are on come over with no warning", Values(allOn).All(v => v) && info.Count == 1
                && info[0].StartsWith("First launch: copied 13 of 14 settings") && warns.Count == 0);

            // No old file: defaults, said once.
            var b = Directory.CreateDirectory(Path.Combine(root, "b")).FullName;
            var fresh = Load(b);
            Check("settings import: no old file means every guard on, said once",
                Values(fresh).All(v => v) && both.Count == 1 && info[0] == "First launch: no local.compatshield.cfg to copy from, so every guard starts on");

            // Old file with none of the keys.
            var c = Directory.CreateDirectory(Path.Combine(root, "c")).FullName;
            File.WriteAllText(Path.Combine(c, SettingsImport.OldFileName), "[1. Spawns and Enemies]\nMonsterLimit = 20\nOrphanLoopGuard = false\n");
            var none = Load(c);
            Check("settings import: an old file without these keys is said once", Values(none).All(v => v) && both.Count == 1
                && info[0] == "First launch: local.compatshield.cfg has none of these settings, so every guard starts on");

            // A value that can't be read: its guards stay on, it isn't counted, and one warning names it once.
            var e2 = Directory.CreateDirectory(Path.Combine(root, "e")).FullName;
            File.WriteAllText(Path.Combine(e2, SettingsImport.OldFileName), "[x]\nErrorLoopGuards = maybe\nStunDurationFix = false\n");
            var bad = Load(e2);
            Show();
            Check("settings import: an unreadable value keeps its guards on and the other values still come over",
                OffIn(bad).SequenceEqual(new[] { "StunDurationFix" }));
            Check("settings import: ... it isn't counted as copied", info.Count == 1 && info[0] == "First launch: copied 1 of 14 settings from local.compatshield.cfg (StunDurationFix = false)");
            Check("settings import: ... and one warning names it once, then the off warning",
                warns.Count == 2 && warns[0] == "First launch: 1 value(s) in local.compatshield.cfg couldn't be read, so the guards they set stay on: ErrorLoopGuards = maybe"
                && warns[1] == OffLine(new[] { "StunDurationFix" }));

            var u = Directory.CreateDirectory(Path.Combine(root, "u")).FullName;
            File.WriteAllText(Path.Combine(u, SettingsImport.OldFileName), "[x]\nErrorLoopGuards = maybe\n");
            var onlyBad = Load(u);
            Show();
            Check("settings import: with only unreadable values there is no 'has none of these settings' line, just the warning",
                Values(onlyBad).All(v => v) && info.Count == 0 && warns.Count == 1 && warns[0].Contains("couldn't be read, so the guards they set stay on: ErrorLoopGuards = maybe"));

            // The old file is there but locked: defaults this time, the piece's file isn't written, so the next launch copies.
            var l = Directory.CreateDirectory(Path.Combine(root, "l")).FullName;
            var lockedOld = Path.Combine(l, SettingsImport.OldFileName);
            File.WriteAllText(lockedOld, "[x]\nErrorLoopGuards = false\n");
            Settings locked;
            using (new FileStream(lockedOld, FileMode.Open, FileAccess.Read, FileShare.None)) locked = Load(l);
            Show();
            Check("settings import: a locked old file gives one warning and every guard on",
                Values(locked).All(v => v) && info.Count == 0 && warns.Count == 1 && warns[0].Contains("is there but couldn't be read"));
            Check("settings import: ... and Mentalize.GameGuards.cfg isn't written", !File.Exists(Path.Combine(l, Settings.FileName)));
            var unlocked = Load(l);
            Check("settings import: the next launch, unlocked, copies it", OffIn(unlocked).SequenceEqual(Keys.Take(7))
                && info.Count == 1 && info[0].StartsWith("First launch: copied 7 of 14") && File.Exists(Path.Combine(l, Settings.FileName)));
        } finally {
            try { Directory.Delete(root, true); } catch { }
        }

        // The summary and the list of guards that are off.
        var sum = Settings.Defaults().Summary();
        Console.WriteLine("  " + sum);
        Check("settings summary: every guard on, in file order", sum == "Settings: on: " + string.Join(", ", Keys) + ".");
        var mixed = new Settings { QuitCrashGuard = false, BlastTargetGuard = false };
        Check("settings summary: some off are listed after the ones on, both in file order",
            mixed.Summary() == "Settings: on: " + string.Join(", ", Keys.Where(k => k != "QuitCrashGuard" && k != "BlastTargetGuard")) + "; off: BlastTargetGuard, QuitCrashGuard."
            && mixed.OffGuards().SequenceEqual(new[] { "BlastTargetGuard", "QuitCrashGuard" }) && mixed.AnyOn);
        var off = new Settings();
        foreach (var k in Keys) typeof(Settings).GetField(k).SetValue(off, false);
        Check("settings summary: all off reads 'every guard is off' and AnyOn is false", off.Summary() == "Settings: every guard is off." && !off.AnyOn && off.OffGuards().SequenceEqual(Keys));
        Check("settings summary: one guard on is enough for AnyOn", new Settings { StunDurationFix = true, BlastTargetGuard = false }.AnyOn);

        // His profile: the first launch there should find all seven keys. Read only.
        var real = Path.Combine(profile, "config", SettingsImport.OldFileName);
        if (!File.Exists(real)) { Skip("settings real: no local.compatshield.cfg in the profile"); return; }
        var found = SettingsImport.Read(real, OldKeys, out bool unreadable);
        Console.WriteLine("  profile values: " + SettingsImport.Describe(found, OldKeys));
        Check("settings real: the profile's local.compatshield.cfg has the seven keys to copy, each a readable bool",
            !unreadable && OldKeys.All(found.ContainsKey) && OldKeys.All(k => bool.TryParse(found[k], out _)));
    }

    // ---------- stepaside: leave a guard to CompatShield while its copy is on ----------

    static readonly string[] ShieldFields = { "orphanLoopGuard", "quitCrashGuard", "errorLoopGuards", "assetRedirect", "blastTargetGuard", "statsRetryGuard",
        "overlapHitGuard", "dotTickGuard", "bulletHitGuard", "totemTetherGuard", "flowerRootFix", "stunDurationFix" };
    static readonly string[] ShieldClasses = { "SoundTracer", "QuitCrashGuard", "HookReelGuard", "AssetRedirect", "BlastTargetGuard", "StatsRetryGuard",
        "OverlapHitGuard", "DotTickGuard", "BulletHitGuard", "TotemTetherGuard", "FlowerRootFix", "StunDurationFix" };
    static readonly string[] GameKeys = { "OrphanSoundGuard", "QuitCrashGuard", "HookReelGuard", "MovedAssetRedirect", "BlastTargetGuard", "StatsRetryGuard",
        "OverlapHitGuard", "DotTickGuard", "BulletHitGuard", "TotemTetherGuard", "RexFlowerRootFix", "StunDurationFix" };

    static void SetShield(bool on) {
        foreach (var f in ShieldFields) typeof(CompatShield.CompatShieldPatcher).GetField(f).SetValue(null, on);
    }

    static string SkipLine(string entry) {
        string key = entry == "HookReelGuard" ? "ErrorLoopGuards" : entry == "OutdatedHookGuard" ? "OutdatedHookGuard" : OldKeyOf(entry);
        string also = key == "ErrorLoopGuards" ? "; that also turns off CompatShield's error-loop guards for single mods"
            : key == "StuckSoundFixes" ? "; that also turns off CompatShield's other stuck-sound entries"
            : key == "RexFlowerFixes" ? "; that also turns off CompatShield's Ancient Scepter flower entry"
            : key == "OutdatedHookGuard" ? "; that also turns off CompatShield's item-text entry that relies on it" : "";
        return $"{entry}: CompatShield's copy is on, skipped (set {key} = false in local.compatshield.cfg to hand it to Game Guards{also})";
    }

    static void StepAsideCheck() {
        var on = Settings.Defaults();
        Check("stepaside: the plan covers the 12 guards applied at the first plugin, in CompatShield's order, with CompatShield's names for them",
            Plan.GameEntries.SequenceEqual(GameKeys) && Plan.Entries.Select(r => r[1]).SequenceEqual(ShieldClasses) && Plan.Entries.Select(r => r[2]).SequenceEqual(ShieldFields)
            && Plan.Entries.All(r => r.Length == 4));
        Check("stepaside: every plan entry is a setting, and the only settings without one are InvalidatorShotGuard (new, no CompatShield copy) and OutdatedHookGuard",
            Keys.Except(Plan.GameEntries).SequenceEqual(new[] { "InvalidatorShotGuard", "OutdatedHookGuard" }) && Plan.GameEntries.All(Keys.Contains));
        var none = Plan.For(on, CompatShieldCheck.From(null), false);
        Check("stepaside: without CompatShield every guard runs and nothing is logged", Plan.GameEntries.All(none.Run) && none.SteppedAside.Count == 0);
        var nul = Plan.For(on, null, false);
        Check("stepaside: no CompatShield check at all (null) means every guard runs", Plan.GameEntries.All(nul.Run) && nul.SteppedAside.Count == 0);
        Check("stepaside: OutdatedHookGuard is never a plan entry (it goes in on its own path)", !none.Run("OutdatedHookGuard"));

        var shield = CompatShieldCheck.From(typeof(Program).Assembly);   // this harness carries a CompatShield stand-in
        Check("stepaside: the stand-in is seen as CompatShield", shield.Present);
        SetShield(true);
        var all = Plan.For(on, shield, true);
        foreach (var line in all.SteppedAside.Values) Console.WriteLine("  " + line);
        Check("stepaside: with CompatShield's copies on, every guard is left to it", !Plan.GameEntries.Any(all.Run) && all.SteppedAside.Count == 13);
        Check("stepaside: each skip line names the CompatShield key that hands it over",
            all.SteppedAside.All(kv => kv.Value == SkipLine(kv.Key)) && all.SteppedAside["OrphanSoundGuard"].Contains("set StuckSoundFixes = false")
            && all.SteppedAside["RexFlowerRootFix"].Contains("set RexFlowerFixes = false") && all.SteppedAside["DotTickGuard"].Contains("set ErrorLoopGuards = false"));

        SetShield(false);
        var offs = Plan.For(on, shield, false);
        Check("stepaside: with CompatShield's copies off, every guard runs here", Plan.GameEntries.All(offs.Run) && offs.SteppedAside.Count == 0);

        bool each = true;
        for (int i = 0; i < ShieldFields.Length; i++) {
            SetShield(false);
            typeof(CompatShield.CompatShieldPatcher).GetField(ShieldFields[i]).SetValue(null, true);
            var p = Plan.For(on, shield, false);
            each &= Plan.GameEntries.Where(e => !p.Run(e)).SequenceEqual(new[] { GameKeys[i] }) && p.SteppedAside.Keys.SequenceEqual(new[] { GameKeys[i] });
        }
        Check("stepaside: guards are weighed one by one, each by its own CompatShield field (errorLoopGuards is HookReelGuard's)", each);

        SetShield(true);
        var mine = new Settings();
        foreach (var k in Keys) typeof(Settings).GetField(k).SetValue(mine, false);
        var mineOff = Plan.For(mine, shield, true);
        Check("stepaside: a guard that is off here runs nowhere and logs nothing, whatever CompatShield does",
            !Plan.GameEntries.Any(mineOff.Run) && mineOff.SteppedAside.Count == 0);
        var partOff = Plan.For(new Settings { BlastTargetGuard = false }, CompatShieldCheck.From(null), false);
        Check("stepaside: without CompatShield a guard that is off here doesn't run and the rest do",
            !partOff.Run("BlastTargetGuard") && Plan.GameEntries.Where(e => e != "BlastTargetGuard").All(partOff.Run));

        // OutdatedHookGuard: its copy in CompatShield is a local, so only the argument (Harmony finalizer owner) decides.
        var hookOnly = Plan.For(on, CompatShieldCheck.From(null), true);
        Check("stepaside: OutdatedHookGuard steps aside when CompatShield's hook guard is on, even with no CompatShield fields to read",
            hookOnly.SteppedAside.Keys.SequenceEqual(new[] { "OutdatedHookGuard" }) && hookOnly.SteppedAside["OutdatedHookGuard"] == SkipLine("OutdatedHookGuard")
            && Plan.GameEntries.All(hookOnly.Run));
        Check("stepaside: ... and not when it's off, whatever CompatShield's other fields say", !Plan.For(on, shield, false).SteppedAside.ContainsKey("OutdatedHookGuard"));
        Check("stepaside: ... and never when it's off here", !Plan.For(new Settings { OutdatedHookGuard = false }, shield, true).SteppedAside.ContainsKey("OutdatedHookGuard"));

        // A CompatShield build that dropped a class, and one whose setting can't be read.
        var ab = AppDomain.CurrentDomain.DefineDynamicAssembly(new AssemblyName("CompatShieldPartial"), AssemblyBuilderAccess.Run);
        var mb = ab.DefineDynamicModule("CompatShieldPartial");
        var pt = mb.DefineType("CompatShield.CompatShieldPatcher", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
        foreach (var f in ShieldFields.Where(f => f != "stunDurationFix")) pt.DefineField(f, typeof(bool), FieldAttributes.Public | FieldAttributes.Static);
        pt.DefineField("stunDurationFix", typeof(int), FieldAttributes.Public | FieldAttributes.Static);   // not a bool: can't be read as a setting
        var patcherType = pt.CreateType();
        foreach (var f in ShieldFields.Where(f => f != "stunDurationFix")) patcherType.GetField(f).SetValue(null, f != "statsRetryGuard");
        foreach (var cls in ShieldClasses.Where(x => x != "FlowerRootFix"))
            mb.DefineType("CompatShield." + cls, TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed).CreateType();
        var partial = CompatShieldCheck.From(ab);
        var pp = Plan.For(on, partial, false);
        foreach (var line in pp.SteppedAside.Values) Console.WriteLine("  partial: " + line);
        Check("stepaside: a CompatShield build without the guard's class (already dropped) leaves that guard here",
            pp.Run("RexFlowerRootFix") && !pp.SteppedAside.ContainsKey("RexFlowerRootFix"));
        Check("stepaside: a setting field that can't be read counts as on (patching twice is worse)", !pp.Run("StunDurationFix") && pp.SteppedAside.ContainsKey("StunDurationFix"));
        Check("stepaside: ... and the others still follow their fields (statsRetryGuard off: runs here)",
            pp.Run("StatsRetryGuard") && Plan.GameEntries.Where(e => e != "RexFlowerRootFix" && e != "StatsRetryGuard").All(e => !pp.Run(e) && pp.SteppedAside.ContainsKey(e)));
        Check("stepaside: a field that isn't there at all counts as on", shield.Bool("noSuchField"));

        // The real CompatShield: the classes and setting fields this piece looks for are still there.
        var src = Path.Combine(CompatShieldRepo(), "CompatShield.cs");
        if (!File.Exists(src)) { Skip("stepaside real: CompatShield.cs not found at " + src); }
        else {
            var text = File.ReadAllText(src);
            int start = text.IndexOf("public static class CompatShieldPatcher", StringComparison.Ordinal);
            var close = Regex.Match(text.Substring(Math.Max(start, 0)), @"\r?\n    \}\r?\n");
            var patcher = start >= 0 && close.Success ? text.Substring(start, close.Index) : "";
            Check("stepaside real: CompatShield.cs declares every class named in Plan.Entries",
                Plan.Entries.All(r => Regex.IsMatch(text, @"(?m)^\s*(public |internal )?static class " + r[1] + @"\b")));
            Check("stepaside real: CompatShieldPatcher declares every setting field named in Plan.Entries as a static bool",
                patcher.Length > 0 && Plan.Entries.All(r => Regex.IsMatch(patcher, @"static bool\b[^;(]*\b" + r[2] + @"\b")));
            Check("stepaside real: each of those fields is bound to the key its skip line names",
                Plan.Entries.All(r => Regex.IsMatch(patcher, @"\b" + r[2] + @"\s*=[^;]*cfg\.Bind\([^;,]*,\s*""" + r[3] + @"""")));
            Check("stepaside real: CompatShield's hook guard is set by OutdatedHookGuard and goes in under the Harmony id this piece looks for",
                Regex.IsMatch(patcher, @"bool hookGuard = cfg\.Bind\([^;,]*,\s*""OutdatedHookGuard""") && patcher.Contains("HookShield.Apply(harmony)")
                && patcher.Contains("new Harmony(\"" + Patcher.CompatShieldHarmonyId + "\")"));
        }
        var built = Path.Combine(CompatShieldRepo(), @"bin\Release\netstandard2.1\CompatShield.dll");
        if (!File.Exists(built)) { Skip("stepaside real: no CompatShield build at " + built); return; }
        using (var m = Cecil.ModuleDefinition.ReadModule(built)) {
            var pd = m.GetType("CompatShield.CompatShieldPatcher");
            Check("stepaside real: the CompatShield build has the classes (namespace CompatShield) and static bool fields this piece reads",
                pd != null && Plan.Entries.All(r => m.GetType("CompatShield." + r[1]) != null
                    && pd.Fields.Any(f => f.Name == r[2] && f.IsStatic && f.FieldType.FullName == "System.Boolean")));
        }
    }

    // ---------- dispatch: when the guards go in ----------

    static readonly Dictionary<string, string[]> Marks = new Dictionary<string, string[]> {
        ["OrphanSoundGuard"] = new[] { "Sound tracer", "Orphan loop guard" },
        ["QuitCrashGuard"] = new[] { "Quit crash guard" },
        ["HookReelGuard"] = new[] { "Hook reel guard", "a hook with a missing owner or victim" },
        ["MovedAssetRedirect"] = new[] { "Asset redirect", "Assets:" },
        ["BlastTargetGuard"] = new[] { "Blast guard" },
        ["StatsRetryGuard"] = new[] { "Stats guard" },
        ["OverlapHitGuard"] = new[] { "Overlap guard" },
        ["DotTickGuard"] = new[] { "DoT guard" },
        ["BulletHitGuard"] = new[] { "Bullet guard" },
        ["TotemTetherGuard"] = new[] { "Totem tether guard", "a sacrifice totem whose first pick is gone" },
        ["RexFlowerRootFix"] = new[] { "REX flower" },
        ["StunDurationFix"] = new[] { "Freeze/stun", "Stun duration fix" },
    };

    static int FirstMark(List<string> lines, string entry) =>
        lines.FindIndex(l => !l.Contains("CompatShield's copy is on") && (Marks[entry].Any(l.Contains) || l.Contains("] " + entry + " not applied:")));

    static void DispatchCheck() {
        var all = new List<string>();
        BepInEx.Logging.Logger.Listeners.Add(new Listener(all));
        List<string> Mine(int from) => all.Skip(from).Where(l => l.Contains(":GameGuards] ")).ToList();
        var me = typeof(Program).Assembly;
        var root = TempDir("dispatch");
        typeof(BepInEx.Paths).GetProperty("ConfigPath").SetValue(null, root);
        // The piece's own file, so Finish reads it instead of importing. The sound and asset guards are off in most parts: their
        // Apply loads the real Wwise and Addressables DLLs (the tracer and assetredirect modes cover those two).
        void Cfg(params string[] offKeys) => File.WriteAllText(Path.Combine(root, Settings.FileName), string.Join("\n",
            Settings.All.GroupBy(e => e.Section).SelectMany(g => new[] { "[" + g.Key + "]" }.Concat(g.Select(e => e.Key + " = " + (offKeys.Contains(e.Key) ? "false" : "true")))))
            + "\n");
        Assembly game = null; CompatShieldCheck shield = null; bool csHook = false; int applied = 0, asked = 0;
        void Arm(CompatShieldCheck cs, bool hookOn) {
            Patcher.ResetForTest();
            game = null; shield = cs; csHook = hookOn; applied = 0; asked = 0;
            Patcher.IsPlugin = a => a == me;
            Patcher.Game = () => game;
            Patcher.ReadCompatShield = () => shield;
            Patcher.CompatShieldHookGuardOn = () => { asked++; return csHook; };
            Patcher.ApplyHookGuard = h => applied++;
            all.Clear();
        }
        int gameDone() => (int)typeof(Patcher).GetField("gameDone", All).GetValue(null);
        string[] soundAndAssets = { "OrphanSoundGuard", "MovedAssetRedirect" };
        var applying = GameKeys.Except(soundAndAssets).ToList();
        try {
            // A. No CompatShield: the hook guard goes in at Finish, the game guards at the first plugin with the game loaded.
            Cfg(soundAndAssets);
            Arm(CompatShieldCheck.From(null), false);
            Patcher.Finish();
            var fin = Mine(0);
            foreach (var l in fin) Console.WriteLine("  A finish: " + l);
            Check("dispatch: Finish reads the settings and logs the summary",
                fin.Any(l => l == "[Info:GameGuards] Settings: on: " + string.Join(", ", Keys.Except(soundAndAssets)) + "; off: MovedAssetRedirect, OrphanSoundGuard."));
            Check("dispatch: without CompatShield the hook guard goes in at Finish (HookGuardRuns 1)", Patcher.HookGuardRuns == 1 && applied == 1
                && fin.Count(l => l.Contains("Outdated hooks: a hook a game update broke is skipped")) == 1);
            Check("dispatch: ... and no game guard yet (GameGuardRuns 0)", Patcher.GameGuardRuns == 0);
            int n = all.Count;
            Patcher.OnAssemblyLoad(typeof(object).Assembly);
            Check("dispatch: a non-plugin load changes nothing (GameGuardRuns 0)", all.Count == n && Patcher.GameGuardRuns == 0 && gameDone() == 0);
            Patcher.OnAssemblyLoad(me);
            Check("dispatch: a plugin load before the game is loaded changes nothing and doesn't use up the first-plugin turn",
                all.Count == n && Patcher.GameGuardRuns == 0 && gameDone() == 0 && asked == 0);
            game = me;   // the stand-ins play RoR2 here
            Patcher.OnAssemblyLoad(me);
            var first = Mine(n);
            foreach (var l in first) Console.WriteLine("  A first plugin: " + l);
            var at = applying.Select(e => FirstMark(first, e)).ToList();
            Console.WriteLine("  first line of each guard: " + string.Join(", ", applying.Select((e, i) => e + "@" + at[i])));
            Check("dispatch: the first plugin load with the game loaded applies the game guards once (GameGuardRuns 1)", Patcher.GameGuardRuns == 1 && gameDone() == 1);
            Check("dispatch: ... each guard that is on says something, in CompatShield's order", at.All(i => i >= 0) && at.Zip(at.Skip(1), (x, y) => x < y).All(ok => ok));
            Check("dispatch: ... guards that are off say nothing", soundAndAssets.All(e => FirstMark(first, e) < 0));
            Check("dispatch: ... and the hook guard isn't applied again (HookGuardRuns still 1)", Patcher.HookGuardRuns == 1 && applied == 1);
            Check("dispatch: a guard that can't go in is logged, not thrown", !all.Any(l => l.Contains("] Not applied: ")) && first.Any(l => l.Contains("not applied")));
            n = all.Count;
            Patcher.OnAssemblyLoad(me);
            Patcher.OnAssemblyLoad(me);
            Check("dispatch: later plugin loads apply nothing again (GameGuardRuns still 1, HookGuardRuns still 1)",
                Patcher.GameGuardRuns == 1 && Patcher.HookGuardRuns == 1 && Mine(n).Count == 0);

            // B. CompatShield loaded with its copies off: everything goes in here, the hook guard at the first plugin.
            Cfg(soundAndAssets);
            Arm(CompatShieldCheck.From(me), false);
            SetShield(false);
            Patcher.Finish();
            Check("dispatch: with CompatShield loaded and its hook guard off, the hook guard goes in at Finish, once (HookGuardRuns 1)",
                Patcher.HookGuardRuns == 1 && applied == 1 && asked == 1 && Mine(0).Count(l => l.Contains("Outdated hooks:")) == 1);
            n = all.Count;
            game = me;
            Patcher.OnAssemblyLoad(me);
            var b = Mine(n);
            Check("dispatch: ... the first plugin applies the game guards (GameGuardRuns 1) and doesn't touch the hook guard again",
                Patcher.GameGuardRuns == 1 && applying.All(e => FirstMark(b, e) >= 0) && Patcher.HookGuardRuns == 1 && applied == 1 && asked == 1
                && b.Count(l => l.Contains("Outdated hooks:")) == 0);
            Patcher.OnAssemblyLoad(me);
            Check("dispatch: ... once (HookGuardRuns 1, GameGuardRuns 1 after another plugin)", Patcher.HookGuardRuns == 1 && Patcher.GameGuardRuns == 1 && asked == 1);

            // C. CompatShield loaded with its copies on, its hook guard too: only the skip lines, in order, nothing applied.
            Cfg();
            Arm(CompatShieldCheck.From(me), true);
            SetShield(true);
            Patcher.Finish();
            var cFin = Mine(0);
            Check("dispatch: with CompatShield's hook guard on, Finish logs the hook guard's skip line once and applies nothing",
                cFin.Count(l => l == "[Info:GameGuards] " + SkipLine("OutdatedHookGuard")) == 1 && Patcher.HookGuardRuns == 0 && applied == 0 && asked == 1);
            n = all.Count;
            game = me;
            Patcher.OnAssemblyLoad(me);
            var c = Mine(n);
            foreach (var l in c) Console.WriteLine("  C first plugin: " + l);
            // InvalidatorShotGuard has no CompatShield copy, so it goes in either way (here it can't find the stand-ins' run event).
            var cNew = c.Where(l => l.Contains("Invalidator shot guard")).ToList();
            var skipOrder = c.Except(cNew).Select(l => GameKeys.FirstOrDefault(e => l == "[Info:GameGuards] " + SkipLine(e))).ToList();
            Check("dispatch: with CompatShield's copies on, the first plugin logs the 12 game skip lines in order, then goes on to InvalidatorShotGuard",
                skipOrder.All(e => e != null) && skipOrder.SequenceEqual(GameKeys) && asked == 1 && cNew.Count == 1 && c.Last() == cNew[0]);
            Check("dispatch: ... and applies nothing (HookGuardRuns 0, GameGuardRuns 1)", Patcher.HookGuardRuns == 0 && applied == 0 && Patcher.GameGuardRuns == 1
                && GameKeys.All(e => FirstMark(c, e) < 0));
            Patcher.OnAssemblyLoad(me);
            Check("dispatch: ... and later plugins don't repeat the skip lines", Mine(n).Count == c.Count && Patcher.HookGuardRuns == 0);

            // D. OutdatedHookGuard off here: never applied, never mentioned.
            Cfg("OutdatedHookGuard", "OrphanSoundGuard", "MovedAssetRedirect");
            Arm(CompatShieldCheck.From(null), false);
            Patcher.Finish();
            game = me;
            Patcher.OnAssemblyLoad(me);
            Check("dispatch: with OutdatedHookGuard off, the hook guard is neither applied nor mentioned (HookGuardRuns 0)",
                Patcher.HookGuardRuns == 0 && applied == 0 && !Mine(0).Any(l => l.Contains("Outdated hooks:") || l.Contains("OutdatedHookGuard:")) && Patcher.GameGuardRuns == 1);

            // E. Every guard off: Finish says so and stops.
            Cfg(Keys);
            Arm(CompatShieldCheck.From(null), false);
            Patcher.Finish();
            Check("dispatch: with every guard off, Finish says nothing is patched and applies nothing",
                Mine(0).Any(l => l == "[Info:GameGuards] Every guard is off, so nothing is patched") && Patcher.HookGuardRuns == 0 && applied == 0);

            // F. An error on the dispatch path is logged, never thrown into the assembly load.
            Cfg(soundAndAssets);
            Arm(CompatShieldCheck.From(null), false);
            Patcher.Game = () => throw new InvalidOperationException("game lookup failed");
            Exception escaped = null;
            try { Patcher.OnAssemblyLoad(me); } catch (Exception e) { escaped = e; }
            Check("dispatch: an error at the first plugin is logged as 'Not applied', not thrown", escaped == null
                && Mine(0).Any(l => l.StartsWith("[Error:GameGuards] Not applied: System.InvalidOperationException: game lookup failed")) && Patcher.GameGuardRuns == 0);
        } finally {
            Patcher.ResetForTest();
            try { Directory.Delete(root, true); } catch { }
        }
    }

    // ---------- dispatchguard: shieldtest's check, pointed at this piece's Patcher ----------

    static int DispatchGuardCheck() {
        int fail = 0; void C(string n, bool ok) { Console.WriteLine((ok ? "PASS " : "FAIL ") + n); if (!ok) fail++; }
        EnsureShieldLogger(); var logs = new List<string>(); var listener = new Listener(logs); BepInEx.Logging.Logger.Listeners.Add(listener);
        var guard = typeof(GameGuards.Patcher).GetMethod("Guarded", BindingFlags.NonPublic | BindingFlags.Static); int next = 0;
        guard.Invoke(null, new object[] { "DispatchStandIn", (Action)(() => throw new InvalidOperationException("stand-in")) });
        guard.Invoke(null, new object[] { "NextStandIn", (Action)(() => next++) }); BepInEx.Logging.Logger.Listeners.Remove(listener);
        C("dispatchguard: throwing apply logs not applied with exception type and message", logs.Any(x => x.Contains("DispatchStandIn not applied") && x.Contains("InvalidOperationException") && x.Contains("stand-in")));
        C("dispatchguard: next apply runs and exception does not escape", next == 1);
        C("dispatchguard: a repeated WarnOnce key logs one warning", WarningOnceCheck("test-dispatchguard"));

        // shieldtest reads ApplyModFixes line by line; here a call counts as wrapped while a Guarded( call it is in is still open.
        var text = File.ReadAllText(GuardSource("Patcher.cs"));
        string Body(string start, string end) { int a = text.IndexOf(start, StringComparison.Ordinal), b = a < 0 ? -1 : text.IndexOf(end, a + 1, StringComparison.Ordinal); return a < 0 || b < 0 ? null : text.Substring(a, b - a); }
        int Opens(string s) => s.Count(ch => ch == '(') - s.Count(ch => ch == ')');
        int Wrapped(string body, out int calls) {
            calls = 0; int bad = 0, depth = 0;
            foreach (var line in body.Split('\n')) {
                int g = line.IndexOf("Guarded(", StringComparison.Ordinal);
                foreach (Match call in Regex.Matches(line, @"\.Apply\(|\bApplyHookGuard\(|\.Configure\(")) {
                    calls++;
                    if (!(depth > 0 || (g >= 0 && call.Index > g) || line.TrimStart().StartsWith("try"))) bad++;
                }
                depth = depth > 0 ? depth + Opens(line) : g >= 0 ? Opens(line.Substring(g)) : 0;
            }
            return bad;
        }
        var apply = Body("internal static void ApplyGameGuards(", "static void Guarded(");
        var hook = Body("static void TryHookGuard(", "/// <summary>The guards CompatShield applied");
        int applyCalls = 0, hookCalls = 0;
        C("dispatchguard: every Apply call in ApplyGameGuards and TryHookGuard is wrapped by Guarded or try",
            apply != null && hook != null && Wrapped(apply, out applyCalls) == 0 && Wrapped(hook, out hookCalls) == 0 && applyCalls == 13 && hookCalls == 1);

        // The same in the build: no Apply is called from ApplyGameGuards itself; each lambda goes straight to Guarded.
        using (var m = Cecil.ModuleDefinition.ReadModule(typeof(Patcher).Assembly.Location)) {
            var p = m.GetType("GameGuards.Patcher");
            bool Ok(string method, int want, Func<Cecil.MethodReference, bool> isApply) {
                var md = p.Methods.First(x => x.Name == method);
                var ins = md.Body.Instructions.ToList();
                bool direct = ins.Any(i => i.Operand is Cecil.MethodReference r && (i.OpCode.Code == Cil.Code.Call || i.OpCode.Code == Cil.Code.Callvirt) && isApply(r));
                var fns = ins.Where(i => i.OpCode.Code == Cil.Code.Ldftn).ToList();
                bool toGuarded = fns.All(f => ins.Skip(ins.IndexOf(f) + 1).Take(4).Any(i => i.Operand is Cecil.MethodReference r && r.Name == "Guarded"));
                var lambdas = fns.Select(f => ((Cecil.MethodReference)f.Operand).Resolve()).Where(x => x != null).ToList();
                int inLambdas = lambdas.Sum(l => l.Body.Instructions.Count(i => i.Operand is Cecil.MethodReference r && isApply(r)));
                return !direct && toGuarded && fns.Count == want && inLambdas == want;
            }
            C("dispatchguard: in the build, ApplyGameGuards calls no Apply itself and passes 13 lambdas, one Apply each, to Guarded",
                Ok("ApplyGameGuards", 13, r => r.Name == "Apply" && r.DeclaringType.Namespace == "GameGuards"));
            C("dispatchguard: ... and TryHookGuard passes its one hook-guard call to Guarded",
                Ok("TryHookGuard", 1, r => r.Name == "Invoke" && r.DeclaringType.Name.StartsWith("Action")));
        }
        return fail;
    }

    // ---------- hookdefer: hooks an unofficial patch skips itself are left to that patch ----------

    static void HookDeferCheck(string profile) {
        var logs = new List<string>();
        BepInEx.Logging.Logger.Listeners.Add(new Listener(logs));
        var hs = typeof(Patcher).Assembly.GetType("GameGuards.HookShield");
        var add = hs.GetMethod("AddFinalizer", BindingFlags.NonPublic | BindingFlags.Static);
        var remove = hs.GetMethod("RemoveFinalizer", BindingFlags.NonPublic | BindingFlags.Static);
        Check("hookdefer: the guard's two finalizers are there", add != null && remove != null);
        var target = typeof(Game).GetMethod(nameof(Game.SetCurrentLanguage));
        Exception Run(MethodInfo fin, Exception e) => (Exception)fin.Invoke(null, new object[] { e, new object[] { target, new OldHook(OldHandler) } });
        var original = HookShield.LeftToOwnPatch;
        var asked = new List<string>();
        bool own = false;
        HookShield.LeftToOwnPatch = o => { asked.Add(o); return own; };
        try {
            var outdated = new InvalidOperationException("Parameter #0 of hook for System.Void Game::SetCurrentLanguage(System.String,System.Boolean) doesn't match");
            var gone = new TargetInvocationException(new TypeLoadException("Could not resolve type with token 01000156 from typeref (expected class 'orig_FireProjectile' in assembly '')"));
            var goneHook = new TypeLoadException("Could not resolve type (expected class 'hook_FireProjectile' in assembly '')");
            var empty = new InvalidOperationException("Stack empty.");
            var unrelated = new Exception[] { new ArgumentException("bad argument"), new InvalidOperationException("Something else went wrong"),
                new TypeLoadException("some unrelated type load failure"), new NullReferenceException() };

            own = false;
            Check("hookdefer: a normal mod's outdated hook is swallowed (null)", Run(add, outdated) == null);
            Check("hookdefer: ... the owner asked about is the hook's own assembly", asked.Count == 1 && asked[0] == "ggtest");
            Check("hookdefer: ... and the skip is logged once as a warning", logs.Count(l => l.StartsWith("[Warning:GameGuards] Skipped an outdated hook so the mod can keep loading: ggtest -> Game.SetCurrentLanguage")) == 1);
            Check("hookdefer: a normal mod's hook with a hook type the update removed is swallowed (orig_ and hook_)", Run(add, gone) == null && Run(add, goneHook) == null);
            Check("hookdefer: a normal mod's 'Stack empty' on remove is swallowed", Run(remove, empty) == null);

            own = true;
            int logged = logs.Count;
            Check("hookdefer: when the owner's patch handles it, the outdated hook's exception comes back unchanged", ReferenceEquals(Run(add, outdated), outdated));
            Check("hookdefer: ... the removed hook type too", ReferenceEquals(Run(add, gone), gone) && ReferenceEquals(Run(add, goneHook), goneHook));
            Check("hookdefer: ... and 'Stack empty' on remove", ReferenceEquals(Run(remove, empty), empty));
            Check("hookdefer: ... with nothing logged by this guard", logs.Count == logged);

            bool through = true;
            foreach (var mine in new[] { false, true }) {
                own = mine;
                foreach (var e in unrelated) through &= ReferenceEquals(Run(add, e), e) && ReferenceEquals(Run(remove, e), e);
                through &= ReferenceEquals(Run(remove, outdated), outdated) && ReferenceEquals(Run(add, empty), empty);
            }
            Check("hookdefer: unrelated exceptions always pass through, for either owner (and each finalizer only takes its own error)", through);
            asked.Clear();
            Check("hookdefer: no exception stays none, without asking about the owner", Run(add, null) == null && Run(remove, null) == null && asked.Count == 0);

            // Through the real HookEndpointManager.Add: what the owner's patch sees.
            var h = new Harmony("test.hookdefer");
            HookShield.Apply(h);
            own = true;
            Exception thrown = null;
            try { HookEndpointManager.Add(target, new OldHook(OldHandler)); } catch (Exception e) { thrown = e; }
            Check("hookdefer: through HookEndpointManager.Add, a hook left to its mod's patch still throws there", thrown is InvalidOperationException && thrown.Message.Contains("doesn't match"));
            own = false;
            thrown = null;
            try { HookEndpointManager.Add(target, new OldHook(OldHandler)); } catch (Exception e) { thrown = e; }
            Check("hookdefer: ... and any other mod's is skipped", thrown == null);
        } finally {
            HookShield.LeftToOwnPatch = original;
        }

        // The default rule.
        Check("hookdefer: the one mod with its own outdated-hook skip is TinkersSatchel, read from its unofficial patch's OutdatedHookGuard.skip",
            HookShield.OwnPatches.Length == 1 && HookShield.OwnPatches[0].SequenceEqual(new[] { "TinkersSatchel", "TinkersSatchelUnofficialPatch", "TinkersSatchelUnofficialPatch.OutdatedHookGuard", "skip" }));
        bool loaded = AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "TinkersSatchelUnofficialPatch");
        Check("hookdefer: without the patch loaded, the default leaves every hook to this guard",
            !loaded && !original("TinkersSatchel") && !original("ggtest") && !original("?"));

        // The real patch and mod, read with Cecil (never loaded).
        var patchers = Path.Combine(profile, "patchers");
        var patchDll = Directory.Exists(patchers) ? Directory.GetFiles(patchers, "TinkersSatchelUnofficialPatch.dll", SearchOption.AllDirectories).FirstOrDefault() : null;
        if (patchDll == null) Skip("hookdefer real: TinkersSatchelUnofficialPatch.dll isn't in the profile's patchers");
        else using (var m = Cecil.ModuleDefinition.ReadModule(patchDll)) {
            var t = m.GetType("TinkersSatchelUnofficialPatch.OutdatedHookGuard");
            var f = t?.Fields.FirstOrDefault(x => x.Name == "skip");
            Console.WriteLine("  patch: " + patchDll);
            Check("hookdefer real: the installed patch has TinkersSatchelUnofficialPatch.OutdatedHookGuard with a static bool skip",
                m.Assembly.Name.Name == "TinkersSatchelUnofficialPatch" && f != null && f.IsStatic && f.FieldType.FullName == "System.Boolean");
        }
        var plugins = Path.Combine(profile, "plugins");
        var modDll = Directory.Exists(plugins) ? Directory.GetFiles(plugins, "TinkersSatchel.dll", SearchOption.AllDirectories).FirstOrDefault() : null;
        if (modDll == null) Skip("hookdefer real: TinkersSatchel.dll isn't in the profile's plugins");
        else using (var m = Cecil.ModuleDefinition.ReadModule(modDll))
            Check("hookdefer real: the installed mod's assembly is named TinkersSatchel (the owner the rule matches)", m.Assembly.Name.Name == "TinkersSatchel");

        // A stand-in patch on disk with the same names: the default follows its switch.
        var dir = Path.Combine(Path.GetTempPath(), "ggtest-hookdefer-" + System.Diagnostics.Process.GetCurrentProcess().Id);
        Directory.CreateDirectory(dir);
        var an = new AssemblyName("TinkersSatchelUnofficialPatch");
        var ab = AppDomain.CurrentDomain.DefineDynamicAssembly(an, AssemblyBuilderAccess.Save, dir);
        var mb = ab.DefineDynamicModule(an.Name, an.Name + ".dll");
        var tb = mb.DefineType("TinkersSatchelUnofficialPatch.OutdatedHookGuard", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
        tb.DefineField("skip", typeof(bool), FieldAttributes.Public | FieldAttributes.Static);
        var pm = tb.DefineMethod("AddPrefix", MethodAttributes.Public | MethodAttributes.Static, typeof(bool), Type.EmptyTypes);
        var pil = pm.GetILGenerator();
        pil.Emit(OpCodes.Ldc_I4_1);
        pil.Emit(OpCodes.Ret);
        tb.CreateType();
        ab.Save(an.Name + ".dll");
        var standIn = Assembly.LoadFrom(Path.Combine(dir, an.Name + ".dll"));
        var skip = standIn.GetType("TinkersSatchelUnofficialPatch.OutdatedHookGuard").GetField("skip");
        skip.SetValue(null, true);
        bool flagOnly = original("TinkersSatchel");
        // The patch's prefix on HookEndpointManager.Add, as the real patch puts in (it always passes the call on here).
        var addMethod = typeof(HookEndpointManager).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .First(m => m.Name == "Add" && !m.IsGenericMethodDefinition && m.GetParameters().Length == 2);
        var standInHarmony = new Harmony("ggtest.hookdefer.standin");
        bool onYes, onOther, offNo;
        try {
            standInHarmony.Patch(addMethod, prefix: new HarmonyMethod(standIn.GetType("TinkersSatchelUnofficialPatch.OutdatedHookGuard").GetMethod("AddPrefix")));
            onYes = original("TinkersSatchel"); onOther = original("ggtest");
            skip.SetValue(null, false);
            offNo = original("TinkersSatchel");
        } finally {
            standInHarmony.UnpatchSelf();
        }
        Check("hookdefer: the patch's skip flag alone isn't enough; without its prefix on HookEndpointManager.Add this guard keeps the hook", !flagOnly);
        Check("hookdefer: with the patch loaded, its skip on and its prefix in, TinkersSatchel's hooks are left to it and nobody else's", onYes && !onOther);
        Check("hookdefer: with its skip off, this guard takes them back", !offNo);
    }

    // ---------- loadpath: nothing on the assembly-load path touches Unity ----------

    static string Shipped() => Environment.GetEnvironmentVariable("GGTEST_SHIPPED")
        ?? Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\..\..\..\bin\Release\netstandard2.1\GameGuards.dll"));

    static IEnumerable<Cil.Instruction> Body(Cecil.MethodDefinition md) => md?.HasBody == true ? md.Body.Instructions : Enumerable.Empty<Cil.Instruction>();

    static bool IsUnity(Cecil.TypeReference t) {
        var ns = t?.Namespace ?? "";
        if (t?.DeclaringType != null) ns = t.DeclaringType.Namespace ?? ns;
        return ns == "UnityEngine" || ns.StartsWith("UnityEngine.");
    }

    // Direct calls only, like CompatShield's check: a delegate made with ldftn (an event handler, a swappable Func) runs later,
    // off the load path. Touching a type's static field runs its static constructor, so those are followed too.
    static List<string> UnityCalls(Cecil.ModuleDefinition m, IEnumerable<Cecil.MethodDefinition> roots, HashSet<Cecil.MethodDefinition> reached) {
        var hits = new List<string>();
        var queue = new Queue<Cecil.MethodDefinition>(roots);
        var typesSeen = new HashSet<Cecil.TypeDefinition>();
        void TypeUsed(Cecil.TypeReference tr) {
            var td = tr as Cecil.TypeDefinition ?? (tr?.Scope == m ? tr.Resolve() : null);
            if (td == null || !typesSeen.Add(td)) return;
            foreach (var c in td.Methods.Where(x => x.IsConstructor && x.IsStatic)) queue.Enqueue(c);
        }
        var codes = new HashSet<Cil.Code> { Cil.Code.Call, Cil.Code.Callvirt, Cil.Code.Newobj,
            Cil.Code.Ldfld, Cil.Code.Ldsfld, Cil.Code.Stfld, Cil.Code.Stsfld, Cil.Code.Ldflda, Cil.Code.Ldsflda };
        while (queue.Count > 0) {
            var md = queue.Dequeue();
            if (md == null || !reached.Add(md)) continue;
            TypeUsed(md.DeclaringType);
            foreach (var ins in Body(md)) {
                if (!codes.Contains(ins.OpCode.Code) || !(ins.Operand is Cecil.MemberReference mr)) continue;
                if (IsUnity(mr.DeclaringType)) hits.Add($"{md.DeclaringType.Name}.{md.Name}: {ins.OpCode} {mr.FullName}");
                var def = ins.Operand as Cecil.MethodDefinition ?? (ins.Operand as Cecil.GenericInstanceMethod)?.ElementMethod as Cecil.MethodDefinition;
                if (def != null) queue.Enqueue(def);
                if (ins.Operand is Cecil.FieldReference fr) TypeUsed(fr.DeclaringType);
            }
        }
        return hits;
    }

    static IEnumerable<Cecil.TypeDefinition> WithNested(Cecil.TypeDefinition t) =>
        t == null ? Enumerable.Empty<Cecil.TypeDefinition>() : new[] { t }.Concat(t.NestedTypes.SelectMany(WithNested));

    static void LoadPathCheck() {
        var path = Shipped();
        if (!File.Exists(path)) { Skip("loadpath: the shipped build is missing at " + path); return; }
        var entries = ShieldClasses.Concat(new[] { "HookShield" }).ToArray();
        using (var m = Cecil.ModuleDefinition.ReadModule(path)) {
            Cecil.TypeDefinition T(string n) => m.GetType(n);
            // Everything the patcher runs while an assembly loads: its own methods and lambdas (OnAssemblyLoad, ApplyGameGuards,
            // TryHookGuard, Finish), the plan, the settings, the shared helpers.
            var roots = new[] { "GameGuards.Patcher", "GameGuards.Plan", "GameGuards.Settings", "Mentalize.Shared.PluginLoad", "Mentalize.Shared.CompatShieldCheck",
                "Mentalize.Shared.SettingsImport", "Mentalize.Shared.LogOnce" }.SelectMany(n => WithNested(T(n))).SelectMany(t => t.Methods).ToList();
            var reached = new HashSet<Cecil.MethodDefinition>();
            var hits = UnityCalls(m, roots, reached);
            bool Reached(string type, string method) => reached.Any(r => r.DeclaringType.FullName == "GameGuards." + type && r.Name == method);
            Check("loadpath: the walk starts at OnAssemblyLoad, ApplyGameGuards, TryHookGuard and Finish",
                new[] { "OnAssemblyLoad", "ApplyGameGuards", "TryHookGuard", "Finish" }.All(x => Reached("Patcher", x)));
            Check("loadpath: the walk reaches every guard's Apply (and the asset redirect's FindEvaluateKey)",
                entries.All(t => Reached(t, "Apply")) && Reached("AssetRedirect", "FindEvaluateKey"));

            // CompatShield's own load path for the same guards: whatever it already called there is what this piece may call too.
            var csPath = Path.Combine(CompatShieldRepo(), @"bin\Release\netstandard2.1\CompatShield.dll");
            List<string> allowed = null;
            if (File.Exists(csPath))
                using (var cs = Cecil.ModuleDefinition.ReadModule(csPath)) {
                    var csRoots = entries.Select(e => cs.GetType("CompatShield." + e)).Where(t => t != null)
                        .SelectMany(t => t.Methods.Where(x => x.Name == "Apply" || x.Name == "FindEvaluateKey")).ToList();
                    allowed = UnityCalls(cs, csRoots, new HashSet<Cecil.MethodDefinition>());
                    Console.WriteLine($"  CompatShield's load path for these guards: {csRoots.Count} roots, {allowed.Count} Unity call(s)");
                }
            foreach (var hit in hits)
                Console.WriteLine("      unity on the load path: " + hit + (allowed?.Contains(hit) == true ? "  (CompatShield's load path makes the same call)" : "  (NOT in CompatShield's)"));
            var extra = hits.Where(x => allowed == null || !allowed.Contains(x)).ToList();
            if (allowed == null && hits.Count > 0) Skip($"loadpath: {hits.Count} Unity call(s) on the load path, and no CompatShield build to compare them with");
            else Check($"loadpath: nothing reachable from loading calls into Unity beyond the same calls CompatShield's load path made for these guards ({hits.Count} found, {hits.Count - extra.Count} the same)"
                + (allowed == null && hits.Count > 0 ? " (no CompatShield build to compare with)" : ""), extra.Count == 0);

            var runTime = new[] { ("BlastTargetGuard", "OnRunStart"), ("BlastTargetGuard", "PatchGuard"), ("BlastTargetGuard", "Finalizer"), ("StatsRetryGuard", "OnRunStart"),
                ("StatsRetryGuard", "Tick"), ("OverlapHitGuard", "OnRunStart"), ("DotTickGuard", "OnRunStart"), ("BulletHitGuard", "OnRunStart"), ("TotemTetherGuard", "OnRunStart"),
                ("TotemTetherGuard", "Prefix"), ("HookReelGuard", "Start"), ("HookReelGuard", "Prefix"), ("SoundTracer", "Tick"), ("SoundTracer", "OnObjectGone"),
                ("SoundTracer", "PostEventPostfix"), ("FlowerRootFix", "Prefix"), ("StunDurationFix", "Prefix"), ("InvalidatorShotGuard", "OnRunStart"), ("InvalidatorShotGuard", "PatchGuard"), ("InvalidatorShotGuard", "Finalizer") };
            var onPath = runTime.Where(x => Reached(x.Item1, x.Item2)).Select(x => x.Item1 + "." + x.Item2).ToList();
            Check("loadpath: run-time code (run-start handlers, patches, ticks) isn't on the load path" + (onPath.Count > 0 ? ": " + string.Join(", ", onPath) : ""), onPath.Count == 0);
            // The run-start guards only subscribe at load and patch at the first run start: Harmony.Patch on the load path can run a
            // game type's static constructor. The others patch at load, as CompatShield always has.
            // Harmony.Patch itself, or the guard's own helper for it (HookShield.Patch, the run-start guards' PatchGuard).
            bool Patches(string type) => Body(T("GameGuards." + type)?.Methods.FirstOrDefault(x => x.Name == "Apply"))
                .Any(i => i.Operand is Cecil.MethodReference r && ((r.DeclaringType.FullName == "HarmonyLib.Harmony" && r.Name == "Patch")
                    || (r.DeclaringType.FullName == "GameGuards." + type && (r.Name == "Patch" || r.Name == "PatchGuard"))));
            var subscribers = new[] { "BlastTargetGuard", "StatsRetryGuard", "OverlapHitGuard", "DotTickGuard", "BulletHitGuard", "TotemTetherGuard", "HookReelGuard", "InvalidatorShotGuard" };
            Check("loadpath: the eight run-start guards don't patch at load", subscribers.All(x => !Patches(x)));
            Check("loadpath: the asset redirect, REX flower, stun, quit-crash and outdated-hook guards do (the control for that check)",
                new[] { "AssetRedirect", "FlowerRootFix", "StunDurationFix", "QuitCrashGuard", "HookShield" }.All(Patches));
            Check("loadpath: no MonoBehaviour of its own (CompatShield 1.4.8-1.4.10 crashed at launch creating one at load)",
                m.Types.SelectMany(WithNested).All(t => t.BaseType == null || !IsUnity(t.BaseType)) && T("GameGuards.SoundTracerTicker") == null);
            var control = UnityCalls(m, m.Types.SelectMany(WithNested).SelectMany(t => t.Methods), new HashSet<Cecil.MethodDefinition>());
            Check("loadpath: the walk does find Unity calls in run-time code (control)", control.Count > hits.Count);
            Check("loadpath: the build carries the AI disclosure", m.Assembly.CustomAttributes.Any(a => a.AttributeType.Name == "AssemblyMetadataAttribute"
                && (string)a.ConstructorArguments[0].Value == "AI_Assisted_Creation"));
            Check("loadpath: the patcher contract is there (TargetDLLs, Patch, Finish)", T("GameGuards.Patcher").Properties.Any(p => p.Name == "TargetDLLs")
                && T("GameGuards.Patcher").Methods.Any(x => x.Name == "Patch" && x.IsPublic && x.IsStatic) && T("GameGuards.Patcher").Methods.Any(x => x.Name == "Finish" && x.IsPublic && x.IsStatic));
            Check("loadpath: no local folder paths in the build", !File.ReadAllText(path, System.Text.Encoding.ASCII).Contains(@"C:\Users"));
        }
    }
}

// A stand-in for CompatShield's patcher and entry classes, for the step-aside and dispatch checks.
namespace CompatShield {
    public static class CompatShieldPatcher {
        public static bool orphanLoopGuard, quitCrashGuard, errorLoopGuards, assetRedirect, blastTargetGuard, statsRetryGuard,
            overlapHitGuard, dotTickGuard, bulletHitGuard, totemTetherGuard, flowerRootFix, stunDurationFix;
    }
    public static class SoundTracer { }
    public static class QuitCrashGuard { }
    public static class HookReelGuard { }
    public static class AssetRedirect { }
    public static class BlastTargetGuard { }
    public static class StatsRetryGuard { }
    public static class OverlapHitGuard { }
    public static class DotTickGuard { }
    public static class BulletHitGuard { }
    public static class TotemTetherGuard { }
    public static class FlowerRootFix { }
    public static class StunDurationFix { }
}
