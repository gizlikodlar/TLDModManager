# TLD Mod Manager v1.4.3 Hotfix

- Fixes a publisher receipt conflict that could block an update after restoring an older backup. Verified packages remain eligible when repository tag search settings change.
- Fixes the in-game Update button for Mod Manager's own verified GitHub DLL. Package identity, ownership and SHA-256 checks still apply.

## Install or update

If your installed version shows **Update available** with no usable **Update** button, use the [manual update steps](https://github.com/gizlikodlar/TLDModManager#update-an-existing-installation). This can affect v1.4.1 and v1.4.2.

For a fresh installation or manual update, close the game and verify the downloaded DLL or ZIP against `SHA256SUMS.txt`. Copy the verified `TldModManager.dll` to the game's `Mods` folder. When updating manually, back up the previous DLL outside `Mods` before replacing it.

Keep `UserData/TldModManager` and `Mods/TldModManager.json` to retain settings and backups. The main ZIP contains the DLL, third-party licenses, and the offline recovery guide and script. The separate offline recovery ZIP contains the guide and script.
