param([Parameter(Mandatory)][string]$Plan, [ValidateSet("Apply","Inspect","Complete","Rollback","Launch")][string]$Mode = "Apply", [int]$WaitForGamePid = 0, [int]$WorkerPid = 0, [long]$WorkerStarted = 0, [string]$GameExe)
$batch = if ($Mode -ne "Launch") { Get-Content -LiteralPath $Plan -Raw | ConvertFrom-Json }
$anyFailed = $false
$ErrorActionPreference = 'Stop'
$root = Split-Path -LiteralPath $PSCommandPath
function Digest([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash }
function Log([string]$Message) {
    try {
        [IO.File]::AppendAllText((Join-Path $root 'Operations.log'), "[$([DateTime]::UtcNow.ToString('o'))] $Message" + [Environment]::NewLine)
    } catch {
        Write-Warning "Unable to write Operations.log: $($_.Exception.Message)"
    }
}

$id = [IO.Path]::GetFileNameWithoutExtension($Plan)
$journal = Join-Path $root ($id + '.journal')
if ($batch.Id -and $batch.Id -ne $id) { throw 'Transaction ID does not match the plan filename.' }
$lock = $null
$script:journalFailed = $false
function Record([string]$Phase, [string]$Source = '', [string]$Destination = '', [string]$Hash = '') {
    $entry = @{ Time = [DateTime]::UtcNow.ToString('o'); Phase = $Phase; Source = $Source; Destination = $Destination; Hash = $Hash }
    $bytes = [Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -Compress -InputObject $entry) + [Environment]::NewLine)
    try {
        $file = [IO.File]::Open($journal, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::Read)
        try {
            if ($file.Length -gt 0) {
                $file.Position = $file.Length - 1
                if ($file.ReadByte() -ne 10) { $file.WriteByte(10) }
            }
            $file.Write($bytes, 0, $bytes.Length)
            $file.Flush($true)
        }
        finally { $file.Dispose() }
    } catch {
        $script:journalFailed = $true
        throw "Transaction journal could not be persisted ($id, $Phase). The plan and recovery files were retained. $($_.Exception.Message)"
    }
}

function CopyDurable([string]$Source, [string]$Destination) {
    $inputFile = [IO.File]::Open($Source, 'Open', 'Read', 'Read')
    try {
        $outputFile = [IO.File]::Open($Destination, 'CreateNew', 'Write', 'None')
        try { $inputFile.CopyTo($outputFile); $outputFile.Flush($true) }
        finally { $outputFile.Dispose() }
    } finally { $inputFile.Dispose() }
}

function BackupVersion([string]$Version) {
    if ($Version -and $Version.Length -le 64 -and $Version -match '^[0-9A-Za-z][0-9A-Za-z.+-]*$') { return $Version }
    return 'unknown'
}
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
    $folder = Join-Path $Directory ([Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $folder | Out-Null
    $file = Join-Path $folder ([IO.Path]::GetFileName($Job.Source))
    CopyDurable $Job.Source $file
    if ((Digest $file) -ne $Job.Original) { throw 'Backup verification failed.' }
    Set-Content -LiteralPath (Join-Path $folder 'sha256.txt') -Value $Job.Original -Encoding Ascii
    Log "Uninstall backup $file"
    return $folder
}

function AssertGameStopped {
    if (Get-Process tld -ErrorAction SilentlyContinue) {
        $script:gameStartedDuringApply = $true
        Record 'GameOpenedDuringTransaction'
        throw 'The game is running. The transaction has been retained.'
    }
}

# Rename first, then verify the object actually removed from the live path.
# A concurrent replacement is retained even if the original path becomes occupied.
function CaptureSource([string]$Source, [string]$Captured, [string]$Expected) {
    Record 'SourceCaptureStarted' $Source $Captured $Expected
    AssertGameStopped
    if ((Digest $Source) -ne $Expected) { throw 'The source changed after backup.' }
    [IO.File]::Move($Source, $Captured)
    if ((Digest $Captured) -ne $Expected) {
        if (!(Test-Path -LiteralPath $Source)) { [IO.File]::Move($Captured, $Source) }
        throw 'The captured source did not match the backup. Its contents were retained.'
    }
    Record 'SourceCaptured' $Source $Captured $Expected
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
    }

    $backups = Join-Path $root 'Backups'
    RequireChild $backups $root
    New-Item -ItemType Directory -Force -Path $backups | Out-Null
    foreach ($move in $Moves) {
        $backup = Join-Path $backups ('{0}.{1}_{2}_{3}.bak' -f [IO.Path]::GetFileName($move.Source),(BackupVersion $move.Version),$move.Original,[Guid]::NewGuid().ToString('N'))
        if ($move.Package) { continue }
        Record "BackupStarted" $move.Source $backup $move.Original
        CopyDurable $move.Source $backup
        if ((Digest $backup) -ne $move.Original) { throw 'Activation backup verification failed.' }
        Record "BackupVerified" $move.Source $backup $move.Original
        Log "Backup $backup"
    }
    New-Item -ItemType Directory -Force -Path $disabled | Out-Null
    try {
        foreach ($move in $Moves) {
            Record "ActivationStarted" $move.Source $move.Destination $move.Original
            AssertGameStopped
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
            $main = if ($move.Package) { PackagePath $move.Package.Main $move.Destination } else { $move.Destination }
            if ((Digest $main) -ne $move.Original) { throw "Activation destination failed verification." }
            if ($move.Package) { [void](CheckOwnedPackage $owned $move.Destination -AllowSettings) }
            Record "ActivationVerified" $move.Source $move.Destination $move.Original
        }
    } catch {
        $failure = $_
        if ($script:journalFailed -or $script:gameStartedDuringApply) { throw $failure }
        for ($i = $done.Count - 1; $i -ge 0; $i--) {
            $move = $done[$i]
            try {
                Record "ActivationRollbackStarted" $move.Destination $move.Source $move.Original
                if ($move.Package) { [IO.Directory]::Move($move.Destination, $move.Source) }
                else { [IO.File]::Move($move.Destination, $move.Source) }
                $restored = if ($move.Package) { PackagePath $move.Package.Main $move.Source } else { $move.Source }
                if ((Digest $restored) -ne $move.Original) { throw "Activation rollback failed verification." }
                Record "ActivationRolledBack" $move.Destination $move.Source $move.Original
            }
            catch { if ($script:journalFailed) { throw }; Log "Activation rollback failed for $($move.Source). Original DLL is at $($move.Destination): $_" }
        }
        throw $failure
    }
    foreach ($move in $done) { Log "Changed activation: $($move.Destination)" }
}

function PackagePath([string]$Relative, [string]$Base) {
    $result = $Base
    foreach ($part in $Relative.Split('/')) {
        if ($part -cnotmatch '^[a-zA-Z0-9][a-zA-Z0-9 _.-]{0,149}$' -or $part -ne $part.Trim() -or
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

function PackageReceiptJson($package) {
    [ordered]@{Folder=$package.Folder;Main=$package.Main;Version=$package.Version;ArchiveHash=$package.ArchiveHash;Files=@(foreach ($f in $package.Files) {
        [ordered]@{Relative=$f.Relative;Hash=$f.Hash}
    })} | ConvertTo-Json -Depth 5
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
        PackageReceiptJson $package | Set-Content -LiteralPath $draftReceipt -Encoding UTF8
        AssertGameStopped
        [IO.Directory]::Move($work, $job.Destination)
        Record 'PackageReceiptPublishStarted' $draftReceipt $receipt (Digest $draftReceipt)
        AssertGameStopped
        [IO.File]::Move($draftReceipt, $receipt)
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
    $receiptHash = Digest $receipt
    if ($settings) { $backupReceipt | Add-Member -NotePropertyName SettingsHash -NotePropertyValue (Digest $settings) -Force }
    $backupReceipt | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $backup 'package.json') -Encoding UTF8
    Set-Content -LiteralPath (Join-Path $backup 'sha256.txt') -Value $job.Original -Encoding Ascii
    $archived = Join-Path $backup $package.Folder
    Record 'PackageArchiveStarted' $source $archived $job.Original
    AssertGameStopped
    [IO.Directory]::Move($source, $archived)
    try {
        [void](CheckOwnedPackage $package $archived -AllowSettings)
        if ((Digest (PackagePath $package.Main $archived)) -ne $job.Original) { throw 'Archived package DLL changed.' }
        if ($settings -and (Digest (PackagePath ([IO.Path]::GetFileName($settings)) $archived)) -ne $backupReceipt.SettingsHash) {
            throw 'Archived package settings changed.'
        }
        Record 'PackageArchiveVerified' $source $archived $job.Original
        CaptureSource $receipt (Join-Path $backup 'ownership.original') $receiptHash
    }
    catch {
        if (!$script:gameStartedDuringApply -and !(Test-Path -LiteralPath $source)) { [IO.Directory]::Move($archived, $source) }
        throw
    }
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
        $oldRoot = Split-Path -Parent $job.Source
        if (!$script:journalFailed -and !$script:gameStartedDuringApply -and !(Test-Path -LiteralPath $oldRoot)) {
            $receipt = Join-Path (Join-Path $root 'PackageInventory') ($old.Package.Folder + '.json')
            [IO.Directory]::Move((Join-Path $backup $old.Package.Folder), $oldRoot)
            [IO.File]::Copy((Join-Path $backup 'package.json'), $receipt, $false)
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
        AssertGameStopped
        [IO.File]::Move($temporary, $job.Destination)
        }
        if ($job.Repository -match '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') {
            try {
                $sources = Join-Path $root 'InstallSources'
                RequireChild $sources $root
                New-Item -ItemType Directory -Force -Path $sources | Out-Null
                $receipt = Join-Path $sources ($job.Hash + '.txt')
                RequireChild $receipt $sources
                $metadata = @(SourceReceiptLines $job)
                $receiptDraft = Join-Path $sources ([Guid]::NewGuid().ToString('N') + '.draft')
                Set-Content -LiteralPath $receiptDraft -Value $metadata -Encoding UTF8
                try {
                    $receiptHash = Digest $receiptDraft
                    if (Test-Path -LiteralPath $receipt) {
                        if ((Digest $receipt) -ne $receiptHash) { throw 'A different publisher receipt already exists.' }
                    } else {
                        Record 'SourceReceiptPublishStarted' $receiptDraft $receipt $receiptHash
                        AssertGameStopped
                        [IO.File]::Move($receiptDraft,$receipt)
                    }
                    if ((Digest $receipt) -ne $receiptHash) { throw 'Publisher receipt verification failed.' }
                    Record 'SourceReceiptVerified' '' $receipt $receiptHash
                } finally {
                    if (Test-Path -LiteralPath $receiptDraft) { Remove-Item -LiteralPath $receiptDraft }
                }
            } catch { throw "Publisher receipt could not be committed: $_" }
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
                if ($script:journalFailed -or $script:gameStartedDuringApply) { break }
                $rollback = Join-Path $root 'RollbackPayloads'
                RequireChild $rollback $root
                New-Item -ItemType Directory -Path $rollback -Force | Out-Null
                if ($item.Package) {
                    $remove = [pscustomobject]@{Package=$item.Package; Source=(PackagePath $item.Package.Main $item.Destination); Original=$item.Hash}
                    [void](RemovePackageDirectory $remove $Mods $rollback)
                } else {
                    $captured = Join-Path $rollback ([Guid]::NewGuid().ToString('N') + '.original')
                    CaptureSource $item.Destination $captured $item.Hash
                }
            } catch { Log "Install rollback failed for $($item.Destination): $_" }
        }
        throw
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
        $archive = WriteBackup $job $uninstalled
        CaptureSource $job.Source (Join-Path $archive 'captured.original') $job.Original
        Log "Uninstalled $($job.Source)"

}

function ApplyUninstallGroup($job, [string]$Mods) {
    ApplyActivationGroup $job.Moves $Mods
    try { ApplyUninstall $job.Removal $Mods }
    catch {
        $failure = $_
        if (!$script:journalFailed -and !$script:gameStartedDuringApply -and (Test-Path -LiteralPath $job.Removal.Source)) {
            $reverse = @(foreach ($move in $job.Moves) {
                [pscustomobject]@{Source=$move.Destination;Destination=$move.Source;Original=$move.Original;Version=$move.Version;Package=$move.Package}
            })
            ApplyActivationGroup $reverse $Mods
        }
        throw $failure
    }
}

function Invoke-ActivationRecovery([string]$Action) {
    RequireChild $Plan $root
    if ([IO.Path]::GetFileName($Plan) -notmatch '^[0-9a-f]{32}\.json$' -or
        $batch.Operations.Count -ne 1 -or $batch.Operations[0].Kind -ne 'ActivationGroup') {
        throw 'Automatic recovery only supports a standalone activation transaction.'
    }
    $mods = [IO.Path]::GetFullPath($batch.Mods)
    $disabled = Join-Path $root 'Disabled\Mods'
    $disabledRoot = Join-Path $root 'Disabled'
    RequireChild $disabledRoot $root
    RequireChild $disabled $disabledRoot
    $gameRoot = Split-Path -Parent $mods
    if ($mods -ne (Join-Path $gameRoot 'Mods') -or $root -ne (Join-Path $gameRoot 'UserData\TldModManager')) {
        throw 'The plan does not belong to this game installation.'
    }
    if ($Action -ne 'Inspect' -and (Get-Process tld -ErrorAction SilentlyContinue)) { throw 'Close the game before recovery.' }

    $pending = [Collections.Generic.List[object]]::new()
    $blocked = $false
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($move in $batch.Operations[0].Moves) {
        $name = [IO.Path]::GetFileName($move.Source)
        $from = [IO.Path]::GetDirectoryName($move.Source)
        $to = if ($from -eq $mods) { $disabled } else { $mods }
        if (($from -ne $mods -and $from -ne $disabled) -or $name -ne [IO.Path]::GetFileName($move.Destination) -or
            $name -eq 'TldModManager.dll' -or !$seen.Add($name) -or $move.Original -notmatch '^[0-9a-f]{64}$') {
            throw 'Invalid recovery paths or digest.'
        }
        RequireChild $move.Source $from
        RequireChild $move.Destination $to
        $present = @(foreach ($location in @($move.Source, $move.Destination)) {
            if (!(Test-Path -LiteralPath $location)) { continue }
            $main = $location
            if ($move.Package) {
                if ($move.Package.Folder -ne $name -or $move.Package.Main -eq 'TldModManager.dll') { throw 'Invalid package identity.' }
                $receipt = PackagePath ($name + '.json') (Join-Path $root 'PackageInventory')
                $owned = Get-Content -LiteralPath $receipt -Raw | ConvertFrom-Json
                if ($owned.Folder -ne $name -or $owned.Main -ne $move.Package.Main) { throw 'Package ownership changed.' }
                [void](CheckOwnedPackage $owned $location -AllowSettings)
                $main = PackagePath $owned.Main $location
            }
            if ((Digest $main) -ne $move.Original) { throw "Recovery stopped: hash mismatch at $location" }
            $location
        })
        $backupFolder = Join-Path $root 'Backups'
        RequireChild $backupFolder $root
        $matching = @(if (!$move.Package -and (Test-Path -LiteralPath $backupFolder)) {
            foreach ($file in Get-ChildItem -LiteralPath $backupFolder -File -Filter ($name + '.*_' + $move.Original + '_*.bak')) {
                RequireChild $file.FullName $backupFolder
                if ((Digest $file.FullName) -eq $move.Original) { $file.FullName }
            }
        })
        [pscustomobject]@{ File=$name; SourcePresent=($present -contains $move.Source);
            DestinationPresent=($present -contains $move.Destination); VerifiedBackups=$matching.Count }
        if ($present.Count -ne 1) { $blocked = $true; continue }
        $wanted = if ($Action -eq 'Rollback') { $move.Source } else { $move.Destination }
        if ($present[0] -ne $wanted) {
            $pending.Add([pscustomobject]@{ Source=$present[0]; Destination=$wanted; Original=$move.Original;
                Version=$move.Version; Package=$move.Package })
        }
    }
    if ($Action -eq 'Inspect') { return }
    if ($blocked) { throw 'Recovery requires manual review of duplicate or missing files. Verified backups are preserved.' }
    Record ('RecoveryStarted:' + $Action)
    if ($pending.Count -gt 0) { ApplyActivationGroup $pending $mods }
    Record ('RecoveryVerified:' + $Action)
    Remove-Item -LiteralPath $Plan
}

function Wait-SteamReady {
    $steam = Get-Process steam -ErrorAction SilentlyContinue | Where-Object Path | Select-Object -First 1
    if (!$steam) { throw 'Steam is not running. Start the game from the Steam Library.' }
    $processLog = Join-Path (Split-Path -LiteralPath $steam.Path) 'logs\gameprocess_log.txt'
    $deadline = [DateTime]::UtcNow.AddSeconds(90)
    do {
        $state = $null
        try {
            $state = Get-Content -LiteralPath $processLog -Tail 1200 -ErrorAction Stop |
                Where-Object { $_ -match 'AppID 305620 adding PID |Remove 305620 from running list' } |
                Select-Object -Last 1
        } catch [IO.IOException] {}
        if ($state -match 'Remove 305620 from running list' -and
            !(Get-Process tld -ErrorAction SilentlyContinue)) { return }
        Start-Sleep -Milliseconds 750
    } while ([DateTime]::UtcNow -lt $deadline)
    throw 'Steam has not cleared the previous game session. Start the game from the Steam Library once Play is available.'
}

if ($Mode -eq 'Launch') {
    try {
        $worker = Get-Process -Id $WorkerPid -ErrorAction SilentlyContinue
        if ($worker -and $worker.StartTime.ToUniversalTime().Ticks -eq $WorkerStarted -and
            !$worker.WaitForExit(30000)) { throw 'Transaction helper did not exit.' }
        RequireChild $Plan $root
        if ((Test-Path -LiteralPath $Plan) -or !(Test-Path -LiteralPath $journal)) {
            throw 'The transaction has not been closed.'
        }
        $phases = @(Get-Content -LiteralPath $journal | ForEach-Object {
            try { (ConvertFrom-Json -InputObject $_).Phase } catch {}
        })
        if ($phases -notcontains 'FilesVerified' -or $phases[-1] -ne 'RestartDelegated') {
            throw 'The transaction did not authorize restart.'
        }
        $parent = Get-CimInstance -ClassName Win32_Process -Filter "ProcessId = $PID"
        $explorer = Get-Process -Id $parent.ParentProcessId -ErrorAction Stop
        if ($explorer.Name -ne 'explorer') { throw 'The restart process was not launched by Explorer.' }
        Record 'ExplorerLauncherStarted' "$PID" "$($explorer.Id)"
        Record 'WaitingForSteamExit'
        Wait-SteamReady
        Record 'SteamLaunchStarting'
        Start-Process 'steam://rungameid/305620' -ErrorAction Stop
        Record 'SteamLaunchRequested'
        $deadline = [DateTime]::UtcNow.AddSeconds(45)
        do {
            $restarted = Get-Process tld -ErrorAction SilentlyContinue | Where-Object Path -eq $GameExe
            if (!$restarted) { Start-Sleep -Milliseconds 500 }
        } until ($restarted -or [DateTime]::UtcNow -ge $deadline)
        if (!$restarted) { throw 'Steam launch was requested, but the game process was not observed.' }
        Record 'GameProcessObserved' "$($restarted.Id)"
        exit 0
    } catch {
        Record 'RestartFailed'
        Log "Restart failed after verified file operations: $_"
        exit 2
    }
}

if ($WaitForGamePid -gt 0 -and $Mode -in @('Complete','Rollback')) {
    $previousGame = Get-Process -Id $WaitForGamePid -ErrorAction SilentlyContinue
    if ($previousGame -and ($previousGame.Name -ne 'tld' -or !$previousGame.WaitForExit(120000))) {
        throw 'Recovery stopped while waiting for the game to exit.'
    }
}

function TestBatchPreflight {
    $mods = [IO.Path]::GetFullPath($batch.Mods)
    $disabled = Join-Path $root 'Disabled\Mods'
    $state = @{}
    function ReadState([string]$path) {
        if ($state.ContainsKey($path)) { return $state[$path] }
        if (Test-Path -LiteralPath $path -PathType Leaf) { return (Digest $path) }
        return $null
    }
    function CheckStage([string]$path, [string]$hash) {
        RequireChild $path (Join-Path $root 'Staging')
        if ((Digest $path) -ne $hash) { throw 'Preflight: staged SHA-256 mismatch.' }
    }
    function CheckJob($job) {
        switch ($job.Kind) {
            'ActivationGroup' { foreach ($move in $job.Moves) { CheckMove $move }; return }
            'InstallGroup' {
                foreach ($item in $job.Installs) { CheckJob $item }
                foreach ($move in $job.Moves) { CheckMove $move }
                return
            }
            'UninstallGroup' {
                foreach ($move in $job.Moves) { CheckMove $move }
                CheckJob $job.Removal
                return
            }
        }
        if ($job.Package -and $job.Kind -ne 'Uninstall') {
            foreach ($file in $job.Package.Files) { CheckStage $file.Staged $file.Hash }
            if ($job.Package.Settings) { CheckStage $job.Package.Settings.Staged $job.Package.Settings.Hash }
        } elseif ($job.Staged) { CheckStage $job.Staged $job.Hash }
        if ($job.Kind -eq 'Install') {
            RequireChild $job.Destination $mods
            if ((Test-Path -LiteralPath $job.Destination) -or $state.ContainsKey($job.Destination)) {
                throw 'Preflight: install destination is occupied.'
            }
            $state[$job.Destination] = $job.Hash
            return
        }
        if ($job.Package) {
            $folder = Split-Path -Parent $job.Source
            $previous = if ($job.Previous) { $job.Previous } else { $job.Package }
            $originalFolder = if ($state.ContainsKey($job.Source)) { $state[$job.Source + '|origin'] } else { $folder }
            if (!$originalFolder) { throw 'Preflight: package source missing.' }
            [void](CheckOwnedPackage $previous $originalFolder -AllowSettings)
        } else {
            RequireChild $job.Source $(if ((Split-Path -Parent $job.Source) -eq $mods) { $mods } else { $disabled })
        }
        if ((ReadState $job.Source) -ne $job.Original) { throw 'Preflight: installed SHA-256 mismatch.' }
        if ($job.Kind -ne 'Uninstall') {
            RequireChild $job.Destination $(if ((Split-Path -Parent $job.Destination) -eq $mods) { $mods } else { $disabled })
            if ($job.Destination -ne $job.Source -and (ReadState $job.Destination)) { throw 'Preflight: destination occupied.' }
            $state[$job.Destination] = $job.Hash
        }
        if ($job.Kind -eq 'ReplacePackage') {
            $state[$job.Source] = $job.Hash
        } elseif ($job.Destination -ne $job.Source) { $state[$job.Source] = $null }
    }
    function CheckMove($move) {
        $from = Split-Path -Parent $move.Source
        $to = if ($from -eq $mods) { $disabled } else { $mods }
        RequireChild $move.Source $(if ($from -eq $mods) { $mods } else { $disabled })
        RequireChild $move.Destination $to
        $source = $move.Source
        $destination = $move.Destination
        if ($move.Package) {
            [void](CheckOwnedPackage $move.Package $source -AllowSettings)
            $source = PackagePath $move.Package.Main $source
            $destination = PackagePath $move.Package.Main $destination
            $state[$destination + '|origin'] = $move.Source
        }
        if ((ReadState $source) -ne $move.Original -or (Test-Path -LiteralPath $move.Destination) -or (ReadState $destination)) {
            throw 'Preflight: activation source or destination changed.'
        }
        $state[$source] = $null
        $state[$destination] = $move.Original
    }
    foreach ($job in $batch.Operations) { CheckJob $job }
}

$recoveryDirectory = Join-Path $root ($id + '.recovery')
$recoveryManifest = Join-Path $recoveryDirectory 'files.json'

function GetRecoveryLeaves($jobs) {
    foreach ($job in $jobs) {
        switch ($job.Kind) {
            'InstallGroup' {
                GetRecoveryLeaves $job.Installs
                if ($job.Moves.Count) { @{Kind='ActivationGroup';Moves=$job.Moves} }
            }
            'UninstallGroup' {
                if ($job.Moves.Count) { @{Kind='ActivationGroup';Moves=$job.Moves} }
                GetRecoveryLeaves @($job.Removal)
            }
            default { $job }
        }
    }
}

function RequireRecoveryPath([string]$path, [string]$mods) {
    $parent = Split-Path -Parent $path
    $disabled = Join-Path $root 'Disabled\Mods'
    $ownership = Join-Path $root 'PackageInventory'
    if ($parent -notin @($mods,$disabled,(Join-Path $root 'InstallSources'),$ownership)) {
        foreach ($base in @($mods,$disabled)) {
            $prefix = $base.TrimEnd('\') + '\'
            if ($path.StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase)) {
                if ((PackagePath ($path.Substring($prefix.Length).Replace('\','/')) $base) -eq $path) { return }
            }
        }
        throw 'Unexpected recovery path.'
    }
    if ($parent -eq (Join-Path $root 'InstallSources') -and [IO.Path]::GetFileName($path) -cnotmatch '^[A-F0-9]{64}\.txt$') {
        throw 'Invalid repository receipt path.'
    }
    RequireChild $path $parent
}

function RecoveryTextBytes([string]$text) {
    $encoding = [Text.UTF8Encoding]::new($true)
    return ,([byte[]]($encoding.GetPreamble() + $encoding.GetBytes($text + [Environment]::NewLine)))
}

function SourceReceiptLines($job) {
    $job.Repository
    if ($job.ReleaseAsset) { $job.ReleaseAsset; [string]$job.TagPrefix; [string]$job.Prereleases; [string]$job.AliasTag }
}

function GetRecoveryStates($leaves) {
    $mods = [IO.Path]::GetFullPath($batch.Mods)
    $disabled = Join-Path $root 'Disabled\Mods'
    $states = @{}
    function GetState([string]$path) {
        $path = [IO.Path]::GetFullPath($path)
        RequireRecoveryPath $path $mods
        if (!$states.ContainsKey($path)) {
            $hash = if (Test-Path -LiteralPath $path) { Digest $path } else { '' }
            $states[$path] = @{Path=$path; Before=$hash; After=$hash; Known=@($hash)}
        }
        return $states[$path]
    }
    function SetState($state, [string]$hash) {
        $state.After = $hash
        if ($state.Known -notcontains $hash) { $state.Known += $hash }
    }
    function SetReceipt($receipt, [byte[]]$bytes, [switch]$RejectConflict) {
        $sha = [Security.Cryptography.SHA256]::Create()
        try { $hash = [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','') } finally { $sha.Dispose() }
        if ($RejectConflict -and $receipt.After -and $receipt.After -ne $hash) { throw 'A different publisher receipt already exists.' }
        SetState $receipt $hash
        $receipt.Payload = $bytes
        $receipt.PayloadHash = $hash
    }
    function PackageMembers($package, [string]$directory) {
        foreach ($file in $package.Files) { GetState (PackagePath $file.Relative $directory) }
        $settings = [IO.Path]::ChangeExtension($package.Main,'.json')
        if (!($package.Files | Where-Object Relative -eq $settings)) { GetState (PackagePath $settings $directory) }
    }
    function Ownership($package) {
        GetState (PackagePath ($package.Folder + '.json') (Join-Path $root 'PackageInventory'))
    }
    function AddPackage($job, [string]$settingsHash) {
        foreach ($file in $job.Package.Files) { SetState (GetState (PackagePath $file.Relative $job.Destination)) $file.Hash }
        if (!$settingsHash -and $job.Package.Settings) { $settingsHash = $job.Package.Settings.Hash }
        if ($settingsHash) {
            $settingsName = [IO.Path]::ChangeExtension($job.Package.Main,'.json')
            if ($job.Package.Files | Where-Object Relative -eq $settingsName) {
                throw 'Publisher package conflicts with preserved user settings.'
            }
            SetState (GetState (PackagePath $settingsName $job.Destination)) $settingsHash
        }
        SetReceipt (Ownership $job.Package) (RecoveryTextBytes (PackageReceiptJson $job.Package))
    }
    foreach ($job in $leaves) {
        if ($job.Kind -eq 'ActivationGroup') {
            foreach ($move in $job.Moves) {
                if ($move.Package) {
                    $owner = Ownership $move.Package
                    if (!$owner.After) { throw 'Managed activation has no ownership receipt.' }
                    foreach ($member in @(PackageMembers $move.Package $move.Source)) {
                        $relative = $member.Path.Substring($move.Source.Length+1).Replace('\','/')
                        SetState (GetState (PackagePath $relative $move.Destination)) $member.After
                        SetState $member ''
                    }
                    continue
                }
                $from = GetState $move.Source
                $to = GetState $move.Destination
                SetState $to $from.After
                SetState $from ''
            }
        } elseif ($job.Kind -eq 'Uninstall') {
            if ($job.Package) {
                foreach ($member in @(PackageMembers $job.Package (Split-Path -Parent $job.Source))) { SetState $member '' }
                SetState (Ownership $job.Package) ''
            } else { SetState (GetState $job.Source) '' }
        } elseif ($job.Kind -in @('Install','ReplacePackage')) {
            if ($job.Package) {
                $settings = ''
                if ($job.Kind -eq 'ReplacePackage') {
                    foreach ($member in @(PackageMembers $job.Previous (Split-Path -Parent $job.Source))) {
                        if ([IO.Path]::GetFileName($member.Path) -eq [IO.Path]::ChangeExtension($job.Previous.Main,'.json') -and
                            !($job.Previous.Files | Where-Object Relative -eq ([IO.Path]::ChangeExtension($job.Previous.Main,'.json')))) {
                            $settings = $member.After
                        }
                        SetState $member ''
                    }
                }
                AddPackage $job $settings
            } else { SetState (GetState $job.Destination) $job.Hash }
            if ($job.Repository -match '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') {
                if ($job.Hash -cnotmatch '^[A-F0-9]{64}$') { throw 'Invalid install digest.' }
                $receipt = GetState (Join-Path (Join-Path $root 'InstallSources') ($job.Hash + '.txt'))
                $lines = @(SourceReceiptLines $job)
                SetReceipt $receipt (RecoveryTextBytes ($lines -join [Environment]::NewLine)) -RejectConflict
            }
        } elseif ($job.Staged) {
            if ($job.Source -ne $job.Destination) { SetState (GetState $job.Source) '' }
            SetState (GetState $job.Destination) $job.Hash
        } else { return }
    }
    return $states.Values
}

function SaveRecoveryManifest {
    if ($id -cnotmatch '^[0-9a-f]{32}$') { return }
    $leaves = @(GetRecoveryLeaves $batch.Operations)
    if ($leaves.Count -lt 2 -and !$batch.Operations[0].Package -and $batch.Operations[0].Kind -notin @('InstallGroup','UninstallGroup')) { return }
    $states = @(GetRecoveryStates $leaves)
    if (!$states.Count) { return }
    RequireChild $recoveryDirectory $root
    New-Item -ItemType Directory -Path $recoveryDirectory | Out-Null
    function SaveCopy([string]$source, [string]$hash) {
        if (!$hash) { return }
        $target = Join-Path $recoveryDirectory ($hash + '.payload')
        if (!(Test-Path -LiteralPath $target)) {
            CopyDurable $source $target
            if ((Digest $target) -ne $hash) { throw 'Recovery snapshot hash mismatch.' }
        }
    }
    foreach ($state in $states) {
        SaveCopy $state.Path $state.Before
        if ($state.Payload) {
            $file = Join-Path $recoveryDirectory ($state.PayloadHash + '.payload')
            if (!(Test-Path -LiteralPath $file)) {
                $output = [IO.File]::Open($file,'CreateNew','Write','None')
                try { $output.Write($state.Payload,0,$state.Payload.Length); $output.Flush($true) } finally { $output.Dispose() }
            }
            if ((Digest $file) -ne $state.PayloadHash) { throw 'Recovery receipt hash mismatch.' }
            $state.Remove('Payload')
            $state.Remove('PayloadHash')
        }
    }
    foreach ($item in $leaves) {
        if ($item.Package) {
            foreach ($member in $item.Package.Files) { if ($member.Staged) { SaveCopy $member.Staged $member.Hash } }
            if ($item.Package.Settings.Staged) { SaveCopy $item.Package.Settings.Staged $item.Package.Settings.Hash }
        } elseif ($item.Staged) { SaveCopy $item.Staged $item.Hash }
    }
    $draft = $recoveryManifest + '.draft'
    $bytes = [Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject @{PlanHash=(Digest $Plan); Files=$states} -Depth 7))
    $stream = [IO.File]::Open($draft, 'CreateNew', 'Write', 'None')
    try { $stream.Write($bytes,0,$bytes.Length); $stream.Flush($true) } finally { $stream.Dispose() }
    [IO.File]::Move($draft,$recoveryManifest)
    Record 'RecoverySnapshotVerified' $Plan $recoveryManifest (Digest $recoveryManifest)
}

function Invoke-MixedRecovery([string]$action) {
    RequireChild $recoveryDirectory $root
    RequireChild $recoveryManifest $recoveryDirectory
    $manifest = Get-Content -LiteralPath $recoveryManifest -Raw | ConvertFrom-Json
    if ($manifest.PlanHash -ne (Digest $Plan)) { throw 'Recovery plan changed.' }
    $snapshotHash = Digest $recoveryManifest
    $sealed = Get-Content -LiteralPath $journal | ForEach-Object {
        try { ConvertFrom-Json $_ -ErrorAction Stop } catch {}
    } | Where-Object { $_.Phase -eq 'RecoverySnapshotVerified' -and $_.Hash -eq $snapshotHash } | Select-Object -First 1
    if (!$sealed) { throw 'Recovery snapshot has no verified journal record.' }
    $mods = [IO.Path]::GetFullPath($batch.Mods)
    $disabled = Join-Path $root 'Disabled\Mods'
    $changes = @()
    $knownPaths = @{}
    $packageDirectories = @{}
    foreach ($file in $manifest.Files) {
        RequireRecoveryPath $file.Path $mods
        $knownPaths[$file.Path] = $true
        foreach ($base in @($mods,$disabled)) {
            $prefix = $base.TrimEnd('\') + '\'
            if (!$file.Path.StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase)) { continue }
            $relative = $file.Path.Substring($prefix.Length).Split('\')
            if ($relative.Length -gt 1) { $packageDirectories[(Join-Path $base $relative[0])] = $true }
        }
    }
    $inspectedDirectories = [Collections.Generic.List[string]]::new()
    function InspectPackageDirectory([string]$directory) {
        if (!(Test-Path -LiteralPath $directory)) { return }
        $item = Get-Item -LiteralPath $directory -Force
        if (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe recovery package directory.' }
        foreach ($child in Get-ChildItem -LiteralPath $directory -Force) {
            if ($child.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked recovery package entries are unsupported.' }
            if ($child.PSIsContainer) { InspectPackageDirectory $child.FullName }
            elseif (!$knownPaths.ContainsKey($child.FullName)) { throw "Unowned recovery package content: $($child.FullName)" }
        }
        $inspectedDirectories.Add($directory)
    }
    foreach ($directory in $packageDirectories.Keys) { InspectPackageDirectory $directory }
    foreach ($file in $manifest.Files) {
        RequireRecoveryPath $file.Path $mods
        $actual = if (Test-Path -LiteralPath $file.Path) { Digest $file.Path } else { '' }
        if ($actual -and $file.Known -notcontains $actual) { throw "Unexpected file contents: $($file.Path)" }
        $wanted = if ($action -eq 'Rollback') { $file.Before } else { $file.After }
        if ($wanted) {
            if ($wanted -cnotmatch '^[A-F0-9]{64}$') { throw 'Invalid recovery digest.' }
            $payload = Join-Path $recoveryDirectory ($wanted + '.payload')
            RequireChild $payload $recoveryDirectory
            if ((Digest $payload) -ne $wanted) { throw 'Recovery payload is damaged.' }
        }
        if ($actual -ne $wanted) { $changes += @{Path=$file.Path; Actual=$actual; Wanted=$wanted} }
    }
    if ($action -eq 'Inspect') { return $changes }
    AssertGameStopped
    Record ('MixedRecoveryStarted:' + $action)
    foreach ($change in $changes) {
        $path = $change.Path
        if ($change.Actual) {
            $capture = Join-Path $recoveryDirectory ([Guid]::NewGuid().ToString('N') + '.original')
            CaptureSource $path $capture $change.Actual
        }
        if ($change.Wanted) {
            AssertGameStopped
            $parent = Split-Path -Parent $path
            New-Item -ItemType Directory -Force -Path $parent | Out-Null
            $temporary = Join-Path $recoveryDirectory ([Guid]::NewGuid().ToString('N') + '.recovery-stage')
            CopyDurable (Join-Path $recoveryDirectory ($change.Wanted + '.payload')) $temporary
            if ((Digest $temporary) -ne $change.Wanted) { throw 'Recovery staging hash mismatch.' }
            Record 'RecoveryPublishStarted' $temporary $path $change.Wanted
            AssertGameStopped
            [IO.File]::Move($temporary,$path)
            if ((Digest $path) -ne $change.Wanted) { throw 'Recovered file hash mismatch.' }
        }
        Record 'RecoveryPathVerified' $path '' $change.Wanted
    }
    foreach ($file in $manifest.Files) {
        $wanted = if ($action -eq 'Rollback') { $file.Before } else { $file.After }
        $actual = if (Test-Path -LiteralPath $file.Path) { Digest $file.Path } else { '' }
        if ($actual -ne $wanted) { throw "Final recovery state changed: $($file.Path)" }
    }
    foreach ($directory in $inspectedDirectories) {
        if ((Test-Path -LiteralPath $directory -PathType Container) -and
            !(Get-ChildItem -LiteralPath $directory -Force | Select-Object -First 1)) {
            AssertGameStopped
            [IO.Directory]::Delete($directory, $false)
        }
    }
    Record ('MixedRecoveryVerified:' + $action)
    Remove-Item -LiteralPath $Plan
}

if ($Mode -eq 'Inspect') {
    if (Test-Path -LiteralPath $recoveryManifest) { Invoke-MixedRecovery $Mode }
    else { Invoke-ActivationRecovery $Mode }
    exit 0
}
try {
    $lock = [IO.File]::Open((Join-Path $root 'transaction.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
} catch {
    Write-Error 'Another Mod Manager transaction holds the file-operation lock.'
    exit 1
}
try {
if ($Mode -ne 'Apply') {
    if (Test-Path -LiteralPath $recoveryManifest) { Invoke-MixedRecovery $Mode }
    else { Invoke-ActivationRecovery $Mode }
    exit 0
}
    $game = Get-Process -Id $batch.GamePid -ErrorAction SilentlyContinue
    if ($game -and $game.StartTime -and $game.StartTime.ToUniversalTime().Ticks.ToString() -eq $batch.Started) {
        if (-not $game.WaitForExit(120000)) { throw 'Timed out waiting for the game to exit.' }
    }
    if (Get-Process tld -ErrorAction SilentlyContinue) { throw 'The game is still running.' }
try { TestBatchPreflight; SaveRecoveryManifest }
catch { Record 'PreflightFailed'; Log "Preflight failed: $_"; exit 1 }
Record 'BatchStarted'
foreach ($job in $batch.Operations) {
$backup = $null
$temporary = $null
$modified = $false
$captured = $null
try {

    Record ("OperationStarted:" + $job.Kind) $job.Source $job.Destination $job.Original
    if ($job.Kind -eq 'ActivationGroup') {
        ApplyActivationGroup $job.Moves $batch.Mods
        Record ("OperationVerified:" + $job.Kind) $job.Source $job.Destination $job.Original
        continue
    }
    if ($job.Kind -eq 'ReplacePackage') {
        ReplacePackageDirectory $job $batch.Mods
        Record ("OperationVerified:" + $job.Kind) $job.Source $job.Destination $job.Original
        continue
    }
    if ($job.Kind -eq 'InstallGroup') {
        ApplyInstallGroup $job $batch.Mods
        Record ("OperationVerified:" + $job.Kind) $job.Source $job.Destination $job.Original
        continue
    }
    if ($job.Kind -eq 'Install') {
        ApplyInstall $job $batch.Mods
        Record ("OperationVerified:" + $job.Kind) $job.Source $job.Destination $job.Original
        continue
    }
    if ($job.Kind -eq 'UninstallGroup') {
        ApplyUninstallGroup $job $batch.Mods
        Record ("OperationVerified:" + $job.Kind) $job.Source $job.Destination $job.Original
        continue
    }
    if ($job.Kind -eq 'Uninstall') {
        ApplyUninstall $job $batch.Mods
        Record ("OperationVerified:" + $job.Kind) $job.Source $job.Destination $job.Original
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
    $backup = Join-Path $folder ('{0}.{1}_{2}_{3}.bak' -f [IO.Path]::GetFileName($job.Source),(BackupVersion $job.Version),$job.Original,[Guid]::NewGuid().ToString('N'))
    Record "BackupStarted" $job.Source $backup $job.Original
    CopyDurable $job.Source $backup
    if ((Digest $backup) -ne $job.Original) { throw 'Backup verification failed.' }
    Record "BackupVerified" $job.Source $backup $job.Original
    Log "Backup $backup"
    if ($job.Staged -or $job.Source -ne $job.Destination) {
        New-Item -ItemType Directory -Force -Path (Split-Path -LiteralPath $job.Destination) | Out-Null
        $temporary = $job.Destination + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
        $candidate = if ($job.Staged) { $job.Staged } else { $backup }
        Copy-Item -LiteralPath $candidate -Destination $temporary
        if ((Digest $temporary) -ne (Digest $candidate)) { throw 'Destination copy verification failed.' }
        $captured = Join-Path $folder ([Guid]::NewGuid().ToString('N') + '.original')
        CaptureSource $job.Source $captured $job.Original
        AssertGameStopped
        [IO.File]::Move($temporary, $job.Destination)
        $modified = $true
    }
    $installedHash = Digest $job.Destination
    $expectedHash = if ($job.Staged) { $job.Hash } else { $job.Original }
    if ($installedHash -ne $expectedHash) { throw 'Installed DLL failed final SHA-256 verification.' }
    Record ("OperationVerified:" + $job.Kind) $job.Source $job.Destination $installedHash
    Log "Applied SHA-256 $installedHash to $($job.Destination)"
} catch {
    if ($script:journalFailed) { throw }
    $anyFailed = $true
    Log "Failed: $_"
    if (!$script:gameStartedDuringApply -and $backup -and $captured -and (Test-Path -LiteralPath $captured)) {
        try {
            if (-not (Test-Path -LiteralPath $job.Source)) {
                [IO.File]::Copy($captured, $job.Source, $false)
            }
        } catch { Log "Automatic recovery failed: $_. Retained source: $captured" }
    }
    $anyFailed = $true
} finally {
    if ($temporary -and (Test-Path -LiteralPath $temporary)) { Remove-Item -LiteralPath $temporary }
}
if ($anyFailed) { break }
}
if ($anyFailed) { Record 'BatchFailed'; exit 1 }
Record 'FilesVerified'
foreach ($job in $batch.Operations) {
    try {
        if ($job.Kind -eq 'InstallGroup') {
            foreach ($item in $job.Installs) { DiscardInstallPayload $item }
        } elseif ($job.Staged -or $job.Kind -in @('Install','ReplacePackage')) {
            DiscardInstallPayload $job
        }
    } catch { Log "Verified transaction staging cleanup failed: $_" }
}
Remove-Item -LiteralPath $Plan
if ($batch.Restart) {
    try {
        $worker = Get-Process -Id $PID
        $exe = Join-Path (Split-Path -LiteralPath $batch.Mods) 'tld.exe'
        $windows = (New-Object -ComObject Shell.Application).Windows()
        $handle = 0
        $desktop = $windows.FindWindowSW(0, 0, 8, [ref]$handle, 1)
        if (!$desktop -or !$desktop.Document.Application) { throw 'Explorer desktop broker is unavailable.' }
        $arguments = '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{0}" -Plan "{1}" -Mode Launch -WorkerPid {2} -WorkerStarted {3} -GameExe "{4}"' -f $PSCommandPath,$Plan,$PID,$worker.StartTime.ToUniversalTime().Ticks,$exe
        Record 'RestartDelegated'
        $desktop.Document.Application.ShellExecute("$PSHOME\powershell.exe", $arguments, $root, 'open', 0)
    } catch {
        Record 'RestartFailed'
        Log "Could not delegate restart after verified file operations: $_"
        exit 2
    }
}
} finally { $lock.Dispose() }
