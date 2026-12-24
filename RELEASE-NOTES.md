# TLD Mod Manager v1.4.7

This maintenance release fixes a plugin management error that could stop changes before any files were applied.

- **Managed plugins.** Uninstalling, enabling, disabling and replacing a plugin now use its complete, verified installation record. This fixes the "Active plugin ownership could not be verified" error when multiple releases contain the same DLL.
- **Clearer recovery guidance.** If a record is missing or inconsistent, the message identifies the affected file and explains what to check. Manually installed plugins remain under manual control.

## Install or update

If you use v1.4.1 or v1.4.2 and the in-game update is unavailable or cannot be queued, follow the [manual update steps](https://github.com/gizlikodlar/TLDModManager#update-an-existing-installation).

For a fresh installation or manual update, close the game and verify the downloaded DLL or ZIP against `SHA256SUMS.txt`. Copy the verified `TldModManager.dll` to the game's `Mods` folder. When updating manually, back up the previous DLL outside `Mods` before replacing it.

Keep `UserData/TldModManager` and `Mods/TldModManager.json` to retain settings and backups. The main ZIP contains the DLL, third-party licenses, and the offline recovery guide and script. The separate offline recovery ZIP contains the guide and script.
