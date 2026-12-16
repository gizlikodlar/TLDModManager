# Verification record

## v1.4.0

The isolated upgrade test used the exact published v1.3.2 DLL and its embedded helper. It verified the v1.4.0 replacement, rejected a checksum mismatch, preserved local settings and restored the official v1.3.2 DLL with offline recovery.

After publication, the v1.3.2 official updater found v1.4.0 on GitHub and downloaded the exact published DLL. Its subsequent dependency review rejected the embedded SharpCompress library. Users upgrading from v1.3.2 should replace the DLL manually.

The final candidate started in Steam on Windows with The Long Dark 2.61 and MelonLoader 0.7.2. Isolated checks covered package integrity and repair, dependency operations, rollback, recovery and clean-cache catalog access. Live verification covered GitHub Device Flow and publishing compatibility results from Developer Tools through the central catalog. The standalone DLL matches the DLL in the main download ZIP by SHA-256.

## v0.9.0 Beta verification notes

## Verified before publication

- Steam Windows and The Long Dark 2.61 with MelonLoader 0.7.2. Existing mods were present during the game tests.
- In the game UI, GitHub validation reported invalid URLs, missing repositories or release files, an empty suitable-asset list, and a SHA-256 mismatch. The hash-mismatch test deliberately altered the expected digest of a real download in the test harness.
- A real Smart Fire Starting update reached Downloading and Pending Restart, then installed the official DLL after game exit.
- A loader-rejected test DLL appeared as Failed to Load. A test harness exercised the disable queue and applied a local rollback after exit. The restored DLL matched its backup by SHA-256.
- The beta package was inspected for its embedded Windows exit helper, UI icons and icon license. The package DLL and installed beta DLL matched by SHA-256.

## Pending or partially verified

Windows window focus was inconsistent in the automated UI session. Full beta UI verification is pending for a valid repository belonging to another mod, a wrong replacement DLL, corrupt or non-mod DLLs, missing required dependencies, and explicit game or MelonLoader version incompatibility. The Windows picker was previously exercised during development, but the full negative-input matrix was not completed in the beta UI.

The failed-load disable queue and local rollback were verified through the live test harness. Click-through verification of disable, uninstall and rollback for a failed-load entry remains pending. A game startup test with only Mod Manager installed was not performed. Startup crash recovery instructions are based on available diagnostics and documented MelonLoader options.

The readme describes available controls and supported scope. Screenshots show the real in-game interface.

## v1.2.1 reported package cases

| Case | Status | Evidence and remaining work |
| --- | --- | --- |
| AudioCore 3.1.5 under Plugins | Reproduced in isolated package fixture | The publisher DLL derives from MelonPlugin. Inventory can list it, while the activation path accepts Mods DLLs and manager-owned archives. Keep the lock. Clarify the tooltip and verify dependency and early-load behavior before considering a plugin-aware move operation. |
| Place Item Scroll 1.0.0 manually extracted | Reproduced in isolated package fixture | The original ZIP contains a nested DLL and manifest. Without a manager receipt, both v1.2.0 and v1.2.1 reject activation and omit the package from routine update discovery. Keep unmanaged package protection. Evaluate publisher guidance or explicit, verified package ownership as a separate feature. |
| Place Item Scroll 1.0.0 with a valid ownership and source receipt | Verified in isolated package fixture | Both builds obtained 1.1.0 from the recorded GitHub Releases response and matched the installed archive digest. v1.2.1 still uses the GitHub fallback for this ZIP. This describes the original v1.2.1 candidate before managed ZIP catalog discovery was added. |

Fixtures use the unmodified publisher DLL and ZIP files with SHA-256 values from their releases. The harness stages the original ZIP in an isolated directory and constructs the ownership and source receipts for the managed case. It does not modify the Steam mod folders or execute either publisher DLL.

### Managed package import follow-up

- Original Place Item Scroll 1.0.0 and 1.1.0 publisher ZIPs passed isolated import, catalog discovery and on-demand digest checks. The existing exit helper applied the 1.1.0 replacement, disabled and re-enabled the complete package, and preserved the settings hash.
- An extra file blocked import without claiming ownership. Early-load plugins remain protected. Live Steam verification of the import dialog and restart is still open.

## Historical v1.2.0 ModData group disable report

The exact cause of the reported disappearance of 33 DLLs and the reported empty backup and disabled folders remains unconfirmed. The v1.2.0 install assets were withdrawn. The v1.2.1 safety tests cover verified copies and recoverable failures in the revised transaction path.

## v1.2.1 final checks

- Regression, compatibility and mixed transaction recovery suites passed on the final source. Mixed recovery covers ZIP replace, install, uninstall, disable and enable with Complete, Rollback, conflict and game-observation cases.
- Steam candidate tests covered Quit during active ZIP verification. An invalid ZIP was rejected without changing the installed package, settings, ownership or companion files.
- Ten sequential Restart Game cycles reached the main menu with new game processes. A separate restart applied a pending switch change. Update All processed two official updates and preserved the verified backups.
- A controlled Steam Play collision preserved a verified source, backup and a recoverable plan. Steam and MelonLoader do not share the helper lock. A manual launch can still see an intermediate file state.
- The final packaged DLL was loaded in Steam to verify the updated What's New and GitHub API Quota pages.
