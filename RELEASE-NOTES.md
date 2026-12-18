# TLD Mod Manager v1.4.5

This maintenance release improves dependency-check efficiency and provides clearer lifecycle diagnostics.

- **Dependency checks.** Avoid redundant scans when catalog and installed mod information have not changed. Required checks still run when dependencies or installed providers change.
- **Lifecycle messages.** The MelonLoader console reports successful initialization and shutdown, gameplay entry, and the return to the main menu.
- **About.** Global Settings includes a refined statement of the project's philosophy.

## Install or update

If you use v1.4.1 or v1.4.2 and the in-game update is unavailable or cannot be queued, follow the [manual update steps](https://github.com/gizlikodlar/TLDModManager#update-an-existing-installation).

For a fresh installation or manual update, close the game and verify the downloaded DLL or ZIP against `SHA256SUMS.txt`. Copy the verified `TldModManager.dll` to the game's `Mods` folder. When updating manually, back up the previous DLL outside `Mods` before replacing it.

Keep `UserData/TldModManager` and `Mods/TldModManager.json` to retain settings and backups. The main ZIP contains the DLL, third-party licenses, and the offline recovery guide and script. The separate offline recovery ZIP contains the guide and script.
