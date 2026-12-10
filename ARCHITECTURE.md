# Update and recovery architecture

The current implementation resolves single DLLs through ModLists or a local verified GitHub connection. Source verification uses the installed DLL hash and the selected release asset and channel. The source record is per installed DLL and stores its asset name, tag prefix, and pre-release choice. Disconnection suppresses catalog rediscovery until a new connection is verified. Local file operations do not require a source. The exit helper accepts operations for multiple independent DLLs, checks each precondition and backs up each original file. ZIP extraction, shared-file ownership, plugin management and manager self-update are future work.

## Update checks and approval

- Resolve each installed package to a verified source and exact release asset. Use the TLD catalog and community JSON for discovery, then verify the configured GitHub repository, release channel, and named package asset. Exclude prereleases, test kits, and assets for other platforms unless explicitly supported by that package's manifest.
- Run metadata-only background checks once the main menu is ready, with a manual Refresh icon beside the installed and update counts. These checks populate the badge and Update Available status without delaying the menu. Offline and unverified sources stay Unknown. There is no automatic update feature.
- Update and Update All explicitly approve package downloads. Verify available release digests, package metadata and compatibility before staging. Stage each approved Update, Enable, Disable or Restore directly in the pending queue. Restart Game requests a normal game shutdown. A normal manual quit also applies the queue. Show package transfer cancellation separately from the enable/disable switch, show the pending count, and disable Restart Game when the queue is empty.

## Package transactions and history

- A local manifest records package identity, DLL files, source, and current version independently of its display name. Check required and optional dependencies before preparing operations. Protect the manager package from disable operations.
- A separate helper waits for the exact game process to exit before changing files. Before replacing a package, store the current files and their hashes. Write an operation journal before applying the queue and keep the previous files until the complete transaction succeeds. On partial failure, restore the previous files before restarting. Mod enable/disable operations use the same journal and preserve the original paths.
- The installed version opens a single anchored menu over the list without changing row geometry. Show verified GitHub releases and local backups newest first, label the installed and latest versions, and prefer a matching local backup for Restore. Download from the verified GitHub asset only when the local backup is absent. Show compatibility and dependency information before staging Restore. Provide a recovery command that reads the local journal and backups even if the game fails to open.

## Manager and helper self-update

- Treat the manager DLL as a protected package from its own verified repository once one is configured. Use the same explicit approvals, history, backup, rollback, and Update All rules as other packages.
- Keep recovery callable outside the game. Store current and previous known-good manager and helper versions separately. A small independent bootstrap can select a verified helper version after the existing helper exits, allowing the running executable to stay untouched. The bootstrap must be able to select the previous helper and restore the manager DLL without loading either new binary.
- Apply a manager and helper update as one transaction when their protocol changes. Keep the previous pair and journal until compatibility and startup checks succeed. A manual offline recovery option must remain available.

## Row operation states

Reserve a fixed-width action slot per row. Keep activation intent independent from the package operation so undoing Enable or Disable leaves any staged update or rollback intact. Present each package operation in the slot as Downloading, Verifying, Pending Restart or Failed. Report real received and total bytes when the server provides a total. Show an indeterminate bar otherwise. A failure exposes the reason and Retry. Cancel a staged package independently from the switch.

Use background downloads and verification with progress snapshots dispatched to the UI. Update All runs the same per-package state machine, so rows expose independent progress. Each queued DLL publishes live snapshots to its row as its transfer runs. Unverified packages and failed version checks show Unknown.