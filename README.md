# Game Guards

**Status:** private test build (0.2.0). Not published anywhere.

Guards for Risk of Rain 2's own code: errors that repeat every physics tick, a crash at quit, hooks and asset paths an update broke, looping sounds left behind, and two spots in combat where the game's own code throws. They aim at the game's code, not at any one mod.

It was made for one large pack (about 190 mods) and our runs on game 1.5.1. It may not apply to another pack.

Game Guards is one piece of the author's earlier patcher CompatShield, split out on its own. The code is the same code CompatShield ran in our runs up to 2026-12-05, with one addition that hasn't run in game yet: the outdated-hook guard leaves a mod's hooks to that mod's own unofficial patch when the patch skips them itself.

## What it changes

Everything happens in memory while the game runs; no file on disk changes apart from its own settings file, `BepInEx\config\Mentalize.GameGuards.cfg`. Each guard has its own setting. None of them cures whatever caused the error: they stop it repeating, and log one line naming it.

### Errors that repeat every tick

In these spots the game does its cleanup only after the work that threw, so one error makes the same work run again on the next physics tick, again and again.

**A blast whose target throws an error**
What we saw: on 2026-11-08, 549 of 560 null errors came from blasts going off again, 159 of them inside 3 seconds.
What this changes: the error is caught for that one target, so the blast hits its other targets and goes away.
Who needs it: the host. Turn it off: `BlastTargetGuard = false`.

**A stat update that throws**
What we saw: on 2026-11-08, 1,293 errors from stat updates, and 69 fps down to 32 with no monsters alive.
What this changes: from the second failure in a row, it waits longer between tries. The error still shows in the log.
Who needs it: each PC. Turn it off: `StatsRetryGuard = false`.

**A melee swing or damage zone whose target throws an error**
What we saw: on 2026-11-08, 228 null errors in 4 seconds, all from damage zones that kept firing and couldn't expire.
What this changes: the error is caught for that one target, so the zone keeps its timer and still expires.
Who needs it: the host. Turn it off: `OverlapHitGuard = false`.

**A damage-over-time tick that throws**
What we saw: on 2026-11-08, 933 of 1,107 damage errors were damage-over-time ticks, 402 of them in one minute. The other attackers in that tick lost their damage.
What this changes: the error is caught for that one attacker.
Who needs it: the host. Turn it off: `DotTickGuard = false`.

**A bullet whose target throws an error**
What we saw: an item that fires bullets on a timer fired again every tick while the error lasted (138 errors in one minute).
What this changes: the error is caught for that one target, so the attack finishes.
Who needs it: the host. Turn it off: `BulletHitGuard = false`.

**A Sacrifice totem whose first pick is gone**
What we saw: 534 errors in 11 seconds from one totem's tether.
What this changes: the tether moves to the totem's next pick, or is put away when nothing is left.
Who needs it: every PC. Turn it off: `TotemTetherGuard = false`.

**A grapple whose owner or target is gone**
What this changes: the grapple's reel fails cleanly instead of throwing every tick.
Who needs it: every PC. Turn it off: `HookReelGuard = false`.

**A Solus Invalidator with no character motor**
What we saw: on 2026-12-09, 15,595 null errors in a few minutes from one Invalidator's lobbed shot, with an explosion sound looping in one spot. The game fires the shot, then throws pushing the Invalidator back, before it can end the attack, so it fires again every physics tick.
What this changes: that one error is caught when the Invalidator has no motor, so the shot goes out once and the attack ends. Any other error goes on as before.
Who needs it: every PC. Turn it off: `InvalidatorShotGuard = false`. New in Game Guards: CompatShield has no copy, so it applies with CompatShield installed too.

### Loading

**A hook a game update broke**
What we saw: on 2026-12-05, 3 hooks in our pack no longer matched game 1.5.1. Without this, the first one stopped the rest of its mod loading.
What this changes: that one hook is skipped and logged, and the mod keeps loading. Removing a hook that was never added is ignored the same way. A mod with its own unofficial patch that skips its hooks keeps that job, because the patch uses the moment to switch on its replacements.
Who needs it: every PC. Turn it off: `OutdatedHookGuard = false`.

**An asset asked for by its old path**
What we saw: the October 2026 update moved hundreds of game assets to new paths, and mods asking for the old path lost that asset. On 2026-12-05, 12 paths were sent on in 5 minutes.
What this changes: when exactly one asset with that file name exists under the new paths, it's loaded from there. Everything else passes through.
Who needs it: every PC. Turn it off: `MovedAssetRedirect = false`.

### Sound

**A crash at quit**
What we saw: on 2026-11-21 and 2026-11-22 the game crashed while quitting, in a sound callback still queued after the sound engine had shut down. No play was lost.
What this changes: those leftover callbacks are skipped at quit.
Who needs it: every PC. Turn it off: `QuitCrashGuard = false`.

**A looping sound left behind**
What we saw: a looping sound whose object was destroyed mid-sound (a flamethrower when the run ends) kept playing into the lobby.
What this changes: the loop stops with its object. One-shot sounds are left alone.
Who needs it: every PC. Turn it off: `OrphanSoundGuard = false`.

### Combat

**A freeze, stun or shock on an enemy that is still spawning**
What we saw: the game's own code throws there, and the rest of the hit is dropped, including the gold and XP on a kill.
What this changes: the missing list is filled in first, so the hit finishes.
Who needs it: the host. Turn it off: `StunDurationFix = false`.

**REX's root flower when one of its enemies is gone**
What we saw: when the flower expired with one rooted enemy already gone, the enemies after it in the list stayed rooted.
What this changes: each living enemy is unrooted on its own, and ones that are gone are skipped.
Who needs it: the host. Turn it off: `RexFlowerRootFix = false`.

Tested: offline checks. Every guard ran in CompatShield through 2026-12-05, apart from the outdated-hook guard's hand-off to a mod's own patch. This piece is not tested in game yet.

## Settings

Every setting is `true` by default. **First launch:** when `Mentalize.GameGuards.cfg` doesn't exist yet and CompatShield's `local.compatshield.cfg` does, the values are copied from it (`ErrorLoopGuards` sets all seven error-loop guards, `StuckSoundFixes` sets `OrphanSoundGuard`, `RexFlowerFixes` sets `RexFlowerRootFix`). One log line says what was copied, and a warning names any value it couldn't read (those guards stay on). If `local.compatshield.cfg` is there but can't be read (another program has it open), every guard starts on for that launch, nothing is written, and the copy is tried again next launch.

| Section | Settings |
|---|---|
| 1. Error loops | `BlastTargetGuard`, `StatsRetryGuard`, `OverlapHitGuard`, `DotTickGuard`, `BulletHitGuard`, `TotemTetherGuard`, `HookReelGuard` |
| 2. Loading | `OutdatedHookGuard`, `MovedAssetRedirect` |
| 3. Sound | `QuitCrashGuard`, `OrphanSoundGuard` |
| 4. Combat | `StunDurationFix`, `RexFlowerRootFix` |

## With CompatShield installed

While CompatShield is installed with its copy of a guard on, Game Guards leaves that guard to CompatShield and logs one line for it, so nothing runs twice. To hand a guard over, turn it off in `local.compatshield.cfg` (the log line names the setting). Some of those settings switch more than one thing in CompatShield, and the log line says so:

- `ErrorLoopGuards` also turns off CompatShield's error-loop guards for single mods.
- `StuckSoundFixes` also turns off its other stuck-sound entries.
- `RexFlowerFixes` also turns off its Ancient Scepter flower entry.
- `OutdatedHookGuard` also turns off an item-text entry that relies on it.

Do that only after Game Guards' first launch. Its first launch copies the values from `local.compatshield.cfg`, so a guard turned off there beforehand comes over off and runs nowhere (`ErrorLoopGuards = false` turns off all seven error-loop guards). If that happens, the log says so in a `First launch: ... came over off` line; turn the guard back on in `Mentalize.GameGuards.cfg`.

## What it doesn't do

- It doesn't change any file on disk, apart from its own settings file.
- It doesn't change damage numbers, items or balance. Where an error used to cut a hit short, the rest of that hit now lands (other attackers' damage, gold and XP on a kill).
- It makes no network requests and collects no data.

## Install

- Put `GameGuards.dll` in `BepInEx\patchers\` (a mod manager does this from a release zip). It's a preloader patcher, not a plugin: the outdated-hook guard goes in before any mod loads, and the rest as the first plugin loads, before any plugin runs.
- In multiplayer, every player should have it: some guards run on each PC (loading, sound, stat updates, the totem and the grapple).
- To remove it, delete the DLL. Nothing is left behind except its settings file.

## Problems

Say your game version and attach `BepInEx\LogOutput.log`. In the log, look for `[GameGuards]`. When it works, you'll see `Settings: on: ...`, on the first launch `First launch: ...`, and one line for each guard as it goes in. A line with "not applied" means the game isn't the version this piece expects, and it left that guard alone.

It's free and comes as is, without warranty.

## License

PolyForm Noncommercial License 1.0.0, the same as CompatShield.

## Credits

- This piece's code was written with AI assistance (Claude, by Anthropic).

Not affiliated with, endorsed by or sponsored by Gearbox, Take-Two or Hopoo Games. Risk of Rain 2 belongs to its owners.
