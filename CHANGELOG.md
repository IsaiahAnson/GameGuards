# Changelog

## 0.1.0 (2026-12-06)

- First build, split out of CompatShield: the seven error-loop guards, the outdated-hook guard, the moved-asset redirect, the quit crash guard, the looping-sound guard and the two combat guards (stun timing, REX's root flower), with the same code apart from the hand-off below.
- One setting per guard, in `Mentalize.GameGuards.cfg`. At the first launch the values are copied from `local.compatshield.cfg` when it exists. A value it can't read is named in a warning and its guards stay on; a guard that comes over off gets a warning too, in case it was turned off there to hand it over.
- While CompatShield is installed with its copy of a guard on, that guard is left to CompatShield and one line is logged.
- The outdated-hook guard leaves a mod's hooks to that mod's own unofficial patch when the patch skips them itself (the TinkersSatchel patch).
- Not tested in game yet.
