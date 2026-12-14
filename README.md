# TLD Mod Manager

[![Version](docs/badges/version.svg)](https://github.com/gizlikodlar/TLDModManager/releases/tag/v1.3.2)
[![Total Downloads](https://img.shields.io/github/downloads/gizlikodlar/TLDModManager/TldModManager.dll?label=Total%20Downloads&displayAssetName=false&color=18743a)](https://github.com/gizlikodlar/TLDModManager/releases)
[![Latest Downloads](https://img.shields.io/github/downloads/gizlikodlar/TLDModManager/v1.3.2/TldModManager.dll?label=Latest%20Downloads&displayAssetName=false&color=28679b)](https://github.com/gizlikodlar/TLDModManager/releases/tag/v1.3.2)
[![Stars](https://img.shields.io/github/stars/gizlikodlar/TLDModManager.svg?style=flat&label=Stars&labelColor=41454a&color=925c00)](https://github.com/gizlikodlar/TLDModManager/stargazers)
[![Watchers](https://img.shields.io/github/watchers/gizlikodlar/TLDModManager.svg?style=flat&label=Watchers&labelColor=41454a&color=6741a6)](https://github.com/gizlikodlar/TLDModManager/watchers)

Manage The Long Dark mods from the game's main menu. Review your installed mods, find releases, and queue supported changes for when the game closes.

[![Download Latest Release](docs/badges/download.svg)](https://github.com/gizlikodlar/TLDModManager/releases/latest)

<img src="docs/images/v1.3.0/main-panel.jpg" width="960" alt="Mod Manager open on The Long Dark main menu">

## Getting started

TLD Mod Manager runs on Windows with the Steam version of The Long Dark. The current release was tested on The Long Dark 2.61 and [MelonLoader 0.7.2](https://github.com/LavaGang/MelonLoader/releases/tag/v0.7.2). Mod Settings is optional.

1. Close the game and download `TldModManager.dll` from the [latest stable release](https://github.com/gizlikodlar/TLDModManager/releases/latest). The optional ZIP includes the same DLL, checksums and an offline recovery script.
2. In Steam, open **The Long Dark > Manage > Browse local files**. Copy the DLL into the game's `Mods` folder.
3. Launch the game and select **Mods** in the lower-right corner of the main menu.

## Find and install mods

### Install from a catalog, GitHub, or a local file

Choose **+ Add Mod** to browse the catalog, select a GitHub release asset, or pick a local DLL or supported ZIP. You can also recover previously removed mods from a verified local backup. Review the installation plan before accepting it.

<img src="docs/images/v1.3.0/add-mod.jpg" width="620" alt="Add Mod menu with file, GitHub, catalog and restore options">

### Search and filter Community Mods

**Community Mods** uses tldmods.net listings enriched with GitHub release metadata. Search by name or combine compatibility, installation, availability and category filters. Sort by name or by the latest date recorded in the catalog. Publisher links open the original documentation, including installation instructions for packages that require manual setup.

<img src="docs/images/v1.3.0/community-mods.jpg" width="620" alt="Community Mods catalog with search, filters and install controls">

### Browse gizlikodlar's collection

Switch to the publisher tab for mods by gizlikodlar. Its compatibility labels apply to the specific release tested by the publisher. TLD Mod Manager also appears here. Select **Installed** on its row to open Manage Mod, or follow **GitHub README** to the project.

<img src="docs/images/v1.3.0/publisher-collection.jpg" width="620" alt="Publisher collection with its five mod listings">

<img src="docs/images/v1.3.0/publisher-collection-installed.jpg" width="620" alt="TLD Mod Manager filtered in the publisher collection with a clickable Installed label">

### Review package identity and requirements

Package Verification shows the selected release, detected mod identity and available checksum evidence. Some eligible releases without a published SHA-256 can be installed with explicit consent after the other checks pass. A published checksum mismatch blocks the operation. Declared loader requirements and unresolved assembly references are checked separately from the publisher's last tested loader version. When a verified release contains a different DLL version, Package Verification shows both versions and flags any pre-release DLL. Install, Update and Update All require explicit approval for these packages. A missing MelonGame declaration requires independent evidence that the mod targets The Long Dark.

<img src="docs/images/v1.3.0/package-verification.jpg" width="620" alt="Package Verification showing publisher checksum, identity and tested MelonLoader version">

**Install from File** displays the selected filename and metadata read from the DLL. When the local SHA-256 matches a cached official release, Mod Manager can identify the repository and compare versions using existing metadata. Managed ZIP packages can also be replaced using **Update from File** with the complete package.

<img src="docs/images/v1.3.0/local-package-verification.jpg" width="620" alt="Local file review showing the selected DLL and MelonLoader compatibility information">

## Manage installed mods

Supported ZIP packages can be up to 512 MiB, with a 2 GiB expanded limit. DLLs are limited to 64 MiB. Packages with multiple DLLs or split layouts require manual installation.

### Versions, compatibility, and dependencies

Open a mod's details to see installed and available versions, source information, dependencies and version history. **Up to date** refers to the mod version. Game compatibility is shown separately as **Working**, **Still Working**, **Not Tested**, **Not Working**, or **Unknown**. A catalog entry confirmed incompatible with the current game version is blocked.

When a required dependency is missing or disabled, **Repair Dependencies** can prepare supported fixes for review. Enable, update and removal operations also account for required dependencies and show related changes before you confirm.

<img src="docs/images/v1.3.0/manage-mod.jpg" width="580" alt="Manage Mod with installed version, compatibility, dependencies and version history">

### Connect a repository and reinstall a release

Use **Connect Repository** to track a manually installed mod through a verified GitHub release stream. When the correct DLL cannot be determined automatically, Asset Selection lists candidate assets for verification. Use **Change Asset** to review a different asset for an existing connection. Separate DLLs in a shared repository retain independent versions, and a new tag with the same binary does not count as an update. **Disconnect** removes online tracking while keeping the installed mod and local backups.

When available, **Reinstall from GitHub** prepares a verified replacement for the installed version. Review the version, source and compatibility notice before confirming. Use **Version History** to restore a verified backup or select a supported older release.

<img src="docs/images/v1.3.0/reinstall-confirmation.jpg" width="620" alt="v1.3.0 Reinstall confirmation before queuing the replacement">

### Queue changes and apply them together

Use the switches to enable or disable supported mods, or choose **Update** or **Update All** to stage verified downloads. Pending rows show what will change when the game closes. Use **Cancel** beside a pending operation to undo it, or choose **Restart Game** to apply queued changes and reopen the game through Steam.

<img src="docs/images/v1.3.0/queued-change.jpg" width="620" alt="v1.3.0 Mods panel showing a queued change and its Cancel action">

### Uninstall, restore, and manage backups

**Uninstall Mod** queues removal and retains settings, the repository connection and a verified backup for supported mods. **Restore Uninstalled Mods** lists eligible local backups you can reinstall. The manager's own uninstall and disable controls are protected.

<img src="docs/images/v1.3.0/restore-uninstalled.jpg" width="620" alt="Restore Uninstalled Mods showing a verified local backup">

Use **Delete** or **Delete All Backups** to remove eligible backups after reviewing the confirmation. Archives with saved settings and backups needed for pending work or recovery are protected.

<img src="docs/images/v1.3.0/delete-backup-confirm.jpg" width="620" alt="Confirmation showing the backup selected for deletion">

<img src="docs/images/v1.3.0/delete-all-backups-confirm.jpg" width="620" alt="Bulk deletion review showing eligible and protected backup counts">

### Update Mod Manager through its official channel

The manager checks its official GitHub release stream and requires a published SHA-256 for self-update. Its Manage Mod page shows the installed version, verified source and version history. The official v1.2.1 build detected v1.3.0 in a post-release check.

<img src="docs/images/v1.3.0/self-update-manage-mod.jpg" width="620" alt="Manage Mod details for TLD Mod Manager with its official GitHub source">

## Notifications and pending changes

### Read the launcher counters

The Mods button shows separate counts for available updates, changes awaiting restart and failed operations. The spinner appears during active checks, downloads, verification and preparation. When idle with no notifications, the launcher shows its icon and label.

<img src="docs/images/v1.3.0/launcher-idle.jpg" width="240" alt="Mods launcher with no notifications"> <img src="docs/images/v1.3.0/launcher-pending.jpg" width="300" alt="Mods launcher showing one pending change">

### Review notifications and toasts

Open the bell to review updates, dependency warnings, failed operations and transaction outcomes. **View Pending Changes** opens the queue. A new-notification toast remains visible until opened or dismissed. Selecting the toast opens Notification Center, while selecting **Mods** dismisses the toast and opens the installed list. Dismissing the toast preserves unread items.

<img src="docs/images/v1.3.0/notifications.jpg" width="620" alt="Notification Center with a Restart Required notice and View Pending Changes">

<img src="docs/images/v1.3.0/notification-toast.jpg" width="380" alt="New notification toast above the Mods launcher">

### Reverse a pending switch change

When reversing a pending switch would cancel work for multiple mods, **Confirm Cancellation** lists the affected changes. A cancellation alone takes effect immediately. Any new queued changes are shown separately and still require a restart.

<img src="docs/images/v1.3.0/confirm-cancellation.jpg" width="620" alt="Confirm Cancellation listing pending changes that will be cleared">

## Global Settings

Open the gear menu in the **Mods** panel.

### Update Checks

Choose when automatic checks run and whether they include disabled mods. Defaults check on every main-menu entry and include disabled mods. Eligible catalog updates and cached GitHub metadata reduce repeated requests. Saved choices are preserved on upgrade.

<img src="docs/images/v1.3.0/update-checks.jpg" width="660" alt="Global Settings Update Checks options">

### GitHub API Quota

See remaining requests, the request limit, the local reset time and cooldown. The page uses headers from existing responses and makes no request of its own.

<img src="docs/images/v1.3.0/github-quota.jpg" width="660" alt="GitHub API Quota settings with request and cooldown information">

### Color Theme

Choose a preset or preview individual HEX colors under **Custom**. Midnight is the default for new installations and **Reset to Default**. An upgrade preserves your selected theme and saved colors.

<img src="docs/images/v1.3.0/color-theme.jpg" width="660" alt="Color Theme settings with preset and Custom options">

### What's New

Open **What's New** in the panel header to see the release summary in-game. The full version history is available in the [changelog](CHANGELOG.md).

<img src="docs/images/v1.3.0/whats-new.jpg" width="620" alt="What's New window with the v1.3.0 summary">

## Verification and recovery

Mod Manager reads DLL metadata without running the candidate. It checks dependency and runtime requirements, verifies published hashes when available and journals file changes. The helper verifies files and backups again after the game exits. Supported interrupted operations can be completed or rolled back.

Supported managed ZIPs contain one mod DLL with its companion files. Package ownership protects those files during updates and removal. Arbitrary multi-DLL bundles, split ZIPs, ZIP64 directory records, encrypted archives, installation variants and layouts with uncertain ownership require manual installation. Follow the publisher's instructions. Use **View GitHub Releases** when a verified publisher link is available.

> [!IMPORTANT]
> Wait for the file helper to finish before clicking **Play** in Steam. **Restart Game** launches the game after the helper finishes. A manual launch can race with the helper because Steam and MelonLoader do not share the transaction lock. If an interrupted operation is reported, review the recovery prompt. The exact cause of the earlier v1.2.0 report involving 33 DLLs remains unconfirmed. Use the latest stable release in place of the withdrawn v1.2.0 build.

| Location under the game folder | What to look for |
| --- | --- |
| `UserData/TldModManager/Backups` | Verified copies of previous versions |
| `UserData/TldModManager/Uninstalled` | Backups of removed mods |
| `UserData/TldModManager/Disabled/Mods` | Disabled DLLs |
| `UserData/TldModManager/Operations.log` | File operations and recovery details |
| `MelonLoader/Latest.log` | Loader and startup diagnostics |

If a mod failed to load, supported entries can be disabled, uninstalled or rolled back. If the game stops before the main menu, close it and check the loader log before moving the suspect DLL out of the active mod folder. The release ZIP includes an independent [offline recovery guide and script](RECOVERY.md) for restoring Mod Manager from a verified local backup.

See [TESTING.md](TESTING.md) for verification scope and remaining limitations.

## Troubleshooting

- **A change is pending.** Quit normally or select **Restart Game** to apply it. Use **Cancel** beside the operation to keep the current state.
- **A repository cannot be verified.** Check the repository URL and choose the DLL for the installed mod. Confirm the release tag prefix and pre-release setting if the repository has several assets.
- **Refresh is waiting for GitHub.** Check [GitHub API Quota](#github-api-quota) for the reset time. Previously verified results can remain visible while new checks are deferred.

## Build and license

Use PowerShell with a local The Long Dark installation containing MelonLoader and its generated IL2CPP assemblies. Run `Build.ps1` with a .NET SDK installed. For a custom installation supply `-GameDir`, `-RuntimeDir` or `-Compiler`. Output is written to `dist/TldModManager.dll`.

TLD Mod Manager is free for personal use under the [project license](LICENSE). The icons are covered by the [Lucide license](assets/lucide/LICENSE). This is an unofficial community project.

Report problems through [GitHub Issues](https://github.com/gizlikodlar/TLDModManager/issues). Include the game, MelonLoader and mod versions, reproduction steps, and relevant log excerpts.

[Latest Release](https://github.com/gizlikodlar/TLDModManager/releases/latest) · [Changelog](CHANGELOG.md)
