# Changelog

## 0.1.0 (2026-12-06)

**Public beta.** The date above records the first standalone build. Multiplayer and native audio shutdown remain unverified.

- The moved-asset redirect also accepts missing `Assets/RoR2/` paths with exactly one matching game key. This restores the chest and drone repair notification panels on game 1.5.1.
- First standalone build, split out of CompatShield: the seven error-loop guards, the outdated-hook guard, the moved-asset redirect, the quit crash guard, the looping-sound guard, and the two combat guards (stun timing, REX's root flower).
- One setting per guard in `Mentalize.GameGuards.cfg`. Copies matching values from `local.compatshield.cfg` on first launch when present and skips any entry already enabled in CompatShield to prevent double-patching.
- The outdated-hook guard leaves a mod's hooks to that mod's own unofficial patcher when that patcher handles them.
- Tested in single player on Risk of Rain 2 `1.5.1.1` with minimal and modded profiles. REX released all surviving targets. The same Unity effect errors occurred with the patcher off and on.
