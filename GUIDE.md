# Game Guards guide

[Back to the 0.1.0 beta overview](README.md)

## What to expect

- Six guards attach while loading and seven at run start. Tests covered minimal and modded profiles, including asset redirects, outdated hooks and sound cleanup.
- A guard can let a hit or game update finish after an error. It logs the problem so you can identify the cause. Damage formulas and drop rates stay the same.
- Game Guards makes no network requests and collects no player data. It writes its own configuration and leaves game and mod files alone.

---

## What It Changes

### 1. Error Loops

In these spots, the game normally cleans up only after work that can throw, so one error can make the same work run again on the next physics tick.

| Situation | What the guard does | Who needs it | Setting |
| --- | --- | --- | --- |
| A blast whose target throws an error goes off again every tick | Catches the error for that target, so the blast finishes hitting other targets and clears itself | Host | `BlastTargetGuard` |
| A stat update that throws retries every physics tick | Keeps the next-tick retry on the first failure, then waits 0.25 s up to 8 s between retries (a real stat change still triggers immediately) | Each PC | `StatsRetryGuard` |
| A melee swing or damage zone whose target throws repeats every tick and cannot expire | Catches the error per target, so the swing or zone keeps its timer and expires | Host | `OverlapHitGuard` |
| A damage-over-time tick throws and loses other attackers' damage | Catches the error per attacker, so the tick finishes and its timer advances | Host | `DotTickGuard` |
| A bullet hit throws before the firing item sets its cooldown timer | Catches the error per target, so the attack finishes and the timer is set | Host | `BulletHitGuard` |
| A Sacrifice totem whose first pick is gone throws every tick | Moves the tether to the next living pick, or puts it away if none remain | Every PC | `TotemTetherGuard` |
| A grapple whose owner or target is gone throws every tick | Sends the grapple into its normal fail state | Every PC | `HookReelGuard` |

### 2. Loading

| Situation | What the guard does | Who needs it | Setting |
| --- | --- | --- | --- |
| A hook no longer matches the current game version, stopping the rest of a mod from loading | Skips that one hook, logs a warning, and ignores removing a hook that was never added. Leaves a mod's hooks to that mod's own patcher when one handles them | Every PC | `OutdatedHookGuard` |
| A mod requests a missing `RoR2/` key or an internal `Assets/RoR2/` path | Loads from the new path when exactly one matching asset filename exists; passes everything else through | Every PC | `MovedAssetRedirect` |

### 3. Sound

| Situation | What the guard does | Who needs it | Setting |
| --- | --- | --- | --- |
| A callback left in the queue after the sound engine shuts down can crash the game on quit | Skips draining leftover callbacks after shutdown | Every PC | `QuitCrashGuard` |
| A looping sound keeps playing after the object that started it is destroyed | Tracks loop-type sound events per object and fades them out over 250 ms when the object is unregistered (one-shots are left alone) | Every PC | `OrphanSoundGuard` |

### 4. Combat

| Situation | What the guard does | Who needs it | Setting |
| --- | --- | --- | --- |
| A freeze, stun, or shock hits a body before `Start()` sets up its duration list, throwing and dropping the rest of the hit (including kill rewards) | Populates the duration list early (matching `Start()`), falling back to the unmodified duration if that fails | Host | `StunDurationFix` |
| When REX's root flower expires and one caught enemy is already gone, an error during unrooting leaves the remaining enemies rooted | Unroots each living enemy separately and skips bodies that are already gone; the game's exit sound and effect still run | Host | `RexFlowerRootFix` |

---

## Install

We recommend testing in a copy of your mod manager profile. Try the same setup with this patcher enabled and disabled.

- Install with r2modman, Thunderstore Mod Manager or Gale. This BepInEx 5 preloader patcher belongs under `BepInEx\patchers\`. Look for `GameGuards.dll` there after installation.
- **Multiplayer remains unverified.** For a private test, install the same version on every PC. Loading, sound, stat retries, tethers and grapples run locally.
- **To roll back**, close the game, disable or remove Game Guards in your mod manager, then restart. The settings file `BepInEx\config\Mentalize.GameGuards.cfg` stays in your profile.

### Compatibility with Similar Mods

All guards check for their expected game code before patching and log `not applied` if the game changes.

- **MiscFixes 1.6.2** allows the game to handle a stun once Game Guards has populated the duration list.
- **BaseGameFixes 1.0.19** also checks for a missing duration list. Once one patcher supplies it, the other leaves it alone.
- **LoopingSoundFix 1.1.1** stops sounds when the audio object is unregistered. Game Guards targets looping sounds with a 250 ms fade. A single-player test with all three mods present confirmed the fade.

---

## Settings

Every setting defaults to `true` in `BepInEx\config\Mentalize.GameGuards.cfg`. Set any key to `false` to turn that guard off.

<details>
<summary><strong>Config keys by section</strong></summary>

| Section | Keys |
| --- | --- |
| `1. Error loops` | `BlastTargetGuard`, `StatsRetryGuard`, `OverlapHitGuard`, `DotTickGuard`, `BulletHitGuard`, `TotemTetherGuard`, `HookReelGuard` |
| `2. Loading` | `OutdatedHookGuard`, `MovedAssetRedirect` |
| `3. Sound` | `QuitCrashGuard`, `OrphanSoundGuard` |
| `4. Combat` | `StunDurationFix`, `RexFlowerRootFix` |

</details>

---

## Troubleshooting

Use the [bug report form](https://github.com/IsaiahAnson/GameGuards/issues/new?template=bug.yml). Include the game and patcher versions, your role, changed settings and steps to reproduce. If possible, compare with the patcher disabled in a duplicate profile. Share only relevant lines from `BepInEx\LogOutput.log` after removing names, account IDs and local paths.

In the log, look for `[GameGuards]`. Before reporting a mod loading issue or missing asset to another mod's author, check whether `OutdatedHookGuard` skipped a hook or `MovedAssetRedirect` redirected a path.

<details>
<summary><strong>Log check reference</strong></summary>

| Log message | Meaning |
| --- | --- |
| `Settings: on: ...` | Lists every guard enabled for this session. |
| `not applied` | Your game version didn't match what that guard expects, so it left that method alone. |
| `Skipped an outdated hook ...` | `OutdatedHookGuard` skipped a hook that no longer matched the game signature so the rest of the mod could keep loading. |
| `Assets: '...' moved to '...'` | `MovedAssetRedirect` resolved a moved asset path to its single matching new key. |

</details>

*(Legacy note: if the older private all-in-one patcher `CompatShield` is also installed with a matching setting enabled, Game Guards skips that entry to avoid double-patching and copies values from `local.compatshield.cfg` on first launch only.)*

---

## Documentation

- **[Changelog](https://github.com/IsaiahAnson/GameGuards/blob/main/CHANGELOG.md):** Release history and build notes.
- [Testing history and offline checks](https://github.com/IsaiahAnson/GameGuards/blob/main/TESTING.md). See the beta notes above for current coverage.
- **[Contributing](https://github.com/IsaiahAnson/GameGuards/blob/main/CONTRIBUTING.md):** Rules for bug reports and pull requests.

---

## License

Licensed under the **[PolyForm Noncommercial License 1.0.0](https://github.com/IsaiahAnson/GameGuards/blob/main/LICENSE)** ([`LICENSE`](https://github.com/IsaiahAnson/GameGuards/blob/main/LICENSE)).

- **Permitted:** Use, change, and share Game Guards for free for any noncommercial purpose.
- **Not Permitted:** Selling it or using it in paid work without prior written permission.

`Copyright (c) 2026 Isaiah Anson (Mentalize)`

---

## Credits

- **AI Assistance:** The patcher was written with Claude by Anthropic and Codex by OpenAI under the author's direction.

<img alt="Claude" src="https://img.shields.io/badge/claude-%23D97757.svg?style=flat-square&logo=claude&logoColor=white" />

Not affiliated with, endorsed by, or sponsored by Gearbox, Take-Two, or Hopoo Games. Risk of Rain 2 belongs to its owners.
