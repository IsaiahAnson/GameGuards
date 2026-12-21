# Game Guards

Game Guards is a BepInEx 5 preloader patcher for Risk of Rain 2 by Mentalize, split out of CompatShield with
the same code. It guards the game's own code: errors that repeat every physics tick, a crash at quit, hooks and
asset paths an update broke, looping sounds left behind, and two combat spots that throw. It aims at game code,
not at one mod. Version 0.1.0 is a public beta. `GUIDE.md` describes every guard.

## Parts

- `src/Patcher.cs`: patcher contract, hook guard at `Finish`, load dispatch. `src/Settings.cs`: 13 settings.
- `src/CatchWrap.cs`: the try/catch helper the error-loop guards use. Other `src/` files: one per guard.
- `shared/`: helpers compiled in as source. The same files are in the other CompatShield split pieces.
- `tests/ggtest/`: offline checks; `tests/shielddata/`: asset keys and member lookups the checks read.

## Commands

- Build: `dotnet build GameGuards.csproj -c Release` (references come from a mod manager profile).
- Tests: `powershell -NoProfile -ExecutionPolicy Bypass -File tools\run_tests.ps1` (exit 0 only with no FAIL).
  SKIP lines are checks whose real DLL wasn't found; compare their count with the last run.

## Rules for every change

1. **Nothing on disk changes** except `BepInEx\config\Mentalize.GameGuards.cfg`. Another mod's files are never
   edited; every change is made in memory.
2. **No double patching.** While CompatShield's copy of a guard is on, Game Guards skips it and logs one line.
   A CompatShield setting that can't be read counts as on.
3. **Settings carry over.** The first launch copies values from `local.compatshield.cfg` (read only, never
   written), with the mapping the settings check pins. A locked file means every guard on for that launch.
4. **Guards stop the repeat, not the report.** `CatchWrap` catches only the one exception type, from its
   start point on, per target; anything else keeps its own stack trace. Every caught error is logged once.
   Don't swap it for a Harmony finalizer that swallows or rethrows.
5. **No balance change.** Damage numbers, items and drop rates stay as they are. Only the rest of a hit that an
   error cut short may now land.
6. **The redirect is exact.** An old asset path is sent on only when exactly one new key with that file name
   exists. Everything else passes through.
7. **Timing stays as tested.** The outdated-hook guard is set at `Finish`, the rest at the first plugin load.
   Code on the assembly-load path must not create or call Unity objects (`loadpath` checks the built DLL).
   A mod's own unofficial patch that skips its hooks keeps that job (`hookdefer`).
8. **A wrong game version is left alone.** A guard whose target doesn't match logs "not applied" and changes
   nothing. Each guard has its own setting, true by default, and the GUIDE.md table matches the code.
9. **No network requests, no data collected.** Keep `Deterministic`, `PathMap` and the AI disclosure metadata.

## Working rules

- Never commit to `main`. One topic per branch and pull request.
- A change in behaviour comes with a ggtest check that fails without it.
- `CatchWrap.cs` is copied from CompatShield; its header says to keep the two copies in step.
- A release bumps the csproj `Version` and `manifest.json` together, with a `CHANGELOG.md` entry.

## Reviewing a pull request

- Check the change against the rules above first, then look for bugs.
- Name the rule a finding breaks, with the file and line.
- Flag a behaviour change with no ggtest check, and a check that was loosened or turned into a SKIP.
- Skip style and naming, and problems that were there before the pull request.
