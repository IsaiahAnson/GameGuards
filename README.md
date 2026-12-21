<p align="center">
  <img src="icon.png" alt="Game Guards Icon" width="128" height="128" />
</p>

<h1 align="center">Game Guards</h1>

<p align="center">
  <strong>BepInEx 5 preloader patcher that guards Risk of Rain 2 against repeating error loops, a quit crash, outdated hooks, moved assets, and orphan looping sounds.</strong>
</p>

<p align="center">
  <img alt="Game" src="https://img.shields.io/badge/Game-Risk%20of%20Rain%202%201.5.x-0f766e?style=flat-square" />
  <img alt="Framework" src="https://img.shields.io/badge/Framework-BepInEx%205%20Preloader-1e3a5f?style=flat-square" />
  <img alt="Patches" src="https://img.shields.io/badge/Patches-In--Memory%20Only-10b981?style=flat-square" />
  <a href="https://github.com/IsaiahAnson/GameGuards/blob/main/LICENSE"><img alt="License" src="https://img.shields.io/badge/License-PolyForm%20Noncommercial%201.0.0-d97706?style=flat-square" /></a>
  <br />
  <img alt=".NET" src="https://img.shields.io/badge/.NET-%235C2D91.svg?style=flat-square&logo=.net&logoColor=white" />
  <img alt="Unity" src="https://img.shields.io/badge/unity-%23000000.svg?style=flat-square&logo=unity&logoColor=white" />
  <img alt="Steam" src="https://img.shields.io/badge/steam-%23000000.svg?style=flat-square&logo=steam&logoColor=white" />
  <a href="https://github.com/IsaiahAnson/GameGuards"><img alt="GitHub" src="https://img.shields.io/badge/github-%23121011.svg?style=flat-square&logo=github&logoColor=white" /></a>
</p>

---

**Game Guards** adds 13 independent, toggleable guards around Risk of Rain 2 code paths that can repeat an error every physics tick, drop the rest of a hit, leave looping sounds running, crash during quit, or stop a mod loading after a game update.

## Overview

- **13 Independent Guards:** Every guard has its own `true`/`false` toggle in `BepInEx\config\Mentalize.GameGuards.cfg`.
- **In-Memory Only:** Never edits game files or other mods' files on disk; removing it undoes everything.
- **No Balance Changes:** Doesn't touch damage numbers, items, or drop rates (only lets the rest of an error-interrupted hit or tick finish).
- **Zero Side Effects:** Makes no network requests and collects no data.

None of the error-loop guards cures whatever caused the underlying error: they stop the repeat and log one line naming it so the rest of the tick, hit, or stage can keep running.

> **Test status:** Single-player testing on Risk of Rain 2 `1.5.1.1` covered minimal and modded profiles. Six guards attached during loading and seven at run start. Tests verified asset redirects, obsolete hook handling and sound cleanup. All three surviving enemies were free when the REX flower expired. Unity logged the same 13 EntangleOrbEffect pool errors with Game Guards off and on. Native shutdown and multiplayer remain unverified.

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
| A sound callback still queued after the sound engine shuts down crashes the game on quit | Skips draining leftover callbacks after shutdown | Every PC | `QuitCrashGuard` |
| A looping sound keeps playing after the object that started it is destroyed | Tracks loop-type sound events per object and fades them out over 250 ms when the object is unregistered (one-shots are left alone) | Every PC | `OrphanSoundGuard` |

### 4. Combat

| Situation | What the guard does | Who needs it | Setting |
| --- | --- | --- | --- |
| A freeze, stun, or shock hits a body before `Start()` sets up its duration list, throwing and dropping the rest of the hit (including kill rewards) | Populates the duration list early (matching `Start()`), falling back to the unmodified duration if that fails | Host | `StunDurationFix` |
| When REX's root flower expires and one caught enemy is already gone, an error during unrooting leaves the remaining enemies rooted | Unroots each living enemy separately and skips bodies that are already gone; the game's exit sound and effect still run | Host | `RexFlowerRootFix` |

---

## Install

- **Mod Manager (Recommended):** Install with r2modman, Thunderstore Mod Manager, or Gale. This is a **BepInEx 5 preloader patcher**, so `GameGuards.dll` lands under `BepInEx\patchers\`, not `BepInEx\plugins\`.
- **Multiplayer:** Every player should install it, because loading, sound, stat-retry, totem, and grapple guards run on each PC.
- **Uninstall:** Remove it in your mod manager (or delete the DLL). Nothing is left behind except `BepInEx\config\Mentalize.GameGuards.cfg`.

### Compatibility with Similar Mods

All guards check for their expected game code before patching and log `not applied` if the game changes.

- **MiscFixes (`SetStateOnHurt.GetModifiedDuration`):** Safe together. Because Game Guards runs as a preloader patcher, its prefix runs first and populates the duration list so the stun keeps its duration while MiscFixes lets vanilla run.
- **BaseGameFixes (`SetStateOnHurt.GetModifiedDuration`):** Safe together. Both check whether the duration list is null before populating it; whichever runs second is a no-op.
- **LoopingSoundFix:** Different hooks (`GameGuards` postfixes `AkSoundEngine.PostEvent` and prefixes `HG.AkGameObjManager.UnregisterDelayed` for a 250 ms fade on loop-named events; `LoopingSoundFix` hooks `AkSoundEngine.UnregisterGameObj*` and stops all active playing IDs on the object, including one-shots). Safe together; `OrphanSoundGuard` is gentler while `LoopingSoundFix` also catches loop sounds without `loop`/`_LP`/`Idle` in the event name.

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

Report problems on [Game Guards' GitHub issues page](https://github.com/IsaiahAnson/GameGuards/issues). Include your game version, whether you were hosting or joining, and attach `BepInEx\LogOutput.log`.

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
- **[Testing](https://github.com/IsaiahAnson/GameGuards/blob/main/TESTING.md):** Offline checks, in-game runs, and pending test items.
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
