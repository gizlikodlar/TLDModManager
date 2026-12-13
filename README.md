# TLD Mod Manager

[![Version](docs/badges/version.svg)](https://github.com/gizlikodlar/TLDModManager/releases/tag/v1.2.1)
[![Total Downloads](https://img.shields.io/github/downloads/gizlikodlar/TLDModManager/TldModManager.dll?label=Total%20Downloads&displayAssetName=false&color=18743a)](https://github.com/gizlikodlar/TLDModManager/releases)
[![Latest Downloads](https://img.shields.io/github/downloads/gizlikodlar/TLDModManager/v1.2.1/TldModManager.dll?label=Latest%20Downloads&displayAssetName=false&color=28679b)](https://github.com/gizlikodlar/TLDModManager/releases/tag/v1.2.1)
[![Stars](https://img.shields.io/github/stars/gizlikodlar/TLDModManager.svg?style=flat&label=Stars&labelColor=41454a&color=925c00)](https://github.com/gizlikodlar/TLDModManager/stargazers)
[![Watchers](https://img.shields.io/github/watchers/gizlikodlar/TLDModManager.svg?style=flat&label=Watchers&labelColor=41454a&color=6741a6)](https://github.com/gizlikodlar/TLDModManager/watchers)

Manage The Long Dark mods from the game's main menu. Review your installed mods, find releases, and queue supported changes for when the game closes.

[![Download Latest Release](docs/badges/download.svg)](https://github.com/gizlikodlar/TLDModManager/releases/tag/v1.2.1)

The current stable release is v1.2.1 for Steam on Windows.

<img src="docs/images/main-menu-overlay.jpg" width="960" alt="Mod Manager open on The Long Dark main menu">

*Screenshots show the v1.2.1 interface in Steam.*

## New in v1.2.1

- **Catalog-first update checks.** For eligible catalog entries, Mod Manager uses the community catalog version to discover updates. GitHub covers other release streams and verifies publisher metadata and asset checksums before installation.
- **Persistent GitHub cache.** Release metadata is reused across game sessions. When GitHub imposes a cooldown, previously verified information can stay visible and missed repositories get priority after the reset.
- **Safer file operations.** The exit helper verifies backups and writes a transaction journal. Supported interrupted DLL, managed ZIP and dependency operations can be completed or rolled back.
- **Verified package import.** Eligible manually installed ZIPs can be imported by comparing their contents with the publisher's archive. Early-load plugins and packages with ambiguous ownership remain protected.
- **Interface improvements.** Browse Mods shows loading status and can retry failed catalog requests. Package errors include expected and detected details when available. Dialog buttons have better spacing.

### GitHub API Quota

Open **Mods → Global Settings → GitHub API Quota**, between **Update Checks** and **Color Theme**. The page shows the remaining requests, request limit, local reset time and cooldown from existing GitHub responses. Values are shown as **Unknown** until the corresponding headers have been received. Opening the page sends no requests. GitHub sign-in is unnecessary.

<img src="docs/images/github-api-quota.jpg" width="660" alt="GitHub API Quota in Global Settings showing the reported quota and cooldown">

## Key Features

### Browse & Install

- Browse the [tldmods.net community catalog](https://tldmods.net/) from the game's main menu and install supported mods without copying DLLs by hand.
- See recognized mods already installed in the Mods folder, including those installed manually.
- Install supported releases from GitHub or choose a local DLL or supported ZIP.

### Mod Management

- Enable, disable, update, reinstall, and uninstall supported mods from one panel.
- Review changes before confirming them, then apply queued operations with a single game restart.

### Automatic Updates

- Connect manually installed mods to verified GitHub releases, including mods outside the community catalog.
- Check for new releases automatically and see in-game update notifications and counts.
- Choose **Update** or **Update All** to review and approve downloads. Apply verified updates on restart.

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
- Verify downloads and use the release's offline recovery tools if the game cannot start.

### Package and file verification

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


The panel lists detected mods and their installed versions. Its update indicator checks known GitHub sources in the background. Click the refresh icon to run another check. Click a mod's gear beside its version to open **Manage Mod**.

- **Enable or disable.** Use a row's switch. The manager moves disabled DLLs into its reserved folder and returns them to their original path when enabled. Switching back before exit cancels the pending switch change.
- **Update.** Choose **Update** for a particular release, or **Update All** for updates with sufficient compatibility evidence. Follow the per-mod download and verification status. A staged transfer can be canceled before it is applied.
- **Rollback.** Open **Manage Mod** and select **Restore** beside a previous version. A verified local backup can be used offline. A remote release must pass the same verification as an update.
- **Apply.** Quit normally, or use **Restart Game** to close the game, apply the queued operations and reopen it through Steam.

<img src="docs/images/manage-mod-version-history.jpg" width="580" alt="Manage Mod window with version history and local backup">

<details>
<summary>See the reinstall confirmation</summary>

<img src="docs/images/confirm-reinstall.jpg" width="620" alt="Confirmation for reinstalling the installed mod version">

</details>

<details>
<summary>See a queued change before restart</summary>

<img src="docs/images/disable-pending.jpg" width="520" alt="Disable Pending (Restart Required) with Cancel and Restart Game controls">

</details>

### Repository connections and local mods


Use **Connect Repository** or **Edit Repository** to supply a GitHub repository, choose an exact DLL asset, and optionally set a release tag prefix or include pre-releases. If the installed version is missing from the release stream, Mod Manager can verify a published DLL for the same mod and ask you to confirm the publisher before saving the connection. The downloaded DLL must match the published SHA-256, assembly, mod name, author, and declared version. A hash mismatch for an existing matching version is rejected. Separate DLLs in the same repository can use different settings. **Disconnect** removes online tracking for that mod.

<img src="docs/images/connect-repository-form.jpg" width="660" alt="Repository editor with GitHub URL, release asset, tag prefix and pre-release controls">

<img src="docs/images/repository-connected.jpg" width="660" alt="Verified Smart Fire Starting repository with its selected DLL asset">

**Local Mod** entries can be enabled, disabled, backed up, restored and uninstalled. **Update from File** opens a local DLL picker and verifies the replacement against the installed assembly.

### Compatibility and update status

**Up to date** describes release availability. Browse Mods separately shows **Working**, **Still Working**, **Not Tested**, **Not Working**, or **Unknown** for the detected game version. A confirmed incompatibility blocks catalog installation. Untested or unknown compatibility can be reviewed before installation.

## Add and remove mods

<img src="docs/images/add-mod-menu.jpg" width="620" alt="Add Mod menu in the game">

Use **+ Add Mod** in the footer.

| Option | What it does |
| --- | --- |
| **Install from File** | Select a single DLL from your computer and review its identity, requirements and target. |
| **Install from GitHub** | Enter a repository URL, select an official DLL asset and release, then review the verified package. |
| **Browse Mods** | Search and filter the community catalog by compatibility, installation status, availability, and category. Inspect publisher, version, and dependencies. Supported DLLs can be queued from the catalog. |
| **Restore Uninstalled Mods** | Reinstall a previously removed mod from a verified local backup. |

In **Browse Mods**, combine text search with the filter controls beneath the search box. The result count updates as you narrow the list. **Working** includes **Still Working**, and the installation filter reflects queued installs and removals. Sort by **Name (A–Z)**, **Name (Z–A)**, or **Recently Updated** using catalog dates. Entries without a listed date appear last. **Reset Filters** restores the default filters and sort order.

<img src="docs/images/browse-mods-catalog.jpg" width="620" alt="Browse Mods showing catalog entries, compatibility labels, and install availability">

<img src="docs/images/restore-uninstalled-mods.jpg" width="620" alt="Restore Uninstalled Mods showing a verified local backup">

Under **Manage Mod**, choose **Uninstall Mod** and confirm. A pending uninstall can be canceled before the game closes. Uninstall preserves the mod's settings, its repository connection and a verified DLL backup. The manager's own uninstall and disable controls are locked.

<img src="docs/images/review-installation.jpg" width="620" alt="Review Installation with dependency and restart details">

<img src="docs/images/review-uninstallation.jpg" width="620" alt="Review Uninstallation with backup and restart information">

## Verification and recovery

Mod Manager inspects DLL metadata without executing the candidate. It checks declared dependencies and runtime requirements, rejects filename and assembly conflicts, and verifies online asset length and SHA-256. Compatibility checks use available metadata and cannot predict every runtime failure. Existing DLLs are backed up before replacement or removal. The exit helper verifies file hashes again after the game process closes.

> [!IMPORTANT]
> Wait for the file helper to finish before clicking **Play** in Steam. **Restart Game** launches the game after the helper finishes. A manual launch can race with file operations because Steam and MelonLoader do not share the transaction lock. If the manager reports an interrupted operation, close the game and use the recovery prompt on the next launch. A controlled collision preserved verified copies and the recovery plan. The exact cause of the earlier v1.2.0 report involving 33 DLLs remains unconfirmed. Use v1.2.1 in place of the withdrawn v1.2.0 build.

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

**Refresh and GitHub limits:** Mod Manager stores successful GitHub release metadata across game sessions. A rate limit delays new network requests until the reset time. Previously verified information can remain visible, while remote changes still require source and file validation.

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
