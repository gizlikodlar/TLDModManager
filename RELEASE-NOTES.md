# TLD Mod Manager v1.4.0

Manage more package types, check installed files and review changes before they apply.

### Multi-file Package Support

Install and manage supported packages with companion files, including eligible ZIP, 7z and ModComponent releases. Backups and removal cover the managed package.

### Package Verification & Repair

Verify installed packages from the main menu and review missing or changed files. Repair restores verified files from the installed release and preserves player settings.

### GitHub Integration & Developer Tools

Sign in with your own GitHub account. Developer Tools shows your eligible releases, publisher compatibility controls and the next scheduled sync in local time.

### Improved Dependency Management

Review missing requirements and the mods affected by removal. Related removals already in the queue can be reviewed and applied together.

### Large Package Support

Install supported DLLs up to 512 MiB and archives up to 1 GiB, with up to 2 GiB of expanded contents.

### Improved Stability & Performance

Package checks run in the background. Failed file operations can be reviewed in recovery, and an invalid package operation can be deferred on normal exit.

### UI Improvements

Read package verification results and notifications, open Manage Mod from a result and reach recovery directly when a pending transaction blocks restart.

### Holiday Snow Animation

Snowfall uses varied flakes and gentle wind. Turn it off under Settings → Effects.

## Install or update

**Upgrade from v1.3.2 by replacing the DLL manually.** The old in-game updater treats v1.4.0's embedded SharpCompress archive library as a missing dependency.

1. Resolve any pending recovery, close the game and wait for the file helper to finish.
2. Download `TldModManager.dll` or extract it from the main ZIP. Verify the download against `SHA256SUMS.txt`.
3. Back up the old DLL outside the game's `Mods` folder and put the new DLL at `Mods/TldModManager.dll`. Launch the game.

Keep `UserData/TldModManager` and `Mods/TldModManager.json` to retain your settings and backups. GitHub sign-in remains associated with your Windows user. The main ZIP includes licenses and offline recovery instructions. A separate offline recovery ZIP is also available.
