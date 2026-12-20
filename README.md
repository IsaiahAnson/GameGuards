# Game Guards

BepInEx 5 preloader patcher for Risk of Rain 2 that adds guards around game code paths that can repeat an error every physics tick, drop the rest of a hit, leave looping sounds running, crash during quit, or stop a mod loading after a game update.

Everything happens in memory while the game runs. No game or mod files on disk are changed apart from its settings file, `BepInEx\config\Mentalize.GameGuards.cfg`. Each guard has its own setting and can be turned off individually.

None of the error-loop guards cures whatever caused the error underneath: they stop the repeat and log one line naming it so the rest of the tick, hit, or stage can keep running.

> **Test status:** Tested in single player on Risk of Rain 2 `1.5.1` (`2026-12-06`, round 2 in a large modded profile: all startup checks passed with no `not applied` lines; totem tether, DoT, blast, and outdated-hook guards all triggered cleanly in play). Minimal-profile and multiplayer sessions have not been tested yet.

## What it changes

### 1. Error loops

In these spots, the game normally cleans up only after work that can throw, so one error can make the same work run again on the next physics tick.

| Situation | What the guard does | Who needs it | Setting |
|---|---|---|---|
| A blast whose target throws an error goes off again every tick | Catches the error for that target, so the blast finishes hitting other targets and clears itself | Host | `BlastTargetGuard` |
| A stat update that throws retries every physics tick | Keeps the next-tick retry on the first failure, then waits 0.25 s up to 8 s between retries (a real stat change still triggers immediately) | Each PC | `StatsRetryGuard` |
| A melee swing or damage zone whose target throws repeats every tick and cannot expire | Catches the error per target, so the swing or zone keeps its timer and expires | Host | `OverlapHitGuard` |
| A damage-over-time tick throws and loses other attackers' damage | Catches the error per attacker, so the tick finishes and its timer advances | Host | `DotTickGuard` |
| A bullet hit throws before the firing item sets its cooldown timer | Catches the error per target, so the attack finishes and the timer is set | Host | `BulletHitGuard` |
| A Sacrifice totem whose first pick is gone throws every tick | Moves the tether to the next living pick, or puts it away if none remain | Every PC | `TotemTetherGuard` |
| A grapple whose owner or target is gone throws every tick | Sends the grapple into its normal fail state | Every PC | `HookReelGuard` |

### 2. Loading

| Situation | What the guard does | Who needs it | Setting |
|---|---|---|---|
| A hook no longer matches the current game version, stopping the rest of a mod from loading | Skips that one hook, logs a warning, and ignores removing a hook that was never added. Leaves a mod's hooks to that mod's own patcher when one handles them | Every PC | `OutdatedHookGuard` |
| A mod requests a game asset by a path moved in game `1.5.0` | Loads from the new path when exactly one matching asset filename exists; passes everything else through | Every PC | `MovedAssetRedirect` |

### 3. Sound

| Situation | What the guard does | Who needs it | Setting |
|---|---|---|---|
| A sound callback still queued after the sound engine shuts down crashes the game on quit | Skips draining leftover callbacks after shutdown | Every PC | `QuitCrashGuard` |
| A looping sound keeps playing after the object that started it is destroyed | Tracks loop-type sound events per object and fades them out over 250 ms when the object is unregistered (one-shots are left alone) | Every PC | `OrphanSoundGuard` |

### 4. Combat

| Situation | What the guard does | Who needs it | Setting |
|---|---|---|---|
| A freeze, stun, or shock hits a body before `Start()` sets up its duration list, throwing and dropping the rest of the hit (including kill rewards) | Populates the duration list early (matching `Start()`), falling back to the unmodified duration if that fails | Host | `StunDurationFix` |
| When REX's root flower expires and one caught enemy is already gone, an error during unrooting leaves the remaining enemies rooted | Unroots each living enemy separately and skips bodies that are already gone; the game's exit sound and effect still run | Host | `RexFlowerRootFix` |

## Compatibility with similar mods

All guards check for their expected game code before patching and log `not applied` if the game changes.

- **MiscFixes (`SetStateOnHurt.GetModifiedDuration`):** Safe together. Both patch the same method, and because Game Guards runs as a preloader patcher, its prefix runs first and populates the duration list so the stun keeps its duration while MiscFixes lets vanilla run.
- **BaseGameFixes (`SetStateOnHurt.GetModifiedDuration`):** Safe together. Both check whether the duration list is null before populating it; whichever runs second is a no-op.
- **LoopingSoundFix:** Different hooks (`GameGuards` postfixes `AkSoundEngine.PostEvent` and prefixes `HG.AkGameObjManager.UnregisterDelayed` for a 250 ms fade on loop-named events; `LoopingSoundFix` hooks `AkSoundEngine.UnregisterGameObj*` and stops all active playing IDs on the object, including one-shots). Safe together; `OrphanSoundGuard` is gentler while `LoopingSoundFix` also catches loop sounds without `loop`/`_LP`/`Idle` in the event name.

## Settings

Every setting defaults to `true` in `BepInEx\config\Mentalize.GameGuards.cfg`. Set any key to `false` to disable that guard.

| Section | Keys |
|---|---|
| `1. Error loops` | `BlastTargetGuard`, `StatsRetryGuard`, `OverlapHitGuard`, `DotTickGuard`, `BulletHitGuard`, `TotemTetherGuard`, `HookReelGuard` |
| `2. Loading` | `OutdatedHookGuard`, `MovedAssetRedirect` |
| `3. Sound` | `QuitCrashGuard`, `OrphanSoundGuard` |
| `4. Combat` | `StunDurationFix`, `RexFlowerRootFix` |

## Install

- **Mod manager (recommended):** Install with r2modman, Thunderstore Mod Manager, or Gale. This is a **BepInEx 5 preloader patcher**, so the DLL installs under `BepInEx\patchers\`, not `BepInEx\plugins\`.
- **Multiplayer:** Every player should install it, because loading, sound, stat-retry, totem, and grapple guards run on each PC.
- **Uninstall:** Remove it in your mod manager (or delete the DLL). Nothing is left behind except the config file.

## Troubleshooting

In `BepInEx\LogOutput.log`, look for `[GameGuards]`.

- Startup prints `Settings: on: ...` and one line per active guard.
- A line containing `not applied` means the game version didn't match what that guard expects, so it left that method alone.
- Before reporting a mod loading issue or missing asset to another mod's author, check whether `OutdatedHookGuard` logged a skipped hook or `MovedAssetRedirect` redirected a path.

Report problems with Game Guards on [GitHub Issues](https://github.com/IsaiahAnson/GameGuards/issues) with your game version and `BepInEx\LogOutput.log`.

## What it doesn't do

- Doesn't edit game or mod files on disk (apart from its own config file).
- Doesn't change damage numbers, items, or balance. (Where an error used to abort a hit partway, the remaining targets, damage, or kill rewards now go through.)
- Doesn't make network requests or collect data.

*(Legacy note: if the older private all-in-one patcher `CompatShield` is also present with a matching setting enabled, Game Guards skips that entry to avoid double-patching and copies values from `local.compatshield.cfg` on first launch only.)*

## License

[PolyForm Noncommercial License 1.0.0](LICENSE).

## Credits

- Written with AI assistance (Claude, by Anthropic) under the author's direction.

Not affiliated with, endorsed by, or sponsored by Gearbox, Take-Two, or Hopoo Games. Risk of Rain 2 belongs to its owners.
