# TLD Mod Manager v1.4.8

- **Steam restarts.** Mod Manager now distinguishes a failed launch from a restart it couldn't confirm. You can check whether your files were applied even if the game didn't reopen.
- **Notifications.** Restart progress and the final result now share one notification. Old results no longer trigger repeated pop-ups.
- **ModComponent packages.** Packages such as Candlelight v2.0.0 can now install when a Unity catalog includes a matching hash file. The installer still validates the catalog and its local bundles.
- **Mods button.** The label and counters stay on one line, and the button scales more consistently on wide screens.

# TLD Mod Manager v1.4.7

This maintenance release fixes a plugin management error that could stop changes before any files were applied.

- **Managed plugins.** Uninstalling, enabling, disabling and replacing a plugin now use its complete, verified installation record. This fixes the "Active plugin ownership could not be verified" error when multiple releases contain the same DLL.
- **Clearer recovery guidance.** If a record is missing or inconsistent, the message identifies the affected file and explains what to check. Manually installed plugins remain under manual control.

# TLD Mod Manager v1.4.6 Hotfix

- Move failed manual dependency installation notices into history and migrate obsolete notices from previous sessions. Clearing history persists across game restarts.
- Resolve obsolete notifications when dependencies are corrected or their mods are removed. Preserve active dependency and recovery warnings, including while recovery inspection is in progress.

# TLD Mod Manager v1.4.5

- Avoid redundant dependency checks when refreshed catalog and installed mod information have not changed. Necessary checks still run when requirements, installed versions, or providers change.
- Report successful initialization and shutdown in the MelonLoader console, along with gameplay entry and the return to the main menu.
- Refine the About page in Global Settings with a new project philosophy paragraph.

# TLD Mod Manager v1.4.4

- Improve package and dependency matching for verified DLLs, plugins, and content packages. Reuse compatible dependencies already installed, and keep experimental releases out of automatic dependency updates.
- Show current and newer versions for identified catalog sources. Manage Mod shows verification details and a review path for eligible updates. Show disconnected and unknown sources separately. Verified release history supports updates from older managed packages.
- Preserve user settings when installing into a folder that already contains them. Improve recovery access, restart reporting, and support for long installation paths.
- Keep installation progress visible through download and verification. Expand search keyboard support, improve notification dismissal, and show successful launcher activity with an inline green check. Warnings and errors stay in the same animated history.
- Add About in Global Settings with the running version and the project repository.

# TLD Mod Manager v1.4.3 Hotfix

- Fix publisher receipt conflicts when restoring, reinstalling, repairing or updating a verified release after a repository tag search setting changes. Package source, ownership and SHA-256 checks remain in effect.
- Restore the Mod Manager Update button's ability to verify and queue the official DLL when the catalog lists the release as a multi-file package.

# TLD Mod Manager v1.4.2

- Keep Browse Mods open after installation and retain the search and scroll position when switching views. Typing in Installed Mods or Browse Mods starts a search.
- Use verified GitHub packages and release-specific requirements from the catalog. Show when a newer release needs verification.
- Verify the installed package separately when saving a repository connection. When available, include compatible dependency updates in the same installation review.
- Recommend stable releases and require an explicit choice for experimental installations. When a release labeled stable contains an experimental DLL, the catalog can offer the preceding verified stable package. Keep long version labels readable in Version History.

# TLD Mod Manager v1.4.1

- Fix the MelonLoader startup warning for the SharpCompress archive library bundled with Mod Manager.
- Fix the SharpCompress dependency check that blocked the in-game upgrade from v1.3.2 to v1.4.0.

# TLD Mod Manager v1.4.0

- **Multi-file Package Support**. Install and manage supported packages with companion files, including eligible ZIP, 7z and ModComponent releases. Backups and removal cover the managed package.
- **Package Verification & Repair**. Verify installed packages from the main menu and review missing or changed files. Repair restores verified files from the installed release and preserves player settings.
- **GitHub Integration & Developer Tools**. Sign in with your own GitHub account. Developer Tools shows your eligible releases, publisher compatibility controls and the next scheduled sync in local time.
- **Improved Dependency Management**. Review missing requirements and the mods affected by removal. Related removals already in the queue can be reviewed and applied together.
- **Large Package Support**. Install supported DLLs up to 512 MiB and archives up to 1 GiB, with up to 2 GiB of expanded contents.
- **Improved Stability & Performance**. Package checks run in the background. Failed file operations can be reviewed in recovery, and an invalid package operation can be deferred on normal exit.
- **UI Improvements**. Read package verification results and notifications, open Manage Mod from a result and reach recovery directly when a pending transaction blocks restart.
- **Holiday Snow Animation**. Snowfall uses varied flakes and gentle wind. Turn it off under Settings → Effects.

# TLD Mod Manager v1.3.2

- Select a DLL when a repository has several eligible assets and no clear match. Manage Mod includes Change Asset. Connections retain their selected file and tag settings, and shared release tags no longer imply that every DLL changed.
- Recognize verified catalog aliases, including catalog links that resolve to a concrete latest release. Separate release tags, mod versions and explicit beta selections remain distinct.
- Package Verification shows the expected and actual DLL versions. For eligible verified packages, Install, Update and Update All require approval when those versions differ. Approval applies to the reviewed package, and the installed mod retains its real DLL version.
- Distinguish an undeclared target game from an incompatible target. Supported catalog evidence and The Long Dark assembly references are required for automatic handling of a package without a game declaration.
- The Mods launcher spinner reflects active operations and clears when the manager is waiting for user approval or a restart.

- Use a short temporary name for the verified original DLL during replacement.

# TLD Mod Manager v1.3.1

- Improve repository discovery for recognized installed mods and support catalog-backed release aliases. Tracking evidence remains separate from verified publisher bindings.
- Show the package, publisher, selected asset, checksum and assembly requirements more clearly. Eligible packages without a published checksum require approval. A published mismatch still blocks the operation.
- For supported runtime assemblies, warn about version differences when the required APIs are available. Missing APIs and unmet mandatory loader requirements remain blocking.
- Improve catalog identity validation for recognized aliases and co-authors and retain verified source details after installing.
- Stream supported ZIP packages up to 512 MiB, with a 2 GiB expanded limit and a 64 MiB DLL limit. Keep CRC-32, SHA-256, encryption and safe-path checks. Recognize supported UnityFS raw resources inside a supported package layout.
- Multi-DLL or split-layout archives such as the original Long Largo v1.2.0 ZIP still require manual installation.

# TLD Mod Manager v1.3.0

- Browse Community Mods and gizlikodlar's collection in separate tabs. Catalog-first update checks reuse verified metadata and persistent caches. Manage Mod shows version and compatibility sources separately from GitHub downloads.
- Browse the official Mod Manager listing in gizlikodlar's collection. Open Manage Mod from its Installed badge. The manager uses its verified self-update path.
- MelonLoader versions omit a zero fourth component and preserve nonzero build revisions.
- Notification Center brings together available updates, dependency warnings, pending operations and verified transaction outcomes. Optional toasts group notifications. Reversing a queued switch uses a dedicated cancellation review.
- New notification toasts stay visible until opened or dismissed. Select Mods to dismiss the toast and open the panel, or select the toast to open Notification Center. Dismissing a toast preserves unread notifications.
- Review missing, disabled and version-mismatched dependencies. Supported dependency repairs can be queued together with their related operation after confirmation.
- Package Verification groups results by package. Eligible releases without a published checksum require explicit consent. A published checksum mismatch blocks staging. Self-updates still require a published checksum.
- Local package review shows the selected file and validated mod metadata. Different tested MelonLoader builds require confirmation. Required loader versions remain enforced.
- Reuse catalog and GitHub metadata for changed installed entries. Match local DLL sources by verified release hash before recording a publisher connection.
- Delete eligible uninstalled backups individually or in bulk. Archives with user settings, open work or recovery protection are preserved.
- Midnight is the default for new installations. Automatic update checks default to every main-menu entry and use valid cache data. Saved preferences are retained.
- ZIP extraction rejects encrypted entries and checks each extracted file against its ZIP CRC-32. Published SHA-256 verification and package identity checks still apply. Split archives and ZIP64 directory records require manual installation.
- Automatic checks include disabled mods by default on new installations and after Reset to Default. Previously saved choices are preserved.
- Inventory metadata is reused between dependency checks. The GitHub API Quota screen reports headers from existing API requests.

Close the game before replacing the DLL. Avoid selecting Steam Play while the file helper is applying changes. Variant selection, GitHub login and Nexus API integration are outside this release.

# Changelog

## v1.2.1

- Read eligible update versions from the community catalog. Use GitHub for independent release streams, fallback checks and publisher asset verification before downloading.
- Persist successful GitHub release metadata across restarts, reduce duplicate requests and keep verified results visible during cooldown. View remaining requests, quota and reset time in Global Settings.
- Journal and verify file operations and backups with SHA-256. Preserve sources and recovery data when an operation is interrupted. Support Complete and Rollback for supported mixed DLL, managed ZIP and dependency transactions.
- Separate the Steam relaunch from the file helper. Wait for the previous Steam session to clear and record the new game process. Avoid manually launching from Steam while the helper is applying changes.
- Import eligible manually installed ZIP packages after comparing their files with the publisher archive. Keep early-load plugins and ambiguous manual packages protected.
- Improve catalog loading, package validation messages and dialog layout. Show verified backups with nonstandard version labels.

## v1.2.0

- Move inventory and release checks off the UI thread and apply results in batches. Reuse catalog data, release metadata, registry reads and unchanged DLL fingerprints.
- Configure automatic checks on main-menu entry, their minimum interval and whether they include disabled mods. Persist the last check across restarts.
- Prioritize missed repositories after GitHub cooldowns and retain verified metadata during temporary failures.
- Add installed-mod search, category and status filters, inline pending and error actions, and a layout that remains steady while filtering.
- Add Global Settings, offline What's New, Modern Green and an expandable Custom palette with HEX editing and live preview. Hearth is the default for new settings.

## v1.1.0

- Browse Mods now supports compatibility, installation, availability, and category filters. Combine them with search, sort by name or catalog update date, and see the matching result count.
- Browse selections survive refreshes and reopening the catalog. Filter changes run locally without GitHub requests.
- Connect a repository when the installed version is absent from GitHub by verifying the published DLL and confirming the publisher. Same-version SHA-256 mismatches are rejected.
- Compare pre-release and stable mod versions using Semantic Versioning precedence, so a stable release is offered as an update from its pre-release.

## v1.0.0

- Added supported ZIP package operations, ownership tracking, and safeguards for known manually installed multi-file packages.
- Added offline recovery, verified self-update, and GitHub metadata caching with rate-limit handling.

## v0.9.0 Beta

- In-game inventory, source bindings, and release checks for supported DLLs.
- Install a local DLL, select a GitHub asset, browse ModLists, and restore uninstalled mods.
- Queue enable, disable, update, rollback and uninstall operations for normal game exit or a Steam restart.
- Check package metadata, dependencies and SHA-256. Preserve previous DLLs and settings.
- Use the gear beside a mod version to open Manage Mod. Show validation failures in the interface.
