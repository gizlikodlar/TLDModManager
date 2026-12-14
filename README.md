# TLD Mod Manager

[![Version](docs/badges/version.svg)](https://github.com/gizlikodlar/TLDModManager/releases/tag/v1.3.0)
[![Total Downloads](https://img.shields.io/github/downloads/gizlikodlar/TLDModManager/TldModManager.dll?label=Total%20Downloads&displayAssetName=false&color=18743a)](https://github.com/gizlikodlar/TLDModManager/releases)
[![Latest Downloads](https://img.shields.io/github/downloads/gizlikodlar/TLDModManager/v1.3.0/TldModManager.dll?label=Latest%20Downloads&displayAssetName=false&color=28679b)](https://github.com/gizlikodlar/TLDModManager/releases/tag/v1.3.0)
[![Stars](https://img.shields.io/github/stars/gizlikodlar/TLDModManager.svg?style=flat&label=Stars&labelColor=41454a&color=925c00)](https://github.com/gizlikodlar/TLDModManager/stargazers)
[![Watchers](https://img.shields.io/github/watchers/gizlikodlar/TLDModManager.svg?style=flat&label=Watchers&labelColor=41454a&color=6741a6)](https://github.com/gizlikodlar/TLDModManager/watchers)

Manage The Long Dark mods from the game's main menu. Review your installed mods, find releases, and queue supported changes for when the game closes.

[![Download Latest Release](docs/badges/download.svg)](https://github.com/gizlikodlar/TLDModManager/releases/latest)

<img src="docs/images/v1.3.0/main-panel.jpg" width="960" alt="Mod Manager open on The Long Dark main menu">

## Key Features

### Browse & Install

- Browse **Community Mods**, which uses [tldmods.net](https://tldmods.net/) records with GitHub release metadata, or switch to **gizlikodlar's collection**. Install supported packages from either tab.
- See recognized mods already installed in the Mods folder, including those installed manually.
- Install supported releases from GitHub or choose a local DLL or supported ZIP.
- Import eligible manually installed ZIP packages by verifying their files against the publisher's archive. Early-load plugins and packages with uncertain ownership retain their protections.

### Mod Management

- Enable, disable, update, reinstall, and uninstall supported mods from one panel.
- Review changes before confirming them, then apply queued operations with a single game restart.

### Update Checks

- Connect manually installed mods to verified GitHub releases, including mods outside the community catalog.
- Discover updates for eligible mods from the community catalog. Other release streams and catalog fallbacks use GitHub.
- See update notifications in the game. GitHub release metadata is cached across game sessions, and repositories skipped during a cooldown are prioritized after the reset.
- Choose **Update** or **Update All** to review and approve downloads. Apply verified updates on restart.

- View the [GitHub API quota](#github-api-quota) in Global Settings.

### Smart Dependency Management

- Find missing required dependencies and include supported downloads in the installation review.
- Review which dependent mods will be disabled when you uninstall a required dependency.
- When re-enabling a dependent mod, include required mods that are disabled or offer to reinstall missing dependencies when a supported catalog release is available.

### Game Version Compatibility

- See compatibility for the detected game version: **Working**, **Still Working**, **Not Tested**, **Not Working**, or **Unknown**.
- Check update availability separately from game compatibility.

### Safety, Backups & Recovery

- Back up supported mods before updates and removals. Restore previous versions or recover uninstalled mods from backup.
- Preserve settings during supported package removal and restoration.
- Track owned package files and block partial changes to verified manual multi-file installations.
- Keep a transaction journal and verify backups with SHA-256. Complete or roll back supported interrupted DLL, managed ZIP and dependency operations.
- Verify downloads and use the release's offline recovery tools if the game cannot start.

### Package and file verification

When a local DLL matches a cached official release by SHA-256, the installation review can identify its publisher repository and compare versions using the existing catalog cache. Inventory changes use current cached metadata first and check only the affected repository when automatic update settings permit.

Install from File shows the selected file and the mod metadata read from the validated DLL. If the installed MelonLoader build differs from the tested build, the review shows the compatibility warning before you approve the operation. Declared minimum or exact version requirements and unresolved assembly references block installation when the installed loader does not satisfy them.

<img src="docs/images/v1.3.0/package-verification.jpg" width="620" alt="Package Verification showing the verified publisher checksum, DLL identity and tested loader version">

<img src="docs/images/v1.3.0/local-package-verification.jpg" width="620" alt="Install from File verification with selected DLL, publisher, mod version and MelonLoader warning">

Supported ZIP packages contain one mod DLL and its companion files. Mod Manager tracks package ownership and verifies files before applying changes. **Update from File** accepts a complete ZIP for an installed managed package.

The validator checks assembly identity and version against the installed runtime and the planned mod environment. A GitHub asset without a published SHA-256 is unavailable for automatic installation. The manager's local update and backup machinery is available for controlled testing. Development builds are excluded from public self-update distribution.

### Verification

Steam testing covered normal Quit with pending work, Quit during ZIP verification, repeated Restart Game, a two-mod Update All with official assets, and Complete and Rollback for interrupted package and dependency operations. See [TESTING.md](TESTING.md) for scope and remaining limitations.

## Requirements and installation

| Requirement | Supported setup |
| --- | --- |
| The Long Dark | Steam on Windows, tested on 2.61 |
| MelonLoader | [0.7.2](https://github.com/LavaGang/MelonLoader/releases/tag/v0.7.2) |
| Other mods and DLC | None required. Mod Settings is optional |

1. Close The Long Dark.
2. Download `TldModManager.dll` from the stable release. The optional ZIP includes the same DLL, its checksum, and offline recovery files.
3. In Steam, select **The Long Dark → Manage → Browse local files**. Copy the DLL into the game's `Mods` folder.
4. Launch the game and select **Mods** in the lower-right corner of the main menu.

The DLL includes the exit helper and interface resources. MelonLoader is installed separately.


## Manage installed mods

<img src="docs/images/v1.3.0/launcher-idle.jpg" width="240" alt="Mods launcher with no notifications"> <img src="docs/images/v1.3.0/launcher-pending.jpg" width="300" alt="Mods launcher showing one pending change">

The launcher shows separate counts for available updates, changes awaiting restart, and failed operations. The bell opens **Notification Center**, where you can review new updates, dependency warnings, and completed transactions. Use **View Pending Changes** to open the current queue. Reversing a pending switch uses **Confirm Cancellation** and takes effect immediately.


The panel lists detected mods and their installed versions. Its update indicator checks known GitHub sources in the background. Click the refresh icon to run another check. Click a mod's gear beside its version to open **Manage Mod**.

- **Enable or disable.** Use a row's switch. The manager moves disabled DLLs into its reserved folder and returns them to their original path when enabled. Switching back before exit cancels the pending switch change.
- **Update.** Choose **Update** for a particular release, or **Update All** for updates with sufficient compatibility evidence. Follow the per-mod download and verification status. A staged transfer can be canceled before it is applied.
- **Rollback.** Open **Manage Mod** and select **Restore** beside a previous version. A verified local backup can be used offline. A remote release must pass the same verification as an update.
- **Apply.** Quit normally, or use **Restart Game** to close the game, apply the queued operations and reopen it through Steam.

<img src="docs/images/v1.3.0/manage-mod.jpg" width="580" alt="Manage Mod window with version history and local backup">

<details>
<summary>See the reinstall confirmation</summary>


</details>

<details>
<summary>See a queued change before restart</summary>


</details>

### Notifications and cancellation

New notification toasts stay visible until opened or dismissed. Select Mods to dismiss the toast and open the panel, or select the toast to open Notification Center. Dismissing a toast preserves unread notifications. Unopened toasts return at the main menu and after a game restart.

<img src="docs/images/v1.3.0/notification-toast.jpg" width="380" alt="Midnight new notification toast above the Mods launcher">

<img src="docs/images/v1.3.0/notifications.jpg" width="620" alt="Notification Center with Restart required and View Pending Changes">

<img src="docs/images/v1.3.0/confirm-cancellation.jpg" width="620" alt="Confirm Cancellation shows which pending operation will be removed">

### Repository connections and local mods


Use **Connect Repository** or **Edit Repository** to supply a GitHub repository, choose an exact DLL asset, and optionally set a release tag prefix or include pre-releases. If the installed version is missing from the release stream, Mod Manager can verify a published DLL for the same mod and ask you to confirm the publisher before saving the connection. The downloaded DLL must match the published SHA-256, assembly, mod name, author, and declared version. A hash mismatch for an existing matching version is rejected. Separate DLLs in the same repository can use different settings. **Disconnect** removes online tracking for that mod.



**Local Mod** entries can be enabled, disabled, backed up, restored and uninstalled. **Update from File** opens a local DLL picker and verifies the replacement against the installed assembly.

### Compatibility and update status

**Manage Mod** identifies the version source, available sources and compatibility source. Publisher compatibility results apply to the specific release tested. **Last Tested** shows the game and loader versions when that information is available.

**Up to date** describes release availability. Browse Mods separately shows **Working**, **Still Working**, **Not Tested**, **Not Working**, or **Unknown** for the detected game version. A confirmed incompatibility blocks catalog installation. Untested or unknown compatibility can be reviewed before installation.

## Add and remove mods

**Restore Uninstalled Mods** can restore eligible archives or permanently delete them after confirmation. **Delete All Backups** shows how many archives can be deleted and how many are kept. Archives with saved user settings and backups needed by pending work or recovery are protected.

<img src="docs/images/v1.3.0/add-mod.jpg" width="620" alt="Add Mod menu in the game">

Use **+ Add Mod** in the footer.

| Option | What it does |
| --- | --- |
| **Install from File** | Select a single DLL from your computer and review its identity, requirements and target. |
| **Install from GitHub** | Enter a repository URL, select an official DLL asset and release, then review the verified package. |
| **Browse Mods** | Search and filter the community catalog by compatibility, installation status, availability, and category. Inspect publisher, version, and dependencies. Supported DLLs can be queued from the catalog. |
| **Restore Uninstalled Mods** | Reinstall a previously removed mod from a verified local backup. |

In **Browse Mods**, combine text search with the filter controls beneath the search box. The result count updates as you narrow the list. **Working** includes **Still Working**, and the installation filter reflects queued installs and removals. Sort by **Name (A–Z)**, **Name (Z–A)**, or **Recently Updated** using catalog dates. Entries without a listed date appear last. Blue GitHub README links open the publisher documentation. **Reset Filters** restores the default filters and sort order.

<img src="docs/images/v1.3.0/community-mods.jpg" width="620" alt="Browse Mods showing catalog entries, compatibility labels, and install availability">

TLD Mod Manager appears in the publisher collection. Select **Installed** on its row to open **Manage Mod**, or use **GitHub README** to open the official project. Its updates follow the verified self-update path. MelonLoader versions omit a zero fourth component and preserve nonzero build revisions.

<img src="docs/images/v1.3.0/publisher-collection.jpg" width="620" alt="Browse Mods with gizlikodlar's collection selected">

<img src="docs/images/v1.3.0/publisher-collection-installed.jpg" width="620" alt="The official manager listing with its clickable Installed label and GitHub link">

<img src="docs/images/v1.3.0/self-update-manage-mod.jpg" width="620" alt="The manager details show MelonLoader 0.7.2 and the official project link">

<img src="docs/images/v1.3.0/restore-uninstalled.jpg" width="620" alt="Restore Uninstalled Mods showing a verified local backup">

Under **Manage Mod**, choose **Uninstall Mod** and confirm. A pending uninstall can be canceled before the game closes. Uninstall preserves the mod's settings, its repository connection and a verified DLL backup. The manager's own uninstall and disable controls are locked.



<img src="docs/images/v1.3.0/delete-backup-confirm.jpg" width="620" alt="Confirmation for deleting one archived backup">

<img src="docs/images/v1.3.0/delete-all-backups-confirm.jpg" width="620" alt="Bulk deletion review with included and protected backup counts">

## Global Settings

Open the gear menu in the **Mods** panel to find these settings.

### Update Checks

New installations check automatically each time the main menu is entered, including disabled mods, and reuse valid cached metadata. **Reset to Default** restores those checks, turns on notification toasts, and selects Midnight after **Apply**. Saved choices are preserved on upgrade.

Turn automatic checks on or off, choose a minimum interval between checks, and decide whether they include disabled mods.

<img src="docs/images/v1.3.0/update-checks.jpg" width="660" alt="Update Checks settings with automatic checks, intervals and the disabled mods toggle">

### GitHub API Quota

See remaining requests, the request limit, local reset time and cooldown. Values come from existing GitHub responses. Opening the page sends no requests.

<img src="docs/images/v1.3.0/github-quota.jpg" width="660" alt="GitHub API Quota in Global Settings showing the reported quota and cooldown">

### Color Theme

Midnight is the default for new installations. Existing theme choices and custom HEX colors are preserved.

Choose a preset or expand **Custom** to edit individual colors. Preview changes before applying them.

<img src="docs/images/v1.3.0/color-theme.jpg" width="660" alt="Color Theme settings showing the available presets and the Custom option">

### What's New

Open **What's New** from the main panel header to review the changes in this build.

<img src="docs/images/v1.3.0/whats-new.jpg" width="620" alt="What's New with the v1.3.0 release summary">

## Verification and recovery

Mod Manager inspects DLL metadata without executing the candidate. It checks declared dependencies and runtime requirements, rejects filename and assembly conflicts, and verifies online asset length and SHA-256. Compatibility checks use available metadata and cannot predict every runtime failure. Existing DLLs are backed up before replacement or removal. The exit helper verifies file hashes again after the game process closes.

> [!IMPORTANT]
ZIP extraction rejects encrypted entries and verifies the ZIP CRC-32 of each extracted file. Split archives and ZIP64 directory records require manual installation.

> Wait for the file helper to finish before clicking **Play** in Steam. **Restart Game** launches the game after the helper finishes. A manual launch can race with file operations because Steam and MelonLoader do not share the transaction lock. If the manager reports an interrupted operation, close the game and use the recovery prompt on the next launch. A controlled collision preserved verified copies and the recovery plan. The exact cause of the earlier v1.2.0 report involving 33 DLLs remains unconfirmed. Use the latest stable release in place of the withdrawn v1.2.0 build.

| Location under the game folder | Contents |
| --- | --- |
| `UserData/TldModManager/Backups` | Previous versions saved before updates and switches |
| `UserData/TldModManager/Uninstalled` | Verified copies of uninstalled mods |
| `UserData/TldModManager/Disabled/Mods` | Disabled DLLs |
| `UserData/TldModManager/Operations.log` | File operations and recovery details |
| `MelonLoader/Latest.log` | Loader and startup diagnostics |

If a mod is present on disk but failed to register, look for **Failed to Load**. From the main menu, a supported DLL in this state can be disabled, uninstalled or rolled back to a local backup.

If the game crashes before reaching the main menu, close it completely, check `MelonLoader/Latest.log`, and move the suspect DLL out of the active `Mods` or `Plugins` folder. A verified backup can be copied back to its original DLL path with the game closed. As a startup diagnostic, MelonLoader 0.7.2 accepts `--no-mods` in Steam launch options. This also disables Mod Manager for that launch. Remove the option before normal modded play. [MelonLoader 0.7.2 documentation](https://github.com/LavaGang/MelonLoader/blob/v0.7.2/README.md)

See [TESTING.md](TESTING.md) and the [release checklist](STABLE-CHECKLIST.md) for verification evidence and open tests.

### Recover Mod Manager after a failed self-update

The release ZIP includes an [offline recovery guide and script](RECOVERY.md). Close the game and select a verified backup from your installation. Recovery retains the previous DLL and leaves settings and source links in UserData.

## Troubleshooting

**Refresh and GitHub limits:** During a cooldown, previously verified information may remain visible. Check [GitHub API Quota](#github-api-quota) for the reset time. Remote changes still require source and file validation.

**Repository not found:** Try the repository URL in the form `https://github.com/owner/repository`. Use **Find DLLs**, choose the asset for your installed mod, and select **Verify & Save**. For projects that publish several DLLs, check the exact asset, tag prefix, and pre-release setting.

**A change is pending:** Changes apply when the game exits. Use **Cancel** beside the pending operation to keep the current state.

## Feature status

| Feature | Current source and verification |
| --- | --- |
| Single-DLL management | Available in the stable release. |
| ZIP installation | Supported for layouts with one mod DLL and companion files. Install, update, rollback, uninstall, restore, and activation were verified with a Steam test package. |
| Multi-file packages | Supported within those managed ZIP layouts. Arbitrary multi-DLL bundles, loose multi-file releases, and shared-file layouts remain outside that scope. |
| File ownership manifests | Implemented for managed ZIP packages. The exit helper records a package inventory under UserData and uses it for managed replacement, removal, and restore. |
| Manager self-update | Official release matching, download verification, and post-exit replacement are included in v1.0.0. A controlled local HTTP download passed staging, Steam restart into a newer QA build, and offline recovery to the original DLL. Official GitHub release discovery was validated separately; an official-channel upgrade has not been observed. |
| External recovery | An independent [PowerShell recovery script](RECOVERY.md) is bundled with the release ZIP. Verified restore and corrupt-backup rejection were tested in isolation, and verified restore was also tested on the Steam installation. |

Unsupported catalog layouts remain visible for inspection. For a multi-file entry marked Unavailable, use **View GitHub Releases** when a valid publisher address is listed. Follow the publisher's installation instructions.

When the installed DLL is verified against its connected repository and exactly matches a multi-file catalog entry, Mod Manager blocks partial updates, reinstalls, restores and removal unless it owns the package. Update All skips the protected entry. For an unlisted or unverified manual package, Mod Manager cannot establish file ownership. Use the publisher instructions for the whole package, particularly if its main DLL is directly under Mods.

## Build and license

Use PowerShell with a local The Long Dark installation containing MelonLoader and its generated IL2CPP assemblies. Run `Build.ps1` with a .NET SDK installed. For a custom installation supply `-GameDir`, `-RuntimeDir` or `-Compiler`. Output is written to `dist/TldModManager.dll`.

TLD Mod Manager is free for personal use under the [project license](LICENSE). The icons are covered by the [Lucide license](assets/lucide/LICENSE). This is an unofficial community project.

Report problems through [GitHub Issues](https://github.com/gizlikodlar/TLDModManager/issues). Include the game, MelonLoader and mod versions, reproduction steps, and relevant log excerpts.

[Latest Release](https://github.com/gizlikodlar/TLDModManager/releases/latest) · [Changelog](CHANGELOG.md)
