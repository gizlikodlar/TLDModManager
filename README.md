# TLD Mod Manager

[![Version](docs/badges/version.svg)](https://github.com/gizlikodlar/TLDModManager/releases/tag/v1.4.8)
[![Steam Only](https://img.shields.io/badge/Platform-Steam%20Only-1b2838?style=flat&logo=steam&logoColor=white&labelColor=41454a)](https://store.steampowered.com/app/305620/The_Long_Dark/)
[![Total Downloads](https://img.shields.io/github/downloads/gizlikodlar/TLDModManager/TldModManager.dll?label=Total%20Downloads&displayAssetName=false&color=18743a)](https://github.com/gizlikodlar/TLDModManager/releases)
[![Latest Downloads](https://img.shields.io/github/downloads/gizlikodlar/TLDModManager/v1.4.8/TldModManager.dll?label=Latest%20Downloads&displayAssetName=false&color=28679b)](https://github.com/gizlikodlar/TLDModManager/releases/tag/v1.4.8)
[![Stars](https://img.shields.io/github/stars/gizlikodlar/TLDModManager.svg?style=flat&label=Stars&labelColor=41454a&color=925c00)](https://github.com/gizlikodlar/TLDModManager/stargazers)
[![Watchers](https://img.shields.io/github/watchers/gizlikodlar/TLDModManager.svg?style=flat&label=Watchers&labelColor=41454a&color=6741a6)](https://github.com/gizlikodlar/TLDModManager/watchers)

Manage The Long Dark mods from the game's main menu. Review installed mods, find releases, and queue supported changes for when the game closes. Verify or repair installed packages from the same menu.

[![Download Latest Release](docs/badges/download.svg)](https://github.com/gizlikodlar/TLDModManager/releases/latest)

<img src="docs/images/v1.4.4/installed-mods.png" width="960" alt="Installed Mods with 21 entries, installed versions, switches, Verify Packages, and restart controls">

*Installed Mods after a verified batch update.*

## Getting started

**Supported Platform: Steam (Windows) only.**

TLD Mod Manager is developed and tested exclusively for the Steam version of The Long Dark on Windows. Other platforms and game distributions are not officially supported.

The reference setup is [The Long Dark](https://store.steampowered.com/app/305620/The_Long_Dark/) 2.61 with [MelonLoader 0.7.2](https://github.com/LavaGang/MelonLoader/releases/tag/v0.7.2). ModSettings integration is optional. Individual mods may require DLC or other mods.

1. In Steam, open **The Long Dark > Manage > Browse local files**. Install MelonLoader for that copy of the game, launch once to let it initialize, then close the game.
2. Download `TldModManager.dll` from the [latest stable release](https://github.com/gizlikodlar/TLDModManager/releases/latest). The optional ZIP includes the same DLL and an offline recovery guide and script.
3. Compare the DLL or ZIP with `SHA256SUMS.txt` from the same release. In PowerShell, run `Get-FileHash -Algorithm SHA256 .\TldModManager.dll`. Substitute the ZIP filename to check the archive.
4. Put one copy of the verified DLL in the game's `Mods` folder. Launch the game and select **Mods** in the lower-right corner of the main menu.

### Installing Mod Manager with existing mods

Mod Manager automatically detects existing mods and eligible plugins and checks for updates when their sources can be reliably identified. Existing settings and saves can be retained.

Mods consisting of a single DLL can generally be used with their existing installation. Mods that include additional files alongside their DLL may lack verified package ownership, which can affect updates, uninstall and repair operations. Packages without sufficient ownership evidence may appear as **Unverified or unmanaged** in **Verify Packages**.

**Recommended.** For the best experience, reinstall your supported mods through Mod Manager, especially multi-file packages. This allows Mod Manager to record the package contents and file ownership from the beginning. Back up your settings and saves, follow the publisher's instructions to remove the previous installation safely, and reinstall through **Browse Mods**.

Eligible packages can also be imported using **Import into Mod Manager** or **Review ModComponent Import** when available. Follow the publisher's installation instructions for packages that require manual installation.

### Update an existing installation

**v1.4.1 and v1.4.2.** These versions can show **Update available** while leaving the **Update** button unavailable. Use the manual update steps if your version cannot queue or apply the update.

**In-game update.** When the **Update** button is available on the **TLD Mod Manager** row in **Installed Mods**, select it, review the verified release and choose **Restart Game** once the update is queued. Wait for Steam to reopen the game and check the new version at the main menu.

SharpCompress is bundled with Mod Manager and needs no separate installation.

**Manual update.** Use these steps whenever your installed version cannot complete the in-game update.

1. Resolve any pending recovery, close the game and wait for the file helper to finish.
2. Download and verify `TldModManager.dll` from the [latest stable release](https://github.com/gizlikodlar/TLDModManager/releases/latest).
3. Back up the old DLL outside `Mods`, then replace `Mods/TldModManager.dll` with the verified download and launch the game.

Keep `UserData/TldModManager`, `Mods/TldModManager.json` if it exists, and your existing mod folders. Those locations hold local settings, package records, repository connections and backups. GitHub sign-in is stored separately for your Windows account.

## Find and install mods

### Install from a catalog, GitHub, or a local file

Choose **+ Add Mod** to browse the catalog, select an asset from a public GitHub repository, or pick a local DLL or complete supported archive. Matching a published checksum can help identify a local file's source. **Restore Uninstalled Mods** opens retained backups for previously removed packages.

<img src="docs/images/v1.4.0/add-mod.png" width="620" alt="Add Mod menu with local files, GitHub, Browse Mods, and Restore Uninstalled Mods">

### Search and filter Community Mods

**Community Mods** uses [tldmods.net](https://tldmods.net/) to discover mods and GitHub to identify their release packages. Search by name, sort by name or recent updates, or combine compatibility, installation, availability, mod type and category filters. Type or press Backspace in **Installed Mods** or **Browse Mods** to focus search. Browse Mods stays open after installation and remembers your search and scroll position when you switch views. The installation review shows download and verification progress until the operation is queued. Publisher links open the original documentation for packages that require manual setup.

<img src="docs/images/v1.4.4/community-mods.png" width="620" alt="Community Mods with compatibility, requirements, search and filters">

*Browse community releases with compatibility and dependency details.*

### Browse gizlikodlar's collection

Switch to the publisher tab for mods by gizlikodlar. Its compatibility labels apply to the specific release tested by the publisher. TLD Mod Manager also appears here. Select **Installed** on a catalog row to open **Manage Mod**, or follow **GitHub README** to the project.

<img src="docs/images/v1.4.4/publisher-collection.png" width="620" alt="Publisher collection with release information and installed status">

*Browse the publisher's catalog separately from community releases.*

### Review package identity and requirements

Browse Mods recommends the latest verified stable release. If a newer experimental release is available, **Choose an installation version** shows **Recommended** and **Experimental** options. A mod with only an experimental release also requires an explicit choice. The choice applies to that installation. Update All and automatic dependency resolution use stable candidates, and an installed prerelease stays in place until you choose an eligible update or restore.

Read **Package Verification** or **Review Installation** before confirming. Check the publisher, selected release, detected mod identity, file list, checksum evidence, game and loader requirements, and dependencies that will be added, enabled, or updated. Eligible releases without a published checksum require explicit approval. A checksum mismatch, incompatible game declaration, unresolved mandatory requirement, or prerelease DLL labeled as a stable release can block the operation. When an eligible package has a version difference, the review shows both versions.

Mod Manager handles standalone mod DLLs, supported MelonLoader plugins, managed multi-file releases and eligible ModComponent content. Supported ZIP, 7z and RAR layouts can include resources and libraries. Use unencrypted archives. The limits are **512 MiB per DLL**, **1 GiB per archive**, and **2 GiB of expanded contents**. Follow the publisher's instructions when the full package cannot be verified or requires a special layout or variant.

<details>
<summary>Version choices and installation plans</summary>

<img src="docs/images/v1.4.4/version-choice.png" width="620" alt="Save Backup with Recommended stable and Experimental options">

*Review the recommended stable package or explicitly select an experimental release.*

<img src="docs/images/v1.4.4/dependency-plan.png" width="620" alt="Camping Tools installation plan with installed and already queued dependencies">

*The install review reuses installed and queued dependencies.*

<img src="docs/images/v1.4.4/dlc-package-plan.png" width="620" alt="Cannery Manufacturing showing verified package members and DLC requirement">

*Review the multi-file Cannery package and its DLC requirement.*

</details>

## Manage installed mods

**Installed Mods** lists detected mods and eligible plugins, with version, update and activation status. Managed files and verified package ownership determine which file actions are available.

### Versions, compatibility, and dependencies

**Up to date** means the installed version matches the selected release channel. **Update Available** means an identified source lists a newer version. **Prerelease installed** identifies a known experimental installation. **Source disconnected** reflects your repository choice. **Update source unknown** indicates an unresolved source, and **Version unknown** indicates an unresolved installed version.

Open **Manage Mod** for repository identity, published SHA-256 evidence, release channel, package integrity, dependencies and version history. A newer version can be listed while its package still requires verification. Use **Review Update** when offered and read the package notices before approving a change. **Update All** follows the automatic update verification rules.

Compatibility is shown separately as **Working**, **Still Working**, **Not Tested**, **Not Working**, or **Unknown**. Last-tested versions reflect the publisher's record. A confirmed incompatibility for the running game version blocks installation.

<img src="docs/images/v1.4.4/installed-source-status.png" width="620" alt="Installed Mods with a disconnected repository and ordinary version statuses">

*Installed Mods shows version and connection status.*

**Dependencies** shows what a mod requires. **Required By** shows which installed mods rely on it. When a required dependency is missing, disabled or the wrong version, **Repair Dependencies** can prepare supported fixes. Enable, update and removal operations show related changes before you confirm.

<img src="docs/images/v1.4.4/manage-mod.png" width="580" alt="Gear Toolbox with package integrity, dependencies and installed dependents">

*Manage Mod shows the source, package integrity and dependent mods in one view.*

### Connect a repository and reinstall a release

Use **Connect Repository** to track an installed mod through a verified GitHub release stream. **Change Asset** lets you select another eligible file in the same repository. Separate DLLs in a shared repository retain independent versions, and **Disconnect** removes online tracking while keeping the installed mod and backups.

**Verify & Save** checks the installed package and looks for eligible updates. When existing installation records identify the exact catalog source and the release lacks a published checksum, you can reconnect it for version checks. Manage Mod shows the missing verification evidence.

When available, **Reinstall from GitHub** prepares a verified replacement for the installed release. **Version History** can restore a local backup or prepare a verified older release. Use **Update from File** for a complete supported replacement package.

### Queue changes and apply them together

Use the switches to queue an activation change. **Update** prepares one mod and **Update All** prepares a group of eligible updates for review. You can queue several compatible installs before restarting, and related installs can reuse a shared dependency. Pending rows show what will change when the game closes.

Use **Cancel** beside a pending operation to undo it. Choose **Restart Game** to apply the queue and reopen Steam, or quit normally and wait for the file helper before launching again.

<img src="docs/images/v1.4.4/update-all.png" width="620" alt="Update All review listing two GitHub releases before confirmation">

*Two real GitHub updates reviewed together in the release-candidate catalog preview.*

<img src="docs/images/v1.4.4/pending-updates.png" width="620" alt="Installed Mods showing the two verified updates awaiting restart">

*Queued rows show which changes will apply when the game closes.*

### Uninstall, restore, and manage backups

Select **Uninstall Mod** in **Manage Mod**. When other mods depend on it, choose **Uninstall with Dependent Mods** to remove the group or **Uninstall Only This Mod** to remove just that package. The second option can disable mods that require it. An optional dependency alone leaves the dependent mod enabled.

Review **Confirm Uninstallation**. Removals and disables appear separately. Existing approved removals can join a linked group, and conflicting changes must be resolved before confirmation. **Back** preserves the queue. Use **Confirm Uninstall** to queue the plan. Use the pending action's **Cancel** button to cancel a linked group together.

<img src="docs/images/v1.4.4/dependent-uninstall.png" width="620" alt="Review Uninstallation with the two dependent-mod choices">

*Choose whether to remove the dependent mods with the selected package.*

<img src="docs/images/v1.4.4/uninstall-only-plan.png" width="620" alt="Confirm Uninstallation separates the package to remove from mods to disable">

*The single-package plan lists which dependents will be disabled.*

Supported removal keeps a verified backup, settings and repository connection. **Restore Uninstalled Mods** lists eligible backups you can reinstall. You can delete eligible backups individually or together after review. Backups needed by pending work or recovery are protected.

<img src="docs/images/v1.4.4/restore-backups.png" width="620" alt="Restore Uninstalled Mods with real local backup versions and Restore actions">

*Select a verified backup from the uninstalled package list.*

### Update Mod Manager through its official channel

Mod Manager checks its official GitHub release stream and requires a published SHA-256 for self-update. Its **Manage Mod** page shows the installed version, verified source and version history. See [Update an existing installation](#update-an-existing-installation) for the in-game steps and manual fallback.

## Notifications and pending changes

### Read the launcher counters

The **Mods** launcher shows separate counts for available updates, changes awaiting restart and failed operations. The spinner appears during checks, downloads, verification and preparation. A green check beside the activity marks success. Warnings and errors show their own messages in the same rolling history.

When you choose **Restart Game**, the notification tracks the file changes and the return to the main menu separately. If the restart is unconfirmed, check whether the game is already running before starting it from Steam. Review the file result before queuing the same changes again.

### Review notifications and toasts

Open the bell to review updates, dependency warnings, package issues and transaction outcomes. Use **View Pending Changes**, **View Verification**, or **View Recovery** when available. **Mark All as Read** clears the unread count. Failed manual dependency installation attempts appear in **History**, including obsolete notices from earlier sessions. **Dismiss**, **Clear Resolved**, and **Clear All** remove eligible history. Active dependency and recovery warnings remain available until the underlying issues are addressed. Open a toast for details or dismiss it and find the notice later in **Notifications**.

<img src="docs/images/v1.4.4/notifications.png" width="620" alt="Notifications showing an update batch, file application, and completed Steam restart">

*Review real update, file application and restart results.*

### Reverse a pending switch change

If reversing a pending **Enable** or **Disable** affects other mods, **Confirm Cancellation** lists the affected changes. Confirming cancels that pending work immediately. Any new queued operations still require the game to close.

<img src="docs/images/v1.4.4/disable-plan.png" width="620" alt="Confirm Disable listing the package and dependent mods affected">

*Review the mods affected before queuing a disable.*

<img src="docs/images/v1.4.4/automatic-enable.png" width="620" alt="Fire Pack installation review includes enabling Modders’ Gear Toolbox">

*A new install can enable an existing dependency within the same plan.*

## Global Settings

Open the gear menu in the **Mods** panel.

### Update Checks

Choose when automatic checks run, set their minimum interval and decide whether to include disabled mods. Manual refresh is available from the main **Mods** panel.

### GitHub API Quota

Check remaining and used API requests and the reset time. The [GitHub integration](#github-integration) section explains anonymous and signed-in access.

### Color Theme

Choose Midnight, Modern Dark, Hearth, Glacier or Modern Green, or preview individual HEX colors under **Custom**. Midnight is the default for new installations and **Reset to Default**. An upgrade preserves your selected theme and saved colors.

<img src="docs/images/v1.4.4/color-theme.png" width="660" alt="Global Settings Color Theme panel with five presets and a custom option">

*Choose a preset or preview your own colors.*

### Notifications and effects

Use **Notifications** settings to control toasts. Open **Effects > Holiday Snow Effect** to turn the panel snowfall on or off, then select **Apply**.

<img src="docs/images/v1.4.0/settings.png" width="660" alt="Global Settings Effects panel with Holiday Snow Effect turned off">

### About

Open **About** to see the installed Manager version, learn about the project, and open its GitHub repository.

<img src="docs/images/v1.4.4/about.png" width="660" alt="Global Settings About with the running version and repository link">

*About shows the running Manager version and project repository.*

### What's New

Open **What's New** in the panel header for the in-game release summary. The full version history is in the [changelog](CHANGELOG.md).

## GitHub integration

Select **GitHub** in the Mod Manager header to open **Account**. The page shows the signed-in GitHub username, access level, remaining and used API requests, and reset countdown. **Unknown** can appear when quota information is unavailable. The limit counts GitHub API requests. A mod can require several requests. Cached results can remain usable while requests are limited.

<img src="docs/images/v1.4.0/github-account-anonymous.png" width="660" alt="GitHub Account with anonymous API usage, Sign In, and a locked Developer Tools tab">

| Without signing in | With your GitHub account |
| --- | --- |
| Browse catalogs, install supported releases or local files, manage mods, verify and repair packages, and use recovery. Public GitHub requests use the anonymous quota. | Use the quota associated with your account. A verified read-and-write session also unlocks Developer Tools for eligible mods you own. |

### Sign in with GitHub

1. In **GitHub → Account**, select **Sign In**. Mod Manager requests a temporary device code and opens the browser.
2. Select **Copy Code**. If the browser did not open, select **Open GitHub** or visit [GitHub's device activation page](https://github.com/login/device).

   <img src="docs/images/v1.4.0/github-device-code.png" width="660" alt="Mod Manager waiting for GitHub approval, with the device code covered and Copy Code available">

3. On the official GitHub page, sign in to your own account if prompted. If GitHub shows **Device Activation**, check the selected account and choose **Continue**. Use **Use a different account** if needed.

   <img src="docs/images/v1.4.0/github-device-account-selection.png" width="560" alt="GitHub Device Activation account selection with the profile picture and username covered">

4. On **Authorize your device**, paste only the code shown in your Mod Manager and select **Continue**.

   <img src="docs/images/v1.4.0/github-device-activation.png" width="560" alt="Official GitHub device activation form with eight empty code fields and a Continue button">

5. Check that GitHub is asking you to authorize **TLD Mod Manager**. Review the public repository permission before selecting **Authorize**. GitHub may show this as existing access if you have authorized the app before.

   <img src="docs/images/v1.4.0/github-device-permissions.png" width="560" alt="GitHub authorization for TLD Mod Manager showing access to public repositories with account and connection details covered">

6. When GitHub confirms that the device is connected, return to Mod Manager. **GitHub → Account** shows **Signed in** and your granted access. If the code expires or you cancel, start a new sign-in. [GitHub Device Flow documentation](https://docs.github.com/en/apps/oauth-apps/building-oauth-apps/authorizing-oauth-apps#device-flow)

   <img src="docs/images/v1.4.0/github-device-success.png" width="560" alt="GitHub confirms that the device is connected">
   <img src="docs/images/v1.4.0/github-connected.png" width="660" alt="GitHub Account in Mod Manager with the username covered, API usage and reset, and read-and-write access">

Enter your GitHub password only on GitHub, in the browser. Device Flow lets GitHub handle account authentication and consent. Mod Manager stores the resulting session in Windows Credential Manager for the current Windows user.

Sign-in requests GitHub's `public_repo` scope. It permits public-repository operations within the GitHub permissions your account already holds. The app uses it to read public releases and save eligible compatibility records. Developer Tools checks mod ownership and requires write access to the repository that holds the metadata. [GitHub OAuth scopes](https://docs.github.com/en/apps/oauth-apps/building-oauth-apps/scopes-for-oauth-apps)

Use **Sign Out** in **Account** to remove the saved local session and return to anonymous requests. To revoke the authorization at GitHub, open **GitHub Settings → Applications → Authorized OAuth Apps**, find TLD Mod Manager and choose **Revoke**. [Manage authorized OAuth apps](https://docs.github.com/en/apps/oauth-apps/using-oauth-apps/reviewing-your-authorized-oauth-apps)

## Developer Tools

Open **GitHub → Developer Tools** after signing in with verified read-and-write access. **My Mods** lists public repositories owned by the signed-in publisher when their mods are already listed in the central catalog. Search by name, repository or asset, then select **Manage**.

<img src="docs/images/v1.4.0/developer-my-mods.png" width="660" alt="Developer Tools My Mods list showing the publisher's catalog entries and Manage buttons">

### Review and publish a compatibility result

<img src="docs/images/v1.4.4/developer-tools.png" width="660" alt="Developer Tools showing metadata access and compatibility options for an untested release">

*A new release starts with its own compatibility status.*

1. Check the repository, selected release, asset and **Metadata Access**. If both channels are available, choose **Stable** or **Prerelease**.
2. Read **Saved Compatibility**, **Last Tested TLD** and the **MelonLoader** version shown for the release. A new result uses the currently running TLD version. The loader version, dependency list, asset and release metadata are reference information in this editor.
3. Choose **Working** or **Not Working** after testing the selected release in the current game version. **Not Tested** is a displayed status for missing compatibility evidence. Review the catalog preview before saving.
4. Select **Save to GitHub** if the metadata is writable. This commits the result to the listing's source repository. For the publisher collection, the commit automatically queues a central catalog refresh. Use **View commit** or **View history** to review the saved result.

### Read the sync status

**Saved on GitHub** confirms the commit. **Published in catalog** appears when the catalog that Mod Manager loaded contains the same result. An automatic refresh can publish ahead of the regular schedule. GitHub Actions queues refreshes, and a successful run can publish several recent saves together.

- **Last catalog update** shows when the loaded catalog was last successfully generated.
- **Next scheduled sync** shows the next regular refresh's planned start in your local time. Queue and processing times determine when the published catalog is available.

If the editor stays open during a refresh, reopen **Manage Mod** to check the result. Mod Manager can reuse a recently fetched catalog for up to five minutes.

<img src="docs/images/v1.4.0/developer-scheduled-sync.png" width="660" alt="Developer Tools compatibility editor with saved status, current catalog preview, and next scheduled sync">

If **Metadata Access** says **Read-only**, review the current result and contact the owner of the source repository if it needs a change. Developer Tools edits compatibility for eligible existing published releases. Releases and assets are managed through GitHub.

## Verification and recovery

### Verify and repair packages

Installed package checks run after the main menu is ready. Select **Verify Packages** in **Installed Mods** for a full check on demand. Results separate verified packages, incomplete or modified packages, missing dependencies and unverified or unmanaged packages.

<img src="docs/images/v1.4.4/package-verification.png" width="620" alt="Package Verification identifying a missing Watches content file">

*Package Verification identifies the affected mod and missing member.*

- **Package Incomplete** means a required file in a managed package is missing.
- **Package Modified** means a required file differs from the recorded version.
- **Missing Dependencies** identifies another required mod or plugin. Missing companion files are reported under **Incomplete Packages**.
- **Unverified or unmanaged** means there is insufficient ownership evidence to verify the package. Editable settings and saves are outside the required file check.

Open **Manage Mod** from the result and select **Repair Package** when available. Review the affected files, confirm the repair and choose **Restart Game**. Repair uses verified files from the installed release, including a matching local copy when available. It replaces only missing or modified required files and keeps other files and player settings. If the original files cannot be verified, repair is blocked with an explanation.

<img src="docs/images/v1.4.4/package-repair.png" width="620" alt="Repair Package showing the installed Watches version and exact missing file">

*Review the exact file before queuing a repair.*

### Restore, roll back, and recover

Mod Manager reads DLL metadata and checks dependency and runtime requirements. It verifies published hashes when available and journals file changes. The helper rechecks files and backups after the game exits.

- **Return to an earlier version.** Use **Version History** to choose an eligible backup or verified older release.
- **Preflight Failed.** Open **View Recovery**, or select **Restart Game** to see the retained plan. **Cancel Operation** closes the game so the helper can archive the plan. In a preflight failure, validation stops before applying mod files.
- **An interrupted operation.** Review **Recovery**. Use **Complete** or **Rollback** when the helper can verify a safe file state. Keep the pending plan, staging files and backups if automatic recovery is unavailable.

<img src="docs/images/v1.4.4/rollback.png" width="620" alt="Confirm Restore comparing BetterFlasks 1.0.2 with the local 1.0.1 backup">

*Compare installed and backup versions before rolling back.*

> [!IMPORTANT]
> Wait for the file helper to finish before clicking **Play** in Steam. **Restart Game** starts the game after the helper finishes.

| Location under the game folder | What to look for |
| --- | --- |
| `UserData/TldModManager/Backups` | Verified copies of previous versions |
| `UserData/TldModManager/Uninstalled` | Backups of removed mods |
| `UserData/TldModManager/Disabled/Mods` | Disabled DLLs |
| `UserData/TldModManager/Operations.log` | File operations and recovery details |
| `MelonLoader/Latest.log` | Loader and startup diagnostics |

If the game stops before the main menu after an update, close it and follow the [offline recovery guide](RECOVERY.md). Both the main release ZIP and the separate offline recovery ZIP include the script. Use a verified backup from your own installation.

See [TESTING.md](TESTING.md) for verification scope and remaining limitations.

## Troubleshooting

Mod Manager reports successful initialization, gameplay entry, main-menu restoration and normal shutdown in the MelonLoader console.

<img src="docs/images/v1.4.5/lifecycle-messages.png" width="720" alt="MelonLoader lifecycle messages with successful initialization and shutdown in light green, and gameplay entry and main-menu restoration in light blue">

*Selected lifecycle messages from a verified gameplay session.*

- **The Mods button is missing.** Wait for the main menu to finish loading. Confirm that MelonLoader starts and that there is one Manager DLL directly under `Mods`. Check `MelonLoader/Latest.log`.
- **A change is pending.** Review **View Pending Changes** and quit normally or choose **Restart Game** to apply the queue. Use **Cancel** beside the operation to keep the current state.
- **An installation is blocked or requires manual installation.** Read **Technical details**. Check the publisher's game, DLC, dependency and package requirements and follow the installation instructions.
- **A package is incomplete or modified.** Open it from the verification result and use **Repair Package** when available. For an unmanaged package, follow the publisher's restore instructions.
- **Verification is deferred.** Review pending work or use **View Recovery**. Resolve the operation, then run **Verify Packages** again.
- **A repository or release asset cannot be found.** Use the publisher's public repository URL and check the correct DLL or archive, tag prefix and release channel.
- **Refresh is waiting for GitHub.** Check [GitHub API Quota](#github-api-quota) for the reset time. Cached results can remain usable, and a signed-in account has its own quota.
- **The game stops before the main menu.** Close the game and check `MelonLoader/Latest.log`. If the issue followed a Manager update, use [Offline Recovery](RECOVERY.md).

### MelonLoader Not Loading (Steam)

If The Long Dark fails to launch after installing MelonLoader, or launches without the loader, try the alternative proxy filename below. This workaround was verified with MelonLoader 0.7.2 on our Steam installation. Use it only if the standard installation fails.

1. Close The Long Dark and make sure the game is no longer running.
2. In your Steam Library, right-click **The Long Dark > Manage > Browse local files**.
3. Find MelonLoader's `version.dll` next to `tld.exe`. Enable **File name extensions** in File Explorer if necessary.
4. Rename `version.dll` to `winhttp.dll`. If `winhttp.dll` already exists, verify which file belongs to MelonLoader before making changes. If MelonLoader already uses `winhttp.dll`, leave it in place. Keep a single MelonLoader proxy in the game folder and preserve unrelated files.
5. Restart The Long Dark through Steam.
6. Check that the MelonLoader console opens and displays its startup messages. If the console is hidden, confirm initialization in the newly written `MelonLoader/Latest.log`. The **Mods** button should appear after the main menu finishes loading.
7. If the workaround fails, close the game, restore the original filename and review the loader log for further errors.

MelonLoader supports both proxy filenames on Windows, as documented in its [proxy DLL section](https://github.com/LavaGang/MelonLoader/blob/v0.7.2/README.md#proxies). The same rename was reported for The Long Dark in [MelonLoader issue #1188](https://github.com/LavaGang/MelonLoader/issues/1188).

## Special Thanks

A special thank you to **TotallyNotThatAnnoyingZioGuy** for the extensive testing, detailed feedback, valuable suggestions, and support throughout the development of TLD Mod Manager.

Your contributions have helped improve the reliability, usability, and overall quality of the project.

Thank you for being a part of this journey!

## Build and license

Use PowerShell with a local The Long Dark installation containing MelonLoader and its generated IL2CPP assemblies. Run `Build.ps1` with a .NET SDK installed. For a custom installation supply `-GameDir`, `-RuntimeDir` or `-Compiler`. Use `-ModSettingsDll` if the build reference is stored outside the default game location. Output is written to `dist/TldModManager.dll`.

TLD Mod Manager is free for personal use under the [project license](LICENSE). The icons are covered by the [Lucide license](assets/lucide/LICENSE). This is an unofficial community project.

Report problems through [GitHub Issues](https://github.com/gizlikodlar/TLDModManager/issues). Include the game, MelonLoader and Mod Manager versions, affected mod and release, and the steps that reproduce the problem. Useful excerpts are in `MelonLoader/Latest.log` and `UserData/TldModManager/Operations.log`. Remove tokens, device codes, email addresses and personal paths before sharing logs or screenshots.

[Latest Release](https://github.com/gizlikodlar/TLDModManager/releases/latest) · [Changelog](CHANGELOG.md)
