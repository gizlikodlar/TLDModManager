# TLD Mod Manager v1.4.5 — Final regression

18 December 2026. The maintenance candidate derives from accepted commit `8fd0032`. Final release preparation changes the version metadata, changelog, release notes, README version links and badge. No additional functional changes were made during release preparation.

## Frozen release artifacts

| File | SHA-256 |
| --- | --- |
| TldModManager.dll | `630c6a5e5cd18ac9cd571aa8b4f546b2daa14b414856fac8fd2791263c353a77` |
| TLDModManager-v1.4.5.zip | `e8bc972f8425ef40888a969e3b3621b7305f61a1622ae4d9589b433176d42be6` |
| TLDModManager-v1.4.5-offline-recovery.zip | `4f1f49b2877e5a716e26ac37eb94b78af251fda3cbc16e29d975ac4a8b476810` |

The compiler completed with warnings treated as errors. Assembly, file, informational and MelonInfo versions are 1.4.5. The standalone DLL, tested DLL, and distribution ZIP DLL match. Both ZIPs were checked against an allowlist and every entry's original hash. Offline Recovery matches the previously verified published archive byte-for-byte. The embedded SharpCompress 0.50.12 DLL matches its expected SHA-256 and retains MelonOptionalDependencies. Known credential patterns, private-key headers and personal build paths were checked in tracked text and in distributable artifacts. No test probes, fixtures, or local profiles are packaged.

## Automated regression

| Suite | Result |
| --- | --- |
| CompatibilityStatusTests | 23/23 |
| BrowseCatalogTests | 19/19 |
| LauncherMessageMotionTests | 21/21 |
| RepositoryConnectionTests | 196/196 |
| Total | 259/259, all exit codes 0 |

The repository and dependency suite used the production catalog snapshot containing 345 records and an isolated fixture. Tests cover source identity, version and provider selection, dependency equivalence and invalidation, package evidence, recovery and compatibility rules. Offline recovery was also exercised using the packaged script with an original v1.4.4 backup and final v1.4.5 DLL in a test directory. The corrupt backup was rejected with a failing exit code. Both legitimate restorations matched the expected hashes and the config hash remained identical.

## Real game tests with the final DLL

The test ran in an isolated copy of Steam's The Long Dark 2.61 with MelonLoader 0.7.2 and a 44-entry mod profile. A new test save created during the previous gameplay audit was used. No original player save was opened by the test.

- Cold startup with an empty catalog cache: one production catalog JSON request, zero GitHub REST requests, one dependency scan. Manager loaded as v1.4.5 and reported successful initialization.
- Manual Refresh with unchanged dependencies: one catalog JSON request, zero GitHub REST requests, one dependency scan. Verify Packages ran one dependency scan without another catalog request.
- Load Game and return to the main menu: normal scene entry and return, correct gameplay and main-menu lifecycle messages, reactivated overlay and ordinary Quit. During 15 seconds of stable gameplay, 3,228 frames were measured. Manager callback time was approximately 1.225 µs/frame, GC allocation 0 bytes/frame, observed Manager work entries 0, managed HTTP requests 0. The measurement covers steady gameplay and not explicitly requested operations already in flight.
- About: final rendered version 1.4.5; 26 combinations of theme, snow setting and display resolution passed (all six themes at 3840×2160 and 1600×1000; Midnight at 1280×720). Both dividers and all lower content remained reachable with the existing scroll view. The first version assertion ran before UI initialization and failed in the test probe; the corrected post-render assertion and all 26 cases passed on the same final DLL.
- The SharpCompress missing-dependency warning did not appear in the final MelonLoader log. Previous real archive regression evidence remains applicable; the bundled archive assembly is unchanged.

The original Steam profile was checked before and after the isolated tests. All 4,614 files remained present. Only the Unity shader usage statistic and console log changed. Original mods, user settings (including the NoSync game settings folder), saves and Manager data retained their hashes.

## Open checks and known limitations

- The public v1.4.4 → v1.4.5 update application is reserved for the user's own test after publication and live catalog propagation. Detection, review, confirmation, file application and restart are distinct results. No success claim is made for an update the user has not yet applied.
- The final release does not change OAuth, archive safety, transaction handling, or the existing package selection and verification rules. The earlier comprehensive v1.4.4 live regression remains the reference for those unchanged paths; a new complete OAuth device authorization, injected recovery failures, native Alt+Tab stall diagnosis, or every individual third-party package installation was not repeated on this maintenance DLL.
- The previously documented Alt+Tab AppHang root cause remains undetermined. Open first-frame, texture preparation, and main-thread SHA-256 performance items remain tracked in BUG-AUDIT.md.
