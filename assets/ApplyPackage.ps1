param([Parameter(Mandatory)][string]$Plan)
$batch = Get-Content -LiteralPath $Plan -Raw | ConvertFrom-Json
$anyFailed = $false
$ErrorActionPreference = 'Stop'
$root = Split-Path -LiteralPath $PSCommandPath
function Digest([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash }
function Log([string]$Message) { Add-Content -LiteralPath (Join-Path $root 'Operations.log') -Value "[$([DateTime]::UtcNow.ToString('o'))] $Message" }

function RequireChild([string]$Path, [string]$Directory) {
    $parent = [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($Path))
    if ($parent -ne [IO.Path]::GetFullPath($Directory).TrimEnd('\')) { throw 'Unexpected package path.' }
    foreach ($candidate in @($parent,$Path)) {
        if ((Test-Path -LiteralPath $candidate) -and ((Get-Item -LiteralPath $candidate -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Linked package paths are unsupported.'
        }
    }
}
function WriteBackup($Job, [string]$Directory) {
    New-Item -ItemType Directory -Force -Path $Directory | Out-Null
    if ($Job.Version -notmatch '^[0-9]+(\.[0-9]+){1,3}$') { throw 'Unexpected installed version format.' }
    $folder = Join-Path $Directory ([Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $folder | Out-Null
    $file = Join-Path $folder ([IO.Path]::GetFileName($Job.Source))
    Copy-Item -LiteralPath $Job.Source -Destination $file
    if ((Digest $file) -ne $Job.Original) { throw 'Backup verification failed.' }
    Set-Content -LiteralPath (Join-Path $folder 'sha256.txt') -Value $Job.Original -Encoding Ascii
    Log "Uninstall backup $file"
}

function ApplyActivationGroup($Moves,[string]$Mods) {
    $disabledRoot = Join-Path $root 'Disabled'
    $disabled = Join-Path $disabledRoot 'Mods'
    RequireChild $disabledRoot $root
    RequireChild $disabled $disabledRoot
    $done = [Collections.Generic.List[object]]::new()
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($move in $Moves) {
        $from = [IO.Path]::GetDirectoryName($move.Source)
        $to = if ($from -eq $Mods) { $disabled } else { $Mods }
        RequireChild $move.Source $(if ($from -eq $Mods) { $Mods } else { $disabled })
        RequireChild $move.Destination $to
        $name = [IO.Path]::GetFileName($move.Source)
        if ($name -eq 'TldModManager.dll' -or $name -ne [IO.Path]::GetFileName($move.Destination) -or !$seen.Add($name)) {
            throw 'Invalid or duplicate activation file.'
        }
        if ($move.Package) {
            if (($from -ne $Mods -and $from -ne $disabled) -or
                $move.Source -ne (PackagePath $move.Package.Folder $from) -or
                $move.Destination -ne (PackagePath $move.Package.Folder $to) -or
                $move.Package.Main -eq 'TldModManager.dll' -or $move.Package.Main.Contains('/')) {
                throw 'Invalid managed package activation.'
            }
            $receipt = PackagePath ($move.Package.Folder + '.json') (Join-Path $root 'PackageInventory')
            $owned = Get-Content -LiteralPath $receipt -Raw | ConvertFrom-Json
            if ($owned.Folder -ne $move.Package.Folder -or $owned.Main -ne $move.Package.Main) {
                throw 'Package ownership changed before activation.'
            }
            [void](CheckOwnedPackage $owned $move.Source -AllowSettings)
            $main = PackagePath $owned.Main $move.Source
        } else { $main = $move.Source }
        if ((Digest $main) -ne $move.Original) { throw "An activation source changed: $name" }
        if (Test-Path -LiteralPath $move.Destination) { throw "Activation destination is occupied: $name" }
        if ($move.Version -notmatch '^[0-9]+(\.[0-9]+){1,3}$') { throw 'Unexpected installed version format.' }
    }

    $backups = Join-Path $root 'Backups'
    RequireChild $backups $root
    New-Item -ItemType Directory -Force -Path $backups | Out-Null
    foreach ($move in $Moves) {
        $backup = Join-Path $backups ('{0}.{1}_{2}_{3}.bak' -f [IO.Path]::GetFileName($move.Source),$move.Version,$move.Original,[Guid]::NewGuid().ToString('N'))
        if ($move.Package) { continue }
        Copy-Item -LiteralPath $move.Source -Destination $backup
        if ((Digest $backup) -ne $move.Original) { throw 'Activation backup verification failed.' }
        Log "Backup $backup"
    }
    New-Item -ItemType Directory -Force -Path $disabled | Out-Null
    try {
        foreach ($move in $Moves) {
            if ($move.Package) {
                $receipt = PackagePath ($move.Package.Folder + '.json') (Join-Path $root 'PackageInventory')
                $owned = Get-Content -LiteralPath $receipt -Raw | ConvertFrom-Json
                if ($owned.Folder -ne $move.Package.Folder -or $owned.Main -ne $move.Package.Main -or
                    (Digest (PackagePath $owned.Main $move.Source)) -ne $move.Original) {
                    throw 'Activation source changed during application.'
                }
                [void](CheckOwnedPackage $owned $move.Source -AllowSettings)
                [IO.Directory]::Move($move.Source, $move.Destination)
            } else {
                if ((Digest $move.Source) -ne $move.Original) { throw 'Activation source changed during application.' }
                [IO.File]::Move($move.Source, $move.Destination)
            }
            $done.Add($move)
        }
    } catch {
        $failure = $_
        for ($i = $done.Count - 1; $i -ge 0; $i--) {
            $move = $done[$i]
            try {
                if ($move.Package) { [IO.Directory]::Move($move.Destination, $move.Source) }
                else { [IO.File]::Move($move.Destination, $move.Source) }
            }
            catch { Log "Activation rollback failed for $($move.Source). Original DLL is at $($move.Destination): $_" }
        }
        throw $failure
    }
    foreach ($move in $done) { Log "Changed activation: $($move.Destination)" }
}

function PackagePath([string]$Relative, [string]$Base) {
    $result = $Base
    foreach ($part in $Relative.Split('/')) {
        if ($part -notmatch '^[a-zA-Z0-9][a-zA-Z0-9 _.-]{0,149}$' -or $part -ne $part.Trim() -or
            $part.EndsWith('.') -or $part.Split('.')[0] -match '^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])$') {
            throw 'Unsafe package path.'
        }
        $result = Join-Path $result $part
        if ((Test-Path -LiteralPath $result) -and ((Get-Item -LiteralPath $result -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Linked package paths are unsupported.'
        }
    }
    return $result
}

function CheckOwnedPackage($Package, [string]$Directory, [switch]$AllowSettings) {
    $paths = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $folders = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($file in $Package.Files) {
        $target = PackagePath $file.Relative $Directory
        if (!$paths.Add($target) -or !(Test-Path -LiteralPath $target -PathType Leaf) -or (Digest $target) -ne $file.Hash) {
            throw "Package file changed or went missing: $($file.Relative)"
        }
        $parent = Split-Path -LiteralPath $target
        while ($parent -ne $Directory) {
            [void]$folders.Add($parent)
            $parent = Split-Path -LiteralPath $parent
        }
    }
    $settings = $null
    if ($AllowSettings) {
        $expected = PackagePath ([IO.Path]::ChangeExtension($Package.Main, '.json')) $Directory
        if (!$paths.Contains($expected) -and (Test-Path -LiteralPath $expected -PathType Leaf)) {
            [void]$paths.Add($expected)
            $settings = $expected
        }
    }
    foreach ($parent in @($Directory) + @($folders)) {
        foreach ($item in Get-ChildItem -LiteralPath $parent -Force) {
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
                (!$paths.Contains($item.FullName) -and !$folders.Contains($item.FullName))) {
                throw "The package directory contains unowned files: $($item.Name)"
            }
        }
    }
    return $settings
}

function RemovePreparedDirectory([string]$Path, [string]$Parent) {
    RequireChild $Path $Parent
    if (Test-Path -LiteralPath $Path -PathType Container) {
        Remove-Item -LiteralPath $Path -Force -Recurse
    }
}

function InstallPackageDirectory($job, [string]$Mods, [string]$currentSettings, [string]$currentSettingsHash) {
    $package = $job.Package
    if ($package.Folder.Contains('/') -or (PackagePath $package.Folder $Mods) -ne $job.Destination) {
        throw 'Invalid package destination.'
    }
    $inventory = Join-Path $root 'PackageInventory'
    RequireChild $inventory $root
    New-Item -ItemType Directory -Path $inventory -Force | Out-Null
    $receipt = PackagePath ($package.Folder + '.json') $inventory
    $disabledMods = Join-Path $root 'Disabled\Mods'
    $otherRoot = if ($Mods -eq $disabledMods) { [string]$batch.Mods } else { $disabledMods }
    if ((Test-Path -LiteralPath $job.Destination) -or (Test-Path -LiteralPath $receipt) -or
        (Test-Path -LiteralPath (PackagePath $package.Folder $otherRoot))) {
        throw 'The package folder or its ownership record is occupied.'
    }
    $work = Join-Path $Mods ('.' + [Guid]::NewGuid().ToString('N'))
    $draftReceipt = Join-Path $inventory ('.' + [Guid]::NewGuid().ToString('N') + '.tmp')
    RequireChild $work $Mods
    RequireChild $draftReceipt $inventory
    New-Item -ItemType Directory -Path $work | Out-Null
    try {
        foreach ($file in $package.Files) {
            RequireChild $file.Staged (Join-Path $root 'Staging')
            if ((Digest $file.Staged) -ne $file.Hash) { throw 'A staged package file failed SHA-256 verification.' }
            $target = PackagePath $file.Relative $work
            New-Item -ItemType Directory -Path (Split-Path -LiteralPath $target) -Force | Out-Null
            [IO.File]::Copy($file.Staged, $target)
            if ((Digest $target) -ne $file.Hash) { throw 'A package copy failed SHA-256 verification.' }
        }
        if (!$currentSettings -and $package.Settings) {
            $currentSettings = $package.Settings.Staged
            $currentSettingsHash = $package.Settings.Hash
            RequireChild $currentSettings (Join-Path $root 'Staging')
        }
        if ($currentSettings) {
            $settingsTarget = PackagePath ([IO.Path]::ChangeExtension($package.Main, '.json')) $work
            if ((Digest $currentSettings) -ne $currentSettingsHash) { throw 'Package settings failed SHA-256 verification.' }
            [IO.File]::Copy($currentSettings, $settingsTarget)
        }
        $main = PackagePath $package.Main $work
        if ((Digest $main) -ne $job.Hash) { throw 'The mod DLL failed SHA-256 verification.' }
        @{Folder=$package.Folder;Main=$package.Main;Version=$package.Version;ArchiveHash=$package.ArchiveHash;Files=@(foreach ($f in $package.Files) {
            @{Relative=$f.Relative;Hash=$f.Hash}
        })} | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $draftReceipt -Encoding UTF8
        [IO.Directory]::Move($work, $job.Destination)
        try { [IO.File]::Move($draftReceipt, $receipt) }
        catch { [IO.Directory]::Move($job.Destination, $work); throw }
    } finally {
        RemovePreparedDirectory $work $Mods
        if (Test-Path -LiteralPath $draftReceipt) { Remove-Item -LiteralPath $draftReceipt }
    }
}

function RemovePackageDirectory($job, [string]$Mods, [string]$backupRoot) {
    $package = $job.Package
    $source = PackagePath $package.Folder $Mods
    if ((PackagePath $package.Main $source) -ne $job.Source) {
        $source = PackagePath $package.Folder (Join-Path $root 'Disabled\Mods')
    }
    if ($package.Folder.Contains('/') -or (PackagePath $package.Main $source) -ne $job.Source) { throw 'Invalid owned package location.' }
    if ((Digest $job.Source) -ne $job.Original) { throw 'The installed mod changed before removal.' }
    $settings = CheckOwnedPackage $package $source -AllowSettings
    $inventory = Join-Path $root 'PackageInventory'
    RequireChild $inventory $root
    $receipt = PackagePath ($package.Folder + '.json') $inventory
    $backup = Join-Path $backupRoot ([Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $backup -Force | Out-Null
    $backupReceipt = Get-Content -LiteralPath $receipt -Raw | ConvertFrom-Json
    if ($settings) { $backupReceipt | Add-Member -NotePropertyName SettingsHash -NotePropertyValue (Digest $settings) -Force }
    $backupReceipt | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $backup 'package.json') -Encoding UTF8
    Set-Content -LiteralPath (Join-Path $backup 'sha256.txt') -Value $job.Original -Encoding Ascii
    $archived = Join-Path $backup $package.Folder
    [IO.Directory]::Move($source, $archived)
    try { Remove-Item -LiteralPath $receipt }
    catch { [IO.Directory]::Move($archived, $source); throw }
    Log "Archived package: $archived"
    return $backup
}

function ReplacePackageDirectory($job, [string]$Mods) {
    if ($job.Previous.Folder -ne $job.Package.Folder -or $job.Previous.Main -ne $job.Package.Main) {
        throw 'Replacement package identity differs from the installed package.'
    }
    $backups = Join-Path $root 'Backups'
    RequireChild $backups $root
    $packageBackups = Join-Path $backups 'Packages'
    RequireChild $packageBackups $backups
    $old = [pscustomobject]@{Package=$job.Previous; Source=$job.Source; Original=$job.Original}
    $backup = RemovePackageDirectory $old $Mods $packageBackups
    try {
        $backupReceipt = Get-Content -LiteralPath (Join-Path $backup 'package.json') -Raw | ConvertFrom-Json
        $settings = if ($backupReceipt.SettingsHash) {
            PackagePath ([IO.Path]::ChangeExtension($job.Previous.Main, '.json')) (Join-Path $backup $job.Previous.Folder)
        }
        $destinationRoot = [IO.Path]::GetDirectoryName($job.Destination)
        if ($destinationRoot -ne $Mods -and $destinationRoot -ne (Join-Path $root 'Disabled\Mods')) {
            throw 'Invalid package replacement root.'
        }
        ApplyInstall $job $destinationRoot $settings $backupReceipt.SettingsHash
    }
    catch {
        $failure = $_
        if (!(Test-Path -LiteralPath $job.Destination)) {
            $receipt = Join-Path (Join-Path $root 'PackageInventory') ($old.Package.Folder + '.json')
            [IO.Directory]::Move((Join-Path $backup $old.Package.Folder), $job.Destination)
            Copy-Item -LiteralPath (Join-Path $backup 'package.json') -Destination $receipt
            Log 'Original package restored.'
        }
        throw $failure
    }
}
function DiscardInstallPayload($job) {
    $paths = if ($job.Package) { @($job.Package.Files | ForEach-Object Staged) } else { @($job.Staged) }
    if ($job.Package.Settings) { $paths += $job.Package.Settings.Staged }
    foreach ($path in $paths) {
        RequireChild $path (Join-Path $root 'Staging')
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
    }
}
function ApplyInstall($job, [string]$Mods, [string]$settings, [string]$settingsHash) {
    $temporary = $null
    try {
        if ($job.Package) { InstallPackageDirectory $job $Mods $settings $settingsHash } else {
        RequireChild $job.Destination $Mods
        RequireChild $job.Staged (Join-Path $root 'Staging')
        if ([IO.Path]::GetFileName($job.Destination) -eq 'TldModManager.dll') { throw 'The manager cannot be installed through this operation.' }
        if ((Test-Path -LiteralPath $job.Destination) -or (Test-Path -LiteralPath (Join-Path $root ('Disabled\Mods\' + [IO.Path]::GetFileName($job.Destination))))) { throw 'The installation destination is occupied.' }
        if ((Digest $job.Staged) -ne $job.Hash) { throw 'The staged DLL failed SHA-256 verification.' }
        $temporary = $job.Destination + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
        Copy-Item -LiteralPath $job.Staged -Destination $temporary
        if ((Digest $temporary) -ne $job.Hash) { throw 'Installation copy verification failed.' }
        [IO.File]::Move($temporary, $job.Destination)
        }
        if ($job.Repository -match '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') {
            try {
                $sources = Join-Path $root 'InstallSources'
                RequireChild $sources $root
                New-Item -ItemType Directory -Force -Path $sources | Out-Null
                $receipt = Join-Path $sources ($job.Hash + '.txt')
                RequireChild $receipt $sources
                $metadata = @($job.Repository)
                if ($job.ReleaseAsset) { $metadata += @($job.ReleaseAsset, [string]$job.TagPrefix, [string]$job.Prereleases, [string]$job.AliasTag) }
                Set-Content -LiteralPath $receipt -Value $metadata -Encoding UTF8
            } catch { Log "File installed, but its repository receipt could not be recorded: $_" }
        }
        Log "Installed SHA-256 $($job.Hash) to $($job.Destination)"

    } finally {
        if ($temporary -and (Test-Path -LiteralPath $temporary)) { Remove-Item -LiteralPath $temporary }
    }
}

function ApplyInstallGroup($job, [string]$Mods) {
    $installed = [Collections.Generic.List[object]]::new()
    try {
        foreach ($item in $job.Installs) {
            ApplyInstall $item $Mods
            $installed.Add($item)
        }
        if ($job.Moves.Count -gt 0) { ApplyActivationGroup $job.Moves $Mods }
    } catch {
        foreach ($item in $installed) {
            try {
                if ($item.Package) {
                    CheckOwnedPackage $item.Package $item.Destination
                    $receipt = Join-Path (Join-Path $root 'PackageInventory') ($item.Package.Folder + '.json')
                    RemovePreparedDirectory $item.Destination $Mods
                    Remove-Item -LiteralPath $receipt
                } elseif ((Digest $item.Destination) -eq $item.Hash) { Remove-Item -LiteralPath $item.Destination }
            } catch { Log "Install rollback failed for $($item.Destination): $_" }
        }
        throw
    } finally {
        foreach ($item in $job.Installs) {
            DiscardInstallPayload $item
        }
    }
}

function ApplyUninstall($job, [string]$Mods) {
        if ($job.Package) {
            $packageBackups = Join-Path $root 'Uninstalled'
            RequireChild $packageBackups $root
            [void](RemovePackageDirectory $job $Mods $packageBackups)
            return
        }
        $parent = [IO.Path]::GetDirectoryName($job.Source)
        $allowed = if ($parent -eq $Mods) { $Mods } else { Join-Path $root 'Disabled\Mods' }
        RequireChild $job.Source $allowed
        if ([IO.Path]::GetFileName($job.Source) -eq 'TldModManager.dll') { throw 'The manager cannot be uninstalled.' }
        if ((Digest $job.Source) -ne $job.Original) { throw 'The installed DLL changed since uninstall was scheduled.' }
        $uninstalled = Join-Path $root 'Uninstalled'
        RequireChild $uninstalled $root
        WriteBackup $job $uninstalled
        Remove-Item -LiteralPath $job.Source
        Log "Uninstalled $($job.Source)"

}

function ApplyUninstallGroup($job, [string]$Mods) {
    ApplyActivationGroup $job.Moves $Mods
    try { ApplyUninstall $job.Removal $Mods }
    catch {
        $failure = $_
        if (Test-Path -LiteralPath $job.Removal.Source) {
            $reverse = @(foreach ($move in $job.Moves) {
                [pscustomobject]@{Source=$move.Destination;Destination=$move.Source;Original=$move.Original;Version=$move.Version;Package=$move.Package}
            })
            ApplyActivationGroup $reverse $Mods
        }
        throw $failure
    }
}

foreach ($job in $batch.Operations) {
$backup = $null
$temporary = $null
$modified = $false
try {

    $game = Get-Process -Id $batch.GamePid -ErrorAction SilentlyContinue
    if ($game -and $game.StartTime -and $game.StartTime.ToUniversalTime().Ticks.ToString() -eq $batch.Started) {
        if (-not $game.WaitForExit(120000)) { throw 'Timed out waiting for the game to exit.' }
    }
    if (Get-Process tld -ErrorAction SilentlyContinue) { throw 'The game is still running.' }
    if ($job.Kind -eq 'ActivationGroup') {
        ApplyActivationGroup $job.Moves $batch.Mods
        continue
    }
    if ($job.Kind -eq 'ReplacePackage') {
        try { ReplacePackageDirectory $job $batch.Mods } finally { DiscardInstallPayload $job }
        continue
    }
    if ($job.Kind -eq 'InstallGroup') {
        ApplyInstallGroup $job $batch.Mods
        continue
    }
    if ($job.Kind -eq 'Install') {
        try { ApplyInstall $job $batch.Mods } finally { DiscardInstallPayload $job }
        continue
    }
    if ($job.Kind -eq 'UninstallGroup') {
        ApplyUninstallGroup $job $batch.Mods
        continue
    }
    if ($job.Kind -eq 'Uninstall') {
        ApplyUninstall $job $batch.Mods
        continue
    }
    if ([IO.Path]::GetFileName($job.Source) -eq 'TldModManager.dll' -or
        [IO.Path]::GetFileName($job.Destination) -eq 'TldModManager.dll') {
        $manager = [IO.Path]::GetFullPath((Join-Path $batch.Mods 'TldModManager.dll'))
        if (!$job.Staged -or [IO.Path]::GetFullPath($job.Source) -ne $manager -or
            [IO.Path]::GetFullPath($job.Destination) -ne $manager) {
            throw 'Mod Manager can only be updated in place with a staged DLL.'
        }
        RequireChild $job.Staged (Join-Path $root 'Staging')
    }
    if ((Digest $job.Source) -ne $job.Original) { throw 'The installed DLL changed since the operation was scheduled.' }
    if ($job.Source -ne $job.Destination -and (Test-Path -LiteralPath $job.Destination)) { throw 'The destination is occupied.' }
    if ($job.Staged -and (Digest $job.Staged) -ne $job.Hash) { throw 'The staged DLL failed SHA-256 verification.' }
    $folder = Join-Path $root 'Backups'
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    if ($job.Version -notmatch '^[0-9]+(\.[0-9]+){1,3}$') { throw 'Unexpected installed version format.' }
    $backup = Join-Path $folder ('{0}.{1}_{2}_{3}.bak' -f [IO.Path]::GetFileName($job.Source),$job.Version,$job.Original,[Guid]::NewGuid().ToString('N'))
    Copy-Item -LiteralPath $job.Source -Destination $backup
    if ((Digest $backup) -ne $job.Original) { throw 'Backup verification failed.' }
    Log "Backup $backup"
    if ($job.Staged -or $job.Source -ne $job.Destination) {
        New-Item -ItemType Directory -Force -Path (Split-Path -LiteralPath $job.Destination) | Out-Null
        $temporary = $job.Destination + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
        $candidate = if ($job.Staged) { $job.Staged } else { $backup }
        Copy-Item -LiteralPath $candidate -Destination $temporary
        if ((Digest $temporary) -ne (Digest $candidate)) { throw 'Destination copy verification failed.' }
        if ($job.Source -eq $job.Destination) { [IO.File]::Replace($temporary, $job.Destination, ($temporary + ".original")); Remove-Item -LiteralPath ($temporary + ".original") -ErrorAction SilentlyContinue }
        else { [IO.File]::Move($temporary, $job.Destination) }
        $modified = $true
        if ($job.Source -ne $job.Destination) { Remove-Item -LiteralPath $job.Source }
    }
    Log "Applied SHA-256 $(Digest $job.Destination) to $($job.Destination)"
} catch {
    Log "Failed: $_"
    if ($modified -and $backup) {
        try {
            if (-not (Test-Path -LiteralPath $job.Source) -or $job.Source -eq $job.Destination) {
                [IO.File]::Copy($backup, $job.Source, $true)
            }
            if ($job.Source -ne $job.Destination) { Remove-Item -LiteralPath $job.Destination }
            Log 'Original DLL restored.'
        } catch { Log "Automatic recovery failed: $_. Verified backup: $backup" }
    }
    $anyFailed = $true
} finally {
    if ($temporary -and (Test-Path -LiteralPath $temporary)) { Remove-Item -LiteralPath $temporary }
    if ($job.Staged -and (Test-Path -LiteralPath $job.Staged)) { Remove-Item -LiteralPath $job.Staged }

}
}
Remove-Item -LiteralPath $Plan
if ($anyFailed) { exit 1 }
if ($batch.Restart) { Start-Process 'steam://rungameid/305620' }


