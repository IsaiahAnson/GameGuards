// Game stand-ins copied from CompatShield's tests/shieldtest/Program.cs. Namespaced like the game so the guards'
// reflection finds them when a check passes this assembly as RoR2. Like shieldtest's, there is no RoR2.Run, BlastAttack,
// OverlapAttack, DotController or BulletAttack here, so the "a game with no X is left alone" checks see the same game.
using System;

public static class Game { public static void SetCurrentLanguage(string lang, bool reload) { } }

public class FakeAddressablesImpl {
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    public object EvaluateKey(object obj) => obj;
}

namespace RoR2 {
    // Stand-ins shaped like the game's team limit: TeamCatalog's TeamDefs and the check in MasterSummon.Perform.
    public enum TeamIndex : sbyte { None = -1, Neutral, Player, Monster, Lunar, Void }
    public class TeamDef { public int softCharacterLimit; }
    public static class TeamCatalog {
        static readonly TeamDef[] teamDefs = { new TeamDef { softCharacterLimit = 40 }, new TeamDef { softCharacterLimit = 20 },
            new TeamDef { softCharacterLimit = 40 }, new TeamDef { softCharacterLimit = 40 }, new TeamDef { softCharacterLimit = 40 } };
        public static TeamDef GetTeamDef(TeamIndex i) => (int)i >= 0 && (int)i < teamDefs.Length ? teamDefs[(int)i] : null;
    }
    public class TeamComponent {
        public static readonly System.Collections.Generic.List<TeamComponent>[] members = {
            new System.Collections.Generic.List<TeamComponent>(), new System.Collections.Generic.List<TeamComponent>(),
            new System.Collections.Generic.List<TeamComponent>(), new System.Collections.Generic.List<TeamComponent>(),
            new System.Collections.Generic.List<TeamComponent>() };
        public static System.Collections.ObjectModel.ReadOnlyCollection<TeamComponent> GetTeamMembers(TeamIndex i) => members[(int)i].AsReadOnly();
        public static void Fill(TeamIndex i, int n) { members[(int)i].Clear(); for (int k = 0; k < n; k++) members[(int)i].Add(new TeamComponent()); }
    }
    public class SpawnCard { }
    public class DirectorSpawnRequest { public TeamIndex? teamIndexOverride; public bool ignoreTeamMemberLimit; }
    public class SceneDirector { }
    public class EquipmentSlot { public int idx; public int equipmentIndex => idx; }
    public class Inventory { public int current = -1; public int currentEquipmentIndex => current; }
    public class CharacterBody { public EquipmentSlot slot; public Inventory inv = new Inventory(); public EquipmentSlot equipmentSlot => slot; public Inventory inventory => inv;
        // REX flower: Entangle stacks; "destroyed" = Unity-null (the harness swaps FlowerRootFix.IsGone to read it).
        // Like the game: SetBuffCount lowers the count first, then OnClientBuffsChanged runs the mods' hooks, and
        // EliteReworks2 / ClassicItemsReturns crash in GetComponent on a destroyed elite / Hit List target.
        public int entangle; public bool destroyed, eliteAffix, throwOther;
        public static int removeCalls;
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public void RemoveBuff(BuffDef buffDef) {
            removeCalls++;
            if (buffDef == RoR2Content.Buffs.Entangle) entangle = Math.Max(0, entangle - 1);
            if (destroyed && eliteAffix) throw new NullReferenceException("Overloading.CharacterBody_OnClientBuffsChanged: GetComponent on a destroyed body");
            if (throwOther) throw new InvalidOperationException("another mod's RemoveBuff hook failed");
        }
        public void RecalculateStats() { }
    }
    public class BuffDef { public string name; }
    public class RoR2Content { public static class Buffs { public static BuffDef Entangle = new BuffDef { name = "Entangle" }; } }
    // Shaped like the real AlterBuffDuration: scales a stun state's duration when it applies to that state.
    public class AlterBuffDuration {
        public float durationScalar = 1f;
        public bool affectsFreeze = true;
        public bool IsStunStateAffected(Type entityState) => affectsFreeze && entityState == typeof(EntityStates.FrozenState);
    }
    // Shaped like the real SetStateOnHurt: the list is filled only in Start(); GetModifiedDuration loops over it unguarded
    // (same IL shape: for (i = 0; i < buffDurationControllers.Length; i++)); SetFrozenInternal starts with that lookup.
    public class SetStateOnHurt {
        public AlterBuffDuration[] attached = new AlterBuffDuration[0];   // what GetComponents<AlterBuffDuration>() returns
        private AlterBuffDuration[] buffDurationControllers;
        public float frozenFor = -1f;
        public bool Started => buffDurationControllers != null;
        public void Start() { buffDurationControllers = attached; }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private float GetModifiedDuration(float duration, Type entityStateType) {
            for (int i = 0; i < buffDurationControllers.Length; i++) {
                AlterBuffDuration a = buffDurationControllers[i];
                if (a != null) duration *= a.IsStunStateAffected(entityStateType) ? a.durationScalar : 1f;
            }
            return duration;
        }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public void SetFrozenInternal(float duration) { frozenFor = GetModifiedDuration(duration, typeof(EntityStates.FrozenState)); }
    }
    public static class EquipmentCatalog { public static int GetEquipmentDef(int index) => index; }
    public class DamageReport { }
    // Gasoline stand-in: each proc's blast kills the next enemy, whose death procs again (nested), chainLeft times.
    public class GlobalEventManager {
        public static int calls, active, maxActive, chainLeft, throwAtCall = -1, deepThrowAt = -1;
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void Boom() => throw new InvalidOperationException("thrown below the blast");
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public static void ProcIgniteOnKill(DamageReport damageReport, int igniteOnKillCount, CharacterBody victimBody, TeamIndex attackerTeamIndex) {
            calls++; active++;
            int me = calls;
            try {
                if (active > maxActive) maxActive = active;
                if (chainLeft-- > 0) ProcIgniteOnKill(damageReport, igniteOnKillCount, victimBody, attackerTeamIndex);
                if (me == throwAtCall) throw new InvalidOperationException("a damage hook failed mid-blast");
                if (me == deepThrowAt) Boom();
            } finally { active--; }
        }
    }
    public class RoR2Application {
        public static event Action onFixedUpdate;
        public static void Tick() => onFixedUpdate?.Invoke();
    }
    // The real Awake copies creditMultiplier into its money waves; the real check for "stage spawner" looks for a
    // SceneDirector/DirectorCore on the same GameObject (the harness swaps in onDirectorObject).
    public class CombatDirector {
        public float creditMultiplier = 1f;
        public float moneyWaveMultiplier;
        public bool onDirectorObject;
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public void Awake() { moneyWaveMultiplier = creditMultiplier; }
    }
    public class MasterSummon {
        public bool ignoreTeamMemberLimit;
        public TeamIndex? teamIndexOverride = TeamIndex.Monster;
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public object Perform() {
            var team = teamIndexOverride ?? TeamIndex.Monster;
            if (!ignoreTeamMemberLimit) {
                var def = TeamCatalog.GetTeamDef(team);
                if (def != null && TeamComponent.GetTeamMembers(team).Count >= def.softCharacterLimit) return null;
            }
            TeamComponent.members[(int)team].Add(new TeamComponent());
            return this;
        }
    }
}

namespace RoR2 {
    public class CharacterMaster { }
    // The real OnServerCharacterDeath keeps one struct local (UniquePickup) used after the roll: the patch's new locals must not clash.
    public struct UniquePickup { public int idx; public float pad; public bool isValid => idx > 0; }
    // Util's drop-chance math (5 x log2(spawnValue + 1); the real one reads spawnValue off the victim's DeathRewards) and
    // its roll, which records what it was handed (the real one rolls Random.Range, a Unity call).
    public static class Util {
        public static float lastChance = -1f, lastLuck = -1f;
        public static CharacterMaster lastMaster;
        public static int rolls;
        public static bool lucky;   // the roll passes
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public static float GetExpAdjustedDropChancePercent(float baseChancePercent, int spawnValue) =>
            baseChancePercent * (float)(Math.Log(spawnValue + 1.0) / Math.Log(2.0));
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public static bool CheckRoll(float percentChance, float luck = 0f, CharacterMaster effectOriginMaster = null) {
            rolls++; lastChance = percentChance; lastLuck = luck; lastMaster = effectOriginMaster;
            return lucky && percentChance > 0f;
        }
    }
}

namespace EntityStates { public class FrozenState { } }

namespace EntityStates.Treebot.TreebotFlower {
    public delegate void orig_RootPulse(TreebotFlower2Projectile self);
    // Shaped like the game's flower state (game 1.5.0). OnExit: unroot every rooted body in one foreach, clear the list,
    // then the exit sound/effect and base.OnExit; rootedBodies is private and only set on the server, like the real field.
    // RootPulse: owner (private in the game; Ancient Scepter reads it through a publicized reference) is only the attacker
    // of the pulse's hits, so a gone or missing owner is fine to the game.
    public class TreebotFlower2Projectile {
        System.Collections.Generic.List<RoR2.CharacterBody> rootedBodies;
        public static int exitSounds, baseExits;
        public void Root(params RoR2.CharacterBody[] bodies) { rootedBodies = new System.Collections.Generic.List<RoR2.CharacterBody>(bodies); }
        public bool Cleared => rootedBodies == null;
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public void OnExit() {
            if (rootedBodies != null) {
                foreach (RoR2.CharacterBody rootedBody in rootedBodies)
                    rootedBody.RemoveBuff(RoR2.RoR2Content.Buffs.Entangle);
                rootedBodies = null;
            }
            exitSounds++;   // Util.PlaySound(exitSoundString, gameObject) and the exit effect
            baseExits++;    // base.OnExit()
        }
        public static float radius = 10f;
        public UnityEngine.GameObject owner;
        public int pulses;
        public object lastAttacker = "none yet";
        public float lastRadius;
        public void RootPulse() { pulses++; lastAttacker = owner; lastRadius = radius; }
    }
    // A future OnExit that also does something else to each body: the fix must leave it alone.
    public class ChangedFlower {
        System.Collections.Generic.List<RoR2.CharacterBody> rootedBodies;
        public void OnExit() {
            if (rootedBodies != null) {
                foreach (RoR2.CharacterBody rootedBody in rootedBodies) {
                    rootedBody.RemoveBuff(RoR2.RoR2Content.Buffs.Entangle);
                    rootedBody.RecalculateStats();
                }
                rootedBodies = null;
            }
        }
    }
    // A future OnExit whose loop also hands each body to a helper outside CharacterBody: also left alone.
    public static class FlowerHelper { public static int touched; public static void Touch(RoR2.CharacterBody b) { touched++; } }
    public class ChangedFlowerHelper {
        System.Collections.Generic.List<RoR2.CharacterBody> rootedBodies;
        public void OnExit() {
            if (rootedBodies != null) {
                foreach (RoR2.CharacterBody rootedBody in rootedBodies) {
                    rootedBody.RemoveBuff(RoR2.RoR2Content.Buffs.Entangle);
                    FlowerHelper.Touch(rootedBody);
                }
                rootedBodies = null;
            }
        }
    }
    // Same loop as 1.5.0, but the exit effect after it changed: the loop is still recognized.
    public class ChangedExitFlower {
        System.Collections.Generic.List<RoR2.CharacterBody> rootedBodies;
        public static int effects;
        public void OnExit() {
            if (rootedBodies != null) {
                foreach (RoR2.CharacterBody rootedBody in rootedBodies)
                    rootedBody.RemoveBuff(RoR2.RoR2Content.Buffs.Entangle);
                rootedBodies = null;
            }
            effects += FlowerHelper.touched;
            System.Console.Write("");
        }
    }
}
