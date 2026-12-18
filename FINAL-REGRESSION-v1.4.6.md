# TLD Mod Manager v1.4.6 hotfix verification

The stable build is based on the notification lifecycle correction in commit 5b6beca. The release changes the notification lifetime and migration behavior, version metadata and documentation. No new package, dependency, archive, transaction or recovery engine is introduced.

## Relevant regression tests

The previous maintenance candidate completed 280 automated checks, including 21 new persistent notification checks. The final stable source was rebuilt, and the existing RepositoryConnectionTests suite was repeated (217/217, exit code 0). The new coverage includes previous-session assembly and content dependency notices, persistence after dismissal and Clear All, real dependency version mismatches, corrected dependencies and removed consumers, deferred verification, disabled mods, and active recovery protection. The unrelated visual matrix and other unchanged test suites were not repeated for this hotfix.

## Real game verification

- The previous candidate reproduced both historical notification records in a real isolated TLD 2.61 / MelonLoader 0.7.2 game, converted them into history, cleared them and verified an empty notification store after the next startup.
- A fresh Coordinates Grabber 5.0.0 installation attempt continued to reject the incompatible KeyboardUtilities dependency and created dismissible history. Balta Tools 1.1.0 offered a verified Modders' Gear Toolbox 1.0.6 dependency exactly once. The latter installation plan was reviewed and cancelled.
- The stable v1.4.6 DLL was installed in the actual Steam game with the existing mod profile. Its two original persistent notices migrated to History, Clear All removed them, and the subsequent game process completed a dependency check with zero issues and no recurrence of the cleared warnings.
- The old Steam DLL, notification data and game settings were backed up. No original saved game was loaded.

## Distribution checks

| Artifact | SHA-256 |
| --- | --- |
| TldModManager.dll | 00721046dfce381a46137b8801fe3bf61468a3fb76cf159c8eb0f3123604887c |
| TLDModManager-v1.4.6.zip | df0feedbb22b970cbf4911edeb46bf79e8ba046c5715a968b01efc098373a2c0 |
| TLDModManager-v1.4.6-offline-recovery.zip | 2f04ed9268a3b3ebfbb2f3b15f3bc2709f7d5c38605ccb62758524d871808e56 |

The installed stable DLL matches the frozen distribution DLL. ZIP entries are allowlisted and individually verified. Both ZIPs include the updated Third-Party Rights wording in LICENSE. The offline recovery guide and script match the v1.4.5 archive byte for byte. Embedded SharpCompress and MelonLoader optional-dependency metadata were checked. The binary and archive contents passed a known credential, private-key and local development path pattern scan. No fixtures, temporary test catalogs, or user data are included in the release.

The real v1.4.5 to v1.4.6 GitHub self-update and production catalog verification follow publication. Their outcomes are recorded separately when completed.
