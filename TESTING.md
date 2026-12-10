# v0.9.0 Beta verification notes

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
