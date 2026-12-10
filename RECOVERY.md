# Recover Mod Manager outside the game

Use this procedure if a Mod Manager update prevents the game from reaching the main menu. The recovery script is available in the development repository and does not require MelonLoader or a running game.

1. Close The Long Dark completely.
2. Open the game's `UserData/TldModManager/Backups` folder. Choose a known working `TldModManager.dll.*.bak` file. The filename contains the version and recorded SHA-256.
3. Run the following command from the repository folder, substituting your actual game directory and backup filename.

```powershell
.\tools\Restore-ModManager.ps1 -GameDirectory 'D:\SteamLibrary\steamapps\common\TheLongDark' -BackupName '<complete backup filename>'
```

Use `-WhatIf` to preview the operation. The script checks the backup hash before replacing the DLL and retains the previous DLL under a unique `.bak` filename. It leaves the backup, repository links, settings and other mods in place. Start the game normally after recovery and check the Mod Manager version.

The digest checks file integrity against the backup record. Use backups from your own installation and select a version you previously confirmed worked. Recovery is manual because a DLL that prevents game startup cannot reliably report its own failure.
