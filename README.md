# TLD Mod Manager

[![Version](docs/badges/version.svg)](https://github.com/gizlikodlar/TLDModManager/releases/tag/v0.9.0)
[![Total Downloads](https://img.shields.io/github/downloads/gizlikodlar/TLDModManager/TldModManager.dll?label=Total%20Downloads&displayAssetName=false&color=18743a)](https://github.com/gizlikodlar/TLDModManager/releases)
[![Latest Downloads](https://img.shields.io/github/downloads/gizlikodlar/TLDModManager/v0.9.0/TldModManager.dll?label=Latest%20Downloads&displayAssetName=false&color=28679b)](https://github.com/gizlikodlar/TLDModManager/releases/tag/v0.9.0)
[![Stars](https://img.shields.io/github/stars/gizlikodlar/TLDModManager.svg?style=flat&label=Stars&labelColor=41454a&color=925c00)](https://github.com/gizlikodlar/TLDModManager/stargazers)
[![Watchers](https://img.shields.io/github/watchers/gizlikodlar/TLDModManager.svg?style=flat&label=Watchers&labelColor=41454a&color=6741a6)](https://github.com/gizlikodlar/TLDModManager/watchers)

Manage The Long Dark mods from the game's main menu. Review your installed mods, find releases, and queue supported changes for when the game closes.

[![Download Latest Release](docs/badges/download.svg)](https://github.com/gizlikodlar/TLDModManager/releases/tag/v0.9.0)

The current downloadable release is v0.9.0 Beta for Windows Steam.

<img src="docs/images/main-menu-overlay.jpg" width="960" alt="Mod Manager open on The Long Dark main menu">

*Screenshots show the current Steam development build. The download above is the v0.9.0 beta.*

## Development source

The following sections describe the current development source. See the feature status table for the scope of the downloadable beta.

The development build adds review dialogs for updates and restores, exact-version **Reinstall from GitHub**, a cached release history for temporary outages, and dependency-aware installation and activation plans. Compatibility information is separate from release availability and reflects the evidence available for the current game and loader.

Supported ZIP packages contain one mod DLL and its companion files. The development build records package ownership, verifies files before application, and preserves backed-up settings during removal and restoration. Package operations are applied after game exit or through **Restart Game**. **Update from File** also supports a complete ZIP for an installed managed package.

The validator checks assembly identity and version against the installed runtime and the planned mod environment. A GitHub asset without a published SHA-256 is unavailable for automatic installation. The manager's local update and backup machinery is available for controlled testing. Development builds are excluded from public self-update distribution.

### Development validation

On the current Windows Steam candidate, a player verified normal startup, the main menu, the Mods panel, Add Mod, and a populated Browse Mods list. The offline recovery script also restored a verified backup on the Steam installation without changing Mod Manager settings. See the [release checklist](STABLE-CHECKLIST.md) for the remaining tests, including a full official-channel upgrade.

## Requirements and installation

| Requirement | Supported setup |
| --- | --- |
| The Long Dark | Steam on Windows, tested on 2.61 |
| MelonLoader | [0.7.2](https://github.com/LavaGang/MelonLoader/releases/tag/v0.7.2) |
| Other mods and DLC | None required by Mod Manager |

1. Close The Long Dark.
2. Download `TldModManager.dll` from the beta release.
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


Use **Connect Repository** or **Edit Repository** to supply a GitHub repository, choose an exact DLL asset, and optionally set a release tag prefix or include pre-releases. The installed DLL must match the selected release stream. Separate DLLs in the same repository can use different settings. **Disconnect** removes online tracking for that mod.

<img src="docs/images/connect-repository-form.jpg" width="660" alt="Connect Repository with GitHub URL, release asset, tag prefix and pre-release controls">

<img src="docs/images/repository-connected.jpg" width="660" alt="Verified Smart Fire Test Kit connection using its own DLL and testkit tag prefix">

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
| **Browse Mods** | Search community ModLists entries and inspect publisher, version, compatibility, dependencies and installed status. Supported DLLs can be queued from the catalog. |
| **Restore Uninstalled Mods** | Reinstall a previously removed mod from a verified local backup. |

<img src="docs/images/browse-mods-catalog.jpg" width="620" alt="Browse Mods showing catalog entries, compatibility labels, and install availability">

<img src="docs/images/restore-uninstalled-mods.jpg" width="620" alt="Restore Uninstalled Mods showing a verified local backup">

Under **Manage Mod**, choose **Uninstall Mod** and confirm. A pending uninstall can be canceled before the game closes. Uninstall preserves the mod's settings, its repository connection and a verified DLL backup. The manager's own uninstall and disable controls are locked.

<img src="docs/images/review-installation.jpg" width="620" alt="Review Installation with dependency and restart details">

<img src="docs/images/review-uninstallation.jpg" width="620" alt="Review Uninstallation with backup and restart information">

## Verification and recovery

Mod Manager inspects DLL metadata without executing the candidate. It checks declared dependencies and runtime requirements, rejects filename and assembly conflicts, and verifies online asset length and SHA-256. Compatibility checks use available metadata and cannot predict every runtime failure. Existing DLLs are backed up before replacement or removal. The exit helper verifies file hashes again after the game process closes.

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

The development repository includes an [offline recovery guide and script](RECOVERY.md). Close the game and select a verified backup from your installation. Recovery retains the previous DLL and leaves settings and source links in UserData. The published beta does not bundle this script.

## Troubleshooting

**Refresh and GitHub limits:** The development build reuses successful GitHub release metadata for five minutes. A rate limit delays new network requests until the reset time. Previously verified information can remain visible, while remote changes still require source and file validation.

**Repository not found:** Try the repository URL in the form `https://github.com/owner/repository`. Use **Find DLLs**, choose the asset for your installed mod, and select **Verify & Save**. For projects that publish several DLLs, check the exact asset, tag prefix, and pre-release setting.

**A change is pending:** Changes apply when the game exits. Use **Cancel** beside the pending operation to keep the current state.

## Feature status

| Feature | Current source and verification |
| --- | --- |
| Single-DLL management | Available in the published beta and current development source. |
| ZIP installation | Implemented in the development source for supported layouts with one mod DLL and companion files. The full live package regression matrix is open. |
| Multi-file packages | Supported within those managed ZIP layouts. Arbitrary multi-DLL bundles, loose multi-file releases, and shared-file layouts remain outside that scope. |
| File ownership manifests | Implemented for managed ZIP packages. The exit helper records a package inventory under UserData and uses it for managed replacement, removal, and restore. |
| Manager self-update | Official release matching, download verification, and post-exit replacement are implemented in the development source. A controlled local HTTP download passed staging, Steam restart into a newer QA build, and offline recovery to the original DLL. Official GitHub release discovery was validated separately; an official-channel upgrade has not been observed. |
| External recovery | An independent [PowerShell recovery script](RECOVERY.md) is available from the repository. Verified restore and corrupt-backup rejection were tested in isolation, and verified restore was also tested on the Steam installation. The published beta does not bundle the script. |

Unsupported catalog layouts remain visible for inspection. For a multi-file entry marked Unavailable, use **View GitHub Releases** when a valid publisher address is listed. Follow the publisher's installation instructions.

When the installed DLL is verified against its connected repository and exactly matches a multi-file catalog entry, Mod Manager blocks partial updates, reinstalls, restores and removal unless it owns the package. Update All skips the protected entry. For an unlisted or unverified manual package, Mod Manager cannot establish file ownership. Use the publisher instructions for the whole package, particularly if its main DLL is directly under Mods.

## Build and license

Use PowerShell with a local The Long Dark installation containing MelonLoader and its generated IL2CPP assemblies. Run `Build.ps1` with a .NET SDK installed. For a custom installation supply `-GameDir`, `-RuntimeDir` or `-Compiler`. Output is written to `dist/TldModManager.dll`.

TLD Mod Manager is free for personal use under the [project license](LICENSE). The icons are covered by the [Lucide license](assets/lucide/LICENSE). This is an unofficial community project.

Report problems through [GitHub Issues](https://github.com/gizlikodlar/TLDModManager/issues). Include the game, MelonLoader and mod versions, reproduction steps, and relevant log excerpts.
