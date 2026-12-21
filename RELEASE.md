# GameGuards release checklist

This is a checklist for the maintainer. The package script only builds local files.

## Public beta 0.1.0

Keep the version number at `0.1.0`. Identify the beta in the package description, README and changelog. Use the same DLL that passed single-player testing. If it changes, rerun the affected tests before distribution.

Disclose the REX effect errors seen with the patcher off and on. Multiplayer and normal Wwise shutdown still need separate tests. Leave any unverified checks open. Obtain explicit approval for a beta with those limitations before publishing.

## Release checks

- [ ] Build the intended revision in Release and run the offline checks. Record any skipped tests and the exact game and dependency versions.
- [ ] Test normal shutdown with Wwise on a disposable installation and test a private lobby with the same build on each PC. A harness that intercepts quit cannot validate native teardown.
- [ ] Verify the README describes the behavior actually tested and clearly names any remaining limitations.
- [ ] Immediately before uploading, review the [Risk of Thunder code of conduct](https://github.com/risk-of-thunder/CoC), [Thunderstore global rules](https://wiki.thunderstore.io/moderation/global-rules) and [AI disclosure guidance](https://wiki.thunderstore.io/llms-and-ai-generated-files). Recheck the [Risk of Rain 2 community notice](https://thunderstore.io/c/riskofrain2/).
- [ ] Keep the AI credits in the README and the assembly metadata accurate. Select **AI Generated** in the community upload form. The manifest does not select that category.
- [ ] Obtain the owner's approval for public access, tagging and distribution. Verify the repository and the raw icon URL are accessible to a signed-out visitor after the approved visibility change.
- [ ] Confirm the project and manifest versions agree and the changelog is dated. Build locally with `python -B -I tools/package.py`. Check the SHA-256 against the sidecar and inspect the six entries. Include the manifest, icon, README, changelog, license and `patchers/GameGuards.dll` only.
- [ ] Confirm the release contains no mirrored game or third-party binaries, lab fixtures, profiles, test data or generated category snapshots.
