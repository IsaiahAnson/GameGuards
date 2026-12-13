// ggtest mode "invalidator": the Solus Invalidator shot guard, on stand-ins and against the real RoR2.dll.
// AI disclosure: written with Claude (Anthropic) under the author's direction.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

public static partial class Program {
    public class FakeShotMotor { }
    public class FakeShotState {
        public FakeShotMotor motor;
        protected FakeShotMotor characterMotor => motor;
    }
    // Like DenialProjectile.FireProjectile: the shot goes out, then the self-push through characterMotor throws when there is none.
    public class FakeShot : FakeShotState {
        public int fired; public bool otherNull, otherError;
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void FireProjectile() {
            fired++;
            if (otherError) throw new InvalidOperationException("not a null");
            if (otherNull) throw new NullReferenceException("something else");
            characterMotor.GetHashCode();
        }
    }
    public class FakeNoShot : FakeShotState { public void Fire() { } }

    static int InvalidatorCheck(string managed) {
        EnsureShieldLogger();
        int fail = 0; void C(string n, bool ok) { Console.WriteLine((ok ? "PASS " : "FAIL ") + n); if (!ok) fail++; }
        var logs = new List<string>(); BepInEx.Logging.Logger.Listeners.Add(new Listener(logs));
        GameGuards.InvalidatorShotGuard.ResetForTest();
        C("invalidator: only a null error from a caster with no motor is swallowed",
            GameGuards.InvalidatorShotGuard.ShouldSwallow(true, false) && !GameGuards.InvalidatorShotGuard.ShouldSwallow(true, true)
            && !GameGuards.InvalidatorShotGuard.ShouldSwallow(false, false));
        var h = new Harmony("test.invalidator");
        C("invalidator: a state without FireProjectile() isn't patched", !GameGuards.InvalidatorShotGuard.PatchGuard(h, typeof(FakeNoShot)));
        C("invalidator: the stand-in shot is patched", GameGuards.InvalidatorShotGuard.PatchGuard(h, typeof(FakeShot)));
        Exception Run(FakeShot s) { try { s.FireProjectile(); return null; } catch (Exception e) { return e; } }
        var bare = new FakeShot();
        var e1 = Run(bare); var e2 = Run(bare);
        C("invalidator: no motor: the shot goes out and the error stops there, so the state can end", e1 == null && e2 == null && bare.fired == 2 && GameGuards.InvalidatorShotGuard.Caught == 2);
        C("invalidator: ... and the log names it once", logs.Count(l => l.Contains("Invalidator shot guard: a Solus Invalidator with no character motor fired its shot")) == 1);
        var withMotor = new FakeShot { motor = new FakeShotMotor() };
        C("invalidator: with a motor nothing changes", Run(withMotor) == null && withMotor.fired == 1 && GameGuards.InvalidatorShotGuard.Caught == 2);
        C("invalidator: a null error from a caster with a motor goes on", Run(new FakeShot { motor = new FakeShotMotor(), otherNull = true }) is NullReferenceException);
        C("invalidator: another error with no motor goes on", Run(new FakeShot { otherError = true }) is InvalidOperationException);
        h.UnpatchSelf();
        GameGuards.InvalidatorShotGuard.ResetForTest();

        var dll = Path.Combine(managed, "RoR2.dll");
        if (!File.Exists(dll)) { Console.WriteLine("SKIP  invalidator real: no RoR2.dll at " + managed); return fail; }
        using (var m = Mono.Cecil.ModuleDefinition.ReadModule(dll)) {
            var t = m.GetType("EntityStates.DefectiveUnit.DenialProjectile");
            var fire = t?.Methods.FirstOrDefault(x => x.Name == "FireProjectile" && x.Parameters.Count == 0 && !x.IsStatic);
            C("invalidator real: DenialProjectile.FireProjectile() is there and returns void", fire != null && fire.ReturnType.MetadataType == Mono.Cecil.MetadataType.Void);
            var body = fire?.Body.Instructions.ToList() ?? new List<Mono.Cecil.Cil.Instruction>();
            int shot = body.FindIndex(i => i.Operand is Mono.Cecil.MethodReference r && r.Name == "FireProjectile" && r.DeclaringType.Name == "ProjectileManager");
            int motor = body.FindIndex(i => i.Operand is Mono.Cecil.MethodReference r && r.Name == "get_characterMotor");
            C("invalidator real: the self-push through characterMotor comes after the projectile is fired", shot >= 0 && motor > shot);
            var tick = t?.Methods.FirstOrDefault(x => x.Name == "FixedUpdate");
            var calls = tick?.Body.Instructions.Where(i => i.Operand is Mono.Cecil.MethodReference).Select(i => ((Mono.Cecil.MethodReference)i.Operand).Name).ToList() ?? new List<string>();
            int f = calls.IndexOf("FireProjectile"), end = calls.LastIndexOf("SetNextStateToMain");
            C("invalidator real: FixedUpdate ends the state after FireProjectile returns", f >= 0 && end > f);
        }
        return fail;
    }
}
