# TLD Mod Manager

[![Download the latest stable release](docs/badges/download.svg)](https://github.com/gizlikodlar/TLDModManager/releases/latest)
[![Release history and downloads](https://img.shields.io/github/downloads/gizlikodlar/TLDModManager/total?label=GitHub%20downloads)](https://github.com/gizlikodlar/TLDModManager/releases)
[![Project license](https://img.shields.io/badge/license-personal%20use-blue)](LICENSE)

**Manage The Long Dark mods from the game's main menu.** Browse supported mods, review dependencies, install or update packages, and verify or repair your installation from one place. File changes wait for the game to close.

<img src="docs/images/v1.4.0/installed-mods.png" width="600" alt="Installed Mods in v1.4.0 with version and activation status, Verify Packages, and restart controls">

[What's new in v1.4.0](CHANGELOG.md) · [Offline recovery](RECOVERY.md) · [Report an issue](https://github.com/gizlikodlar/TLDModManager/issues)

## Contents

- [Install or upgrade](#install-or-upgrade)
- [Browse and install mods](#browse-and-install-mods)
- [Manage installed mods](#manage-installed-mods)
- [Verify and repair packages](#verify-and-repair-packages)
- [Backups and recovery](#backups-and-recovery)
- [GitHub integration](#github-integration)
- [Developer Tools](#developer-tools)
- [Notifications and settings](#notifications-and-settings)
- [Troubleshooting](#troubleshooting)
- [Get help](#get-help)

## Install or upgrade

### Requirements

| Requirement | Supported setup |
| --- | --- |
| Platform | Windows, Steam edition of [The Long Dark](https://store.steampowered.com/app/305620/The_Long_Dark/) |
| Verification baseline | The Long Dark **2.61** with [MelonLoader **0.7.2**](https://github.com/LavaGang/MelonLoader/releases/tag/v0.7.2) |
| DLC and other mods | Mod Manager can run on its own. Individual mods may require DLC or other mods. ModSettings integration is optional. |

The verification baseline describes the tested setup. For other storefronts, operating systems or loader versions, support is unverified.

### First installation

1. In Steam, open **The Long Dark → Manage → Browse local files**.
2. Install [MelonLoader](https://github.com/LavaGang/MelonLoader/releases/tag/v0.7.2) for that copy of the game. Launch once to let it initialize, then close the game.
3. Download `TldModManager.dll` from the [latest stable release](https://github.com/gizlikodlar/TLDModManager/releases/latest). If you prefer the ZIP, extract it first. It contains the DLL and an offline recovery guide and script.
4. Compare the DLL or ZIP's SHA-256 with `SHA256SUMS.txt` from the same release. PowerShell can calculate it with `Get-FileHash -Algorithm SHA256 .\TldModManager.dll`. Use the ZIP filename if you downloaded the archive.
5. Put **one copy** of `TldModManager.dll` directly in the game's `Mods` folder. Open the game and select **Mods** in the lower-right corner of the main menu.

### Update an existing installation

**Use a manual update when upgrading from v1.3.2 to v1.4.0.** The v1.3.2 in-game updater treats the archive library embedded in v1.4.0 as a missing dependency.

1. Resolve any pending recovery, close the game and wait for the file helper to finish.
2. Download and verify `TldModManager.dll` from the [v1.4.0 stable release](https://github.com/gizlikodlar/TLDModManager/releases/tag/v1.4.0).
3. Back up the old DLL outside `Mods`, then replace `Mods/TldModManager.dll` with the verified download and launch the game.

Keep `UserData/TldModManager`, `Mods/TldModManager.json` if it exists, and your existing mod folders. Those locations hold local settings, package records, repository connections and backups. GitHub sign-in is stored separately for your Windows account.

## Browse and install mods

Open **Browse Mods** and choose **Community Mods** or a publisher collection such as **gizlikodlar's collection**. Community Mods uses [tldmods.net](https://tldmods.net/) listings and publisher release information. Search by mod name, use the available filters, or open the publisher's page for instructions. Sort by name or recent updates. Use the compatibility, installation, availability, mod type and category filters to narrow the list. Select **Installed** on a catalog entry to open its **Manage Mod** screen.

<img src="docs/images/v1.4.0/browse-mods.png" width="660" alt="Community Mods with version, compatibility and dependency details and Install buttons">

<details>
<summary>Publisher collection</summary>

<img src="docs/images/v1.4.0/publisher-collection.png" width="660" alt="Publisher collection with release information and installed status">

</details>

### Choose an installation source

| Option | When to use it |
| --- | --- |
| **Browse Mods** | Review a listed mod's version, compatibility and dependencies, then select **Install** when available. |
| **Install from File** | Select a local DLL or a complete supported archive. Matching a published checksum can help identify the source of a local file. |
| **Install from GitHub** | Enter the publisher's public repository address and choose the release asset if multiple files are offered. |
| **Restore Uninstalled Mods** | Bring back a supported mod or package from a retained local backup. |

<img src="docs/images/v1.4.0/add-mod.png" width="660" alt="Add Mod menu with local files, GitHub, Browse Mods, and Restore Uninstalled Mods">

1. Read **Package Verification** or **Review Installation**. Check the publisher, chosen release and files, compatibility, checksum evidence, and the required mods that will be added or enabled.
2. Confirm to queue the reviewed operation. You can queue several compatible installs before restarting. Required dependencies are reviewed with their packages, and a shared dependency can be reused.
3. Use **Restart Game** to apply the queue and reopen Steam, or quit normally and wait for the file helper before launching again.

**Supported packages.** The manager handles standalone mod DLLs, supported MelonLoader plugins, managed multi-file releases and eligible ModComponent content. Supported ZIP, 7z and RAR layouts may include resources and libraries. Use unencrypted archives. Limits are **512 MiB per DLL**, **1 GiB per archive**, and **2 GiB of expanded contents**.

**When manual installation is required.** Use the publisher's instructions if the manager cannot verify the complete package, a variant needs special setup, or the layout is outside supported formats. A checksum mismatch, incompatible game declaration, or unresolved mandatory requirement can block installation. Eligible releases without a published checksum require review and explicit approval.

## Manage installed mods

**Installed Mods** lists detected mods, including eligible plugins, and shows version, update and activation state. Some manually installed packages and plugins have fewer file actions until ownership can be verified. **Manage Mod** opens the installed version, release and compatibility information, dependency details, package integrity and version history.

<img src="docs/images/v1.4.0/manage-mod.png" width="660" alt="Manage Mod showing installed version, compatibility, repository, package integrity, dependencies, and version history">

- **Enable / Disable** queues an activation change. Review dependent changes before confirming. Disabled mods can remain listed for future use.
- **Update** prepares one mod. **Update All** prepares a group of eligible updates for review. Select **Update from File** when you have the complete supported replacement package.
- **Connect Repository** links an installed mod to a verified release stream. **Change Asset** selects a different eligible file in that repository. **Disconnect** removes online tracking while keeping the installed files and backups.
- **Reinstall from GitHub** prepares a verified copy of the installed release when available. **Version History** also offers supported older releases and local **Restore** actions.
- **Dependencies** shows what the mod requires. **Required By** shows which installed mods rely on it. A missing, disabled or version-mismatched dependency can show a **Repair Dependencies** action for supported fixes.

**Read status labels independently.** **Up to date** is about the mod version. **Working** and **Still Working** indicate matching compatibility evidence. **Not Tested** indicates a release without a confirmed result for the running game version, and **Unknown** indicates unavailable evidence. **Not Working** blocks an install for the affected game version when the catalog confirms the incompatibility. Last tested versions reflect the publisher's record.

### Uninstall with or without dependent mods

1. Select **Uninstall Mod** in **Manage Mod**.
2. If other mods depend on it, select **Uninstall with Dependent Mods** or **Uninstall Only This Mod**. The second option can disable mods that require the one you are removing. Optional dependencies alone do not cause a mod to be disabled.
3. Check **Confirm Uninstallation**. Removals and disables appear separately. Existing approved removals can join a linked group, and conflicting pending changes must be resolved first.
4. Select **Confirm Uninstall** when the plan matches what you want. **Back** from the final review leaves the queue as it was. Use the pending action's **Cancel** button to undo a queued change. Linked removals are canceled as a group. If reversing a pending **Enable** or **Disable** affects other mods, review the affected changes in **Confirm Cancellation**.

<img src="docs/images/v1.4.0/uninstall-confirmation.png" width="660" alt="Confirm Uninstallation listing the mod to remove with Back and Confirm Uninstall buttons">

## Verify and repair packages

Package checks run after the main menu is ready. To run a full check on demand, select **Verify Packages** in **Installed Mods**. Results distinguish **Verified Packages**, **Incomplete Packages**, **Modified Packages**, **Missing Dependencies**, and **Unverified or unmanaged packages**.

<img src="docs/images/v1.4.0/verify-packages.png" width="660" alt="Package Verification results showing verified packages and counts for each other category">

- **Package Incomplete** means a required part of a managed package is missing.
- **Package Modified** means a required file differs from the recorded version.
- **Missing Dependencies** refers to another mod or plugin that is required. Missing content files that belong to the same package are reported under **Incomplete Packages**.
- **Unverified or unmanaged** means there is insufficient ownership evidence to make a reliable integrity claim. Editable settings and saves are outside the required package file check.

To repair a supported package, open **Manage Mod** from the result, select **Repair Package** and review the affected files. Confirm the repair, then use **Restart Game**. The manager restores verified files from the installed release, using a matching local copy when available. It replaces only missing or modified required files and preserves the other files and player settings. If the exact original files cannot be verified, repair is blocked with an explanation.

## Backups and recovery

| Situation | Action |
| --- | --- |
| Return to an earlier version | Open **Version History** and choose an eligible backup or verified older release. |
| Reinstall a removed package | Choose **Restore Uninstalled Mods**. Eligible backups can also be deleted after review. Backups needed for open work or recovery are protected. |
| **Preflight Failed** | Select **View Recovery**, or use **Restart Game** to open the retained plan. Choose **Cancel Operation** to archive the failed plan before any mod files were applied. The game closes so the helper can archive it. |
| An operation was interrupted after files began changing | Review **Recovery**. Choose **Complete** or **Rollback** when the helper can verify a safe file state. |
| Mod Manager prevents the main menu from opening | Close the game and follow the [Offline Recovery guide](RECOVERY.md). Use the recovery script in the main ZIP or the offline-recovery ZIP from the same release, and a verified backup from your own installation. |

<img src="docs/images/v1.4.0/restore-backups.png" width="660" alt="Restore Uninstalled Mods with local backup versions and Restore and Delete actions">

Wait until the helper finishes before clicking **Play** in Steam. Use **Restart Game** to let the helper handle the relaunch. Keep the pending plan, staging and backups if automatic recovery is unavailable.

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

## Notifications and settings

The **Mods** launcher shows available updates, changes awaiting restart and failed operations. It indicates when a check, download or package verification is running.

The bell opens **Notifications**. Read package issues, available updates, pending changes and transaction results. Use **View Pending Changes**, **View Verification**, or **View Recovery** when available. **Resolved** items are past notices and can be dismissed individually or removed with **Clear Resolved**. Use **Mark All as Read** to clear the unread count. Open a toast to see its details, or dismiss it and find the notice later in **Notifications**.

<img src="docs/images/v1.4.0/notifications.png" width="660" alt="Notifications window with Mark All as Read, Clear Resolved, and Clear All">

Open the gear icon in the **Mods** header for **Global Settings**.

- **Update Checks** controls automatic checks, their minimum interval and whether disabled mods are included. Manual refresh is available from the main Mods panel.
- **GitHub API Quota** shows the current request allowance and reset information.
- **Color Theme** offers Midnight, Modern Dark, Hearth, Glacier, Modern Green, and a custom palette. **Notifications** controls notification toasts.
- **Effects → Holiday Snow Effect** turns the panel snowfall on or off. Select **Apply** to save the choice.
- **What's New** in the header summarizes the current release. See the [changelog](CHANGELOG.md) for version history.

<img src="docs/images/v1.4.0/settings.png" width="660" alt="Global Settings Effects panel with Holiday Snow Effect turned off">

<details>
<summary>Theme presets and What's New</summary>

<img src="docs/images/v1.4.0/color-theme.png" width="660" alt="Global Settings Color Theme panel with five presets and a custom option">
<img src="docs/images/v1.4.0/whats-new.png" width="660" alt="What's New window showing the v1.4.0 release highlights">

</details>

## Troubleshooting

| What you see | What to do |
| --- | --- |
| **Mods** button is missing | Wait for the game to finish loading the main menu. Confirm that MelonLoader starts, the DLL is directly under `Mods`, and only one Manager DLL is active. Check `MelonLoader/Latest.log`. |
| **Manual installation required** or **Installation blocked** | Read **Technical details**. Check the publisher's supported game version, DLC, dependencies and package instructions. Use a complete, supported package or follow the publisher's installation instructions. |
| **Not checked** or verification deferred | Review the pending operation or use **View Recovery**. After the pending transaction is resolved, run **Verify Packages** again. |
| **Package Incomplete** or **Package Modified** | Open the mod from the verification result and use **Repair Package** if available. For a manual package without verified ownership, follow the publisher's restore instructions. |
| A mod still appears after you queued removal | Check **View Pending Changes** and use **Restart Game** to apply the queue. If recovery opens, resolve the retained plan before queuing further changes. |
| A repository or release asset cannot be found | Use the publisher's public repository URL and select the correct DLL or archive. Check the tag prefix, release channel and asset under **Manage Mod**. |
| **SharpCompress** is reported missing while updating from v1.3.2 | Use the manual DLL replacement under [Update an existing installation](#update-an-existing-installation). The library is included in the v1.4.0 DLL. |
| GitHub quota is low or zero | Check the reset time in **GitHub → Account**. Wait for the quota reset, use cached results, or sign in to use your account's quota. |
| The game stops before the main menu | Close the game. Check `MelonLoader/Latest.log` and use [Offline Recovery](RECOVERY.md) if the issue followed a Mod Manager update. |

## Get help

Open a [GitHub issue](https://github.com/gizlikodlar/TLDModManager/issues). Include your game, MelonLoader and Mod Manager versions, the affected mod and release, and the steps that led to the issue. Useful excerpts are in `MelonLoader/Latest.log` and `UserData/TldModManager/Operations.log`. Remove tokens, device codes, email addresses and personal file paths before sharing logs or screenshots.

See [TESTING.md](TESTING.md) for the verification scope and [LICENSE](LICENSE) for the project's personal-use terms. Icons use the [Lucide license](assets/lucide/LICENSE). TLD Mod Manager is an unofficial community project.
