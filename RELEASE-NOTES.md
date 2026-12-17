# TLD Mod Manager v1.4.2

- Browse Mods stays open after installation and remembers your search and scroll position. Start typing in either mod list to search.
- Catalog installs and updates use verified GitHub packages and the requirements for each release. The manager calls out newer releases that still need verification.
- Verify & Save checks your installed package before looking for updates. Compatible dependency updates can join the same installation review.
- The installer recommends the latest verified stable release and asks before installing an experimental version. Installed prereleases stay in place until you choose an eligible update or restore. Version History keeps long labels readable.

## Install or update

When upgrading from v1.4.1, use the manual update steps. v1.4.1 can detect v1.4.2 while leaving the update button unavailable.

For a fresh installation or manual update, close the game and verify the downloaded DLL or ZIP against `SHA256SUMS.txt`. Copy the verified `TldModManager.dll` to the game's `Mods` folder. When updating manually, back up the previous DLL outside `Mods` before replacing it.

Keep `UserData/TldModManager` and `Mods/TldModManager.json` to retain settings and backups. The main ZIP contains the DLL, third-party licenses, and the offline recovery guide and script. The separate offline recovery ZIP contains the guide and script.
