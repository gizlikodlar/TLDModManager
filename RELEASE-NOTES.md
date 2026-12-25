# TLD Mod Manager v1.4.8

- **Steam restarts.** Mod Manager now distinguishes a failed launch from a restart it couldn't confirm. You can check whether your files were applied even if the game didn't reopen.
- **Notifications.** Restart progress and the final result now share one notification. Old results no longer trigger repeated pop-ups.
- **ModComponent packages.** Packages such as Candlelight v2.0.0 can now install when a Unity catalog includes a matching hash file. The installer still validates the catalog and its local bundles.
- **Mods button.** The label and counters stay on one line, and the button scales more consistently on wide screens.

## Install or update

**Steam for Windows only.** Keep your existing settings, receipts and backups when updating. There is no need to delete UserData.

If you use v1.4.1 or v1.4.2 and the in-game update is unavailable or cannot be queued, follow the [manual update steps](https://github.com/gizlikodlar/TLDModManager#update-an-existing-installation).

For a fresh installation or manual update, close the game and verify the downloaded DLL or ZIP against `SHA256SUMS.txt`. Copy the verified `TldModManager.dll` to the game's `Mods` folder. When updating manually, back up the previous DLL outside `Mods` before replacing it.

Keep `UserData/TldModManager` and `Mods/TldModManager.json` to retain settings and backups. The main ZIP contains the DLL, third-party licenses, and the offline recovery guide and script. The separate offline recovery ZIP contains the guide and script.
