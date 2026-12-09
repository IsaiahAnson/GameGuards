// Game Guards: a Solus Invalidator with no character motor no longer fires its projectile every physics tick.
// New in Game Guards (no CompatShield copy). AI disclosure: written with Claude (Anthropic) under the author's direction.

using System;
using System.Reflection;
using HarmonyLib;

namespace GameGuards
{
    /// <summary>
    /// EntityStates.DefectiveUnit.DenialProjectile (the Solus Invalidator's lobbed shot) fires in FixedUpdate once its wind-up is
    /// over, then ends itself with SetNextStateToMain. FireProjectile spawns the projectile and only then pushes the caster back
    /// through characterMotor.velocity, so a caster with no character motor throws after the projectile is out, the state never
    /// ends, and it fires again every physics tick: on 2026-12-09, 15,595 errors from one Invalidator and a looping explosion
    /// sound in one spot. The finalizer swallows that one error when the caster has no motor, so FixedUpdate goes on to end the
    /// attack as the game meant (minus the self-push it couldn't do). Any other error, or a caster with a motor, goes on as before.
    /// The missing motor itself isn't cured: this stops it repeating and names it in the log once.
    /// </summary>
    public static class InvalidatorShotGuard
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        static Harmony patcher;
        static Assembly game;
        static bool patched;
        static PropertyInfo motorProperty;
        internal static int Caught;

        public static void Apply(Harmony h, Assembly ror2)
        {
            try
            {
                patcher = h;
                game = ror2;
                var ev = ror2.GetType("RoR2.Run")?.GetEvent("onRunStartGlobal", BindingFlags.Public | BindingFlags.Static);
                if (ev == null) throw new MissingMemberException("RoR2.Run.onRunStartGlobal not found");
                ev.AddEventHandler(null, Delegate.CreateDelegate(ev.EventHandlerType, typeof(InvalidatorShotGuard).GetMethod(nameof(OnRunStart), BindingFlags.NonPublic | BindingFlags.Static)));
            }
            catch (Exception e)
            {
                Patcher.Log.LogWarning("Invalidator shot guard: can't watch run starts, not applied: " + e.Message);
            }
        }

        static void OnRunStart(object run)
        {
            if (patched) return;
            patched = true;
            try { PatchGuard(patcher, game.GetType("EntityStates.DefectiveUnit.DenialProjectile")); }
            catch (Exception e) { Patcher.Log.LogWarning("Invalidator shot guard: can't patch DenialProjectile, not applied: " + e.Message); }
        }

        internal static bool PatchGuard(Harmony h, Type shot)
        {
            var fire = shot?.GetMethod("FireProjectile", Any | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
            var motor = shot?.GetProperty("characterMotor", Any);
            if (fire == null || fire.IsStatic || fire.ReturnType != typeof(void) || motor == null || motor.GetIndexParameters().Length != 0)
            {
                Patcher.Log.LogWarning("Invalidator shot guard: DenialProjectile.FireProjectile() or its characterMotor not found (game updated?), not applied");
                return false;
            }
            motorProperty = motor;
            h.Patch(fire, finalizer: new HarmonyMethod(typeof(InvalidatorShotGuard).GetMethod(nameof(Finalizer), BindingFlags.NonPublic | BindingFlags.Static)));
            Patcher.Log.LogInfo("Invalidator shot guard: a Solus Invalidator with no character motor now ends its shot instead of firing it every physics tick");
            return true;
        }

        static Exception Finalizer(object __instance, Exception __exception)
        {
            if (!(__exception is NullReferenceException)) return __exception;
            try
            {
                if (!ShouldSwallow(true, Alive(motorProperty.GetValue(__instance, null)))) return __exception;
                Caught++;
                Patcher.WarnOnce("invalidator-shot", "Invalidator shot guard: a Solus Invalidator with no character motor fired its shot; its self-push was skipped so the attack ends instead of firing every tick (the missing motor isn't cured)");
                return null;
            }
            catch (Exception e)
            {
                Patcher.WarnOnce("invalidator-shot-check", "Invalidator shot guard: couldn't check the caster's motor, so the error goes on: " + e.Message);
                return __exception;
            }
        }

        static bool Alive(object x) => x != null && !x.Equals(null);

        /// <summary>Only a null error from a caster with no motor is swallowed.</summary>
        public static bool ShouldSwallow(bool nullReference, bool motorAlive) => nullReference && !motorAlive;

        internal static void ResetForTest()
        {
            patched = false;
            motorProperty = null;
            Caught = 0;
        }
    }
}
