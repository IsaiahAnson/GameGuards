# Testing

## Offline checks

Run after building `GameGuards.csproj` in Release:

```powershell
dotnet build GameGuards.csproj -c Release
powershell -NoProfile -ExecutionPolicy Bypass -File tools\run_tests.ps1
```

Checks exit `0` only with zero failures. `SKIP` lines mean a referenced real DLL wasn't found locally.

## In-game runs

| Date | Build | Profile / Mode | Result |
|---|---|---|---|
| `2026-12-06` | `0.1.0` | Game `1.5.1`, single player, large modded profile (round 2) | **Pass.** All startup lines present, no `not applied`. Triggered in play: `TotemTetherGuard` (1), `DotTickGuard` (2), `BlastTargetGuard` (1), and `OutdatedHookGuard` (`MapZone.TryZoneStart`). |

## Pending checks before public upload

- Minimal profile (BepInExPack + GameGuards only) smoke test
- Compatibility run alongside `Phreel-BaseGameFixes`, `score-MiscFixes`, and `Goorakh-LoopingSoundFix`
- Multiplayer run (host + client)
- PR `#10` (`InvalidatorShotGuard`) live check (RunPilot / Wildborn round 60)
