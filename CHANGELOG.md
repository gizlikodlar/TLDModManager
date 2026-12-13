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
