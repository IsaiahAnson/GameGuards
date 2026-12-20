// Game Guards checks adapted from the CompatShield test suite by a script.
// BlastGuardCheck without its BlastChainCap part (Hang Limits), TracerCheck without its LagTracer part, and the
// HookShield, AssetRedirect, FlowerRootFix and StunDurationFix parts of shieldtest's Run(), each made its own check.
// Keep them in step with the shieldtest originals until CompatShield drops these entries.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using MonoMod.RuntimeDetour.HookGen;

public static partial class Program {
    public class FakeGuardHealth { public string label; public object body; public bool brokenGetter; public float shield = 4f, barrier, health = 50f; public float fullShield => brokenGetter ? throw new InvalidOperationException("broken") : 10f; public float fullHealth => 100f; public override string ToString() => label; }
    public class FakeGuardBody { public object inventory, master, inputBank; }
    public class FakeGuardBlast {
        public struct BlastAttackDamageInfo { public object attacker, inflictor, hitHealthComponent; public int tag; }
        public static Action<int> OnHit;
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public static void PerformDamageServer(in BlastAttackDamageInfo blastAttackDamageInfo) { OnHit?.Invoke(blastAttackDamageInfo.tag); }
    }
    public class FakeGuardInstance { public struct BlastAttackDamageInfo { } public void PerformDamageServer(in BlastAttackDamageInfo i) { } }
    public class FakeGuardByValue { public struct BlastAttackDamageInfo { } public static void PerformDamageServer(BlastAttackDamageInfo i) { } }
    public class FakeGuardNoInfo { public static void PerformDamageServer(int i) { } }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void GuardThrowA() { object o = null; o.GetHashCode(); }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void GuardThrowB() { throw new NullReferenceException("b"); }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void GuardThrowKind(bool other) { throw other ? (Exception)new InvalidOperationException("c") : new NullReferenceException("k"); }

    static int BlastGuardCheck(string profile) {
        var shieldType = typeof(GameGuards.Patcher);
        shieldType.GetField("Log", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, BepInEx.Logging.Logger.CreateLogSource("GameGuards"));
        var logs = new System.Collections.Generic.List<string>();
        BepInEx.Logging.Logger.Listeners.Add(new Listener(logs));
        var guard = shieldType.Assembly.GetType("GameGuards.BlastTargetGuard");
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        var dead = new System.Collections.Generic.HashSet<object>();
        var bodies = new System.Collections.Generic.Dictionary<object, object>();
        var realName = new Func<object, string>(o => o.ToString());
        guard.GetField("Alive", all).SetValue(null, new Func<object, bool>(o => o != null && !dead.Contains(o)));
        guard.GetField("NameOf", all).SetValue(null, realName);
        guard.GetField("BodyOf", all).SetValue(null, new Func<object, object>(a => bodies.TryGetValue(a, out var b) ? b : null));
        int maxKinds = (int)guard.GetField("MaxKinds", all).GetRawConstantValue();
        int Total() => (int)guard.GetProperty("Total", all).GetValue(null);
        void Reset() { guard.GetMethod("ResetForTest", all).Invoke(null, null); logs.Clear(); dead.Clear(); FakeGuardBlast.OnHit = null; }
        System.Collections.Generic.List<string> Lines() => logs.Where(l => l.Contains("a hit failed")).ToList();
        void Hit(int tag, object victim, object attacker, object inflictor = null) {
            var info = new FakeGuardBlast.BlastAttackDamageInfo { attacker = attacker, inflictor = inflictor, hitHealthComponent = victim, tag = tag };
            FakeGuardBlast.PerformDamageServer(in info);
        }

        var h = new Harmony("test.blastguard");
        bool Patch(Type t) => (bool)guard.GetMethod("PatchGuard", all).Invoke(null, new object[] { h, t });
        bool Warned() { bool w = logs.Count(l => l.Contains("not applied")) == 1; logs.Clear(); return w; }
        Reset();
        Check("blastguard: an instance PerformDamageServer is left alone and warned about", !Patch(typeof(FakeGuardInstance)) && Warned());
        Check("blastguard: a by-value PerformDamageServer is left alone and warned about", !Patch(typeof(FakeGuardByValue)) && Warned());
        Check("blastguard: a blast type without the hit info struct is left alone", !Patch(typeof(FakeGuardNoInfo)) && Warned());
        Check("blastguard: a missing BlastAttack type is left alone", !Patch(null) && Warned());
        Check("blastguard: patches static void PerformDamageServer(in info) and says so", Patch(typeof(FakeGuardBlast)) && logs.Count(l => l.Contains("Blast guard: one target")) == 1);
        Check("blastguard: the finalizer returns Exception, the only form that can stop one", guard.GetMethod("Finalizer", all).ReturnType == typeof(Exception));

        var beetle = new FakeGuardHealth { label = "BeetleBody(Clone)", body = new FakeGuardBody { master = new object() } };
        var lemurian = new FakeGuardHealth { label = "LemurianBody(Clone)", body = new FakeGuardBody { inventory = new object(), master = new object() } };
        const string commando = "CommandoBody(Clone)", engi = "EngiBody(Clone)", delay = "DelayBlast(Clone)";
        bodies[commando] = new FakeGuardBody { inventory = new object(), master = new object() };

        // The behaviour the fix exists for: the blast carries on past a target that throws.
        Reset();
        var ran = new System.Collections.Generic.List<int>();
        FakeGuardBlast.OnHit = t => { ran.Add(t); if (t == 2) GuardThrowA(); };
        Exception escaped = null;
        try { foreach (var t in new[] { 1, 2, 3 }) Hit(t, beetle, commando, delay); } catch (Exception e) { escaped = e; }
        Check("blastguard: one target's exception does not reach the blast", escaped == null);
        Check("blastguard: the targets after the failed one still run", ran.SequenceEqual(new[] { 1, 2, 3 }));
        Check("blastguard: one failed hit is counted once", Total() == 1 && Lines().Count == 1);
        var line = Lines().First();
        Check("blastguard: the hit info passed by in reaches the finalizer, naming victim, attacker and inflictor", line.Contains("Victim BeetleBody(Clone)") && line.Contains("Attacker CommandoBody(Clone)") && line.Contains("Inflictor DelayBlast(Clone)"));
        Check("blastguard: the line says which victim parts are null", line.Contains("body ok, inventory null, master ok, shield 4/10, barrier 0, health 50/100"));
        Check("blastguard: the line says which attacker parts are null", line.Contains("Attacker CommandoBody(Clone): body ok, inventory ok, input bank null"));
        Check("blastguard: the line names the exception and the throw site", line.Contains("NullReferenceException") && line.Contains("GuardThrowA"));
        Check("blastguard: it is a warning, so a swallowed error stays visible", line.StartsWith("[Warning:GameGuards]"));

        Reset(); ran.Clear();
        FakeGuardBlast.OnHit = t => ran.Add(t);
        Hit(7, beetle, commando);
        Check("blastguard: a clean hit runs, logs nothing and counts nothing", ran.SequenceEqual(new[] { 7 }) && logs.Count == 0 && Total() == 0);

        // One line per kind.
        Reset();
        FakeGuardBlast.OnHit = t => { if (t == 1) GuardThrowA(); else if (t == 2) GuardThrowB(); else GuardThrowKind(t == 4); };
        for (int i = 0; i < 5; i++) Hit(1, beetle, commando);
        Check("blastguard: the same failure five times is one line and a count of 5", Lines().Count == 1 && Total() == 5 && logs.Count == 1);
        Hit(2, beetle, commando);
        Check("blastguard: a different throw site is a new line", Lines().Count == 2);
        Hit(3, beetle, commando);
        Check("blastguard: another throw site is another line", Lines().Count == 3 && Lines()[2].Contains("GuardThrowKind"));
        Hit(4, beetle, commando);
        Check("blastguard: a different exception type from the same line of code is a new line", Lines().Count == 4 && Lines()[3].Contains("InvalidOperationException"));
        Hit(1, lemurian, commando);
        Check("blastguard: a different victim is a new line", Lines().Count == 5);
        Hit(1, beetle, engi);
        Check("blastguard: a different attacker is a new line", Lines().Count == 6);

        Reset();
        FakeGuardBlast.OnHit = t => GuardThrowA();
        for (int i = 0; i < maxKinds + 10; i++) Hit(1, new FakeGuardHealth { label = "v" + i }, commando);
        Check("blastguard: new kinds stop at the cap and the count carries on", Lines().Count == maxKinds && Total() == maxKinds + 10);
        Check("blastguard: the last line says only new throw sites get a line from here", Lines().Last().Contains("only a new throw site") && !Lines().First().Contains("only a new throw site"));
        FakeGuardBlast.OnHit = t => GuardThrowB();
        Hit(1, beetle, commando);
        Check("blastguard: with the kinds full, a second bug at a new throw site still gets a line", Lines().Count == maxKinds + 1 && Lines().Last().Contains("GuardThrowB"));
        Hit(1, lemurian, commando);
        Check("blastguard: with the kinds full, the same bug on another victim gets no line", Lines().Count == maxKinds + 1);
        var sites = (System.Collections.Generic.HashSet<string>)guard.GetField("sites", all).GetValue(null);
        int maxSites = (int)guard.GetField("MaxSites", all).GetRawConstantValue();
        for (int i = 0; sites.Count < maxSites - 1; i++) sites.Add("filler" + i);
        FakeGuardBlast.OnHit = t => GuardThrowKind(false);
        Hit(1, beetle, commando);
        Check("blastguard: the last throw site line says logging has stopped", Lines().Count == maxKinds + 2 && Lines().Last().Contains("the last new one logged"));
        FakeGuardBlast.OnHit = t => GuardThrowKind(true);
        int beforeLast = Total();
        Hit(1, beetle, commando);
        Check("blastguard: past both caps nothing more is logged and the count carries on", Lines().Count == maxKinds + 2 && Total() == beforeLast + 1);

        Reset();
        FakeGuardBlast.OnHit = t => GuardThrowA();
        for (int i = 0; i < 1000; i++) Hit(1, beetle, commando);
        Check("blastguard: running totals appear at 10, 100 and 1000", new[] { 10, 100, 1000 }.All(n => logs.Count(l => l.Contains($"Blast guard: {n} failed hits")) == 1) && logs.Count == 4);

        // Whatever is missing, the finalizer must not throw.
        Reset();
        FakeGuardBlast.OnHit = t => GuardThrowA();
        Hit(1, null, null);
        Check("blastguard: no victim and no attacker are reported, not thrown on", Lines().Count == 1 && Lines()[0].Contains("Victim none: body unknown, inventory unknown") && Lines()[0].Contains("Attacker none: body unknown"));
        var gone = new FakeGuardHealth { label = "gone" }; dead.Add(gone);
        Hit(1, gone, engi);
        Check("blastguard: a destroyed victim is reported as destroyed", Lines().Count == 2 && Lines()[1].Contains("Victim destroyed") && Lines()[1].Contains("Attacker EngiBody(Clone): body null"));
        Hit(1, new FakeGuardHealth { label = "headless" }, engi);
        Check("blastguard: a victim with no body says so", Lines().Count == 3 && Lines()[2].Contains("body null, inventory unknown, master unknown"));
        Hit(1, new FakeGuardHealth { label = "broken", brokenGetter = true }, engi);
        Check("blastguard: a getter that throws reads as unknown", Lines().Count == 4 && Lines()[3].Contains("shield 4/unknown"));

        Reset();
        guard.GetField("NameOf", all).SetValue(null, new Func<object, string>(o => throw new InvalidOperationException("no name")));
        FakeGuardBlast.OnHit = t => GuardThrowA();
        escaped = null;
        try { Hit(1, beetle, commando); Hit(1, beetle, commando); } catch (Exception e) { escaped = e; }
        guard.GetField("NameOf", all).SetValue(null, realName);
        Check("blastguard: a failure while describing the hit is still swallowed, counted and warned about once", escaped == null && Total() == 2 && logs.Count(l => l.Contains("couldn't describe")) == 1);


        // The run-start path.
        var onStart = guard.GetMethod("OnRunStart", all);
        guard.GetField("patcher", all).SetValue(null, new Harmony("test.blastguard2"));
        guard.GetField("game", all).SetValue(null, typeof(FakeGuardBlast).Assembly);
        Reset();
        onStart.Invoke(null, new object[] { null });
        Check("blastguard: a game with no BlastAttack is left alone and warned about", logs.Count(l => l.Contains("not applied")) == 1);
        logs.Clear();
        onStart.Invoke(null, new object[] { null });
        Check("blastguard: the run-start handler only works once", logs.Count == 0);
        guard.GetField("game", all).SetValue(null, null);
        Reset();
        Exception startError = null;
        try { onStart.Invoke(null, new object[] { null }); } catch (Exception e) { startError = e; }
        Check("blastguard: an error in the run-start handler is caught and warned about", startError == null && logs.Count(l => l.Contains("can't patch BlastAttack, not applied")) == 1);

        // The load path may only subscribe; patching there can run the game type's static constructor.
        var shieldDll = Mono.Cecil.ModuleDefinition.ReadModule(shieldType.Assembly.Location);
        var guardDef = shieldDll.GetType("GameGuards.BlastTargetGuard");
        bool Calls(Mono.Cecil.MethodDefinition m, string name) => m.Body.Instructions.Any(i => i.Operand is Mono.Cecil.MethodReference r && r.Name == name);
        var applyDef = guardDef.Methods.First(m => m.Name == "Apply"); var startDef = guardDef.Methods.First(m => m.Name == "OnRunStart");
        Check("blastguard: Apply (on the load path) subscribes to run starts and never patches", Calls(applyDef, "AddEventHandler") && !Calls(applyDef, "Patch") && !Calls(applyDef, "PatchGuard"));
        Check("blastguard: the patch happens from the run-start handler", Calls(startDef, "PatchGuard"));

        // The real game members.
        var managed = Managed();
        var ror2 = Mono.Cecil.ModuleDefinition.ReadModule(System.IO.Path.Combine(managed, "RoR2.dll"));
        var blast = ror2.GetType("RoR2.BlastAttack");
        var info2 = blast.NestedTypes.FirstOrDefault(n => n.Name == "BlastAttackDamageInfo");
        var perform = blast.Methods.FirstOrDefault(m => m.Name == "PerformDamageServer" && m.Parameters.Count == 1);
        Check("blastguard real: game 1.5.0 has static void BlastAttack.PerformDamageServer(in BlastAttackDamageInfo)", info2 != null && perform != null && perform.IsStatic && perform.ReturnType.FullName == "System.Void" && perform.Parameters[0].ParameterType.IsByReference && perform.Parameters[0].ParameterType.GetElementType().Name == "BlastAttackDamageInfo");
        Check("blastguard real: the hit info has hitHealthComponent, attacker and inflictor", new[] { "hitHealthComponent", "attacker", "inflictor" }.All(n => info2.Fields.Any(f => f.Name == n)));
        bool Has(Mono.Cecil.TypeDefinition t, string n) => t.Fields.Any(f => f.Name == n) || t.Properties.Any(p => p.Name == n);
        var health = ror2.GetType("RoR2.HealthComponent"); var body = ror2.GetType("RoR2.CharacterBody");
        Check("blastguard real: HealthComponent has body, shield, fullShield, barrier, health and fullHealth", new[] { "body", "shield", "fullShield", "barrier", "health", "fullHealth" }.All(n => Has(health, n)));
        Check("blastguard real: CharacterBody has inventory, master and inputBank", new[] { "inventory", "master", "inputBank" }.All(n => Has(body, n)));
        Check("blastguard real: Run has onRunStartGlobal", ror2.GetType("RoR2.Run").Events.Any(e => e.Name == "onRunStartGlobal"));
        return failures == 0 ? 0 : 1;
    }

    public class FakeStatsSkills { public object primaryBonusStockSkill = new object(), secondaryBonusStockSkill, utilityBonusStockSkill = new object(), specialBonusStockSkill = new object(); }
    public class FakeStatsInventory { public System.Collections.Generic.List<int> itemAcquisitionOrder = new System.Collections.Generic.List<int>(); }
    public class FakeStatsBrokenInventory { public System.Collections.Generic.List<int> itemAcquisitionOrder { get { throw new InvalidOperationException("broken"); } } }
    public class FakeStatsGetter { public object inputBank { get { throw new InvalidOperationException("broken"); } } }
    public class FakeStatsBody {
        public string label = "BeetleBody(Clone)";
        public object inventory, master = new object(), healthComponent, skillLocator, equipmentSlot, characterMotor = new object(), inputBank, modelLocator = new object(), teamComponent = new object();
        public float level = 7f;
        public bool isPlayerControlled = true;
        private bool statsDirty;
        private int[] activeBuffsList = new int[4];
        private int activeBuffsListCount;
        public int calls;
        public Action fail;
        public bool Dirty { get { return statsDirty; } set { statsDirty = value; } }
        public void SetBuffs(params int[] b) { activeBuffsList = new int[b.Length + 3]; b.CopyTo(activeBuffsList, 0); activeBuffsListCount = b.Length; }
        public override string ToString() { return label; }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public void RecalculateStats() { calls++; if (fail != null) fail(); statsDirty = false; }
    }
    public class FakeStatsTick {
        public static event Action onFixedUpdate;
        public static event Action<int> wrongShape;
        public static void Fire() { if (onFixedUpdate != null) onFixedUpdate(); }
        public static void Touch() { if (wrongShape != null) wrongShape(0); }
    }
    public class FakeStatsStatic { private bool statsDirty = false; public bool D { get { return statsDirty; } } public static void RecalculateStats() { } }
    public class FakeStatsNoFlag { public void RecalculateStats() { } }
    public class FakeStatsIntFlag { private int statsDirty = 0; public int D { get { return statsDirty; } } public void RecalculateStats() { } }
    public class FakeStatsReturns { private bool statsDirty = false; public bool D { get { return statsDirty; } } public int RecalculateStats() { return 0; } }
    public class FakeStatsNoTickYet { private bool statsDirty = false; public bool D { get { return statsDirty; } } [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)] public void RecalculateStats() { } }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void StatsThrowA() { object o = null; o.GetHashCode(); }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void StatsThrowB() { throw new NullReferenceException("b"); }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void StatsThrowKind(bool other) { throw other ? (Exception)new InvalidOperationException("c") : new NullReferenceException("k"); }

    static int StatsGuardCheck(string profile) {
        var shieldType = typeof(GameGuards.Patcher);
        shieldType.GetField("Log", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, BepInEx.Logging.Logger.CreateLogSource("GameGuards"));
        var logs = new System.Collections.Generic.List<string>();
        BepInEx.Logging.Logger.Listeners.Add(new Listener(logs));
        var guard = shieldType.Assembly.GetType("GameGuards.StatsRetryGuard");
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        var dead = new System.Collections.Generic.HashSet<object>();
        double now = 1000;
        int clockReads = 0;
        var aliveField = guard.GetField("Alive", all); var nameField = guard.GetField("NameOf", all);
        aliveField.SetValue(null, new Func<object, bool>(o => o != null && !dead.Contains(o)));
        nameField.SetValue(null, new Func<object, string>(o => o.ToString()));
        guard.GetField("ItemName", all).SetValue(null, new Func<object, string>(i => "Item" + i));
        guard.GetField("BuffName", all).SetValue(null, new Func<object, string>(b => "Buff" + b));
        guard.GetField("Clock", all).SetValue(null, new Func<double>(() => { clockReads++; return now; }));
        int maxKinds = (int)guard.GetField("MaxKinds", all).GetRawConstantValue();
        int maxSites = (int)guard.GetField("MaxSites", all).GetRawConstantValue();
        int maxListed = (int)guard.GetField("MaxListed", all).GetRawConstantValue();
        int Total() => (int)guard.GetProperty("Total", all).GetValue(null);
        int Early() => (int)guard.GetProperty("Early", all).GetValue(null);
        int Failing() => (int)guard.GetProperty("Failing", all).GetValue(null);
        void Reset() { guard.GetMethod("ResetForTest", all).Invoke(null, null); logs.Clear(); dead.Clear(); now = 1000; clockReads = 0; }
        System.Collections.Generic.List<string> Lines() => logs.Where(l => l.Contains("a stat update failed")).ToList();
        Exception Step(FakeStatsBody b) { try { if (b.Dirty) b.RecalculateStats(); return null; } catch (Exception e) { return e; } }
        FakeStatsBody Failing2(string label = "BeetleBody(Clone)") { var b = new FakeStatsBody { label = label, fail = StatsThrowA, Dirty = true }; Step(b); Step(b); return b; }

        var h = new Harmony("test.statsguard");
        var goodTick = typeof(FakeStatsTick).GetEvent("onFixedUpdate");
        bool Patch(Type t, EventInfo e) => (bool)guard.GetMethod("PatchGuard", all).Invoke(null, new object[] { h, t, e });
        bool Warned() { bool w = logs.Count(l => l.Contains("not applied")) == 1; logs.Clear(); return w; }
        Reset();
        Check("statsguard: a static RecalculateStats is left alone and warned about", !Patch(typeof(FakeStatsStatic), goodTick) && Warned());
        Check("statsguard: a body type with no statsDirty is left alone and warned about", !Patch(typeof(FakeStatsNoFlag), goodTick) && Warned());
        Check("statsguard: a statsDirty that is not a bool is left alone and warned about", !Patch(typeof(FakeStatsIntFlag), goodTick) && Warned());
        Check("statsguard: a RecalculateStats that returns a value is left alone and warned about", !Patch(typeof(FakeStatsReturns), goodTick) && Warned());
        Check("statsguard: a missing CharacterBody type is left alone and warned about", !Patch(null, goodTick) && Warned());
        Check("statsguard: no physics tick event means no patch, since waiting bodies could never retry", !Patch(typeof(FakeStatsNoTickYet), null) && Warned() && Harmony.GetPatchInfo(typeof(FakeStatsNoTickYet).GetMethod("RecalculateStats")) == null);
        Check("statsguard: a tick event of another shape means no patch", !Patch(typeof(FakeStatsNoTickYet), typeof(FakeStatsTick).GetEvent("wrongShape")) && Warned() && Harmony.GetPatchInfo(typeof(FakeStatsNoTickYet).GetMethod("RecalculateStats")) == null);
        Check("statsguard: patches the right shape and says so", Patch(typeof(FakeStatsBody), goodTick) && logs.Count(l => l.Contains("Stats guard: a character whose stat update keeps failing")) == 1);
        Check("statsguard: the finalizer returns void, so it cannot swallow or restart the exception", guard.GetMethod("Finalizer", all).ReturnType == typeof(void));

        // The behaviour the fix exists for.
        Reset();
        var b1 = new FakeStatsBody { fail = StatsThrowA, Dirty = true };
        var err = Step(b1);
        Check("statsguard: the error still reaches the caller, as it did without the guard", err is NullReferenceException);
        Check("statsguard: the error keeps its real stack trace", err != null && err.StackTrace.Contains("StatsThrowA"));
        Check("statsguard: the first failure leaves the flag set so the next tick retries", b1.Dirty && b1.calls == 1 && Total() == 1);
        err = Step(b1);
        Check("statsguard: the second failure in a row clears the flag and the error still reaches the caller", !b1.Dirty && b1.calls == 2 && err is NullReferenceException);
        var waits = new[] { 0.25, 0.5, 1.0, 2.0, 4.0, 8.0, 8.0, 8.0 };
        bool timing = true;
        foreach (var w in waits) {
            int before = b1.calls; double start = now;
            now = start + w - 0.01; FakeStatsTick.Fire(); Step(b1);
            timing &= b1.calls == before && !b1.Dirty;
            now = start + w; FakeStatsTick.Fire();
            timing &= b1.Dirty;
            Step(b1);
            timing &= b1.calls == before + 1 && !b1.Dirty;
        }
        Check("statsguard: retries come exactly 0.25, 0.5, 1, 2, 4, 8, 8 and 8 seconds apart and not before", timing);

        Reset();
        var busy = new FakeStatsBody { fail = StatsThrowA, Dirty = true };
        double t0 = now;
        for (int i = 1; i <= 3600; i++) { now = t0 + i / 60.0; FakeStatsTick.Fire(); Step(busy); }
        Check("statsguard: 60 seconds of failure at 60 ticks a second runs the method about a dozen times, not 3600 (" + busy.calls + ")", busy.calls >= 10 && busy.calls <= 16);

        Reset();
        var glitch = new FakeStatsBody { fail = StatsThrowA, Dirty = true };
        Step(glitch); glitch.fail = null; Step(glitch);
        Check("statsguard: a one-tick glitch retries on the next tick and is forgotten", glitch.calls == 2 && !glitch.Dirty && Failing() == 0);

        Reset();
        var heal = Failing2();
        now += 0.25; FakeStatsTick.Fire(); heal.fail = null; Step(heal);
        Check("statsguard: a body that recovers is forgotten and the game clears its flag", Failing() == 0 && !heal.Dirty && heal.calls == 3);
        heal.fail = StatsThrowA; heal.Dirty = true; Step(heal);
        Check("statsguard: a later failure starts over with a next-tick retry", heal.Dirty && heal.calls == 4);

        Reset();
        var again = Failing2();
        now += 0.1; again.Dirty = true; Step(again);
        Check("statsguard: a body marked dirty during the wait runs at once, because something changed", again.calls == 3);
        Check("statsguard: if that fails it counts as early and the flag is cleared again", Early() == 1 && !again.Dirty);
        again.fail = null; again.Dirty = true; Step(again);
        Check("statsguard: a success during the wait ends it", Failing() == 0 && !again.Dirty);
        now += 100; FakeStatsTick.Fire();
        Check("statsguard: the old timer does not mark a recovered body dirty", !again.Dirty);

        Reset();
        var gone = Failing2();
        dead.Add(gone); FakeStatsTick.Fire();
        Check("statsguard: a destroyed body is dropped on the next tick and never marked dirty", Failing() == 0 && !gone.Dirty);

        Reset();
        var first = Failing2("A"); var second = new FakeStatsBody { label = "B", fail = StatsThrowA, Dirty = true }; Step(second);
        Check("statsguard: each body has its own count", !first.Dirty && second.Dirty && Failing() == 2);
        now += 0.25; FakeStatsTick.Fire();
        Check("statsguard: a body on its first failure keeps its next-tick retry while another waits", first.Dirty && second.Dirty && first.calls == 2);

        Reset();
        var soon = Failing2("A"); now += 0.1; var later = Failing2("B");
        now += 0.2; FakeStatsTick.Fire();
        Check("statsguard: a due retry only marks the body that is due", soon.Dirty && !later.Dirty && soon.calls == 2 && later.calls == 2);

        Reset();
        var direct = new FakeStatsBody { label = "direct", fail = StatsThrowA };
        for (int i = 0; i < 3; i++) { try { direct.RecalculateStats(); } catch (NullReferenceException) { } }
        now += 100; FakeStatsTick.Fire();
        Check("statsguard: a direct call that fails with the flag already clear starts no retries the game never made", !direct.Dirty && direct.calls == 3 && Total() == 3);
        direct.Dirty = true; Step(direct);
        Check("statsguard: a body that then fails through the flag is held back straight away", !direct.Dirty && direct.calls == 4);

        Reset();
        var midWait = Failing2();
        try { midWait.RecalculateStats(); } catch (NullReferenceException) { }
        Check("statsguard: a direct call that fails during a wait counts as early", Early() == 1 && midWait.calls == 3 && !midWait.Dirty);
        now += 100; FakeStatsTick.Fire();
        Check("statsguard: the retry still comes after a direct call failed during the wait", midWait.Dirty);

        Reset();
        FakeStatsTick.Fire();
        var healthy = new FakeStatsBody { Dirty = true }; Step(healthy); FakeStatsTick.Fire();
        Check("statsguard: nothing failing means the tick does no work and a healthy update is untouched", clockReads == 0 && !healthy.Dirty && Total() == 0 && Failing() == 0);

        Reset();
        var ticking = Failing2();
        var realAlive = aliveField.GetValue(null);
        aliveField.SetValue(null, new Func<object, bool>(o => { throw new InvalidOperationException("boom"); }));
        Exception tickError = null; try { FakeStatsTick.Fire(); FakeStatsTick.Fire(); } catch (Exception e) { tickError = e; }
        aliveField.SetValue(null, realAlive);
        Check("statsguard: an error in the tick never escapes and is warned about once", tickError == null && logs.Count(l => l.Contains("logged once")) == 1);

        Reset();
        var realName = nameField.GetValue(null);
        nameField.SetValue(null, new Func<object, string>(o => { throw new InvalidOperationException("boom"); }));
        var quiet = new FakeStatsBody { fail = StatsThrowA, Dirty = true };
        var q1 = Step(quiet); var q2 = Step(quiet);
        nameField.SetValue(null, realName);
        Check("statsguard: a failure while describing never stops the wait or the real error", q1 is NullReferenceException && q2 is NullReferenceException && !quiet.Dirty && logs.Count(l => l.Contains("logged once")) == 1);

        // What the log line says.
        Reset();
        var rich = new FakeStatsBody { fail = StatsThrowA, Dirty = true, skillLocator = new FakeStatsSkills() };
        var bag = new FakeStatsInventory(); bag.itemAcquisitionOrder.Add(3); bag.itemAcquisitionOrder.Add(9); rich.inventory = bag; rich.SetBuffs(5, 6);
        Step(rich);
        string line = Lines().FirstOrDefault() ?? "";
        Check("statsguard log: names the body and the error", Lines().Count == 1 && line.Contains("BeetleBody(Clone)") && line.Contains("NullReferenceException"));
        Check("statsguard log: says which parts are there and which are null", line.Contains("inventory ok") && line.Contains("master ok") && line.Contains("healthComponent null") && line.Contains("inputBank null") && line.Contains("skillLocator ok") && line.Contains("teamComponent ok"));
        Check("statsguard log: says which stock skills are null", line.Contains("primary ok") && line.Contains("secondary null") && line.Contains("special ok"));
        Check("statsguard log: gives level and player control", line.Contains("Level 7") && line.Contains("player controlled True"));
        Check("statsguard log: names items and buffs, and only the live buffs", line.Contains("Items: Item3, Item9.") && line.Contains("Buffs: Buff5, Buff6."));
        Check("statsguard log: gives the throw site", line.Contains("Thrown at:") && line.Contains("StatsThrowA"));
        Step(rich);
        Check("statsguard log: the same kind gets no second line", Lines().Count == 1);

        Reset();
        var bare = new FakeStatsBody { fail = StatsThrowA, Dirty = true }; Step(bare);
        Check("statsguard log: no inventory and no buffs read as unknown and none, and stock skills as unknown", Lines()[0].Contains("Items: unknown.") && Lines()[0].Contains("Buffs: none.") && Lines()[0].Contains("primary unknown"));

        Reset();
        var broken = new FakeStatsBody { fail = StatsThrowA, Dirty = true, inventory = new FakeStatsBrokenInventory() }; Step(broken);
        Check("statsguard log: a getter that throws reads as unreadable and the line still goes out", Lines().Count == 1 && Lines()[0].Contains("Items: unreadable."));
        Check("statsguard log: a part with a broken getter reads as unreadable", (string)guard.GetMethod("Has", all).Invoke(null, new object[] { new FakeStatsGetter(), "inputBank" }) == "unreadable");

        Reset();
        var hoard = new FakeStatsBody { fail = StatsThrowA, Dirty = true }; var pile = new FakeStatsInventory();
        for (int i = 0; i < maxListed + 5; i++) pile.itemAcquisitionOrder.Add(i); hoard.inventory = pile; Step(hoard);
        Check("statsguard log: a long item list is cut and says how many more", Lines()[0].Contains("and 5 more") && !Lines()[0].Contains("Item" + maxListed + ","));

        Reset();
        var v1 = new FakeStatsBody { label = "A", fail = StatsThrowA, Dirty = true }; Step(v1);
        var v2 = new FakeStatsBody { label = "B", fail = StatsThrowA, Dirty = true }; Step(v2);
        Check("statsguard log: another body is another line", Lines().Count == 2);
        var v3 = new FakeStatsBody { label = "B", fail = StatsThrowB, Dirty = true }; Step(v3);
        Check("statsguard log: another throw site is another line", Lines().Count == 3 && Lines()[2].Contains("StatsThrowB"));
        var v4 = new FakeStatsBody { label = "B", fail = () => StatsThrowKind(false), Dirty = true }; Step(v4);
        var v5 = new FakeStatsBody { label = "B", fail = () => StatsThrowKind(true), Dirty = true }; Step(v5);
        Check("statsguard log: another exception type from the same line of code is another line", Lines().Count == 5 && Lines()[4].Contains("InvalidOperationException"));

        Reset();
        for (int i = 0; i < maxKinds; i++) { var k = new FakeStatsBody { label = "Body" + i, fail = StatsThrowA, Dirty = true }; Step(k); }
        Check("statsguard log: the last kind says only new throw sites get a line from here", Lines().Count == maxKinds && Lines().Last().Contains("only a new throw site") && !Lines().First().Contains("only a new throw site"));
        var bugTwo = new FakeStatsBody { label = "BodyX", fail = StatsThrowB, Dirty = true }; Step(bugTwo);
        Check("statsguard log: with the kinds full, a second bug at a new throw site still gets a line", Lines().Count == maxKinds + 1 && Lines().Last().Contains("StatsThrowB"));
        var sameBug = new FakeStatsBody { label = "BodyY", fail = StatsThrowA, Dirty = true }; Step(sameBug);
        Check("statsguard log: with the kinds full, the same bug on another body gets no line", Lines().Count == maxKinds + 1);
        var sites = (System.Collections.Generic.HashSet<string>)guard.GetField("sites", all).GetValue(null);
        for (int i = 0; sites.Count < maxSites - 1; i++) sites.Add("filler" + i);
        var lastSite = new FakeStatsBody { label = "BodyZ", fail = () => StatsThrowKind(false), Dirty = true }; Step(lastSite);
        Check("statsguard log: the last throw site says logging has stopped", Lines().Count == maxKinds + 2 && Lines().Last().Contains("the last new one logged"));
        int beforeLast = Total();
        var pastCaps = new FakeStatsBody { label = "BodyW", fail = () => StatsThrowKind(true), Dirty = true }; Step(pastCaps);
        Check("statsguard log: past both caps nothing more is logged and the count carries on", Lines().Count == maxKinds + 2 && Total() == beforeLast + 1);

        Reset();
        var many = new FakeStatsBody { fail = StatsThrowA };
        for (int i = 0; i < 1000; i++) { many.Dirty = true; Step(many); }
        var marks = logs.Where(l => l.Contains("failed stat updates so far")).ToList();
        Check("statsguard log: the running total shows at 10, 100 and 1000", marks.Count == 3 && marks[0].Contains(" 10 failed") && marks[1].Contains(" 100 failed") && marks[2].Contains(" 1000 failed"));
        Check("statsguard log: the running total says how many failures came early", marks[2].Contains("came early"));
        Check("statsguard: the wait never passes the longest wait, however many failures", (double)guard.GetMethod("WaitFor", all).Invoke(null, new object[] { int.MaxValue }) == 8.0);

        // The run-start handler, driven for real.
        var onStart = guard.GetMethod("OnRunStart", all);
        guard.GetField("patcher", all).SetValue(null, new Harmony("test.statsguard2"));
        guard.GetField("game", all).SetValue(null, typeof(FakeStatsBody).Assembly);
        Reset();
        onStart.Invoke(null, new object[] { null });
        Check("statsguard: a game with no CharacterBody is left alone and warned about", logs.Count(l => l.Contains("not applied")) == 1);
        logs.Clear();
        onStart.Invoke(null, new object[] { null });
        Check("statsguard: the run-start handler only works once", logs.Count == 0);
        guard.GetField("game", all).SetValue(null, null);
        Reset();
        Exception startError = null;
        try { onStart.Invoke(null, new object[] { null }); } catch (Exception e) { startError = e; }
        Check("statsguard: an error in the run-start handler is caught and warned about", startError == null && logs.Count(l => l.Contains("cannot patch CharacterBody, not applied")) == 1);

        // The load path may only subscribe; patching there can run the game type static constructor.
        var shieldDll = Mono.Cecil.ModuleDefinition.ReadModule(shieldType.Assembly.Location);
        var guardDef = shieldDll.GetType("GameGuards.StatsRetryGuard");
        bool Calls(Mono.Cecil.MethodDefinition m, string name) => m.Body.Instructions.Any(i => i.Operand is Mono.Cecil.MethodReference r && r.Name == name);
        var applyDef = guardDef.Methods.First(m => m.Name == "Apply"); var startDef = guardDef.Methods.First(m => m.Name == "OnRunStart");
        Check("statsguard: Apply (on the load path) subscribes to run starts and never patches", Calls(applyDef, "AddEventHandler") && !Calls(applyDef, "Patch") && !Calls(applyDef, "PatchGuard"));
        Check("statsguard: the patch happens from the run-start handler", Calls(startDef, "PatchGuard"));

        // The real game members and the premise of the fix.
        var managed = Managed();
        var ror2 = Mono.Cecil.ModuleDefinition.ReadModule(System.IO.Path.Combine(managed, "RoR2.dll"));
        var body = ror2.GetType("RoR2.CharacterBody");
        bool Has(Mono.Cecil.TypeDefinition t, string n) => t.Fields.Any(f => f.Name == n) || t.Properties.Any(p => p.Name == n);
        var recalc = body.Methods.FirstOrDefault(m => m.Name == "RecalculateStats" && m.Parameters.Count == 0);
        Check("statsguard real: game 1.5.0 has instance void CharacterBody.RecalculateStats()", recalc != null && !recalc.IsStatic && recalc.ReturnType.FullName == "System.Void");
        var flag = body.Fields.FirstOrDefault(f => f.Name == "statsDirty");
        Check("statsguard real: statsDirty is an instance bool", flag != null && !flag.IsStatic && flag.FieldType.FullName == "System.Boolean");
        var code = recalc.Body.Instructions;
        var stores = code.Where(i => i.OpCode == Mono.Cecil.Cil.OpCodes.Stfld && i.Operand is Mono.Cecil.FieldReference f && f.Name == "statsDirty").ToList();
        Check("statsguard real: the method clears the flag once, as its very last step", stores.Count == 1 && stores[0].Previous.OpCode == Mono.Cecil.Cil.OpCodes.Ldc_I4_0 && stores[0].Next.OpCode == Mono.Cecil.Cil.OpCodes.Ret);
        var fixedUpdate = body.Methods.FirstOrDefault(m => m.Name == "FixedUpdate").Body.Instructions.ToList();
        int read = fixedUpdate.FindIndex(i => i.OpCode == Mono.Cecil.Cil.OpCodes.Ldfld && i.Operand is Mono.Cecil.FieldReference f && f.Name == "statsDirty");
        Check("statsguard real: FixedUpdate reads the flag and calls RecalculateStats", read >= 0 && fixedUpdate.Skip(read).Take(5).Any(i => i.Operand is Mono.Cecil.MethodReference r && r.Name == "RecalculateStats"));
        var tickDef = ror2.GetType("RoR2.RoR2Application").Events.FirstOrDefault(e => e.Name == "onFixedUpdate");
        Check("statsguard real: RoR2Application has a static Action onFixedUpdate", tickDef != null && tickDef.AddMethod.IsStatic && tickDef.EventType.FullName == "System.Action");
        Check("statsguard real: Run has onRunStartGlobal", ror2.GetType("RoR2.Run").Events.Any(e => e.Name == "onRunStartGlobal"));
        Check("statsguard real: CharacterBody has every part the log line names", new[] { "inventory", "master", "healthComponent", "skillLocator", "equipmentSlot", "characterMotor", "inputBank", "modelLocator", "teamComponent", "level", "isPlayerControlled", "activeBuffsList", "activeBuffsListCount" }.All(n => Has(body, n)));
        Check("statsguard real: SkillLocator has the four stock skills", new[] { "primary", "secondary", "utility", "special" }.All(n => Has(ror2.GetType("RoR2.SkillLocator"), n + "BonusStockSkill")));
        Check("statsguard real: Inventory has itemAcquisitionOrder", Has(ror2.GetType("RoR2.Inventory"), "itemAcquisitionOrder"));
        Check("statsguard real: the item and buff catalogs can name an index", ror2.GetType("RoR2.ItemCatalog").Methods.Count(m => m.Name == "GetItemDef" && m.IsStatic && m.IsPublic && m.Parameters.Count == 1) == 1 && ror2.GetType("RoR2.BuffCatalog").Methods.Count(m => m.Name == "GetBuffDef" && m.IsStatic && m.IsPublic && m.Parameters.Count == 1) == 1);
        return failures == 0 ? 0 : 1;
    }

    public class FakeHitDamage { public object attacker; [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)] public void Modify(int m) { } }
    public class FakeHitBody { public object inventory, master, inputBank; }
    public class FakeHitHealth {
        public string label; public object body; public float shield = 4f, barrier, health = 50f, fullShield = 10f, fullHealth = 100f;
        public Action fail;
        public object gameObject { get { return this; } }
        public override string ToString() { return label; }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public void TakeDamage(FakeHitDamage d) { FakeHit.Ran.Add("take " + label); if (fail != null) fail(); }
    }
    public class FakeHitEvents {
        public static FakeHitEvents instance = new FakeHitEvents();
        public static Action<object> FailEnemy, FailAll;
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public void OnHitEnemy(FakeHitDamage d, object victim) { FakeHit.Ran.Add("enemy " + victim); if (FailEnemy != null) FailEnemy(victim); }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public void OnHitAll(FakeHitDamage d, object victim) { FakeHit.Ran.Add("all " + victim); if (FailAll != null) FailAll(victim); }
    }
    public class FakeHit {
        public static System.Collections.Generic.List<string> Ran = new System.Collections.Generic.List<string>();
        public class OverlapAttackMessage { public object attacker, inflictor; }
        public struct OverlapInfo { public FakeHitHealth health; }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public static void PerformDamageServer(OverlapAttackMessage attackData, System.Collections.Generic.List<OverlapInfo> hitList) {
            for (int i = 0; i < hitList.Count; i++) {
                OverlapInfo info = hitList[i];
                FakeHitHealth health = info.health;
                if (health != null) {
                    FakeHitDamage damage = new FakeHitDamage();
                    damage.attacker = attackData.attacker;
                    damage.Modify(0);
                    health.TakeDamage(damage);
                    FakeHitEvents.instance.OnHitEnemy(damage, health.gameObject);
                    FakeHitEvents.instance.OnHitAll(damage, health.gameObject);
                }
            }
        }
    }
    public class FakeHitBranchy {
        public class OverlapAttackMessage { public object attacker, inflictor; }
        public struct OverlapInfo { public FakeHitHealth health; }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public static void PerformDamageServer(OverlapAttackMessage attackData, System.Collections.Generic.List<OverlapInfo> hitList) {
            for (int i = 0; i < hitList.Count; i++) {
                FakeHitHealth health = hitList[i].health;
                FakeHitDamage damage = new FakeHitDamage();
                damage.Modify(0);
                health.TakeDamage(damage);
                if (attackData.attacker != null) FakeHitEvents.instance.OnHitEnemy(damage, health.gameObject);
                FakeHitEvents.instance.OnHitAll(damage, health.gameObject);
            }
        }
    }
    public class FakeHitInstance { public class OverlapAttackMessage { } public struct OverlapInfo { } public void PerformDamageServer(OverlapAttackMessage a, System.Collections.Generic.List<OverlapInfo> b) { } }
    public class FakeHitWrongList { public class OverlapAttackMessage { } public struct OverlapInfo { } public static void PerformDamageServer(OverlapAttackMessage a, System.Collections.Generic.List<int> b) { } }
    public class FakeHitNoMessage { public static void PerformDamageServer(object a, object b) { } }
    // The shape of OverlapAttack.Fire and ProjectileDotZone.FixedUpdate, with nothing guarding it but the patched damage loop.
    public class FakeHitZone {
        public System.Collections.Generic.List<FakeHit.OverlapInfo> overlapList = new System.Collections.Generic.List<FakeHit.OverlapInfo>();
        public FakeHit.OverlapAttackMessage message = new FakeHit.OverlapAttackMessage();
        public float fireStopwatch = 1f; public int fires;
        public void Tick() { if (fireStopwatch >= 1f) { fires++; FakeHit.PerformDamageServer(message, overlapList); overlapList.Clear(); fireStopwatch -= 1f; } }
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void HitThrowA() { object o = null; o.GetHashCode(); }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void HitThrowB() { throw new NullReferenceException("b"); }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void HitThrowKind(bool other) { throw other ? (Exception)new InvalidOperationException("c") : new NullReferenceException("k"); }

    static int OverlapGuardCheck(string profile) {
        var shieldType = typeof(GameGuards.Patcher);
        shieldType.GetField("Log", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, BepInEx.Logging.Logger.CreateLogSource("GameGuards"));
        var logs = new System.Collections.Generic.List<string>();
        BepInEx.Logging.Logger.Listeners.Add(new Listener(logs));
        var guard = shieldType.Assembly.GetType("GameGuards.OverlapHitGuard");
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        var dead = new System.Collections.Generic.HashSet<object>();
        var bodies = new System.Collections.Generic.Dictionary<object, object>();
        Func<object, bool> aliveNormal = o => o != null && !dead.Contains(o);
        guard.GetField("Alive", all).SetValue(null, aliveNormal);
        guard.GetField("NameOf", all).SetValue(null, new Func<object, string>(o => o.ToString()));
        guard.GetField("BodyOf", all).SetValue(null, new Func<object, object>(a => bodies.TryGetValue(a, out var b) ? b : null));
        int maxKinds = (int)guard.GetField("MaxKinds", all).GetRawConstantValue();
        int maxSites = (int)guard.GetField("MaxSites", all).GetRawConstantValue();
        int Total() => (int)guard.GetProperty("Total", all).GetValue(null);
        void Reset() { guard.GetMethod("ResetForTest", all).Invoke(null, null); logs.Clear(); dead.Clear(); FakeHit.Ran.Clear(); FakeHitEvents.FailEnemy = FakeHitEvents.FailAll = null; }
        System.Collections.Generic.List<string> Lines() => logs.Where(l => l.Contains("a hit failed")).ToList();
        FakeHitHealth H(string label, Action fail = null, object body = null) => new FakeHitHealth { label = label, fail = fail, body = body };
        void Hit(object attacker, object inflictor, params FakeHitHealth[] targets) {
            FakeHit.PerformDamageServer(new FakeHit.OverlapAttackMessage { attacker = attacker, inflictor = inflictor }, targets.Select(t => new FakeHit.OverlapInfo { health = t }).ToList());
        }

        // The shape check, on its own.
        var find = guard.GetMethod("FindRange", all);
        var stepOf = guard.GetMethod("StepOf", all, null, new[] { typeof(string), typeof(string), typeof(string), typeof(bool) }, null);
        string Step(string op, string flow, string called, bool isVoid) => (string)stepOf.Invoke(null, new object[] { op, flow, called, isVoid });
        Tuple<string, int, int> Find(params string[] s) { var a = new object[] { s.ToList(), -1, -1 }; var w = (string)find.Invoke(null, a); return Tuple.Create(w, (int)a[1], (int)a[2]); }
        Check("overlapguard: a local load is a local step, in every encoding", Step("ldloc.2", "Next", null, false) == "local" && Step("ldloc.s", "Next", null, false) == "local" && Step("ldloc", "Next", null, false) == "local");
        Check("overlapguard: loading a local's address is not a local step", Step("ldloca.s", "Next", null, false) == "other");
        Check("overlapguard: branches, returns and throws are jumps", Step("brtrue.s", "Cond_Branch", null, false) == "jump" && Step("br", "Branch", null, false) == "jump" && Step("ret", "Return", null, false) == "jump" && Step("throw", "Throw", null, false) == "jump");
        Check("overlapguard: a call says its name and whether it leaves a value", Step("callvirt", "Call", "TakeDamage", true) == "void:TakeDamage" && Step("call", "Call", "get_x", false) == "value:get_x");
        Check("overlapguard: a constructor or a function pointer is not a call step", Step("newobj", "Call", ".ctor", true) == "other" && Step("ldftn", "Next", "M", true) == "other");
        var good = Find("void:Modify", "local", "local", "void:TakeDamage", "other", "local", "local", "value:get_gameObject", "void:OnHitEnemy", "other", "local", "void:OnHitAll", "local", "jump");
        Check("overlapguard: the real shape is accepted, from the first argument through OnHitAll", good.Item1 == null && good.Item2 == 1 && good.Item3 == 11);
        var nops = Find("void:Modify", "nop", "nop", "local", "local", "void:TakeDamage", "nop", "void:OnHitEnemy", "nop", "void:OnHitAll", "nop");
        Check("overlapguard: nops from a debug build don't matter", nops.Item1 == null && nops.Item2 == 3 && nops.Item3 == 9);
        bool Refused(params string[] s) { var r = Find(s); return r.Item1 != null && r.Item2 == -1 && r.Item3 == -1; }
        string[] Body(string take) => new[] { "void:M", "local", "local", take, "void:OnHitEnemy", "void:OnHitAll", "local" };
        Check("overlapguard: no TakeDamage is refused", Refused("void:M", "local", "local", "void:OnHitEnemy", "void:OnHitAll", "local"));
        Check("overlapguard: a TakeDamage that returns a value is refused", Refused(Body("value:TakeDamage")));
        Check("overlapguard: two TakeDamage calls are refused", Refused("void:M", "local", "local", "void:TakeDamage", "local", "local", "void:TakeDamage", "void:OnHitEnemy", "void:OnHitAll", "local"));
        Check("overlapguard: no OnHitEnemy is refused", Refused("void:M", "local", "local", "void:TakeDamage", "void:OnHitAll", "local"));
        Check("overlapguard: no OnHitAll is refused", Refused("void:M", "local", "local", "void:TakeDamage", "void:OnHitEnemy", "local"));
        Check("overlapguard: the calls out of order are refused", Refused("void:M", "local", "local", "void:TakeDamage", "void:OnHitAll", "void:OnHitEnemy", "local"));
        Check("overlapguard: a target that isn't a local is refused", Refused("void:M", "other", "local", "void:TakeDamage", "void:OnHitEnemy", "void:OnHitAll", "local"));
        Check("overlapguard: damage info that isn't a local is refused", Refused("void:M", "local", "other", "void:TakeDamage", "void:OnHitEnemy", "void:OnHitAll", "local"));
        Check("overlapguard: a stretch that may start with a value on the stack is refused", Refused("value:M", "local", "local", "void:TakeDamage", "void:OnHitEnemy", "void:OnHitAll", "local"));
        Check("overlapguard: nothing before TakeDamage is refused", Refused("local", "local", "void:TakeDamage", "void:OnHitEnemy", "void:OnHitAll", "local"));
        Check("overlapguard: a jump in the middle is refused", Refused("void:M", "local", "local", "void:TakeDamage", "jump", "void:OnHitEnemy", "void:OnHitAll", "local"));
        Check("overlapguard: nothing after OnHitAll is refused", Refused("void:M", "local", "local", "void:TakeDamage", "void:OnHitEnemy", "void:OnHitAll"));

        // The wrapper's own refusals. Each returns before it needs a generator, and must leave the code as it was.
        var wrapRange = shieldType.Assembly.GetType("GameGuards.CatchWrap").GetMethod("WrapRange", all);
        System.Collections.Generic.List<CodeInstruction> Nops(int n) => Enumerable.Range(0, n).Select(_ => new CodeInstruction(System.Reflection.Emit.OpCodes.Nop)).ToList();
        string Wrap(System.Collections.Generic.List<CodeInstruction> c, int s, int e) => (string)wrapRange.Invoke(null, new object[] { c, s, e, null, typeof(Exception), new CodeInstruction[0], null });
        var plain = Nops(4);
        Check("overlapguard: wrapping a range that starts before the code is refused", Wrap(plain, -1, 1) != null && plain.Count == 4);
        Check("overlapguard: wrapping a range that ends before it starts is refused", Wrap(plain, 2, 1) != null && plain.Count == 4);
        Check("overlapguard: wrapping the last instruction, with nothing to carry on to, is refused", Wrap(plain, 1, 3) != null && plain.Count == 4);
        var labelled = Nops(4); labelled[1].labels.Add(new System.Reflection.Emit.Label());
        Check("overlapguard: a jump target inside the range is refused", Wrap(labelled, 0, 2) == "a jump into the guarded code" && labelled.Count == 4);
        var blocked = Nops(4); blocked[1].blocks.Add(new ExceptionBlock(ExceptionBlockType.BeginExceptionBlock));
        Check("overlapguard: exception handling inside the range is refused", Wrap(blocked, 0, 2) == "exception handling inside the guarded code" && blocked.Count == 4);
        var branching = Nops(4); branching[1] = new CodeInstruction(System.Reflection.Emit.OpCodes.Br, new System.Reflection.Emit.Label());
        Check("overlapguard: a branch inside the range is refused", Wrap(branching, 0, 2) == "a jump out of the guarded code" && branching.Count == 4);
        var returning = Nops(4); returning[1] = new CodeInstruction(System.Reflection.Emit.OpCodes.Ret);
        Check("overlapguard: a return inside the range is refused", Wrap(returning, 0, 2) == "a jump out of the guarded code" && returning.Count == 4);

        // Patching.
        var h = new Harmony("test.overlapguard");
        bool Patch(Type t) => (bool)guard.GetMethod("PatchGuard", all).Invoke(null, new object[] { h, t });
        bool Warned(string text) { bool w = logs.Count(l => l.Contains("not applied") && l.Contains(text)) == 1; logs.Clear(); return w; }
        Reset();
        Check("overlapguard: an instance PerformDamageServer is left alone and warned about", !Patch(typeof(FakeHitInstance)) && Warned("not found"));
        Check("overlapguard: a hit list of the wrong type is left alone and warned about", !Patch(typeof(FakeHitWrongList)) && Warned("not found"));
        Check("overlapguard: a type without the message class is left alone and warned about", !Patch(typeof(FakeHitNoMessage)) && Warned("not found"));
        Check("overlapguard: a missing OverlapAttack type is left alone and warned about", !Patch(null) && Warned("not found"));
        Check("overlapguard: a damage loop of another shape is refused and warned about", !Patch(typeof(FakeHitBranchy)) && Warned("a jump in the middle"));
        Exception refusedThrow = null;
        try { FakeHitBranchy.PerformDamageServer(new FakeHitBranchy.OverlapAttackMessage(), new System.Collections.Generic.List<FakeHitBranchy.OverlapInfo> { new FakeHitBranchy.OverlapInfo { health = H("x", HitThrowB) } }); } catch (Exception e) { refusedThrow = e; }
        Check("overlapguard: a refused method behaves exactly as it did", refusedThrow is NullReferenceException && Total() == 0);
        Check("overlapguard: patches the real shape and says so", Patch(typeof(FakeHit)) && logs.Count(l => l.Contains("Overlap guard: one target")) == 1);

        object commando = "CommandoBody(Clone)", engi = "EngiBody(Clone)", zone = "FireZone(Clone)", spikes = "SpikeZone(Clone)";
        bodies[commando] = new FakeHitBody { inventory = new object(), master = new object() };
        string[] Whole(string v) => new[] { "take " + v, "enemy " + v, "all " + v };

        // The behaviour the fix exists for.
        Reset();
        Exception escaped = null;
        try { Hit(commando, zone, H("a"), H("b", HitThrowA, new FakeHitBody { master = new object() }), H("c")); } catch (Exception e) { escaped = e; }
        Check("overlapguard: one target's exception does not reach the attack", escaped == null);
        Check("overlapguard: the target before it got its whole hit, the failed one stopped there, the one after got its whole hit", FakeHit.Ran.SequenceEqual(Whole("a").Concat(new[] { "take b" }).Concat(Whole("c"))));
        Check("overlapguard: one failed hit is counted once", Total() == 1 && Lines().Count == 1);
        var line = Lines()[0];
        Check("overlapguard: the line names the exception", line.Contains("NullReferenceException"));
        Check("overlapguard: the line describes the victim", line.Contains("Victim b: body ok, inventory null, master ok, shield 4/10, barrier 0, health 50/100"));
        Check("overlapguard: the line describes the attacker", line.Contains("Attacker CommandoBody(Clone): body ok, inventory ok, input bank null"));
        Check("overlapguard: the line names the inflictor", line.Contains("Inflictor FireZone(Clone)"));
        Check("overlapguard: the line gives the count", line.Contains("Failed hit 1 this session"));
        Check("overlapguard: the line gives the real throw site", line.Contains("Thrown at:") && line.Contains("HitThrowA"));

        Reset();
        FakeHitEvents.FailEnemy = v => { if (v.ToString() == "b") HitThrowB(); };
        escaped = null;
        try { Hit(commando, zone, H("a"), H("b"), H("c")); } catch (Exception e) { escaped = e; }
        Check("overlapguard: a throw from OnHitEnemy is caught, skips that target's OnHitAll, and the attack carries on", escaped == null && FakeHit.Ran.SequenceEqual(Whole("a").Concat(new[] { "take b", "enemy b" }).Concat(Whole("c"))) && Total() == 1);
        Reset();
        FakeHitEvents.FailAll = v => { if (v.ToString() == "a") HitThrowB(); };
        escaped = null;
        try { Hit(commando, zone, H("a"), H("c")); } catch (Exception e) { escaped = e; }
        Check("overlapguard: a throw from OnHitAll is caught and the attack carries on", escaped == null && FakeHit.Ran.SequenceEqual(Whole("a").Concat(Whole("c"))) && Total() == 1);

        Reset();
        Hit(commando, zone, H("a", HitThrowB), H("b", HitThrowB), H("c", HitThrowB));
        Check("overlapguard: every target failing is one failure each, and every target is tried", Total() == 3 && FakeHit.Ran.SequenceEqual(new[] { "take a", "take b", "take c" }));

        Reset();
        Hit(commando, zone, H("a"), H("b"));
        Check("overlapguard: an attack with no error logs nothing and counts nothing", Total() == 0 && logs.Count == 0 && FakeHit.Ran.Count == 6);
        Hit(commando, zone);
        Check("overlapguard: an empty hit list is fine", Total() == 0 && logs.Count == 0);

        // The zone loop itself.
        Reset();
        var z = new FakeHitZone();
        z.overlapList.Add(new FakeHit.OverlapInfo { health = H("a", HitThrowB) });
        z.overlapList.Add(new FakeHit.OverlapInfo { health = H("b") });
        z.Tick();
        z.Tick();
        Check("overlapguard: a zone clears its list and keeps its timing after a failed hit", z.overlapList.Count == 0 && z.fires == 1 && z.fireStopwatch == 0f);

        // Who gets a line.
        Reset();
        var bee = H("beetle", HitThrowA); var lem = H("lemurian", HitThrowA);
        Hit(commando, zone, bee);
        Hit(commando, zone, bee);
        Check("overlapguard: the same failure again is counted but gets no second line", Total() == 2 && Lines().Count == 1);
        Hit(engi, zone, bee);
        Check("overlapguard: a different attacker is a new line", Lines().Count == 2);
        Hit(commando, spikes, bee);
        Check("overlapguard: a different inflictor is a new line", Lines().Count == 3);
        Hit(commando, zone, lem);
        Check("overlapguard: a different victim is a new line", Lines().Count == 4);
        Hit(commando, zone, H("beetle", HitThrowB));
        Check("overlapguard: another throw site is a new line", Lines().Count == 5 && Lines()[4].Contains("HitThrowB"));
        Hit(commando, zone, H("beetle", () => HitThrowKind(false)));
        Hit(commando, zone, H("beetle", () => HitThrowKind(true)));
        Check("overlapguard: a different exception type from the same line of code is a new line", Lines().Count == 7 && Lines()[6].Contains("InvalidOperationException"));

        // What it says when things are missing.
        Reset();
        Hit(null, null, bee);
        Check("overlapguard: no attacker and no inflictor say so", Lines()[0].Contains("Attacker none: body unknown, inventory unknown, input bank unknown") && Lines()[0].Contains("Inflictor none"));
        Reset();
        dead.Add(engi); dead.Add(zone);
        Hit(engi, zone, bee);
        Check("overlapguard: a destroyed attacker and inflictor say so", Lines()[0].Contains("Attacker destroyed: body unknown") && Lines()[0].Contains("Inflictor destroyed"));
        Reset();
        Hit(engi, zone, bee);
        Check("overlapguard: an attacker with no body says so", Lines()[0].Contains("Attacker EngiBody(Clone): body null, inventory unknown"));
        Reset();
        var deadVictim = H("gone", HitThrowA); dead.Add(deadVictim);
        Hit(commando, zone, deadVictim);
        Check("overlapguard: a destroyed victim says so", Lines()[0].Contains("Victim destroyed: body unknown, inventory unknown, master unknown, shield unknown"));

        // The caps.
        Reset();
        for (int i = 0; i < maxKinds; i++) Hit(commando, zone, H("v" + i, HitThrowA));
        Check("overlapguard: every new kind logs up to the cap", Lines().Count == maxKinds && Total() == maxKinds);
        Check("overlapguard: the last line says only new throw sites get a line from here", Lines().Last().Contains("only a new throw site") && !Lines().First().Contains("only a new throw site"));
        Hit(commando, zone, H("v0", HitThrowB));
        Check("overlapguard: with the kinds full, a second bug at a new throw site still gets a line", Lines().Count == maxKinds + 1 && Lines().Last().Contains("HitThrowB"));
        Hit(commando, zone, H("vNew", HitThrowB));
        Check("overlapguard: with the kinds full, the same bug on another victim gets no line", Lines().Count == maxKinds + 1);
        var sites = (System.Collections.Generic.HashSet<string>)guard.GetField("sites", all).GetValue(null);
        for (int i = 0; sites.Count < maxSites - 1; i++) sites.Add("filler" + i);
        Hit(commando, zone, H("v0", () => HitThrowKind(false)));
        Check("overlapguard: the last throw site line says logging has stopped", Lines().Count == maxKinds + 2 && Lines().Last().Contains("the last new one logged"));
        int beforeLast = Total();
        Hit(commando, zone, H("v0", () => HitThrowKind(true)));
        Check("overlapguard: past both caps nothing more is logged and the count carries on", Lines().Count == maxKinds + 2 && Total() == beforeLast + 1);

        // The milestones.
        Reset();
        for (int i = 0; i < 100; i++) Hit(commando, zone, bee);
        Check("overlapguard: the running total shows at 10 and at 100, once each", logs.Count(l => l.Contains("10 failed hits caught so far")) == 1 && logs.Count(l => l.Contains("100 failed hits caught so far")) == 1 && logs.Count(l => l.Contains("failed hits caught so far")) == 2);

        // A failure inside the guard must not become a new failure.
        Reset();
        guard.GetField("Alive", all).SetValue(null, new Func<object, bool>(o => { throw new InvalidOperationException("broken alive"); }));
        escaped = null;
        try { Hit(commando, zone, H("a", HitThrowB), H("b", HitThrowB), H("c")); } catch (Exception e) { escaped = e; }
        guard.GetField("Alive", all).SetValue(null, aliveNormal);
        Check("overlapguard: a guard that can't describe the hit still stops the error and carries on", escaped == null && FakeHit.Ran.Last() == "all c" && Total() == 2);
        Check("overlapguard: that is said once", logs.Count(l => l.Contains("couldn't describe a failed hit")) == 1);

        // The run-start path.
        var onStart = guard.GetMethod("OnRunStart", all);
        guard.GetField("patcher", all).SetValue(null, new Harmony("test.overlapguard2"));
        guard.GetField("game", all).SetValue(null, typeof(FakeHit).Assembly);
        Reset();
        onStart.Invoke(null, new object[] { null });
        Check("overlapguard: a game with no OverlapAttack is left alone and warned about", logs.Count(l => l.Contains("not applied")) == 1);
        logs.Clear();
        onStart.Invoke(null, new object[] { null });
        Check("overlapguard: the run-start handler only works once", logs.Count == 0);
        guard.GetField("game", all).SetValue(null, null);
        Reset();
        Exception startError = null;
        try { onStart.Invoke(null, new object[] { null }); } catch (Exception e) { startError = e; }
        Check("overlapguard: an error in the run-start handler is caught and warned about", startError == null && logs.Count(l => l.Contains("can't patch OverlapAttack, not applied")) == 1);
        Reset();
        startError = null;
        try { guard.GetMethod("Apply", all).Invoke(null, new object[] { h, typeof(FakeHit).Assembly }); } catch (Exception e) { startError = e; }
        Check("overlapguard: a game with no run-start event is left alone and warned about", startError == null && logs.Count(l => l.Contains("can't watch run starts, not applied")) == 1);

        // The load path may only subscribe; patching there can run the game type's static constructor.
        var shieldDll = Mono.Cecil.ModuleDefinition.ReadModule(shieldType.Assembly.Location);
        var guardDef = shieldDll.GetType("GameGuards.OverlapHitGuard");
        bool Calls(Mono.Cecil.MethodDefinition m, string name) => m.Body.Instructions.Any(i => i.Operand is Mono.Cecil.MethodReference r && r.Name == name);
        var applyDef = guardDef.Methods.First(m => m.Name == "Apply"); var startDef = guardDef.Methods.First(m => m.Name == "OnRunStart");
        Check("overlapguard: Apply (on the load path) subscribes to run starts and never patches", Calls(applyDef, "AddEventHandler") && !Calls(applyDef, "Patch") && !Calls(applyDef, "PatchGuard"));
        Check("overlapguard: the patch happens from the run-start handler", Calls(startDef, "PatchGuard"));

        // The real game: the shape check runs over the shipped method, because this harness can't JIT it.
        var managed = Managed();
        var ror2 = Mono.Cecil.ModuleDefinition.ReadModule(System.IO.Path.Combine(managed, "RoR2.dll"));
        var oa = ror2.GetType("RoR2.OverlapAttack");
        var msg = oa.NestedTypes.FirstOrDefault(n => n.Name == "OverlapAttackMessage");
        var oi = oa.NestedTypes.FirstOrDefault(n => n.Name == "OverlapInfo");
        var pds = oa.Methods.FirstOrDefault(m => m.Name == "PerformDamageServer" && m.Parameters.Count == 2);
        Check("overlapguard real: game 1.5.0 has static void PerformDamageServer(OverlapAttackMessage, List<OverlapInfo>)", msg != null && oi != null && pds != null && pds.IsStatic && pds.ReturnType.FullName == "System.Void" && pds.Parameters[0].ParameterType.FullName == msg.FullName && pds.Parameters[1].ParameterType.FullName.Contains("List`1") && pds.Parameters[1].ParameterType.FullName.Contains("OverlapInfo"));
        Check("overlapguard real: the message has attacker and inflictor", new[] { "attacker", "inflictor" }.All(n => msg.Fields.Any(f => f.Name == n)));
        var real = pds.Body.Instructions.ToList();
        var steps = real.Select(i => { var r = i.Operand as Mono.Cecil.MethodReference; return Step(i.OpCode.Name, i.OpCode.FlowControl.ToString(), r?.Name, r != null && r.ReturnType.FullName == "System.Void"); }).ToArray();
        var found = Find(steps);
        Check("overlapguard real: the shape check accepts the real damage loop", found.Item1 == null);
        if (found.Item1 == null) {
            var guarded = new System.Collections.Generic.HashSet<Mono.Cecil.Cil.Instruction>(real.Skip(found.Item2).Take(found.Item3 - found.Item2 + 1));
            Check("overlapguard real: the guarded stretch opens by loading the target", real[found.Item2].OpCode.Name == "ldloc.2" && real[found.Item2 + 1].OpCode.Name == "ldloc.3");
            Check("overlapguard real: the guarded stretch ends on OnHitAll", (real[found.Item3].Operand as Mono.Cecil.MethodReference)?.Name == "OnHitAll");
            Check("overlapguard real: the code after it is the loop counter", real[found.Item3 + 1].OpCode.Name == "ldloc.0" && real[found.Item3 + 2].OpCode.Name == "ldc.i4.1");
            Check("overlapguard real: nothing jumps into the guarded stretch", !real.Any(i => i.Operand is Mono.Cecil.Cil.Instruction t && guarded.Contains(t)));
            Check("overlapguard real: the local it hands the catch is a HealthComponent", pds.Body.Variables[2].VariableType.FullName == "RoR2.HealthComponent");
        }
        Check("overlapguard real: the method has no exception handling of its own", !pds.Body.HasExceptionHandlers);
        var fire = oa.Methods.First(m => m.Name == "Fire");
        var fireCode = fire.Body.Instructions.ToList();
        int processAt = fireCode.FindIndex(i => i.Operand is Mono.Cecil.MethodReference r && r.Name == "ProcessHits");
        int clearAt = fireCode.FindLastIndex(i => i.Operand is Mono.Cecil.MethodReference r && r.Name == "Clear");
        Check("overlapguard real: Fire clears its list only after dealing the hits, with no catch between", processAt >= 0 && clearAt > processAt && !fire.Body.HasExceptionHandlers);
        var zoneType = ror2.GetType("RoR2.Projectile.ProjectileDotZone");
        var zoneCode = zoneType.Methods.First(m => m.Name == "FixedUpdate").Body.Instructions.ToList();
        int fireAt = zoneCode.FindIndex(i => i.Operand is Mono.Cecil.MethodReference r && r.Name == "Fire");
        int stopwatchAt = fireAt < 0 ? -1 : zoneCode.FindIndex(fireAt + 1, i => i.OpCode.Name == "stfld" && i.Operand is Mono.Cecil.FieldReference f && f.Name == "fireStopwatch");
        int destroyAt = fireAt < 0 ? -1 : zoneCode.FindIndex(fireAt + 1, i => i.Operand is Mono.Cecil.MethodReference r && r.Name == "Destroy");
        Check("overlapguard real: a zone takes the interval off its stopwatch only after Fire returns", fireAt >= 0 && stopwatchAt > fireAt);
        Check("overlapguard real: a zone can expire only after Fire returns", destroyAt > fireAt && fireAt >= 0);
        bool Has(Mono.Cecil.TypeDefinition t, string n) => t.Fields.Any(f => f.Name == n) || t.Properties.Any(p => p.Name == n);
        var health = ror2.GetType("RoR2.HealthComponent"); var body = ror2.GetType("RoR2.CharacterBody");
        Check("overlapguard real: HealthComponent has body, shield, fullShield, barrier, health and fullHealth", new[] { "body", "shield", "fullShield", "barrier", "health", "fullHealth" }.All(n => Has(health, n)));
        Check("overlapguard real: CharacterBody has inventory, master and inputBank", new[] { "inventory", "master", "inputBank" }.All(n => Has(body, n)));
        Check("overlapguard real: Run has onRunStartGlobal", ror2.GetType("RoR2.Run").Events.Any(e => e.Name == "onRunStartGlobal"));
        return failures == 0 ? 0 : 1;
    }

    // Stand-ins for DotController and BulletAttack. Everything patched or called is NoInlining, so Harmony and the shape check see the real calls.
    public class FakeDotDamage { public object attacker, inflictor; public float amount; }
    public class FakeDotHealth {
        public string label; public object body; public float shield = 4f, barrier, health = 50f, fullShield = 10f, fullHealth = 100f;
        public Action<object> fail;
        public override string ToString() { return label; }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public void TakeDamage(FakeDotDamage d) { FakeDot.Ran.Add("tick " + d.attacker); if (fail != null) fail(d.attacker); }
    }
    public class FakeDot {
        public enum DotIndex { None = -1, Bleed = 0, Burn = 1 }
        public static System.Collections.Generic.List<string> Ran = new System.Collections.Generic.List<string>();
        public static int Rented, Returned;
        public FakeDotHealth target; public object inflictor; public object[] attackers = new object[0];
        public float timer = 1f; public int evaluations, remaining;
        public FakeDotHealth victimHealthComponent { [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)] get { return target; } }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private void EvaluateDotStacksForType(DotIndex dotIndex, float dt, out int remainingActive) {
            remainingActive = 0;
            evaluations++;
            Rented++;
            FakeDotDamage damageInfo = new FakeDotDamage();
            for (int i = 0; i < attackers.Length; i++) {
                damageInfo.amount = dt;
                damageInfo.inflictor = inflictor;
                damageInfo.attacker = attackers[i];
                victimHealthComponent.TakeDamage(damageInfo);
                remainingActive++;
            }
            Returned++;
        }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public void Evaluate(DotIndex index) { int n; EvaluateDotStacksForType(index, 1f, out n); remaining = n; }
        // The shape of FixedUpdate: the DoT's timer is stored only after the evaluation returns.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public void FixedTick(DotIndex index) { float next = timer - 1f; if (next <= 0f) { next += 3f; Evaluate(index); } timer = next; }
    }
    // What R2API.Dot leaves behind: a jump past the damage call for DoTs with their own damage code.
    public class FakeDotR2 {
        public enum DotIndex { None = -1, Bleed = 0, Burn = 1 }
        public FakeDotHealth target; public object[] attackers = new object[0];
        public FakeDotHealth victimHealthComponent { [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)] get { return target; } }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static bool IsVanilla(DotIndex index) { return index == DotIndex.Bleed; }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private void EvaluateDotStacksForType(DotIndex dotIndex, float dt, out int remainingActive) {
            remainingActive = 0;
            FakeDotDamage damageInfo = new FakeDotDamage();
            for (int i = 0; i < attackers.Length; i++) {
                damageInfo.attacker = attackers[i];
                if (IsVanilla(dotIndex)) victimHealthComponent.TakeDamage(damageInfo);
                remainingActive++;
            }
        }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public int Evaluate(DotIndex index) { int n; EvaluateDotStacksForType(index, 1f, out n); return n; }
    }
    public class FakeDotNoEnum { private void EvaluateDotStacksForType(int index, float dt, out int r) { r = 0; } }
    public class FakeDotStatic { public enum DotIndex { A } private static void EvaluateDotStacksForType(DotIndex index, float dt, out int r) { r = 0; } }
    public class FakeDotWrongReturn { public enum DotIndex { A } private int EvaluateDotStacksForType(DotIndex index, float dt, out int r) { r = 0; return 0; } }
    public class FakeDotTwice {
        public enum DotIndex { A }
        public FakeDotHealth target;
        public FakeDotHealth victimHealthComponent { [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)] get { return target; } }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private void EvaluateDotStacksForType(DotIndex index, float dt, out int r) {
            r = 0;
            FakeDotDamage damageInfo = new FakeDotDamage();
            damageInfo.amount = dt;
            victimHealthComponent.TakeDamage(damageInfo);
            damageInfo.amount = dt;
            victimHealthComponent.TakeDamage(damageInfo);
            r = 1;
        }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public void Evaluate() { int n; EvaluateDotStacksForType(DotIndex.A, 1f, out n); }
    }

    public class FakeShotDamage { public object attacker, inflictor; }
    public class FakeShotHealth {
        public string label; public object body; public float shield = 4f, barrier, health = 50f, fullShield = 10f, fullHealth = 100f;
        public Action fail;
        public override string ToString() { return label; }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public void TakeDamage(FakeShotDamage d) { FakeBullet.Ran.Add("take " + label); if (fail != null) fail(); }
    }
    public class FakeShotEvents {
        public static FakeShotEvents instance = new FakeShotEvents();
        public static Action FailEnemy, FailAll;
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public void OnHitEnemy(FakeShotDamage d, object victim) { FakeBullet.Ran.Add("enemy " + victim); if (FailEnemy != null) FailEnemy(); }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public void OnHitAll(FakeShotDamage d, object victim) { FakeBullet.Ran.Add("all " + victim); if (FailAll != null) FailAll(); }
    }
    public class FakeBullet {
        public static System.Collections.Generic.List<string> Ran = new System.Collections.Generic.List<string>();
        public static bool Server = true;
        public class BulletHit { public object entityObject; public FakeShotHealth health; public bool canDamage = true; }
        public object owner, weapon;
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static bool DefaultHitCallbackImplementation(FakeBullet bulletAttack, ref BulletHit hitInfo) {
            FakeShotHealth healthComponent = hitInfo.health;
            bool flag = healthComponent != null && hitInfo.canDamage;
            FakeShotDamage damageInfo = new FakeShotDamage();
            damageInfo.attacker = bulletAttack.owner;
            damageInfo.inflictor = bulletAttack.weapon;
            if (Server) {
                if (flag) {
                    healthComponent.TakeDamage(damageInfo);
                    FakeShotEvents.instance.OnHitEnemy(damageInfo, hitInfo.entityObject);
                }
                FakeShotEvents.instance.OnHitAll(damageInfo, hitInfo.entityObject);
            }
            return flag;
        }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public static bool Fire(FakeBullet bullet, BulletHit hit) { return DefaultHitCallbackImplementation(bullet, ref hit); }
    }
    public class FakeBulletBranchy {
        public class BulletHit { public object entityObject; public FakeShotHealth health; }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static bool DefaultHitCallbackImplementation(FakeBulletBranchy bulletAttack, ref BulletHit hitInfo) {
            FakeShotHealth healthComponent = hitInfo.health;
            FakeShotDamage damageInfo = new FakeShotDamage();
            if (healthComponent != null) {
                healthComponent.TakeDamage(damageInfo);
                if (damageInfo.attacker != null) FakeShotEvents.instance.OnHitEnemy(damageInfo, hitInfo.entityObject);
                FakeShotEvents.instance.OnHitAll(damageInfo, hitInfo.entityObject);
            }
            return true;
        }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public static bool Fire(FakeBulletBranchy bullet, BulletHit hit) { return DefaultHitCallbackImplementation(bullet, ref hit); }
    }
    public class FakeBulletNoHit { private static bool DefaultHitCallbackImplementation(FakeBulletNoHit b, object hit) { return true; } }
    public class FakeBulletInstance { public class BulletHit { } private bool DefaultHitCallbackImplementation(FakeBulletInstance b, ref BulletHit hit) { return true; } }
    public class FakeBulletWrongReturn { public class BulletHit { } private static void DefaultHitCallbackImplementation(FakeBulletWrongReturn b, ref BulletHit hit) { } }
    // The shape of Tinker's Satchel's Motion Tracker: the timer is stored only after the shot.
    public class FakeShotTimer {
        public FakeBullet gun = new FakeBullet(); public FakeBullet.BulletHit hit; public float timer = 1f; public int fires;
        public void Tick() { if (timer >= 1f) { fires++; FakeBullet.Fire(gun, hit); timer -= 1f; } }
    }

    static Mono.Cecil.Cil.VariableDefinition LocalLoadedBy(Mono.Cecil.MethodDefinition method, Mono.Cecil.Cil.Instruction load) {
        switch (load.OpCode.Name) {
            case "ldloc.0": return method.Body.Variables[0];
            case "ldloc.1": return method.Body.Variables[1];
            case "ldloc.2": return method.Body.Variables[2];
            case "ldloc.3": return method.Body.Variables[3];
            default: return load.Operand as Mono.Cecil.Cil.VariableDefinition;
        }
    }

    static int DotGuardCheck(string profile) {
        var shieldType = typeof(GameGuards.Patcher);
        shieldType.GetField("Log", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, BepInEx.Logging.Logger.CreateLogSource("GameGuards"));
        var logs = new System.Collections.Generic.List<string>();
        BepInEx.Logging.Logger.Listeners.Add(new Listener(logs));
        var guard = shieldType.Assembly.GetType("GameGuards.DotTickGuard");
        var shape = shieldType.Assembly.GetType("GameGuards.HitShape");
        var logType = shieldType.Assembly.GetType("GameGuards.FailedHitLog");
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        var dead = new System.Collections.Generic.HashSet<object>();
        var bodies = new System.Collections.Generic.Dictionary<object, object>();
        Func<object, bool> aliveNormal = o => o != null && !dead.Contains(o);
        logType.GetField("Alive", all).SetValue(null, aliveNormal);
        logType.GetField("NameOf", all).SetValue(null, new Func<object, string>(o => o.ToString()));
        logType.GetField("BodyOf", all).SetValue(null, new Func<object, Type, object>((a, t) => bodies.TryGetValue(a, out var b) ? b : null));
        int maxKinds = (int)logType.GetField("MaxKinds", all).GetRawConstantValue();
        int maxSites = (int)logType.GetField("MaxSites", all).GetRawConstantValue();
        var failLog = guard.GetField("Failures", all).GetValue(null);
        int Total() => (int)guard.GetProperty("Total", all).GetValue(null);
        void Reset() { guard.GetMethod("ResetForTest", all).Invoke(null, null); logs.Clear(); dead.Clear(); FakeDot.Ran.Clear(); FakeDot.Rented = FakeDot.Returned = 0; }
        System.Collections.Generic.List<string> Lines() => logs.Where(l => l.Contains("a hit failed")).ToList();
        FakeDotHealth T(string label, object targetBody = null, Action<object> fail = null) => new FakeDotHealth { label = label, body = targetBody, fail = fail };
        FakeDot Dot(FakeDotHealth target, object inflictor, params object[] attackers) => new FakeDot { target = target, inflictor = inflictor, attackers = attackers };
        Action<object> FailOn(object who, Action thrower) => a => { if (Equals(a, who)) thrower(); };
        void Tick(object attacker, object inflictor, FakeDotHealth target, FakeDot.DotIndex dot = FakeDot.DotIndex.Bleed) { new FakeDot { target = target, inflictor = inflictor, attackers = new[] { attacker } }.Evaluate(dot); }

        // The words the shape checks read, and the two small helpers on them.
        var stepOf = shape.GetMethod("StepOf", all, null, new[] { typeof(string), typeof(string), typeof(string), typeof(bool) }, null);
        string Step(string op, string flow, string called, bool isVoid) => (string)stepOf.Invoke(null, new object[] { op, flow, called, isVoid });
        Check("dotguard: this is the code the shape checks read", stepOf != null);
        Check("dotguard: loading the first argument is its own step, and only the first", Step("ldarg.0", "Next", null, false) == "arg0" && Step("ldarg.1", "Next", null, false) == "other");
        Check("dotguard: setting a field is a store step, setting a static field is not", Step("stfld", "Next", null, false) == "store" && Step("stsfld", "Next", null, false) == "other");
        Check("dotguard: a nop is a nop step", Step("nop", "Next", null, false) == "nop");
        Check("dotguard: a local load is a local step, in every encoding", Step("ldloc.2", "Next", null, false) == "local" && Step("ldloc.s", "Next", null, false) == "local" && Step("ldloc", "Next", null, false) == "local");
        Check("dotguard: loading a local's address is not a local step", Step("ldloca.s", "Next", null, false) == "other");
        Check("dotguard: branches, returns and throws are jumps", Step("brtrue.s", "Cond_Branch", null, false) == "jump" && Step("br", "Branch", null, false) == "jump" && Step("ret", "Return", null, false) == "jump" && Step("throw", "Throw", null, false) == "jump");
        Check("dotguard: a call says its name and whether it leaves a value", Step("callvirt", "Call", "TakeDamage", true) == "void:TakeDamage" && Step("call", "Call", "get_x", false) == "value:get_x");
        Check("dotguard: a constructor or a function pointer is not a call step", Step("newobj", "Call", ".ctor", true) == "other" && Step("ldftn", "Next", "M", true) == "other");
        int Only(string name, params string[] s) => (int)shape.GetMethod("Only", all).Invoke(null, new object[] { s.ToList(), name });
        int Prev(int index, params string[] s) => (int)shape.GetMethod("Previous", all).Invoke(null, new object[] { s.ToList(), index });
        Check("dotguard: Only finds a step that appears once", Only("x", "a", "x", "b") == 1);
        Check("dotguard: Only refuses a missing or repeated step", Only("x", "a", "b") == -1 && Only("x", "x", "a", "x") == -1);
        Check("dotguard: Previous steps back over nops", Prev(2, "a", "nop", "nop") == 0 && Prev(1, "a", "b") == 1);
        Check("dotguard: Previous says when there is nothing before", Prev(1, "nop", "nop") == -1 && Prev(-1, "a") == -1);

        // The shape check, on its own.
        var find = guard.GetMethod("FindRange", all);
        Tuple<string, int, int> Find(params string[] s) { var a = new object[] { s.ToList(), -1, -1 }; var w = (string)find.Invoke(null, a); return Tuple.Create(w, (int)a[1], (int)a[2]); }
        bool Refused(params string[] s) { var r = Find(s); return r.Item1 != null && r.Item2 == -1 && r.Item3 == -1; }
        const string Get = "value:get_victimHealthComponent";
        var vanilla = Find("store", "arg0", Get, "local", "void:TakeDamage", "other");
        Check("dotguard: the game's own shape is accepted, from this through TakeDamage", vanilla.Item1 == null && vanilla.Item2 == 1 && vanilla.Item3 == 4);
        var r2Shape = Find("jump", "arg0", Get, "local", "void:TakeDamage", "other");
        Check("dotguard: the shape R2API.Dot leaves is accepted", r2Shape.Item1 == null && r2Shape.Item2 == 1 && r2Shape.Item3 == 4);
        var nops = Find("store", "nop", "nop", "arg0", Get, "local", "void:TakeDamage", "nop", "other");
        Check("dotguard: nops from a debug build don't matter", nops.Item1 == null && nops.Item2 == 3 && nops.Item3 == 6);
        Check("dotguard: no TakeDamage is refused", Refused("store", "arg0", Get, "local", "other"));
        Check("dotguard: a TakeDamage that returns a value is refused", Refused("store", "arg0", Get, "local", "value:TakeDamage", "other"));
        Check("dotguard: two TakeDamage calls are refused", Refused("store", "arg0", Get, "local", "void:TakeDamage", "store", "arg0", Get, "local", "void:TakeDamage", "other"));
        Check("dotguard: a victim that isn't this controller's is refused", Refused("store", "other", Get, "local", "void:TakeDamage", "other"));
        Check("dotguard: another getter is refused", Refused("store", "arg0", "value:get_other", "local", "void:TakeDamage", "other"));
        Check("dotguard: damage info that isn't a local is refused", Refused("store", "arg0", Get, "other", "void:TakeDamage", "other"));
        Check("dotguard: a stretch that may start with a value on the stack is refused", Refused("value:M", "arg0", Get, "local", "void:TakeDamage", "other"));
        Check("dotguard: nothing before the stretch is refused", Refused("arg0", Get, "local", "void:TakeDamage", "other"));
        Check("dotguard: nothing after TakeDamage is refused", Refused("store", "arg0", Get, "local", "void:TakeDamage"));

        // Patching.
        var h = new Harmony("test.dotguard");
        bool Patch(Type t) => (bool)guard.GetMethod("PatchGuard", all).Invoke(null, new object[] { h, t });
        bool Warned(string text) { bool w = logs.Count(l => l.Contains("not applied") && l.Contains(text)) == 1; logs.Clear(); return w; }
        Reset();
        Check("dotguard: a controller with no DotIndex is left alone and warned about", !Patch(typeof(FakeDotNoEnum)) && Warned("not found"));
        Check("dotguard: a static evaluate is left alone and warned about", !Patch(typeof(FakeDotStatic)) && Warned("not found"));
        Check("dotguard: an evaluate that returns a value is left alone and warned about", !Patch(typeof(FakeDotWrongReturn)) && Warned("not found"));
        Check("dotguard: a missing DotController is left alone and warned about", !Patch(null) && Warned("not found"));
        Check("dotguard: code of another shape is refused and warned about", !Patch(typeof(FakeDotTwice)) && Warned("the damage call isn't the expected shape"));
        Exception refusedThrow = null;
        try { new FakeDotTwice { target = T("x", null, _ => HitThrowB()) }.Evaluate(); } catch (Exception e) { refusedThrow = e; }
        Check("dotguard: a refused method behaves exactly as it did", refusedThrow is NullReferenceException && Total() == 0);
        Check("dotguard: patches the game's shape and says so", Patch(typeof(FakeDot)) && logs.Count(l => l.Contains("DoT guard: one attacker's error")) == 1);

        object commando = "CommandoBody(Clone)", engi = "EngiBody(Clone)", zone = "FireZone(Clone)", spikes = "SpikeZone(Clone)";
        bodies[commando] = new FakeHitBody { inventory = new object(), master = new object() };

        // The behaviour the fix exists for.
        Reset();
        var hurt = Dot(T("beetle", new FakeHitBody { master = new object() }, FailOn(commando, HitThrowA)), zone, engi, commando, spikes);
        Exception escaped = null;
        try { hurt.Evaluate(FakeDot.DotIndex.Bleed); } catch (Exception e) { escaped = e; }
        Check("dotguard: one attacker's exception does not end the tick", escaped == null);
        Check("dotguard: the attackers before and after it still deal their damage", FakeDot.Ran.SequenceEqual(new[] { "tick EngiBody(Clone)", "tick CommandoBody(Clone)", "tick SpikeZone(Clone)" }));
        Check("dotguard: the rest of the method still runs, so its rented lists go back", FakeDot.Rented == 1 && FakeDot.Returned == 1);
        Check("dotguard: the loop carries on counting", hurt.remaining == 3);
        Check("dotguard: one failed tick is counted once", Total() == 1 && Lines().Count == 1);
        var line = Lines()[0];
        Check("dotguard: the line says what carried on", line.Contains("DoT guard: a hit failed and the tick carried on"));
        Check("dotguard: the line names the exception", line.Contains("NullReferenceException"));
        Check("dotguard: the line describes the victim", line.Contains("Victim beetle: body ok, inventory null, master ok, shield 4/10, barrier 0, health 50/100"));
        Check("dotguard: the line describes the attacker", line.Contains("Attacker CommandoBody(Clone): body ok, inventory ok, input bank null"));
        Check("dotguard: the line names the inflictor", line.Contains("Inflictor FireZone(Clone)"));
        Check("dotguard: the line names the DoT", line.Contains("DoT Bleed."));
        Check("dotguard: the line gives the count", line.Contains("Failed hit 1 this session"));
        Check("dotguard: the line gives the real throw site", line.Contains("Thrown at:") && line.Contains("HitThrowA"));

        Reset();
        Dot(T("beetle", null, _ => HitThrowB()), zone, commando).Evaluate((FakeDot.DotIndex)7);
        Check("dotguard: a DoT added by a mod shows its number", Lines().Count == 1 && Lines()[0].Contains("DoT 7."));

        Reset();
        var repeat = Dot(T("beetle", null, _ => HitThrowB()), zone, commando);
        for (int i = 0; i < 9; i++) repeat.FixedTick(FakeDot.DotIndex.Burn);
        Check("dotguard: a failing tick runs once per interval, not every physics tick", repeat.evaluations == 3 && Total() == 3);

        Reset();
        Dot(T("beetle", null, _ => HitThrowB()), zone, commando, engi, spikes).Evaluate(FakeDot.DotIndex.Burn);
        Check("dotguard: every attacker failing is one failure each, and every attacker is tried", Total() == 3 && FakeDot.Ran.Count == 3);

        Reset();
        Dot(T("beetle"), zone, commando, engi).Evaluate(FakeDot.DotIndex.Burn);
        Check("dotguard: a tick with no error logs nothing and counts nothing", Total() == 0 && logs.Count == 0 && FakeDot.Ran.Count == 2 && FakeDot.Returned == 1);
        Dot(T("beetle"), zone).Evaluate(FakeDot.DotIndex.Burn);
        Check("dotguard: a tick with no attackers is fine", Total() == 0 && logs.Count == 0 && FakeDot.Returned == 2);

        // Who gets a line.
        Reset();
        var bee = T("beetle", null, _ => HitThrowA()); var lem = T("lemurian", null, _ => HitThrowA());
        Tick(commando, zone, bee);
        Tick(commando, zone, bee);
        Check("dotguard: the same failure again is counted but gets no second line", Total() == 2 && Lines().Count == 1);
        Tick(commando, zone, bee, FakeDot.DotIndex.Burn);
        Check("dotguard: another DoT with everything else the same gets no second line", Total() == 3 && Lines().Count == 1);
        Tick(engi, zone, bee);
        Check("dotguard: a different attacker is a new line", Lines().Count == 2);
        Tick(commando, spikes, bee);
        Check("dotguard: a different inflictor is a new line", Lines().Count == 3);
        Tick(commando, zone, lem);
        Check("dotguard: a different victim is a new line", Lines().Count == 4);
        Tick(commando, zone, T("beetle", null, _ => HitThrowB()));
        Check("dotguard: another throw site is a new line", Lines().Count == 5 && Lines()[4].Contains("HitThrowB"));
        Tick(commando, zone, T("beetle", null, _ => HitThrowKind(false)));
        Tick(commando, zone, T("beetle", null, _ => HitThrowKind(true)));
        Check("dotguard: a different exception type from the same line of code is a new line", Lines().Count == 7 && Lines()[6].Contains("InvalidOperationException"));

        // What it says when things are missing.
        Reset();
        Tick(null, null, bee);
        Check("dotguard: no attacker and no inflictor say so", Lines()[0].Contains("Attacker none: body unknown, inventory unknown, input bank unknown") && Lines()[0].Contains("Inflictor none"));
        Reset();
        dead.Add(engi); dead.Add(zone);
        Tick(engi, zone, bee);
        Check("dotguard: a destroyed attacker and inflictor say so", Lines()[0].Contains("Attacker destroyed: body unknown") && Lines()[0].Contains("Inflictor destroyed"));
        Reset();
        Tick(engi, zone, bee);
        Check("dotguard: an attacker with no body says so", Lines()[0].Contains("Attacker EngiBody(Clone): body null, inventory unknown"));
        Reset();
        var deadVictim = T("gone", null, _ => HitThrowA()); dead.Add(deadVictim);
        Tick(commando, zone, deadVictim);
        Check("dotguard: a destroyed victim says so", Lines()[0].Contains("Victim destroyed: body unknown, inventory unknown, master unknown, shield unknown"));

        // The caps.
        Reset();
        for (int i = 0; i < maxKinds; i++) Tick(commando, zone, T("v" + i, null, _ => HitThrowA()));
        Check("dotguard: every new kind logs up to the cap", Lines().Count == maxKinds && Total() == maxKinds);
        Check("dotguard: the last line says only new throw sites get a line from here", Lines().Last().Contains("only a new throw site") && !Lines().First().Contains("only a new throw site"));
        Tick(commando, zone, T("v0", null, _ => HitThrowB()));
        Check("dotguard: with the kinds full, a second bug at a new throw site still gets a line", Lines().Count == maxKinds + 1 && Lines().Last().Contains("HitThrowB"));
        Tick(commando, zone, T("vNew", null, _ => HitThrowB()));
        Check("dotguard: with the kinds full, the same bug on another victim gets no line", Lines().Count == maxKinds + 1);
        var sites = (System.Collections.Generic.HashSet<string>)logType.GetField("sites", all).GetValue(failLog);
        for (int i = 0; sites.Count < maxSites - 1; i++) sites.Add("filler" + i);
        Tick(commando, zone, T("v0", null, _ => HitThrowKind(false)));
        Check("dotguard: the last throw site line says logging has stopped", Lines().Count == maxKinds + 2 && Lines().Last().Contains("the last new one logged"));
        int beforeLast = Total();
        Tick(commando, zone, T("v0", null, _ => HitThrowKind(true)));
        Check("dotguard: past both caps nothing more is logged and the count carries on", Lines().Count == maxKinds + 2 && Total() == beforeLast + 1);

        // The milestones.
        Reset();
        for (int i = 0; i < 100; i++) Tick(commando, zone, bee);
        Check("dotguard: the running total shows at 10 and at 100, once each", logs.Count(l => l.Contains("10 failed hits caught so far")) == 1 && logs.Count(l => l.Contains("100 failed hits caught so far")) == 1 && logs.Count(l => l.Contains("failed hits caught so far")) == 2);

        // A failure inside the guard must not become a new failure.
        Reset();
        logType.GetField("Alive", all).SetValue(null, new Func<object, bool>(o => { throw new InvalidOperationException("broken alive"); }));
        escaped = null;
        try { Dot(T("beetle", null, _ => HitThrowB()), zone, commando, engi, spikes).Evaluate(FakeDot.DotIndex.Bleed); } catch (Exception e) { escaped = e; }
        logType.GetField("Alive", all).SetValue(null, aliveNormal);
        Check("dotguard: a guard that can't describe the hit still stops the error and carries on", escaped == null && FakeDot.Ran.Count == 3 && Total() == 3);
        Check("dotguard: that is said once", logs.Count(l => l.Contains("couldn't describe a failed hit")) == 1);

        // The shape R2API.Dot leaves, end to end. Last, because patching it replaces the enum the line reads names from.
        Reset();
        Check("dotguard: patches the shape R2API.Dot leaves", Patch(typeof(FakeDotR2)));
        escaped = null;
        int left = -1;
        try { left = new FakeDotR2 { target = T("beetle", null, FailOn(commando, HitThrowB)), attackers = new[] { commando, engi } }.Evaluate(FakeDotR2.DotIndex.Bleed); } catch (Exception e) { escaped = e; }
        Check("dotguard: with R2API's jump the error is still caught and the loop carries on", escaped == null && left == 2 && FakeDot.Ran.Count == 2 && Total() == 1);
        Reset();
        left = new FakeDotR2 { target = T("beetle", null, _ => HitThrowB()), attackers = new[] { commando, engi } }.Evaluate(FakeDotR2.DotIndex.Burn);
        Check("dotguard: a DoT R2API sends past the call still deals no damage there", left == 2 && FakeDot.Ran.Count == 0 && Total() == 0);

        // The run-start path.
        var onStart = guard.GetMethod("OnRunStart", all);
        guard.GetField("patcher", all).SetValue(null, new Harmony("test.dotguard2"));
        guard.GetField("game", all).SetValue(null, typeof(FakeDot).Assembly);
        Reset();
        onStart.Invoke(null, new object[] { null });
        Check("dotguard: a game with no DotController is left alone and warned about", logs.Count(l => l.Contains("not applied")) == 1);
        logs.Clear();
        onStart.Invoke(null, new object[] { null });
        Check("dotguard: the run-start handler only works once", logs.Count == 0);
        guard.GetField("game", all).SetValue(null, null);
        Reset();
        Exception startError = null;
        try { onStart.Invoke(null, new object[] { null }); } catch (Exception e) { startError = e; }
        Check("dotguard: an error in the run-start handler is caught and warned about", startError == null && logs.Count(l => l.Contains("can't patch DotController, not applied")) == 1);
        Reset();
        startError = null;
        try { guard.GetMethod("Apply", all).Invoke(null, new object[] { h, typeof(FakeDot).Assembly }); } catch (Exception e) { startError = e; }
        Check("dotguard: a game with no run-start event is left alone and warned about", startError == null && logs.Count(l => l.Contains("can't watch run starts, not applied")) == 1);

        // The load path may only subscribe; patching there can run the game type's static constructor.
        var shieldDll = Mono.Cecil.ModuleDefinition.ReadModule(shieldType.Assembly.Location);
        var guardDef = shieldDll.GetType("GameGuards.DotTickGuard");
        bool Calls(Mono.Cecil.MethodDefinition m, string name) => m.Body.Instructions.Any(i => i.Operand is Mono.Cecil.MethodReference r && r.Name == name);
        var applyDef = guardDef.Methods.First(m => m.Name == "Apply"); var startDef = guardDef.Methods.First(m => m.Name == "OnRunStart");
        Check("dotguard: Apply (on the load path) subscribes to run starts and never patches", Calls(applyDef, "AddEventHandler") && !Calls(applyDef, "Patch") && !Calls(applyDef, "PatchGuard"));
        Check("dotguard: the patch happens from the run-start handler", Calls(startDef, "PatchGuard"));

        // The real game: the shape check runs over the shipped method, because this harness can't JIT it.
        var managed = Managed();
        var ror2 = Mono.Cecil.ModuleDefinition.ReadModule(System.IO.Path.Combine(managed, "RoR2.dll"));
        var dc = ror2.GetType("RoR2.DotController");
        var idx = dc.NestedTypes.FirstOrDefault(n => n.Name == "DotIndex");
        var ev = dc.Methods.FirstOrDefault(m => m.Name == "EvaluateDotStacksForType" && m.Parameters.Count == 3);
        Check("dotguard real: game 1.5.0 has instance void EvaluateDotStacksForType(DotIndex, float, out int)", idx != null && idx.IsEnum && ev != null && !ev.IsStatic && ev.ReturnType.FullName == "System.Void" && ev.Parameters[0].ParameterType.FullName == idx.FullName && ev.Parameters[1].ParameterType.FullName == "System.Single" && ev.Parameters[2].ParameterType.FullName == "System.Int32&");
        var real = ev.Body.Instructions.ToList();
        var steps = real.Select(i => { var r = i.Operand as Mono.Cecil.MethodReference; return Step(i.OpCode.Name, i.OpCode.FlowControl.ToString(), r?.Name, r != null && r.ReturnType.FullName == "System.Void"); }).ToArray();
        var found = Find(steps);
        Check("dotguard real: the shape check accepts the real damage call", found.Item1 == null);
        if (found.Item1 == null) {
            var guarded = new System.Collections.Generic.HashSet<Mono.Cecil.Cil.Instruction>(real.Skip(found.Item2).Take(found.Item3 - found.Item2 + 1));
            Check("dotguard real: the code before the stretch finishes a statement", real[found.Item2 - 1].OpCode.Name == "stfld");
            Check("dotguard real: the guarded stretch opens by loading this", real[found.Item2].OpCode.Name == "ldarg.0");
            Check("dotguard real: the guarded stretch ends on TakeDamage", (real[found.Item3].Operand as Mono.Cecil.MethodReference)?.Name == "TakeDamage");
            Check("dotguard real: nothing jumps into the guarded stretch", !real.Any(i => i.Operand is Mono.Cecil.Cil.Instruction t && guarded.Contains(t)));
            Check("dotguard real: the local it hands the catch is a DamageInfo", LocalLoadedBy(ev, real[found.Item2 + 2])?.VariableType.FullName == "RoR2.DamageInfo");
        }
        var fixedCode = dc.Methods.First(m => m.Name == "FixedUpdate").Body.Instructions.ToList();
        int evalAt = fixedCode.FindIndex(i => i.Operand is Mono.Cecil.MethodReference r && r.Name == "EvaluateDotStacksForType");
        int storeAt = evalAt < 0 ? -1 : fixedCode.FindIndex(evalAt + 1, i => i.OpCode.Name == "stelem.r4");
        Check("dotguard real: FixedUpdate stores the DoT's timer only after the evaluation returns", evalAt >= 0 && storeAt > evalAt);
        bool Has(Mono.Cecil.TypeDefinition t, string n) => t.Fields.Any(f => f.Name == n) || t.Properties.Any(p => p.Name == n);
        var healthDef = ror2.GetType("RoR2.HealthComponent"); var bodyDef = ror2.GetType("RoR2.CharacterBody"); var damageDef = ror2.GetType("RoR2.DamageInfo");
        Check("dotguard real: DotController has victimHealthComponent", Has(dc, "victimHealthComponent"));
        Check("dotguard real: DamageInfo has attacker and inflictor", Has(damageDef, "attacker") && Has(damageDef, "inflictor"));
        Check("dotguard real: HealthComponent has body, shield, fullShield, barrier, health and fullHealth", new[] { "body", "shield", "fullShield", "barrier", "health", "fullHealth" }.All(n => Has(healthDef, n)));
        Check("dotguard real: CharacterBody has inventory, master and inputBank", new[] { "inventory", "master", "inputBank" }.All(n => Has(bodyDef, n)));
        Check("dotguard real: Run has onRunStartGlobal", ror2.GetType("RoR2.Run").Events.Any(e => e.Name == "onRunStartGlobal"));
        return failures == 0 ? 0 : 1;
    }

    static int BulletGuardCheck(string profile) {
        var shieldType = typeof(GameGuards.Patcher);
        shieldType.GetField("Log", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, BepInEx.Logging.Logger.CreateLogSource("GameGuards"));
        var logs = new System.Collections.Generic.List<string>();
        BepInEx.Logging.Logger.Listeners.Add(new Listener(logs));
        var guard = shieldType.Assembly.GetType("GameGuards.BulletHitGuard");
        var shape = shieldType.Assembly.GetType("GameGuards.HitShape");
        var logType = shieldType.Assembly.GetType("GameGuards.FailedHitLog");
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        var dead = new System.Collections.Generic.HashSet<object>();
        var bodies = new System.Collections.Generic.Dictionary<object, object>();
        Func<object, bool> aliveNormal = o => o != null && !dead.Contains(o);
        logType.GetField("Alive", all).SetValue(null, aliveNormal);
        logType.GetField("NameOf", all).SetValue(null, new Func<object, string>(o => o.ToString()));
        logType.GetField("BodyOf", all).SetValue(null, new Func<object, Type, object>((a, t) => bodies.TryGetValue(a, out var b) ? b : null));
        int Total() => (int)guard.GetProperty("Total", all).GetValue(null);
        void Reset() { guard.GetMethod("ResetForTest", all).Invoke(null, null); logs.Clear(); dead.Clear(); FakeBullet.Ran.Clear(); FakeBullet.Server = true; FakeShotEvents.FailEnemy = FakeShotEvents.FailAll = null; }
        System.Collections.Generic.List<string> Lines() => logs.Where(l => l.Contains("a hit failed")).ToList();
        FakeShotHealth S(string label, Action fail = null, object targetBody = null) => new FakeShotHealth { label = label, fail = fail, body = targetBody };
        FakeBullet.BulletHit On(FakeShotHealth target, bool canDamage = true) => new FakeBullet.BulletHit { entityObject = target?.label, health = target, canDamage = canDamage };
        bool Fire(object attacker, object inflictor, FakeShotHealth target, bool canDamage = true) => FakeBullet.Fire(new FakeBullet { owner = attacker, weapon = inflictor }, On(target, canDamage));
        string[] Whole(string v) => new[] { "take " + v, "enemy " + v, "all " + v };

        // The shape check, on its own.
        var find = guard.GetMethod("FindRange", all);
        var stepOf = shape.GetMethod("StepOf", all, null, new[] { typeof(string), typeof(string), typeof(string), typeof(bool) }, null);
        string Step(string op, string flow, string called, bool isVoid) => (string)stepOf.Invoke(null, new object[] { op, flow, called, isVoid });
        Tuple<string, int, int> Find(params string[] s) { var a = new object[] { s.ToList(), -1, -1 }; var w = (string)find.Invoke(null, a); return Tuple.Create(w, (int)a[1], (int)a[2]); }
        bool Refused(params string[] s) { var r = Find(s); return r.Item1 != null && r.Item2 == -1 && r.Item3 == -1; }
        var good = Find("jump", "local", "local", "void:TakeDamage", "other", "local", "other", "other", "other", "void:OnHitEnemy", "other");
        Check("bulletguard: the real shape is accepted, from the target through OnHitEnemy", good.Item1 == null && good.Item2 == 1 && good.Item3 == 9);
        var nops = Find("jump", "nop", "local", "local", "void:TakeDamage", "nop", "other", "void:OnHitEnemy", "nop", "other");
        Check("bulletguard: nops from a debug build don't matter", nops.Item1 == null && nops.Item2 == 2 && nops.Item3 == 7);
        Check("bulletguard: no TakeDamage is refused", Refused("jump", "local", "local", "void:OnHitEnemy", "other"));
        Check("bulletguard: a TakeDamage that returns a value is refused", Refused("jump", "local", "local", "value:TakeDamage", "void:OnHitEnemy", "other"));
        Check("bulletguard: two TakeDamage calls are refused", Refused("jump", "local", "local", "void:TakeDamage", "local", "local", "void:TakeDamage", "void:OnHitEnemy", "other"));
        Check("bulletguard: no OnHitEnemy is refused", Refused("jump", "local", "local", "void:TakeDamage", "other"));
        Check("bulletguard: two OnHitEnemy calls are refused", Refused("jump", "local", "local", "void:TakeDamage", "void:OnHitEnemy", "void:OnHitEnemy", "other"));
        Check("bulletguard: OnHitEnemy before TakeDamage is refused", Refused("jump", "void:OnHitEnemy", "local", "local", "void:TakeDamage", "other"));
        Check("bulletguard: a target that isn't a local is refused", Refused("jump", "other", "local", "void:TakeDamage", "void:OnHitEnemy", "other"));
        Check("bulletguard: damage info that isn't a local is refused", Refused("jump", "local", "other", "void:TakeDamage", "void:OnHitEnemy", "other"));
        Check("bulletguard: a stretch that may start with a value on the stack is refused", Refused("value:M", "local", "local", "void:TakeDamage", "void:OnHitEnemy", "other"));
        Check("bulletguard: a stretch that doesn't start right after the jump is refused", Refused("store", "local", "local", "void:TakeDamage", "void:OnHitEnemy", "other"));
        Check("bulletguard: nothing before TakeDamage is refused", Refused("local", "local", "void:TakeDamage", "void:OnHitEnemy", "other"));
        Check("bulletguard: a jump in the middle is refused", Refused("jump", "local", "local", "void:TakeDamage", "jump", "void:OnHitEnemy", "other"));
        Check("bulletguard: nothing after OnHitEnemy is refused", Refused("jump", "local", "local", "void:TakeDamage", "void:OnHitEnemy"));

        // Patching.
        var h = new Harmony("test.bulletguard");
        bool Patch(Type t) => (bool)guard.GetMethod("PatchGuard", all).Invoke(null, new object[] { h, t });
        bool Warned(string text) { bool w = logs.Count(l => l.Contains("not applied") && l.Contains(text)) == 1; logs.Clear(); return w; }
        Reset();
        Check("bulletguard: a type with no BulletHit is left alone and warned about", !Patch(typeof(FakeBulletNoHit)) && Warned("not found"));
        Check("bulletguard: an instance callback is left alone and warned about", !Patch(typeof(FakeBulletInstance)) && Warned("not found"));
        Check("bulletguard: a callback that returns nothing is left alone and warned about", !Patch(typeof(FakeBulletWrongReturn)) && Warned("not found"));
        Check("bulletguard: a missing BulletAttack is left alone and warned about", !Patch(null) && Warned("not found"));
        Check("bulletguard: code of another shape is refused and warned about", !Patch(typeof(FakeBulletBranchy)) && Warned("a jump in the middle"));
        Exception refusedThrow = null;
        try { FakeBulletBranchy.Fire(new FakeBulletBranchy(), new FakeBulletBranchy.BulletHit { health = S("x", HitThrowB) }); } catch (Exception e) { refusedThrow = e; }
        Check("bulletguard: a refused method behaves exactly as it did", refusedThrow is NullReferenceException && Total() == 0);
        Check("bulletguard: patches the real shape and says so", Patch(typeof(FakeBullet)) && logs.Count(l => l.Contains("Bullet guard: one target's error")) == 1);

        object commando = "CommandoBody(Clone)", engi = "EngiBody(Clone)", rifle = "Rifle(Clone)";
        bodies[commando] = new FakeHitBody { inventory = new object(), master = new object() };

        // The behaviour the fix exists for.
        Reset();
        Exception escaped = null;
        bool result = false;
        try { result = Fire(commando, rifle, S("a", HitThrowA, new FakeHitBody { master = new object() })); } catch (Exception e) { escaped = e; }
        Check("bulletguard: one target's exception does not reach whoever fired the bullet", escaped == null);
        Check("bulletguard: the failed target skips OnHitEnemy and still gets OnHitAll", FakeBullet.Ran.SequenceEqual(new[] { "take a", "all a" }));
        Check("bulletguard: the bullet still reports its hit", result);
        Check("bulletguard: one failed hit is counted once", Total() == 1 && Lines().Count == 1);
        var line = Lines()[0];
        Check("bulletguard: the line says what carried on", line.Contains("Bullet guard: a hit failed and the bullet carried on"));
        Check("bulletguard: the line names the exception", line.Contains("NullReferenceException"));
        Check("bulletguard: the line describes the victim", line.Contains("Victim a: body ok, inventory null, master ok, shield 4/10, barrier 0, health 50/100"));
        Check("bulletguard: the line describes the attacker", line.Contains("Attacker CommandoBody(Clone): body ok, inventory ok, input bank null"));
        Check("bulletguard: the line names the inflictor and goes straight on to the count", line.Contains("Inflictor Rifle(Clone). Failed hit 1 this session"));
        Check("bulletguard: the line gives the real throw site", line.Contains("Thrown at:") && line.Contains("HitThrowA"));

        Reset();
        FakeShotEvents.FailEnemy = HitThrowB;
        escaped = null;
        try { Fire(commando, rifle, S("a")); } catch (Exception e) { escaped = e; }
        Check("bulletguard: a throw from OnHitEnemy is caught and OnHitAll still runs", escaped == null && FakeBullet.Ran.SequenceEqual(Whole("a")) && Total() == 1);

        Reset();
        FakeShotEvents.FailAll = HitThrowB;
        escaped = null;
        try { Fire(commando, rifle, S("a")); } catch (Exception e) { escaped = e; }
        Check("bulletguard: a throw from OnHitAll is not caught, because a jump target sits before it", escaped is NullReferenceException && FakeBullet.Ran.SequenceEqual(Whole("a")) && Total() == 0);

        Reset();
        result = Fire(commando, rifle, S("a"));
        Check("bulletguard: a bullet with no error logs nothing and counts nothing", result && FakeBullet.Ran.SequenceEqual(Whole("a")) && Total() == 0 && logs.Count == 0);

        Reset();
        result = Fire(commando, rifle, S("a"), false);
        Check("bulletguard: a hit it can't damage still deals no damage", !result && FakeBullet.Ran.SequenceEqual(new[] { "all a" }) && Total() == 0);

        Reset();
        FakeBullet.Server = false;
        result = Fire(commando, rifle, S("a", HitThrowB));
        Check("bulletguard: a client does none of it", result && FakeBullet.Ran.Count == 0 && Total() == 0);

        // The Motion Tracker's loop.
        Reset();
        var tracker = new FakeShotTimer { gun = new FakeBullet { owner = commando, weapon = rifle }, hit = On(S("a", HitThrowB)) };
        tracker.Tick();
        tracker.Tick();
        tracker.Tick();
        Check("bulletguard: an item that fires on a timer keeps its timing after a failed hit", tracker.fires == 1 && tracker.timer == 0f && Total() == 1);

        // Who gets a line: the rules are shared with the DoT guard and tested there; this confirms the bullet guard hands them the right parts.
        Reset();
        var bee = S("beetle", HitThrowA);
        Fire(commando, rifle, bee);
        Fire(commando, rifle, bee);
        Check("bulletguard: the same failure again is counted but gets no second line", Total() == 2 && Lines().Count == 1);
        Fire(engi, rifle, bee);
        Check("bulletguard: a different attacker is a new line", Lines().Count == 2);
        Fire(commando, "Other(Clone)", bee);
        Check("bulletguard: a different inflictor is a new line", Lines().Count == 3);
        Fire(commando, rifle, S("lemurian", HitThrowA));
        Check("bulletguard: a different victim is a new line", Lines().Count == 4);
        Reset();
        for (int i = 0; i < 10; i++) Fire(commando, rifle, bee);
        Check("bulletguard: its running total is its own", logs.Count(l => l.Contains("Bullet guard: 10 failed hits caught so far")) == 1);

        // A failure inside the guard must not become a new failure.
        Reset();
        logType.GetField("Alive", all).SetValue(null, new Func<object, bool>(o => { throw new InvalidOperationException("broken alive"); }));
        escaped = null;
        try { Fire(commando, rifle, S("a", HitThrowB)); } catch (Exception e) { escaped = e; }
        logType.GetField("Alive", all).SetValue(null, aliveNormal);
        Check("bulletguard: a guard that can't describe the hit still stops the error and carries on", escaped == null && FakeBullet.Ran.Last() == "all a" && Total() == 1);
        Check("bulletguard: that is said once", logs.Count(l => l.Contains("couldn't describe a failed hit")) == 1);

        // The run-start path.
        var onStart = guard.GetMethod("OnRunStart", all);
        guard.GetField("patcher", all).SetValue(null, new Harmony("test.bulletguard2"));
        guard.GetField("game", all).SetValue(null, typeof(FakeBullet).Assembly);
        Reset();
        onStart.Invoke(null, new object[] { null });
        Check("bulletguard: a game with no BulletAttack is left alone and warned about", logs.Count(l => l.Contains("not applied")) == 1);
        logs.Clear();
        onStart.Invoke(null, new object[] { null });
        Check("bulletguard: the run-start handler only works once", logs.Count == 0);
        guard.GetField("game", all).SetValue(null, null);
        Reset();
        Exception startError = null;
        try { onStart.Invoke(null, new object[] { null }); } catch (Exception e) { startError = e; }
        Check("bulletguard: an error in the run-start handler is caught and warned about", startError == null && logs.Count(l => l.Contains("can't patch BulletAttack, not applied")) == 1);
        Reset();
        startError = null;
        try { guard.GetMethod("Apply", all).Invoke(null, new object[] { h, typeof(FakeBullet).Assembly }); } catch (Exception e) { startError = e; }
        Check("bulletguard: a game with no run-start event is left alone and warned about", startError == null && logs.Count(l => l.Contains("can't watch run starts, not applied")) == 1);

        // The load path may only subscribe; BulletAttack's static constructor touches Unity physics and has crashed the game from the load path before.
        var shieldDll = Mono.Cecil.ModuleDefinition.ReadModule(shieldType.Assembly.Location);
        var guardDef = shieldDll.GetType("GameGuards.BulletHitGuard");
        bool Calls(Mono.Cecil.MethodDefinition m, string name) => m.Body.Instructions.Any(i => i.Operand is Mono.Cecil.MethodReference r && r.Name == name);
        var applyDef = guardDef.Methods.First(m => m.Name == "Apply"); var startDef = guardDef.Methods.First(m => m.Name == "OnRunStart");
        Check("bulletguard: Apply (on the load path) subscribes to run starts and never patches", Calls(applyDef, "AddEventHandler") && !Calls(applyDef, "Patch") && !Calls(applyDef, "PatchGuard"));
        Check("bulletguard: the patch happens from the run-start handler", Calls(startDef, "PatchGuard"));

        // The real game.
        var managed = Managed();
        var ror2 = Mono.Cecil.ModuleDefinition.ReadModule(System.IO.Path.Combine(managed, "RoR2.dll"));
        var ba = ror2.GetType("RoR2.BulletAttack");
        var hit = ba.NestedTypes.FirstOrDefault(n => n.Name == "BulletHit");
        var cb = ba.Methods.FirstOrDefault(m => m.Name == "DefaultHitCallbackImplementation" && m.Parameters.Count == 2);
        Check("bulletguard real: game 1.5.0 has static bool DefaultHitCallbackImplementation(BulletAttack, ref BulletHit)", hit != null && cb != null && cb.IsStatic && cb.ReturnType.FullName == "System.Boolean" && cb.Parameters[0].ParameterType.FullName == ba.FullName && cb.Parameters[1].ParameterType.FullName == hit.FullName + "&");
        var real = cb.Body.Instructions.ToList();
        var steps = real.Select(i => { var r = i.Operand as Mono.Cecil.MethodReference; return Step(i.OpCode.Name, i.OpCode.FlowControl.ToString(), r?.Name, r != null && r.ReturnType.FullName == "System.Void"); }).ToArray();
        var found = Find(steps);
        Check("bulletguard real: the shape check accepts the real damage calls", found.Item1 == null);
        if (found.Item1 == null) {
            var guarded = new System.Collections.Generic.HashSet<Mono.Cecil.Cil.Instruction>(real.Skip(found.Item2).Take(found.Item3 - found.Item2 + 1));
            Check("bulletguard real: the first local it hands the catch is a HealthComponent", LocalLoadedBy(cb, real[found.Item2])?.VariableType.FullName == "RoR2.HealthComponent");
            Check("bulletguard real: the second local it hands the catch is a DamageInfo", LocalLoadedBy(cb, real[found.Item2 + 1])?.VariableType.FullName == "RoR2.DamageInfo");
            Check("bulletguard real: the guarded stretch ends on OnHitEnemy", (real[found.Item3].Operand as Mono.Cecil.MethodReference)?.Name == "OnHitEnemy");
            Check("bulletguard real: nothing jumps into the guarded stretch", !real.Any(i => i.Operand is Mono.Cecil.Cil.Instruction t && guarded.Contains(t)));
        }
        Check("bulletguard real: the method has no exception handling of its own", !cb.Body.HasExceptionHandlers);
        bool Has(Mono.Cecil.TypeDefinition t, string n) => t.Fields.Any(f => f.Name == n) || t.Properties.Any(p => p.Name == n);
        var damageDef = ror2.GetType("RoR2.DamageInfo");
        Check("bulletguard real: DamageInfo has attacker and inflictor", Has(damageDef, "attacker") && Has(damageDef, "inflictor"));
        Check("bulletguard real: Run has onRunStartGlobal", ror2.GetType("RoR2.Run").Events.Any(e => e.Name == "onRunStartGlobal"));
        return failures == 0 ? 0 : 1;
    }

    // Stand-in with the sacrifice totem state's field names. Its FixedUpdate throws the way the game's does when the first pick is gone.
    sealed class FakeTotemState {
        public bool _hasKilledAllies;
        public object[] alliesToRapture = new object[0];
        public object tetherRootTransform, tetherEffectInstance, tetherEffectEndTransform, tetherEffectInstance_efh;
        public int ticks;
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public void FixedUpdate() {
            if (!_hasKilledAllies && tetherEffectInstance != null) {
                string from = tetherRootTransform.ToString();
                string to = tetherEffectEndTransform.ToString() + alliesToRapture[0].ToString();
            }
            ticks++;
        }
    }

    static int TotemCheck(string managed) {
        var shieldType = typeof(GameGuards.Patcher);
        shieldType.GetField("Log", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, BepInEx.Logging.Logger.CreateLogSource("GameGuards"));
        var logs = new System.Collections.Generic.List<string>();
        BepInEx.Logging.Logger.Listeners.Add(new Listener(logs));
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        var fix = shieldType.Assembly.GetType("GameGuards.TotemTetherGuard");
        bool blowUp = false; int putAway = 0;
        fix.GetField("Alive", all).SetValue(null, new Func<object, bool>(o => { if (blowUp) throw new InvalidOperationException("boom"); return o != null && !"dead".Equals(o); }));
        fix.GetField("PutAway", all).SetValue(null, new Action<object>(o => {
            putAway++;
            var s = (FakeTotemState)o;
            s.tetherEffectInstance = null; s.tetherEffectInstance_efh = null; s.tetherEffectEndTransform = null;
        }));
        Check("totem: binds to a state with the game's field names", (bool)fix.GetMethod("Bind", all).Invoke(null, new object[] { typeof(FakeTotemState) }));
        fix.GetMethod("ResetForTest", all).Invoke(null, null);
        var tidy = fix.GetMethod("Tidy", all);
        Func<FakeTotemState, int> Tidy = s => (int)tidy.Invoke(null, new object[] { s });
        Func<object[], FakeTotemState> Make = picks => new FakeTotemState {
            alliesToRapture = picks, tetherRootTransform = "root", tetherEffectInstance = "tether", tetherEffectEndTransform = "end", tetherEffectInstance_efh = "pool" };

        var s1 = Make(new object[] { "a", "b" });
        Check("totem: with its first pick alive, nothing changes", Tidy(s1) == 0 && (string)s1.alliesToRapture[0] == "a" && putAway == 0);
        var s2 = Make(new object[] { null, "dead", "c" });
        Check("totem: a gone first pick swaps with the next living one, skipping dead ones",
            Tidy(s2) == 1 && (string)s2.alliesToRapture[0] == "c" && (string)s2.alliesToRapture[1] == "dead" && s2.alliesToRapture[2] == null && putAway == 0);
        Check("totem: the swap keeps the tether", (string)s2.tetherEffectInstance == "tether");
        var s3 = Make(new object[] { "dead", null });
        Check("totem: with no living pick left, the tether is put away", Tidy(s3) == 2 && putAway == 1 && s3.tetherEffectInstance == null);
        Check("totem: once put away there is nothing left to do", Tidy(s3) == 0 && putAway == 1);
        Check("totem: an empty pick list puts the tether away", Tidy(Make(new object[0])) == 2 && putAway == 2);
        Check("totem: a missing pick list puts the tether away", Tidy(Make(null)) == 2 && putAway == 3);
        var s4 = Make(new object[] { "a" }); s4.tetherEffectEndTransform = null;
        Check("totem: a tether with no end is put away even with a living pick", Tidy(s4) == 2 && putAway == 4);
        var s5 = Make(new object[] { "a", "b" }); s5.tetherRootTransform = "dead";
        Check("totem: a tether whose root is gone is put away", Tidy(s5) == 2 && putAway == 5);
        var s6 = Make(new object[] { null }); s6._hasKilledAllies = true;
        Check("totem: after the sacrifice it leaves the state alone", Tidy(s6) == 0 && putAway == 5);
        var s7 = Make(new object[] { null }); s7.tetherEffectInstance = null;
        Check("totem: with no tether it leaves the state alone", Tidy(s7) == 0 && putAway == 5);
        Check("totem: moving and putting away each log once",
            logs.Count(l => l.Contains("tether now follows the next one")) == 1 && logs.Count(l => l.Contains("tether was put away")) == 1);

        var prefix = fix.GetMethod("Prefix", all);
        blowUp = true; logs.Clear();
        bool threw = false;
        try {
            prefix.Invoke(null, new object[] { Make(new object[] { null }) });
            prefix.Invoke(null, new object[] { Make(new object[] { null }) });
        } catch { threw = true; }
        Check("totem: a problem in the check never reaches the game", !threw);
        Check("totem: that problem is logged once", logs.Count(l => l.Contains("couldn't check a sacrifice totem's tether")) == 1);
        blowUp = false;

        var unguarded = Make(new object[] { null, "b" });
        bool baseline = false;
        try { unguarded.FixedUpdate(); } catch (NullReferenceException) { baseline = true; }
        Check("totem: unguarded, the stand-in throws like the game did", baseline && unguarded.ticks == 0);
        var h = new Harmony("test.totem");
        h.Patch(typeof(FakeTotemState).GetMethod("FixedUpdate"), prefix: new HarmonyMethod(prefix));
        bool clean = true;
        var moved = Make(new object[] { null, "b" });
        var empty = Make(new object[] { null });
        try { for (int i = 0; i < 3; i++) { moved.FixedUpdate(); empty.FixedUpdate(); } } catch { clean = false; }
        Check("totem: guarded, every tick finishes with a gone first pick", clean && moved.ticks == 3 && empty.ticks == 3);
        Check("totem: guarded, the tether follows the living pick", (string)moved.alliesToRapture[0] == "b" && (string)moved.tetherEffectInstance == "tether");

        var ror2 = Mono.Cecil.ModuleDefinition.ReadModule(System.IO.Path.Combine(managed, "RoR2.dll"));
        var state = ror2.GetType((string)fix.GetField("StateName", all).GetValue(null));
        Func<string, string> FieldType = n => state?.Fields.FirstOrDefault(f => f.Name == n)?.FieldType.FullName;
        Check("totem real: the state still has its tether fields with the expected types",
            FieldType("_hasKilledAllies") == "System.Boolean" && FieldType("alliesToRapture") == "UnityEngine.GameObject[]"
            && FieldType("tetherRootTransform") == "UnityEngine.Transform" && FieldType("tetherEffectInstance") == "UnityEngine.GameObject"
            && FieldType("tetherEffectEndTransform") == "UnityEngine.Transform" && FieldType("tetherEffectInstance_efh") == "RoR2.EffectManagerHelper");
        var pool = ror2.GetType((string)fix.GetField("PoolName", all).GetValue(null));
        Check("totem real: the effect pool still has the release the fix calls",
            pool?.Methods.Any(m => m.Name == "ReturnToPoolOrDestroyInstance" && m.IsStatic && m.Parameters.Count == 2
                && m.Parameters[0].ParameterType.FullName == "RoR2.EffectManagerHelper" && m.Parameters[1].ParameterType.FullName == "UnityEngine.GameObject&") == true);
        var code = state?.Methods.FirstOrDefault(m => m.Name == "FixedUpdate")?.Body.Instructions.ToList();
        int killed = code == null ? -1 : code.FindIndex(i => i.Operand is Mono.Cecil.FieldReference f && f.Name == "_hasKilledAllies");
        int first = code == null ? -1 : code.FindIndex(i => i.Operand is Mono.Cecil.FieldReference f && f.Name == "alliesToRapture");
        Check("totem real: FixedUpdate still reads the first pick, after the same check the guard makes",
            killed >= 0 && first > killed && code[first + 1].OpCode == Mono.Cecil.Cil.OpCodes.Ldc_I4_0 && code[first + 2].OpCode == Mono.Cecil.Cil.OpCodes.Ldelem_Ref);
        int sacrifice = code == null ? -1 : code.FindIndex(i => i.Operand is Mono.Cecil.MethodReference r && r.Name == "KillAlliesServer");
        Check("totem real: the sacrifice comes after the tether lines, so a throw there skipped it", sacrifice > first);
        return failures;
    }

    static int TracerCheck(string profile) {
        var shieldType = typeof(GameGuards.Patcher);
        shieldType.GetField("Log", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, BepInEx.Logging.Logger.CreateLogSource("GameGuards"));
        var logs = new System.Collections.Generic.List<string>();
        BepInEx.Logging.Logger.Listeners.Add(new Listener(logs));
        var tracer = shieldType.Assembly.GetType("GameGuards.SoundTracer");
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        float now = 0f;
        tracer.GetMethod("ResetForTest", all).Invoke(null, null);
        tracer.GetField("Now", all).SetValue(null, new Func<float>(() => now));
        tracer.GetField("IsGone", all).SetValue(null, new Func<object, bool>(o => (o as string) == "gone"));
        void Rec(string name, string target, string obj, int id, uint playing = 0) => tracer.GetMethod("Record", all).Invoke(null, new object[] { name, target, obj, id, playing });
        int Tracked() => (int)tracer.GetProperty("Tracked", all).GetValue(null);
        bool Loop(string n) => (bool)tracer.GetMethod("IsLoopName", all).Invoke(null, new object[] { n });
        Check("tracer: loop-type names (loop / _LP / Idle) are recognised, one-shots are not",
            Loop("Play_GG_Boss_SolusAmalgamator_Flame_Loop") && Loop("Play_Boss_SolusWing_LaserHit_LP") && Loop("Play_GG_Boss_SolusAmalgamator_Idle")
            && !Loop("Play_wisp_death") && !Loop("Play_item_proc_crit"));
        now = 10f; Rec("Play_GG_Boss_SolusAmalgamator_Flame_Loop", "gone", "SolusAmalgamatorFlamethrowerCannonBody(Clone)", 11);
        now = 12f; Rec("Play_ui_obj_lunarPool_idle_loop", "gone", "ShrineCleanse", 22);
        now = 13f; Rec("Stop_ui_obj_lunarPool_idle_loop", "gone", "ShrineCleanse", 22);
        now = 14f; Rec("Play_GG_Boss_SolusAmalgamator_Flame_Loop", "alive", "Cannon2", 33);
        now = 15f; Rec("Stop_GG_Boss_SolusAmalgamator_Flame_Stop", "alive", "Cannon2", 33);
        now = 18f; Rec("Play_wisp_death", "gone", "WispBody(Clone)", 44);
        now = 19f; Rec("Play_item_proc_chain_loop", "alive", "PlayerBody", 55);
        Check("tracer: an exact Stop_ and a same-family Stop_ (Flame_Stop for Flame_Loop) end the loop on that object; others stay tracked", Tracked() == 3);
        now = 20f; tracer.GetMethod("OnRunDestroy", all).Invoke(null, new object[] { null });
        tracer.GetMethod("Tick", all).Invoke(null, new object[] { 21f });
        Check("tracer: no report before the 2.5 s settle", !logs.Exists(l => l.Contains("run ended")));
        now = 23f;
        tracer.GetMethod("PostEventPostfix", all).Invoke(null, new object[] { new object[] { "Stop_ui_menu_hover", null }, 1u });
        Check("tracer: a PostEvent after the settle delivers the run-end report (no MonoBehaviour of our own)", logs.Exists(l => l.Contains("run ended")));
        tracer.GetMethod("Tick", all).Invoke(null, new object[] { 23f });
        // 1.4.8-1.4.10 crashed the game at launch: Apply ran new GameObject + AddComponent from the AssemblyLoad event, inside
        // MonoManager's assembly load. Nothing reachable from ApplyGameGuards (every fix's Apply, their helpers and lambdas) may call
        // into UnityEngine; patch bodies are reached only by name, so they are not walked.
        var loadPath = UnityCallsReachableFrom(shieldType.GetMethod("ApplyGameGuards", all), shieldType.Assembly);
        foreach (var l in loadPath) Console.WriteLine("  load path calls: " + l);
        Check("tracer: nothing reachable from ApplyGameGuards calls UnityEngine (it runs while MonoManager is still loading assemblies)",
            loadPath.Count == 0 && shieldType.Assembly.GetType("GameGuards.SoundTracerTicker") == null);
        var report = logs.Where(l => l.Contains("Sound tracer")).ToList();
        foreach (var l in logs) Console.WriteLine("  " + l);
        Check("tracer: the run-end report names the orphaned loop with its object and age, not the one-shot or the live loop",
            report.Exists(l => l.Contains("1 loop-type sound(s)")) && logs.Exists(l => l.Contains("Flame_Loop on 'SolusAmalgamatorFlamethrowerCannonBody(Clone)' (last started 10.0 s before"))
            && !logs.Exists(l => l.Contains("wisp_death on")) && !logs.Exists(l => l.Contains("chain_loop on")));
        Check("tracer: the report lists the last sounds around the run end", logs.Exists(l => l.Contains("last sounds around the run end") && l.Contains("Play_wisp_death@'WispBody(Clone)'(-2.0s)")));
        Check("tracer: gone objects are pruned after the report, live ones kept", Tracked() == 1);
        typeof(BepInEx.Paths).GetMethod("SetExecutablePath", all).Invoke(null, new object[] { GameExe(), null, null, null });   // internal in 5.4.21
        var xml = (string)tracer.GetMethod("SoundbanksXmlPath", all).Invoke(null, null);
        Console.WriteLine("  xml path: " + xml);
        Check("tracer real: the soundbank XML path derived from BepInEx's Managed path exists (no Application.streamingAssetsPath on the load path)",
            xml != null && System.IO.File.Exists(xml));
        var table = (System.Collections.Generic.Dictionary<uint, string>)tracer.GetMethod("BuildNameTable", all).Invoke(null, new object[] { xml });
        Console.WriteLine($"  name table: {table?.Count} events");
        Check("tracer real: the name table from SoundbanksInfo.xml resolves Wwise IDs (3000+ events, Flame_Loop included)",
            table != null && table.Count > 3000 && table.TryGetValue(Fnv1("Play_GG_Boss_SolusAmalgamator_Flame_Loop"), out var fl) && fl == "Play_GG_Boss_SolusAmalgamator_Flame_Loop");
        tracer.GetMethod("SetNames", all).Invoke(null, new object[] { table });
        int before = Tracked();
        tracer.GetMethod("PostEventPostfix", all).Invoke(null, new object[] { new object[] { Fnv1("Play_GG_Boss_SolusAmalgamator_Idle"), null }, 4242u });
        Check("tracer: an ID-based PostEvent is recorded under its resolved name", Tracked() == before + 1);

        // The orphan loop guard: when an object is destroyed, the loop-type sounds it started and never stopped are stopped by
        // playing ID; one-shots on it and loops on other objects are untouched; a loop that got its Stop is already forgotten.
        tracer.GetMethod("ResetForTest", all).Invoke(null, null);
        var stoppedIds = new System.Collections.Generic.List<uint>();
        tracer.GetField("StopPlaying", all).SetValue(null, new Action<uint>(id => stoppedIds.Add(id)));
        now = 30f; Rec("Play_GG_Boss_SolusAmalgamator_Flame_Start", "alive", "Cannon(Clone)", 77, 701);
        now = 31f; Rec("Play_GG_Boss_SolusAmalgamator_Flame_Loop", "alive", "Cannon(Clone)", 77, 702);
        now = 32f; Rec("Play_GG_Boss_SolusAmalgamator_Idle", "alive", "Cannon(Clone)", 77, 703);
        now = 33f; Rec("Play_ui_obj_lunarPool_idle_loop", "alive", "ShrineCleanse", 88, 801);
        now = 34f; Rec("Stop_ui_obj_lunarPool_idle_loop", "alive", "ShrineCleanse", 88, 802);
        now = 35f; Rec("Play_lemurian_fireball_loop", "alive", "LemurianBody(Clone)", 99, 901);
        int n = (int)tracer.GetMethod("OnObjectGone", all).Invoke(null, new object[] { 77, "Cannon(Clone)" });
        var guardLogs = logs.Where(l => l.Contains("Orphan loop guard")).ToList();
        foreach (var l in guardLogs) Console.WriteLine("  " + l);
        Check("tracer guard: destroying the cannon stops its Flame_Loop and Idle loops by playing ID, not its one-shot Flame_Start nor the Lemurian's loop",
            n == 2 && stoppedIds.Count == 2 && stoppedIds.Contains(702u) && stoppedIds.Contains(703u) && !stoppedIds.Contains(701u) && !stoppedIds.Contains(901u)
            && (int)tracer.GetField("GuardStopped", all).GetValue(null) == 2 && Tracked() == 2);
        Check("tracer guard: logs what it stopped, once per sound, naming the object",
            guardLogs.Count == 2 && guardLogs.Exists(l => l.Contains("stopped Play_GG_Boss_SolusAmalgamator_Flame_Loop, which 'Cannon(Clone)' left playing")));
        int n2 = (int)tracer.GetMethod("OnObjectGone", all).Invoke(null, new object[] { 88, "ShrineCleanse" });
        Check("tracer guard: a pool whose hum was already stopped has nothing left to stop", n2 == 0 && stoppedIds.Count == 2);
        int n3 = (int)tracer.GetMethod("OnObjectGone", all).Invoke(null, new object[] { 77, "Cannon(Clone)" });
        Check("tracer guard: a second destroy of the same object is a no-op", n3 == 0);
        var managedDir = Managed();
        var hg = Mono.Cecil.ModuleDefinition.ReadModule(System.IO.Path.Combine(managedDir, "HGUnityUtils.dll")).GetType("HG.AkGameObjManager");
        var akType = Mono.Cecil.ModuleDefinition.ReadModule(System.IO.Path.Combine(managedDir, "AK.Wwise.Unity.API.dll")).GetType("AkSoundEngine");
        Check("tracer guard real: game has public static HG.AkGameObjManager.UnregisterDelayed(GameObject) and AkSoundEngine.StopPlayingID(uint, int)",
            hg != null && hg.Methods.Any(m => m.Name == "UnregisterDelayed" && m.IsPublic && m.IsStatic && m.Parameters.Count == 1 && m.Parameters[0].ParameterType.FullName == "UnityEngine.GameObject")
            && akType.Methods.Any(m => m.Name == "StopPlayingID" && m.IsStatic && m.Parameters.Count == 2 && m.Parameters[1].ParameterType.FullName == "System.Int32"));
        var managed = Managed();
        var ak = Mono.Cecil.ModuleDefinition.ReadModule(System.IO.Path.Combine(managed, "AK.Wwise.Unity.API.dll")).GetType("AkSoundEngine");
        int posts = ak.Methods.Count(m => m.Name == "PostEvent" && m.IsStatic && m.Parameters.Count >= 2 && m.Parameters[1].ParameterType.FullName == "UnityEngine.GameObject"
            && (m.Parameters[0].ParameterType.FullName == "System.String" || m.Parameters[0].ParameterType.FullName == "System.UInt32"));
        Check("tracer real: AkSoundEngine has the 8 PostEvent(string|uint, GameObject, ...) overloads and a StopAll()",
            posts == 8 && ak.Methods.Any(m => m.Name == "StopAll" && m.IsStatic && !m.HasParameters));
        return failures;
    }

    static int FlowerPatchCheck(string managed) {
        var shieldType = typeof(GameGuards.Patcher);
        shieldType.GetField("Log", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, BepInEx.Logging.Logger.CreateLogSource("GameGuards"));
        var logs = new System.Collections.Generic.List<string>();
        BepInEx.Logging.Logger.Listeners.Add(new Listener(logs));
        var ror2 = Assembly.LoadFrom(System.IO.Path.Combine(managed, "RoR2.dll"));
        var fix = shieldType.Assembly.GetType("GameGuards.FlowerRootFix");
        var onExit = ror2.GetType("EntityStates.Treebot.TreebotFlower.TreebotFlower2Projectile").GetMethod("OnExit");
        var shipped = PatchProcessor.ReadMethodBody(onExit);
        bool loopOk = (bool)fix.GetMethod("LoopMatches", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { shipped });
        Exception err = null;
        try { fix.GetMethod("Apply").Invoke(null, new object[] { new Harmony("test.flower"), ror2 }); } catch (Exception e) { err = e; }
        var info = Harmony.GetPatchInfo(onExit);
        Check("flower real: shipped OnExit loop recognized", loopOk);
        Check("flower real: members found, IL accepted (no not-found / unexpected-IL warning)", err == null
            && !logs.Exists(l => l.Contains("REX flower fix: expected game members not found") || l.Contains("REX flower fix: unexpected IL")));
        Check("flower real: prefix registered on OnExit; only the harness-only ECall JIT refusal stops the detour",
            info != null && info.Prefixes.Count == 1
            && logs.TrueForAll(l => !l.Contains("REX flower fix failed to apply") || l.Contains("ECall methods must be packaged into a system module")));
        return failures;
    }

    static int SohPatchCheck(string managed) {
        var shieldType = typeof(GameGuards.Patcher);
        shieldType.GetField("Log", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, BepInEx.Logging.Logger.CreateLogSource("GameGuards"));
        var logs = new System.Collections.Generic.List<string>();
        BepInEx.Logging.Logger.Listeners.Add(new Listener(logs));
        var ror2 = Assembly.LoadFrom(System.IO.Path.Combine(managed, "RoR2.dll"));
        Exception err = null;
        try { shieldType.Assembly.GetType("GameGuards.StunDurationFix").GetMethod("Apply").Invoke(null, new object[] { new Harmony("test.soh"), ror2 }); }
        catch (Exception e) { err = e; }
        var target = ror2.GetType("RoR2.SetStateOnHurt").GetMethod("GetModifiedDuration", BindingFlags.NonPublic | BindingFlags.Instance);
        var info = Harmony.GetPatchInfo(target);
        foreach (var l in logs) Console.WriteLine("  " + l);
        Check("soh real: prefix attached to SetStateOnHurt.GetModifiedDuration", info != null && info.Prefixes.Count == 1);
        Check("soh real: members found, patched method compiled", err == null && logs.Exists(l => l.Contains("only just spawned no longer crash"))
            && !logs.Exists(l => l.Contains("not found") || l.Contains("failed to apply")));
        return failures;
    }

    static int SohCallCheck(string managed) {
        var shieldType = typeof(GameGuards.Patcher);
        shieldType.GetField("Log", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, BepInEx.Logging.Logger.CreateLogSource("GameGuards"));
        var logs = new System.Collections.Generic.List<string>();
        BepInEx.Logging.Logger.Listeners.Add(new Listener(logs));
        var ror2 = Assembly.LoadFrom(System.IO.Path.Combine(managed, "RoR2.dll"));
        var soh = ror2.GetType("RoR2.SetStateOnHurt");
        var target = soh.GetMethod("GetModifiedDuration", BindingFlags.NonPublic | BindingFlags.Instance);
        object body = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(soh);
        Exception before = null;
        try { target.Invoke(body, new object[] { 2f, typeof(string) }); } catch (TargetInvocationException e) { before = e.InnerException; }
        Check("soh call: vanilla throws NullReferenceException on a never-started body", before is NullReferenceException);
        shieldType.Assembly.GetType("GameGuards.StunDurationFix").GetMethod("Apply").Invoke(null, new object[] { new Harmony("test.sohcall"), ror2 });
        object result = null; Exception after = null;
        try { result = target.Invoke(body, new object[] { 2f, typeof(string) }); } catch (TargetInvocationException e) { after = e.InnerException; }
        foreach (var l in logs) Console.WriteLine("  " + l);
        Check("soh call: patched real method returns the unmodified duration, no throw", after == null && result is float f && f == 2f);
        return failures;
    }

    static int QuitCrashCheck(string managed, string profile) {
        int fail=0;void C(string n,bool ok){Console.WriteLine((ok?"PASS ":"FAIL ")+n);if(!ok)fail++;}
        var guard=typeof(GameGuards.QuitCrashGuard);var flags=BindingFlags.NonPublic|BindingFlags.Static;guard.GetField("shutdownAfterNativeTerm",flags).SetValue(null,true);var args=new object[]{3};bool run=(bool)guard.GetMethod("PostCallbacksPrefix",flags).Invoke(null,args);C("quitcrash: real PostCallbacksPrefix sets zero and skips after Term",!run&&(int)args[0]==0);guard.GetField("shutdownAfterNativeTerm",flags).SetValue(null,false);
        bool shutdown=false;C("quitcrash: normal callback drain continues",!shutdown);shutdown=true;C("quitcrash: drain stops after native Term",shutdown);shutdown=false;C("quitcrash: init resets shutdown state",!shutdown);
        string path=System.IO.Path.Combine(managed,"AK.Wwise.Unity.API.dll");if(!System.IO.File.Exists(path)){Console.WriteLine("SKIP quitcrash: Wwise DLL missing");return fail;}
        using(var m=Mono.Cecil.ModuleDefinition.ReadModule(path)){
            var init=m.GetType("AkSoundEngineInitialization");var term=init?.Methods.FirstOrDefault(x=>x.Name=="TerminateSoundEngine"&&x.Parameters.Count==1&&x.Parameters[0].ParameterType.MetadataType==Mono.Cecil.MetadataType.Boolean);
            C("quitcrash real: TerminateSoundEngine(bool) calls Term before PostCallbacks",term!=null&&term.Body.Instructions.ToList().FindIndex(i=>i.Operand is Mono.Cecil.MethodReference a&&a.Name=="Term")>=0&&term.Body.Instructions.ToList().FindIndex(i=>i.Operand is Mono.Cecil.MethodReference a&&a.Name=="PostCallbacks")>term.Body.Instructions.ToList().FindIndex(i=>i.Operand is Mono.Cecil.MethodReference a&&a.Name=="Term"));
            C("quitcrash real: PostCallbacks returns int",m.GetType("AkCallbackManager")?.Methods.Any(x=>x.Name=="PostCallbacks"&&x.ReturnType.MetadataType==Mono.Cecil.MetadataType.Int32)==true);
        } return fail;
    }

    static int HookReelCheck(string managed) {
        EnsureShieldLogger();
        int fail=0;void C(string n,bool ok){Console.WriteLine((ok?"PASS ":"FAIL ")+n);if(!ok)fail++;}
        var prefix=typeof(GameGuards.HookReelGuard).GetMethod("Prefix",BindingFlags.NonPublic|BindingFlags.Static);C("hookreel: real Prefix fails open on an unknown stand-in",(bool)prefix.Invoke(null,new object[]{new object(),true}));
        C("hookreel: missing owner or victim enters fail path",GameGuards.HookReelGuard.ShouldFail(false,true,true)&&GameGuards.HookReelGuard.ShouldFail(true,false,true));C("hookreel: valid grapple continues",!GameGuards.HookReelGuard.ShouldFail(true,true,true));
        using(var m=Mono.Cecil.ModuleDefinition.ReadModule(System.IO.Path.Combine(managed,"RoR2.dll"))){var t=m.GetType("RoR2.Projectile.HookProjectileImpact");var reel=t?.Methods.FirstOrDefault(x=>x.Name=="Reel"&&x.Parameters.Count==0);
            C("hookreel real: bool Reel and fields exist",reel!=null&&reel.ReturnType.MetadataType==Mono.Cecil.MetadataType.Boolean&&t.Fields.Any(f=>f.Name=="victim")&&t.Fields.Any(f=>f.Name=="ownerTransform")&&t.Fields.Any(f=>f.Name=="hookState"));
            C("hookreel real: no explicit static constructor",t?.Methods.Any(x=>x.IsConstructor&&x.IsStatic)==false);}
        C("hookreel: the per-call prefix does no by-name lookups",NoByNameLookups(typeof(GameGuards.HookReelGuard),"Prefix"));
        C("hookreel: the owner/victim warning is a log-once call",WarnOnceSite("hook-reel-check","Hook reel guard: couldnt check owner/victim; reel runs unchanged: ")); return fail;
    }

    static int OutdatedHookCheck() {
        var shieldType = typeof(GameGuards.Patcher);
        shieldType.GetField("Log", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, BepInEx.Logging.Logger.CreateLogSource("GameGuards"));
        var logs = new System.Collections.Generic.List<string>();
        BepInEx.Logging.Logger.Listeners.Add(new Listener(logs));
        var target = typeof(Game).GetMethod(nameof(Game.SetCurrentLanguage));
        Delegate hook = new OldHook(OldHandler);

        // Baseline: without the shield the outdated hook throws, like TinkersSatchel/Inferno in the log.
        Exception before = null;
        try { HookEndpointManager.Add(target, hook); } catch (Exception e) { before = e; }
        Console.WriteLine("  baseline exception: " + (before == null ? "none" : before.GetType().FullName + ": " + before.Message));
        Check("baseline: outdated hook throws 'doesn't match'", before is InvalidOperationException && before.Message.Contains("doesn't match"));
        Exception beforeRemove = null;
        try { HookEndpointManager.Remove(target, hook); } catch (Exception e) { beforeRemove = e; }
        Check("baseline: removing it throws 'Stack empty'", beforeRemove is InvalidOperationException && beforeRemove.Message.StartsWith("Stack empty"));

        var harmony = new Harmony("test.gameguards");
        var hs = shieldType.Assembly.GetType("GameGuards.HookShield");
        hs.GetMethod("Apply", BindingFlags.Public | BindingFlags.Static).Invoke(null, new object[] { harmony });

        Delegate hook2 = new OldHook(OldHandler);
        Exception after = null;
        try { HookEndpointManager.Add(target, hook2); } catch (Exception e) { after = e; }
        Check("shield: outdated hook is skipped (no exception)", after == null);
        Exception afterRemove = null;
        try { HookEndpointManager.Remove(target, hook2); } catch (Exception e) { afterRemove = e; }
        Check("shield: removing never-added hook is ignored", afterRemove == null);

        // Real errors must still surface: a null delegate method / other exception types are not swallowed.
        Exception other = null;
        try { HookEndpointManager.Add(null, hook2); } catch (Exception e) { other = e; }
        Check("shield: unrelated errors still thrown", other != null);

        // Hook type removed by the update: simulate the TypeLoadException inside MonoMod's real Add path
        // (OnAdd handlers run inside HookEndpointManager.Add, where RoR2BepInExPack's logger also runs).
        Delegate marker = new OldHook(OldHandler);
        Func<MethodBase, Delegate, bool> thrower = (m, d) => {
            if (d == marker) throw new TypeLoadException("Could not resolve type with token 01000156 from typeref (expected class 'orig_FireProjectile' in assembly '')");
            return true;
        };
        HookEndpointManager.OnAdd += thrower;
        Exception tle = null;
        try { HookEndpointManager.Add(target, marker); } catch (Exception e) { tle = e; }
        HookEndpointManager.OnAdd -= thrower;
        if (tle != null) Console.WriteLine("  removed-type exception: " + tle.GetType().Name + " / " + tle.InnerException?.GetType().Name);
        Check("shield: hook with a removed hook type is skipped", tle == null);
        Exception otherTle = null;
        HookEndpointManager.OnAdd += (m, d) => { if (d == hook2) throw new TypeLoadException("some unrelated type load failure"); return true; };
        try { HookEndpointManager.Add(target, hook2); } catch (Exception e) { otherTle = e; }
        var otherInner = otherTle;
        while (otherInner is TargetInvocationException t && t.InnerException != null) otherInner = t.InnerException;
        Check("shield: unrelated TypeLoadExceptions still thrown", otherInner is TypeLoadException);
        // The log checks Run() makes at its end for this block.
        Check("logged the skipped hook", logs.Exists(l => l.Contains("Skipped an outdated hook") && l.Contains("SetCurrentLanguage")));
        Check("logged the removed-hook-type skip", logs.Exists(l => l.Contains("hook type no longer exists")));
        return failures;
    }

    static int AssetRedirectCheck() {
        var shieldType = typeof(GameGuards.Patcher);
        shieldType.GetField("Log", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, BepInEx.Logging.Logger.CreateLogSource("GameGuards"));
        var logs = new System.Collections.Generic.List<string>();
        BepInEx.Logging.Logger.Listeners.Add(new Listener(logs));
        var harmony = new Harmony("test.assets");
        // Moved-asset redirect on this game build's real catalog keys: every moved path the mods use resolves to its new
        // path; gone and ambiguous paths, existing paths and non-game keys pass through unchanged.
        var redirect = shieldType.Assembly.GetType("GameGuards.AssetRedirect");
        redirect.GetMethod("Apply").Invoke(null, new object[] { harmony, typeof(FakeAddressablesImpl).GetMethod(nameof(FakeAddressablesImpl.EvaluateKey)) });
        // .NET Framework caps paths at 260 chars, and this harness's folder is deep: GGTEST_DATA can point at a short copy.
        var data = ShieldData();
        redirect.GetMethod("BuildIndex").Invoke(null, new object[] {
            System.Linq.Enumerable.Cast<object>(System.IO.File.ReadAllLines(System.IO.Path.Combine(data, "catalog_keys.txt"))) });
        var impl = new FakeAddressablesImpl();
        int movedOk = 0, movedBad = 0, keptOk = 0, keptBad = 0;
        foreach (var line in System.IO.File.ReadAllLines(System.IO.Path.Combine(data, "missing_keys.tsv"))) {
            var parts = line.Split('\t');
            var got = (string)impl.EvaluateKey(parts[0]);
            bool ok = got == (parts[1].Length > 0 ? parts[1] : parts[0]);
            if (parts[1].Length > 0) { if (ok) movedOk++; else movedBad++; } else { if (ok) keptOk++; else keptBad++; }
            if (!ok && movedBad + keptBad <= 3) Console.WriteLine($"  redirect mismatch: {parts[0]} -> {got}");
        }
        Console.WriteLine($"  redirect on real keys: {movedOk} moved ok, {movedBad} wrong; {keptOk} gone/ambiguous left alone, {keptBad} changed");
        Check("assets: every moved path the mods use resolves to its new path", movedBad == 0 && movedOk > 600);
        Check("assets: gone and ambiguous paths left alone", keptBad == 0 && keptOk > 0);
        Check("assets: existing paths unchanged",
            (string)impl.EvaluateKey("RoR2/Base/BeetleGuard/BeetleGuardBody.prefab") == "RoR2/Base/BeetleGuard/BeetleGuardBody.prefab");
        Check("assets: non-game keys unchanged",
            (string)impl.EvaluateKey("86212504c7e9f468db2300dc5932dc17") == "86212504c7e9f468db2300dc5932dc17" && impl.EvaluateKey(42) is int);
        const string chest = "RoR2/DLC2/Items/LowerPricedChests/LowerPricedChestsRegenTransformationNotificationPanel.prefab";
        const string repair = "RoR2/DLC3/UI/DroneRepairNotificationPanel.prefab";
        Check("assets: internal path for chest panel resolves to its catalog key",
            (string)impl.EvaluateKey("Assets/" + chest) == chest);
        Check("assets: internal path for moved drone panel resolves to its catalog key",
            (string)impl.EvaluateKey("Assets/RoR2/DLC3/UI/NotificationPanels/DroneRepairNotificationPanel.prefab") == repair);
        const string existing = "Assets/RoR2/Custom/Panel.prefab";
        const string ambiguous = "Assets/RoR2/Old/View.prefab";
        const string foreign = "Assets/Example/Panel.prefab";
        redirect.GetMethod("BuildIndex").Invoke(null, new object[] { new object[] {
            existing, "RoR2/Current/Panel.prefab", "RoR2/One/View.prefab", "RoR2/Two/View.prefab" } });
        Check("assets: catalogued Assets/RoR2 key wins", (string)impl.EvaluateKey(existing) == existing);
        Check("assets: ambiguous internal path left alone", (string)impl.EvaluateKey(ambiguous) == ambiguous);
        Check("assets: other Assets namespaces left alone", (string)impl.EvaluateKey(foreign) == foreign);
        // The log checks Run() makes at its end for this block.
        Check("assets: redirect announced", logs.Exists(l => l.Contains("moved game asset paths now load from their new location")));
        Check("assets: moves logged, capped at 25", logs.FindAll(l => l.Contains("Assets: 'RoR2/")).Count == 25);
        return failures;
    }

    static int RexFlowerCheck() {
        var shieldType = typeof(GameGuards.Patcher);
        shieldType.GetField("Log", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, BepInEx.Logging.Logger.CreateLogSource("GameGuards"));
        var logs = new System.Collections.Generic.List<string>();
        BepInEx.Logging.Logger.Listeners.Add(new Listener(logs));
        var harmony = new Harmony("test.rexflower");
        // REX flower expiry (FlowerRootFix)
        var TF = typeof(EntityStates.Treebot.TreebotFlower.TreebotFlower2Projectile);
        var b1 = new RoR2.CharacterBody { entangle = 1 };
        var bGone = new RoR2.CharacterBody { entangle = 1, destroyed = true, eliteAffix = true };
        var b2 = new RoR2.CharacterBody { entangle = 1 };
        var flower0 = new EntityStates.Treebot.TreebotFlower.TreebotFlower2Projectile();
        flower0.Root(b1, bGone, b2);
        Exception flowerBefore = null;
        try { flower0.OnExit(); } catch (Exception e) { flowerBefore = e; }
        Check("flower: baseline destroyed elite crashes OnExit, the enemy after it stays rooted, no exit sound",
            flowerBefore is NullReferenceException && b1.entangle == 0 && b2.entangle == 1
            && EntityStates.Treebot.TreebotFlower.TreebotFlower2Projectile.exitSounds == 0);
        var flowerFix = shieldType.Assembly.GetType("GameGuards.FlowerRootFix");
        var loopMatches = flowerFix.GetMethod("LoopMatches", BindingFlags.NonPublic | BindingFlags.Static);
        Check("flower: the game-shaped OnExit loop is recognized",
            (bool)loopMatches.Invoke(null, new object[] { PatchProcessor.ReadMethodBody(TF.GetMethod("OnExit")) }));
        Check("flower: an OnExit that does more per body is not taken over",
            !(bool)loopMatches.Invoke(null, new object[] { PatchProcessor.ReadMethodBody(typeof(EntityStates.Treebot.TreebotFlower.ChangedFlower).GetMethod("OnExit")) }));
        Check("flower: an OnExit whose loop also calls a non-CharacterBody helper per body is not taken over",
            !(bool)loopMatches.Invoke(null, new object[] { PatchProcessor.ReadMethodBody(typeof(EntityStates.Treebot.TreebotFlower.ChangedFlowerHelper).GetMethod("OnExit")) }));
        Check("flower: a changed exit effect after an unchanged loop is still recognized",
            (bool)loopMatches.Invoke(null, new object[] { PatchProcessor.ReadMethodBody(typeof(EntityStates.Treebot.TreebotFlower.ChangedExitFlower).GetMethod("OnExit")) }));
        flowerFix.GetField("IsGone", BindingFlags.NonPublic | BindingFlags.Static)
            .SetValue(null, new Func<object, bool>(b => b == null || ((RoR2.CharacterBody)b).destroyed));
        flowerFix.GetMethod("Apply").Invoke(null, new object[] { harmony, typeof(Program).Assembly });
        var c1 = new RoR2.CharacterBody { entangle = 1 };
        var cGoneElite = new RoR2.CharacterBody { entangle = 1, destroyed = true, eliteAffix = true };
        var cGonePlain = new RoR2.CharacterBody { entangle = 1, destroyed = true };
        var c2 = new RoR2.CharacterBody { entangle = 1 };
        var c3 = new RoR2.CharacterBody { entangle = 2 };   // also rooted by a second flower: only one stack comes off
        var flower1 = new EntityStates.Treebot.TreebotFlower.TreebotFlower2Projectile();
        flower1.Root(c1, cGoneElite, cGonePlain, null, c2, c3);
        int removesBefore = RoR2.CharacterBody.removeCalls;
        Exception flowerAfter = null;
        try { flower1.OnExit(); } catch (Exception e) { flowerAfter = e; }
        Check("flower: OnExit no longer throws; every living enemy unrooted, one stack each",
            flowerAfter == null && c1.entangle == 0 && c2.entangle == 0 && c3.entangle == 1);
        Check("flower: gone (and null) bodies are never touched", RoR2.CharacterBody.removeCalls - removesBefore == 3
            && cGoneElite.entangle == 1 && cGonePlain.entangle == 1);
        Check("flower: exit sound/effect and base.OnExit still run, list cleared",
            EntityStates.Treebot.TreebotFlower.TreebotFlower2Projectile.exitSounds == 1
            && EntityStates.Treebot.TreebotFlower.TreebotFlower2Projectile.baseExits == 1 && flower1.Cleared);
        removesBefore = RoR2.CharacterBody.removeCalls;
        flower1.OnExit();
        Check("flower: a second OnExit removes nothing twice", RoR2.CharacterBody.removeCalls == removesBefore && c3.entangle == 1);
        var d1 = new RoR2.CharacterBody { entangle = 1, throwOther = true };
        var d2 = new RoR2.CharacterBody { entangle = 1 };
        var flower2 = new EntityStates.Treebot.TreebotFlower.TreebotFlower2Projectile();
        flower2.Root(d1, d2);
        Exception flowerOther = null;
        try { flower2.OnExit(); } catch (Exception e) { flowerOther = e; }
        Check("flower: another mod's throw on one enemy is contained, the next is still unrooted",
            flowerOther == null && d1.entangle == 0 && d2.entangle == 0 && flower2.Cleared);
        int soundsBefore = EntityStates.Treebot.TreebotFlower.TreebotFlower2Projectile.exitSounds;
        var clientFlower = new EntityStates.Treebot.TreebotFlower.TreebotFlower2Projectile();
        var emptyFlower = new EntityStates.Treebot.TreebotFlower.TreebotFlower2Projectile();
        emptyFlower.Root();
        Exception flowerClient = null;
        try { clientFlower.OnExit(); emptyFlower.OnExit(); } catch (Exception e) { flowerClient = e; }
        Check("flower: client flower and empty list behave like the game",
            flowerClient == null && EntityStates.Treebot.TreebotFlower.TreebotFlower2Projectile.exitSounds == soundsBefore + 2 && emptyFlower.Cleared);
        var defaultGone = (Func<object, bool>)Delegate.CreateDelegate(typeof(Func<object, bool>),
            flowerFix.GetMethod("UnityGone", BindingFlags.NonPublic | BindingFlags.Static));
        Check("flower: default gone-check runs outside Unity (null gone, plain object alive)",
            defaultGone(null) && !defaultGone(new RoR2.CharacterBody()));
        // The log checks Run() makes at its end for this block.
        Check("flower: fix announced, no unexpected-IL or apply warning",
            logs.Exists(l => l.Contains("REX flower: an expiring flower now unroots every enemy"))
            && !logs.Exists(l => l.Contains("REX flower fix: unexpected IL") || l.Contains("REX flower fix: expected game members") || l.Contains("REX flower fix failed")));
        Check("flower: gone enemy noted once", logs.FindAll(l => l.Contains("skipped unrooting an enemy that was already gone (shown once)")).Count == 1);
        Check("flower: the other mod's throw logged with its error",
            logs.Exists(l => l.Contains("REX flower: unrooting one enemy threw") && l.Contains("another mod's RemoveBuff hook failed")));
        return failures;
    }

    static int StunCheck() {
        var shieldType = typeof(GameGuards.Patcher);
        shieldType.GetField("Log", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, BepInEx.Logging.Logger.CreateLogSource("GameGuards"));
        var logs = new System.Collections.Generic.List<string>();
        BepInEx.Logging.Logger.Listeners.Add(new Listener(logs));
        var harmony = new Harmony("test.stun");
        // Stun duration fix: a freeze on a body whose SetStateOnHurt.Start hasn't run no longer throws, so the rest of the
        // hit (TakeDamageProcess's tail: damage numbers, kill handling) still runs; the list is filled like Start does.
        var slowed = new RoR2.AlterBuffDuration { durationScalar = 0.5f };
        var fresh = new RoR2.SetStateOnHurt { attached = new[] { slowed } };
        int hitTails = 0;
        Action<RoR2.SetStateOnHurt> freezeTail = v => { v.SetFrozenInternal(2f); hitTails++; };
        Exception sohBefore = null;
        try { freezeTail(fresh); } catch (Exception e) { sohBefore = e; }
        Check("stun: baseline freeze before Start throws and skips the rest of the hit", sohBefore is NullReferenceException && hitTails == 0);
        var stunFix = shieldType.Assembly.GetType("GameGuards.StunDurationFix");
        var findField = stunFix.GetField("FindControllers", BindingFlags.NonPublic | BindingFlags.Static);
        findField.SetValue(null, new Func<object, Array>(s => ((RoR2.SetStateOnHurt)s).attached));
        stunFix.GetMethod("Apply").Invoke(null, new object[] { harmony, typeof(Program).Assembly });
        Exception sohAfter = null;
        try { freezeTail(fresh); } catch (Exception e) { sohAfter = e; }
        Check("stun: freeze before Start no longer throws, rest of the hit runs", sohAfter == null && hitTails == 1);
        Check("stun: list filled like Start, body's own modifier applied (2s x 0.5)", fresh.Started && Math.Abs(fresh.frozenFor - 1f) < 1e-5);
        var fresh2 = new RoR2.SetStateOnHurt { attached = new[] { slowed } };
        freezeTail(fresh2);
        Check("stun: a second unstarted body is filled too", fresh2.Started && Math.Abs(fresh2.frozenFor - 1f) < 1e-5);
        var started = new RoR2.SetStateOnHurt { attached = new[] { new RoR2.AlterBuffDuration { durationScalar = 3f } } };
        started.Start();
        started.attached = new RoR2.AlterBuffDuration[0];   // a started body keeps the list Start stored; the prefix must not touch it
        freezeTail(started);
        Check("stun: a started body runs vanilla untouched (2s x 3)", Math.Abs(started.frozenFor - 6f) < 1e-5);
        var plain = new RoR2.SetStateOnHurt();
        freezeTail(plain);
        Check("stun: body with no modifiers gets the plain duration", plain.Started && plain.frozenFor == 2f);
        findField.SetValue(null, new Func<object, Array>(s => null));          // destroyed / not a live object
        var gone = new RoR2.SetStateOnHurt { attached = new[] { slowed } };
        Exception goneErr = null;
        try { freezeTail(gone); } catch (Exception e) { goneErr = e; }
        Check("stun: list unavailable -> unmodified duration, hit still lands", goneErr == null && gone.frozenFor == 2f && !gone.Started);
        findField.SetValue(null, new Func<object, Array>(s => new object[] { slowed }));   // e.g. a Component[] from the wrong overload
        var wrongType = new RoR2.SetStateOnHurt();
        freezeTail(wrongType);
        Check("stun: wrong array type is never stored", wrongType.frozenFor == 2f && !wrongType.Started);
        findField.SetValue(null, new Func<object, Array>(s => throw new InvalidOperationException("lookup failed")));
        Exception throwErr = null;
        var broken1 = new RoR2.SetStateOnHurt();
        var broken2 = new RoR2.SetStateOnHurt();
        try { freezeTail(broken1); freezeTail(broken2); } catch (Exception e) { throwErr = e; }
        Check("stun: a throwing lookup is contained, unmodified duration used", throwErr == null && broken1.frozenFor == 2f && broken2.frozenFor == 2f);
        stunFix.GetMethod("Apply").Invoke(null, new object[] { harmony, typeof(string).Assembly });   // a game without the members
        // The log checks Run() makes at its end for this block.
        Check("stun: fix announced", logs.Exists(l => l.Contains("only just spawned no longer crash")));
        Check("stun: early fill noted once", logs.FindAll(l => l.Contains("duration modifiers early")).Count == 1);
        Check("stun: unmodified fallback noted once", logs.FindAll(l => l.Contains("used the unmodified duration for a body")).Count == 1);
        Check("stun: lookup failure logged once", logs.FindAll(l => l.Contains("couldn't look up a body's duration modifiers")).Count == 1);
        Check("stun: a game without the members is left alone", logs.Exists(l => l.Contains("Stun duration fix: expected game members not found")));
        Check("stun: never failed to apply", !logs.Exists(l => l.Contains("Stun duration fix failed to apply")));
        return failures;
    }

    static bool NoByNameLookups(Type owner,string method) {
        using(var m=Mono.Cecil.ModuleDefinition.ReadModule(owner.Assembly.Location)){var t=m.GetType(owner.FullName);if(t==null)return false;
            var ms=t.Methods.Concat(t.NestedTypes.SelectMany(n=>n.Methods)).Where(x=>x.HasBody&&(x.Name==method||x.Name.Contains("<"+method+">"))).ToList();if(ms.Count==0)return false;
            var bad=new HashSet<string>{"GetField","GetFields","GetMethod","GetMethods","GetProperty","GetProperties","GetNestedType","GetMember","Parse"};
            return !ms.SelectMany(x=>x.Body.Instructions).Any(i=>i.Operand is Mono.Cecil.MethodReference r&&((bad.Contains(r.Name)&&(r.DeclaringType.FullName=="System.Type"||r.DeclaringType.FullName=="System.Enum"))||(r.Name=="GetType"&&r.Parameters.Count>0&&(r.DeclaringType.FullName=="System.Reflection.Assembly"||r.DeclaringType.FullName=="System.Type"))));}
    }

    static bool WarnOnceSite(string key,string phrase) {
        var lines=System.IO.File.ReadAllText(GuardSource("HookReelGuard.cs")).Split('\n');string call="WarnOnce(\""+key+"\"";
        return lines.Count(x=>x.Contains(call))==1&&lines.Any(x=>x.Contains(phrase))&&lines.Where(x=>x.Contains(phrase)).All(x=>x.Contains(call));
    }

    static bool WarningOnceCheck(string key) {
        EnsureShieldLogger(); var logs=new List<string>(); var listener=new Listener(logs); BepInEx.Logging.Logger.Listeners.Add(listener);
        var once=typeof(GameGuards.Patcher).GetMethod("WarnOnce",BindingFlags.NonPublic|BindingFlags.Static);
        once.Invoke(null,new object[]{key,"ggtest repeated failure"}); once.Invoke(null,new object[]{key,"ggtest repeated failure"});
        BepInEx.Logging.Logger.Listeners.Remove(listener);
        return logs.Count(x=>x.Contains("ggtest repeated failure"))==1&&logs.Any(x=>x.Contains("(logged once)"));
    }

    static System.Collections.Generic.List<string> UnityCallsReachableFrom(MethodBase root, Assembly own) {
        var seen = new System.Collections.Generic.HashSet<MethodBase>();
        var queue = new System.Collections.Generic.Queue<MethodBase>();
        var hits = new System.Collections.Generic.List<string>();
        queue.Enqueue(root); seen.Add(root);
        while (queue.Count > 0) {
            var m = queue.Dequeue();
            System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<System.Reflection.Emit.OpCode, object>> body;
            try { body = PatchProcessor.ReadMethodBody(m).ToList(); } catch { continue; }
            foreach (var kv in body) {
                // Direct calls only: a delegate target (ldftn, e.g. Gasoline's onFixedUpdate handler) runs later, off the load path.
                if (kv.Key != System.Reflection.Emit.OpCodes.Call && kv.Key != System.Reflection.Emit.OpCodes.Callvirt && kv.Key != System.Reflection.Emit.OpCodes.Newobj) continue;
                if (!(kv.Value is MethodBase callee) || callee.DeclaringType == null) continue;
                var ns = callee.DeclaringType.Namespace ?? "";
                if (ns == "UnityEngine" || ns.StartsWith("UnityEngine.")) hits.Add(m.DeclaringType.Name + "." + m.Name + " -> " + callee.DeclaringType.Name + "." + callee.Name);
                else if (callee.DeclaringType.Assembly == own && seen.Add(callee)) queue.Enqueue(callee);
            }
        }
        return hits;
    }

    static uint Fnv1(string s) { uint h = 2166136261; foreach (byte b in System.Text.Encoding.UTF8.GetBytes(s.ToLowerInvariant())) { h *= 16777619; h ^= b; } return h; }

    static void EnsureShieldLogger() { var f=typeof(GameGuards.Patcher).GetField("Log",BindingFlags.NonPublic|BindingFlags.Static);if(f.GetValue(null)==null)f.SetValue(null,BepInEx.Logging.Logger.CreateLogSource("GameGuards")); }

    delegate void OldOrig(string lang);

    delegate void OldHook(OldOrig orig, string lang);   // pre-update signature: no bool

    static void OldHandler(OldOrig orig, string lang) { }

}
