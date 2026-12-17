# TLD Mod Manager v1.4.4

- **Package and dependency reliability.** Improved matching for verified DLLs, plugins, and content packages. Compatible installed dependencies are reused, while experimental releases still require an explicit choice.
- **Clearer catalog and update status.** Installed Mods shows version and connection status. Manage Mod explains missing verification evidence and offers review for eligible updates. Verified release history supports updates from older managed packages.
- **Settings, recovery, and restart.** Existing user settings are preserved in supported installs. Recovery can open another retained plan, and restart reports file application and game startup separately. Long installation paths are supported by the file helper.
- **Installation and interface.** Confirmed installs show download and verification progress. Search supports Backspace and dismissible notices can be cleared individually. Launcher activities transition smoothly and gain a green check when successful.
- **About.** Global Settings shows the running version, project background, and official repository.

## Install or update

If you use v1.4.1 or v1.4.2 and the in-game update is unavailable or cannot be queued, follow the [manual update steps](https://github.com/gizlikodlar/TLDModManager#update-an-existing-installation).

For a fresh installation or manual update, close the game and verify the downloaded DLL or ZIP against `SHA256SUMS.txt`. Copy the verified `TldModManager.dll` to the game's `Mods` folder. When updating manually, back up the previous DLL outside `Mods` before replacing it.

Keep `UserData/TldModManager` and `Mods/TldModManager.json` to retain settings and backups. The main ZIP contains the DLL, third-party licenses, and the offline recovery guide and script. The separate offline recovery ZIP contains the guide and script.
