# TLD Mod Manager v1.0.0 release checklist

Only actionable work is tracked. Evidence in parentheses applies to the completed part of each item.

## Maintainer identity before commits and releases

- When committing as `gizlikodlar`, verify the repository-local `user.name` is `gizlikodlar`, `user.email` is `30573598+gizlikodlar@users.noreply.github.com`, and `user.useConfigOnly` is `true`. Confirm any address change against the authenticated GitHub account and its attributed commits.
- Run `sh .github/scripts/verify-publication-identity.sh commit` from the repository root. On the maintainer checkout, install the same script as the `prepare-commit-msg` hook in the directory returned by `git rev-parse --git-path hooks` and make it executable. Keep any existing hook checks when integrating it. The hook checks the identities Git will use, including an explicit author override.
- Before creating the release tag, run `sh .github/scripts/verify-publication-identity.sh release <candidate-commit>` with GitHub CLI on `PATH`. It checks both identities recorded on the candidate commit and the signed-in `github.com` account. Before publishing, confirm the GitHub tag resolves to the verified SHA and use `gh release create` with `--repo gizlikodlar/TLDModManager` and `--verify-tag`.
- Stop if any identity check fails. Correct the local configuration or GitHub CLI session before proceeding. Preserve existing published history and tags.

## 1. Baseline

- **Completed** — Back up and fingerprint working source and Steam DLL (baseline backup 0d046ca1; SHA-256 6D930389…)
- **Not Started** — Compare all remaining regressions against baseline

## 2. Git history

- **Completed** — Clone and integrate local source without rewriting history (b7e5f10, verified on GitHub)
- **Partially Completed** — Push verified fixes as validation progresses

## 3. Audit prior changes

- **Partially Completed** — Compare sources, logs and docs (b7e5f10 and c53d911)
- **Partially Completed** — Recheck current candidate against archived evidence: reinstall-qa/live.log verified wrong DLL rejection and exact-version reinstall; manager-final-qa/cache-live.log verified disk cache after restart and online refresh; manager-third-qa/live.log verified runtime assembly acceptance/rejection. Scroll behavior still needs live confirmation.

## 4. Self-update

- **Completed** — Controlled Steam self-update: a loopback HTTP fixture delivered the v1.0.1 QA DLL into the actual transfer queue. Production staging and the exit helper applied SHA-256 A3E598E39C34C59B41E44677F97294F7BB19AA1AEFD467697E27B4EDCC2FADA2 after backing up v1.0.0. The new Steam MelonLoader session loaded v1.0.1. The QA driver confirmed the new version at the main menu. Offline recovery then restored exact v1.0.0 (CBF41644…), Sources.json was unchanged by SHA-256, and temporary QA files were removed from Steam. This fixture supplies a selected asset and does not simulate official GitHub discovery.

- **Partially Completed** — Verify detection, review, download, identity, digest, staging, backup and restart (ReleaseChecks.cs, ApplyPackage.ps1 and historical self-restart.log. Five source-based channel and ambiguity assertions passed: installed beta accepted, mismatched beta excluded, newer preview excluded, stable candidate retained and conflicting stable digests rejected. See qa/SELF-UPDATE.md for the no-public-release protocol)
- **Completed** — Offline recovery passed on the actual Steam filesystem with the game closed. Previous DLL restored by hash, JSON settings hashes preserved, and the exact tested candidate was put back. Isolated corrupt backup rejection also passed (tools/Restore-ModManager.ps1).
- **Not Started** — Verify deployment of a future official upgrade through GitHub. Controlled network, staging, restart and recovery have passed independently of public release availability. Official v0.9.0 beta DLL download matched GitHub size and SHA-256 446f73eb619876cd541c2f76d21383565dead7c6622bc8d95693d3f7716ca285.

## 5. Startup

- **Completed** — Audited MelonPriority(-100), MelonLoader 0.7.2 ascending registration order and Unity/menu readiness gating. Steam registered the manager before the other mods in the recorded session; startup Refresh followed IL2CPP support initialization (ManagerMod.cs and Steam log).

- **Partially Completed** — Compare Steam startup with baseline, no Manager and candidate (MelonLoader logs and baseline visual result)
- **Completed** — User verified normal startup and main menu on candidate CBF41644… . Black automated capture is not evidence of a startup failure.

- **Not Started** — Verify manager visibility behavior when entering Survival and returning to the main menu.

## 6. Compatibility

- **Completed** — Dynamic detection uses Unity Application.version and catalog TestedOn metadata without a fixed game-version fallback. All 21 compatibility tests passed, including the simulated 2.61 to 2.62 transition. An actual TLD upgrade was not exercised.

- **Completed** — Isolated dynamic classification (21 cases, qa/CompatibilityStatusTests.cs)
- **Not Started** — Verify actual catalog and overrides, current-version block, warning and live labels

## 7. Manage Mod compatibility

- **Completed** — Normalize catalog loader versions independently of assembly checks (CatalogCompatibility.SameLoaderVersion and QA cases)
- **Not Started** — Verify five fields and Unknown fallback in live UI

## 8. Rate limit and cache

- **Completed** — Accepted for v1.0.0. Live warm-cache manual and return Refresh each used 0 HTTP requests and 8 cache hits in the instrumented session; isolated fixture tested the final TTL and persisted quota behavior. Final live smoke test may recheck this without reopening development.

- **Completed** — Source-based loopback HTTP test verified 300 s positive and 20 s latest-release 404 caching. Separate fresh processes made zero requests during persisted 403/reset and 429/Retry-After cooldowns. Both resumed with one HTTP request and one cache hit after expiry. The socket server recorded exactly six requests. No live GitHub quota or Steam UserData was used.
- **Not Started** — Future efficiency work: evaluate ETag and a persistent raw HTTP cache. Verified result fallback and persisted cooldown remain separate.

- **Completed** — The player verified startup/return Refresh, spinner and launcher counters in Steam. Latest.log records a successful return-to-menu check and repeated manual checks with one verified update retained.



## 9. Browse Mods

- **Completed** — User verified Mods, Add Mod, Browse Mods, and successful catalog list display with candidate CBF41644… .

- **Not Started** — Verify installed, pending, incompatible and unavailable states
- **Not Started** — Verify warning, cancellation, retained search, filters and scrolling to last entry

## 10. BetterFlasks and packages

- **Partially Completed** — Publisher link and manual multi-file safety guard added. Isolated source-based tests passed exact verified-repository identity matching, rejection of weak matches, managed ZIP bypass, mixed eligibility, alternate release URL deduplication and publisher link construction. Reviewed update, reinstall, restore and uninstall enforcement, including the exit check. Live operation/UI retest is open.

- **Partially Completed** — Inspect v1.0.1 asset and existing package gate. GitHub lists one DLL with digest 9b37c8ae…; the live catalog declares 1.0.1 but points to v1.0.2 and a latest alias for the same filename. The multiple-URL gate is conservative; the version mismatch independently prevents treating this as a verified v1.0.1 recipe.
- **Not Started** — Verify authoritative layout and hashes before permitting installation
- **Completed** — Stable ZIP QA passed live installation v1.0.0, update to v1.1.0, Version History rollback to v1.0.0, uninstall, and Restore from Backup on Steam. Operations.log confirms each apply/archive. All three owned hashes match for the active package, both version backups and uninstall backup. No live fixture settings file was present; saved JSON preservation passed separately in the isolated helper fixture.

## 11. Repository bindings

- **Completed** — User observed rejection of an incorrect GitHub URL and successfully verified and saved the correct Smart Fire Test Kit repository in Steam. The saved view shows SmartFireTestKit.dll, testkit- and pre-releases enabled (docs/images/repository-connected.jpg).

- **Partially Completed** — Verify Smart Fire Starting disconnect/reconnect (Steam log 16:35)
- **Not Started** — Test direct release URL, asset, tag prefix, prerelease, Test Kit separation and persistence

## 12. Dependencies

- **Partially Completed** — Managed ZIP activation now moves the whole folder with the existing ownership receipt. An isolated Disable/Enable round trip using the real fixture files preserved all owned SHA-256 values, the receipt and a seeded settings JSON. The four DLL helper and eight dependency graph checks passed again. Live ZIP activation remains open.

- **Partially Completed** — Re-ran eight dependency graph assertions and four current-helper scenarios covering grouped Enable/Disable, destination collision and second-move rollback. Archived Steam QA also covered transitive activation, optional dependencies and group cancellation. Missing-dependency remote installation, dependent uninstall and Update All on the current candidate remain open.

- **Not Started** — Verify recursive install and enable, shared dependencies, cycles, version conflicts and review order
- **Not Started** — Verify disable, uninstall, Required By and group cancellation

## 13. Update and history

- **Completed** — Final RC 1B62F023… passed player-driven Update All and Restart Game. Operations.log at 09:31:15 UTC records the v1.1.1 backup (SHA-256 941522C4…) and v1.1.2 application (B4CC9243…). Both files match their logged hashes and the new MelonLoader session loaded v1.1.2.

- **Completed** — Live Smart Fire Starting v1.1.2 exact-version GitHub reinstall on candidate CBF41644… . Player observed Reinstall Pending and used Restart Game. Operations.log records the verified backup and Applied SHA-256 at 23:30:29 UTC. Installed DLL, new backup and official GitHub asset all match B4CC9243CEE71FCE739942267FAF961748066C728E57EC861FED73BCC3CB5F3C. Latest.log confirms v1.1.2 loaded from Mods. No pending helper plan remained. Two staging files predate the test.

- **Not Started** — Verify Downloads picker, wrong DLL refusal, reinstall exact version, disabled Update All and dependency ordering
- **Not Started** — Verify local and remote history, five rows and restore compatibility

## 14. File safety

- **Completed** — Verify helper rejects incorrect SHA-256 and preserves existing DLL (RejectSelf.ps1)
- **Not Started** — Test identity, runtime references, malformed files, conflicts, interruption, restore and settings hashes
- **Not Started** — Verify View Error, Retry and Dismiss

## 15. Pending operations

- **Completed** — On the Steam v1.0.0 candidate (SHA-256 CBF41644168F0171AC7F13C51C55FE4E1E326BCD6C986AC22DBE60C19CFF290D), the player verified that Cancel restored the switch and cleared Pending. Restart Game applied Enable, then applied Disable on a second restart. Both launches reached the menu and the final state was Disabled with zero pending operations. Operations.log independently records both SmartFireTestKit.dll moves.

- **Completed** — Current Steam capture shows Disable Pending (Restart Required), Cancel, and Restart Game. This verifies visual staging, not application after exit (docs/images/disable-pending.jpg).

- **Not Started** — Verify the remaining operation labels, conflicting actions, group cancellation and dependency consistency. Single-mod Enable/Disable and Cancel are verified above.

## 16. UI

- **Partially Completed** — The development build enlarges the settings gear 30% and shows separate blue update and yellow restart counts, counts pending rows only in the restart count, and displays tooltips. Build passed; live visual confirmation remains open.

- **Partially Completed** — Verify panel order, footer, independent scrollbars, modalities, Add Mod icons, Manage Mod layout and actionable review at multiple resolutions. Current F12 screenshots show the main panel, Add Mod, Browse Mods, version history, reinstall, uninstall and a dependency installation plan. Interaction and multiple-resolution checks remain open.

## 17. Architecture

- **Completed** — Reviewed future-proofing across Unity IMGUI, IL2CPP, Assembly-CSharp, Harmony references, file helper and offline recovery. Architecture is frozen for v1.0.0 unless a critical regression is found.
- **Not Started (future improvement)** — Isolate game menu and UICamera access behind a narrow compatibility layer. Existing menu and rendering fallback behavior is retained for v1.0.0.

## 18. Regression suite

- **Partially Completed** — Run current compatibility and helper tests (21 cases and digest rejection)
- **Not Started** — Complete live install, transfer, dependency, failure, restart, staging, rollback, cache and UI matrix

## 19. Documentation

- **Not Started** — Update English README and guide, credits, compatibility, package safety, cache, self-update and recovery
- **Not Started** — Align CHANGELOG, TESTING and ARCHITECTURE with verified behavior

## 20. Screenshots and badges

- **Completed** — Reviewed all 15 current 3840×2160 Steam F12 captures and published eight optimized screenshots under docs/images/. README identifies the current development build and retains the published beta links.

## 21. Stable release

- **Completed** — Frozen RC SHA-256 1B62F02319EDEA774C8E352757A1E4FD8EF62838787A8C813EA1AFF845E60362 matches installed Steam DLL and preserved RC copy. CLR AssemblyVersion and FileVersion are 1.0.0.0; InformationalVersion and MelonInfo are 1.0.0. Cecil verified the simple assembly name and MelonInfo identity remain unchanged.

- **Completed** — Final RC Update All and restart, live manual package policy, stale Uninstall plan rejection, and managed ZIP Disable/Enable passed. Temporary QA files and package records were cleared from Steam.
- **Completed** — Version metadata aligned, RC frozen and Steam hash verified. Automated checks passed: 21 compatibility, eight dependency, five self-update channel, five rate-limit header, one digest rejection and four helper group checks. Final live tests passed and the stable release was published.

- **Completed** — Public v1.0.0 is Latest and neither draft nor pre-release. Downloaded DLL, ZIP and checksum file match local artifacts; ZIP contains the exact tested Steam DLL.

## 22. Reporting

- **Partially Completed** — Record evidence and push safe increments
- **Not Started** — Reconcile all 22 areas and report remaining limitations, commit and artifact hashes
