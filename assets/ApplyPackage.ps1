param([Parameter(Mandatory)][string]$Plan, [ValidateSet("Apply","Inspect","InspectTransaction","PrepareRetry","Retry","Cancel","Complete","Rollback","Launch")][string]$Mode = "Apply", [int]$WaitForGamePid = 0, [int]$WorkerPid = 0, [long]$WorkerStarted = 0, [string]$GameExe, [string]$ReleaseEvidence)

# Keep validated plan and journal paths in their normal form. Apply the Win32
# extended prefix only when handing a path to Windows PowerShell or System.IO.
function ExtendedPath([string]$Path) {
    if (!$Path) { return $Path }
    if ($Path.StartsWith('\\?\') -or $Path.StartsWith('\\.\')) { throw 'Device paths are unsupported.' }
    $full = [IO.Path]::GetFullPath($Path)
    $relative = $full.Substring([IO.Path]::GetPathRoot($full).Length)
    foreach ($segment in $relative.Split('\')) {
        if ($segment.Contains(':') -or $segment.EndsWith(' ') -or $segment.EndsWith('.') -or
            $segment.Split('.')[0].TrimEnd(' ') -match '^(CON|PRN|AUX|NUL|COM[0-9\u00b9\u00b2\u00b3]|LPT[0-9\u00b9\u00b2\u00b3])$') {
            throw 'The transaction path contains an unsupported Windows name.'
        }
    }
    if ($full.StartsWith('\\')) { return '\\?\UNC\' + $full.Substring(2) }
    return '\\?\' + $full
}

function FileSystemPath([string]$Path) {
    # Windows PowerShell also applies the legacy 248-character directory limit.
    if ($Path.Length -ge 248) { return (ExtendedPath $Path) }
    return $Path
}

function MoveDirectory([string]$Source, [string]$Destination) {
    if ([Math]::Max($Source.Length, $Destination.Length) -ge 248) {
        $Source = ExtendedPath $Source
        $Destination = ExtendedPath $Destination
    }
    [IO.Directory]::Move($Source, $Destination)
}

function LogicalPath([string]$Path) {
    if ($Path.StartsWith('\\?\UNC\', [StringComparison]::OrdinalIgnoreCase)) { return '\\' + $Path.Substring(8) }
    if ($Path.StartsWith('\\?\')) { return $Path.Substring(4) }
    return $Path
}

$batch = if ($Mode -ne "Launch") { Get-Content -LiteralPath (FileSystemPath $Plan) -Raw | ConvertFrom-Json }
$anyFailed = $false
$ErrorActionPreference = 'Stop'
$policyResource = '__EMBEDDED_PACKAGE_SIZE_POLICY__'
$packageSizePolicy = if ($policyResource.StartsWith('__')) {
    Get-Content -LiteralPath (FileSystemPath (Join-Path $PSScriptRoot 'package-size-policy.json')) -Raw | ConvertFrom-Json
} else {
    [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($policyResource)) | ConvertFrom-Json
}
if ($packageSizePolicy.metadataBytes -le 0 -or $packageSizePolicy.metadataBytes -gt $packageSizePolicy.dllBytes -or
    $packageSizePolicy.dllBytes -gt $packageSizePolicy.archiveBytes -or $packageSizePolicy.archiveBytes -gt $packageSizePolicy.expandedBytes) {
    throw 'Invalid package size policy.'
}
$root = if ($Mode -in @('InspectTransaction','PrepareRetry')) { Split-Path -Parent ([IO.Path]::GetFullPath($Plan)) }
    else { Split-Path -LiteralPath $PSCommandPath }
function Digest([string]$Path) { (Get-FileHash -LiteralPath (FileSystemPath $Path) -Algorithm SHA256).Hash }
function Log([string]$Message) {
    try {
        [IO.File]::AppendAllText((FileSystemPath (Join-Path $root 'Operations.log')), "[$([DateTime]::UtcNow.ToString('o'))] $Message" + [Environment]::NewLine)
    } catch {
        Write-Warning "Unable to write Operations.log: $($_.Exception.Message)"
    }
}

$id = [IO.Path]::GetFileNameWithoutExtension($Plan)
$journal = Join-Path $root ($id + '.journal')
if ($batch.Id -and $batch.Id -ne $id) { throw 'Transaction ID does not match the plan filename.' }
$lock = $null
$script:journalFailed = $false
function Record([string]$Phase, [string]$Source = '', [string]$Destination = '', [string]$Hash = '', [string]$Detail = '') {
    $entry = @{ Time = [DateTime]::UtcNow.ToString('o'); Phase = $Phase; Source = $Source; Destination = $Destination; Hash = $Hash }
    if ($Detail) { $entry.Detail = $Detail }
    $bytes = [Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -Compress -InputObject $entry) + [Environment]::NewLine)
    try {
        $file = [IO.File]::Open((FileSystemPath $journal), [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::Read)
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

function RequirePackageSpace([string]$Path, [long]$Bytes) {
    $drive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot([IO.Path]::GetFullPath($Path)))
    if ($drive.AvailableFreeSpace -lt $Bytes) { throw "Insufficient free space to prepare package files ($Bytes bytes required)." }
}

function CopyDurable([string]$Source, [string]$Destination) {
    $inputFile = [IO.File]::Open((FileSystemPath $Source), 'Open', 'Read', 'Read')
    try {
        RequirePackageSpace $Destination $inputFile.Length
        $outputFile = [IO.File]::Open((FileSystemPath $Destination), 'CreateNew', 'Write', 'None')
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
        if ((Test-Path -LiteralPath (FileSystemPath $candidate)) -and ((Get-Item -LiteralPath (FileSystemPath $candidate) -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Linked package paths are unsupported.'
        }
    }
}
function WriteBackup($Job, [string]$Directory) {
    New-Item -ItemType Directory -Force -Path (FileSystemPath $Directory) | Out-Null
    $folder = Join-Path $Directory ([Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path (FileSystemPath $folder) | Out-Null
    $file = Join-Path $folder ([IO.Path]::GetFileName($Job.Source))
    CopyDurable $Job.Source $file
    if ((Digest $file) -ne $Job.Original) { throw 'Backup verification failed.' }
    Set-Content -LiteralPath (FileSystemPath (Join-Path $folder 'sha256.txt')) -Value $Job.Original -Encoding Ascii
    Log "Uninstall backup $file"
    return $folder
}

function StandaloneRoots([string]$Mods, $manifest, [string]$Source, [string]$Hash) {
    $active = $Mods
    $disabledRoot = Join-Path $root 'Disabled'
    $disabled = Join-Path $disabledRoot 'Mods'
    if ($manifest.Plugin -eq $true) {
        $game = Split-Path -Parent $Mods
        if ($Mods -ne (Join-Path $game 'Mods') -or $root -ne (Join-Path $game 'UserData\TldModManager')) {
            throw 'Invalid plugin game root.'
        }
        $active = Join-Path $game 'Plugins'
        $disabled = Join-Path $disabledRoot 'Plugins'
        RequireChild $active $game
        if ($Source) {
            if ($manifest.Members.Count -ne 1 -or $manifest.Members[0].Role -cne 'EntryPoint' -or
                $manifest.Members[0].Target -ne [IO.Path]::GetFileName($Source) -or $manifest.Members[0].Hash -cne $Hash) {
                throw 'Invalid plugin ownership manifest.'
            }
            $record = PackageManifestPath $manifest
            RequireChild $record (Join-Path $root 'PackageStore')
            $owner = PluginOwnershipPath $manifest
            if (!(Test-Path -LiteralPath (FileSystemPath $record)) -or (Digest $record) -ne [IO.Path]::GetFileNameWithoutExtension($record).Split('-')[1]) {
                throw ("The verified installation record for {0} is missing or damaged. Cancel Operation, close the game, then check the original package and its backup before retrying." -f $manifest.Members[0].Target)
            }
            if (!(Test-Path -LiteralPath (FileSystemPath $owner)) -or (Digest $owner) -ne (Digest $record)) {
                throw ("The active installation record for {0} is missing or differs from the verified plugin history. Cancel Operation, close the game, then check the plugin files and installation record before retrying." -f $manifest.Members[0].Target)
            }
        }
    }
    RequireChild $disabledRoot $root
    RequireChild $disabled $disabledRoot
    return @{Active=$active;Disabled=$disabled}
}

function AssertPluginInstallTarget([string]$Mods, [string]$Destination, $manifest) {
    if ($manifest.Plugin -ne $true) { return }
    $name = [IO.Path]::GetFileName($Destination)
    $game = Split-Path -Parent $Mods
    foreach ($folder in @($Mods, (Join-Path $root 'Disabled\Mods'), $game,
        (Join-Path $game 'MelonLoader\net6'), (Join-Path $game 'MelonLoader\Il2CppAssemblies'))) {
        if (Test-Path -LiteralPath (FileSystemPath (Join-Path $folder $name))) {
            throw 'The plugin filename conflicts with a mod or protected game component.'
        }
    }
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
    [IO.File]::Move((FileSystemPath $Source), (FileSystemPath $Captured))
    if ((Digest $Captured) -ne $Expected) {
        if (!(Test-Path -LiteralPath (FileSystemPath $Source))) { [IO.File]::Move((FileSystemPath $Captured), (FileSystemPath $Source)) }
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
        $locations = StandaloneRoots $Mods $move.OriginalManifest $move.Source $move.Original
        $from = [IO.Path]::GetDirectoryName($move.Source)
        $to = if ($from -eq $locations.Active) { $locations.Disabled } else { $locations.Active }
        RequireChild $move.Source $(if ($from -eq $locations.Active) { $locations.Active } else { $locations.Disabled })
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
            $owned = Get-Content -LiteralPath (FileSystemPath $receipt) -Raw | ConvertFrom-Json
            if ($owned.Folder -ne $move.Package.Folder -or $owned.Main -ne $move.Package.Main) {
                throw 'Package ownership changed before activation.'
            }
            [void](CheckOwnedPackage $owned $move.Source -AllowSettings)
            $main = PackagePath $owned.Main $move.Source
        } else { $main = $move.Source }
        if ((Digest $main) -ne $move.Original) { throw "An activation source changed: $name" }
        if (Test-Path -LiteralPath (FileSystemPath $move.Destination)) { throw "Activation destination is occupied: $name" }
    }

    $backups = Join-Path $root 'Backups'
    RequireChild $backups $root
    New-Item -ItemType Directory -Force -Path (FileSystemPath $backups) | Out-Null
    foreach ($move in $Moves) {
        $backup = Join-Path $backups ('{0}.{1}_{2}_{3}.bak' -f [IO.Path]::GetFileName($move.Source),(BackupVersion $move.Version),$move.Original,[Guid]::NewGuid().ToString('N'))
        if ($move.Package) { continue }
        Record "BackupStarted" $move.Source $backup $move.Original
        CopyDurable $move.Source $backup
        if ((Digest $backup) -ne $move.Original) { throw 'Activation backup verification failed.' }
        Record "BackupVerified" $move.Source $backup $move.Original
        Log "Backup $backup"
    }
    New-Item -ItemType Directory -Force -Path (FileSystemPath $disabled) | Out-Null
    try {
        foreach ($move in $Moves) {
            Record "ActivationStarted" $move.Source $move.Destination $move.Original
            AssertGameStopped
            New-Item -ItemType Directory -Force -Path (FileSystemPath (Split-Path -Parent $move.Destination)) | Out-Null
            if ($move.Package) {
                $receipt = PackagePath ($move.Package.Folder + '.json') (Join-Path $root 'PackageInventory')
                $owned = Get-Content -LiteralPath (FileSystemPath $receipt) -Raw | ConvertFrom-Json
                if ($owned.Folder -ne $move.Package.Folder -or $owned.Main -ne $move.Package.Main -or
                    (Digest (PackagePath $owned.Main $move.Source)) -ne $move.Original) {
                    throw 'Activation source changed during application.'
                }
                [void](CheckOwnedPackage $owned $move.Source -AllowSettings)
                MoveDirectory $move.Source $move.Destination
            } else {
                if ((Digest $move.Source) -ne $move.Original) { throw 'Activation source changed during application.' }
                [IO.File]::Move((FileSystemPath $move.Source), (FileSystemPath $move.Destination))
            }
            $done.Add($move)
            $main = if ($move.Package) { PackagePath $move.Package.Main $move.Destination } else { $move.Destination }
            if ((Digest $main) -ne $move.Original) { throw "Activation destination failed verification." }
            if ($move.Package) { [void](CheckOwnedPackage $owned $move.Destination -AllowSettings) }
            PublishPackageManifest $move.OriginalManifest
            Record "ActivationVerified" $move.Source $move.Destination $move.Original
        }
    } catch {
        $failure = $_
        if ($script:journalFailed -or $script:gameStartedDuringApply) { throw $failure }
        for ($i = $done.Count - 1; $i -ge 0; $i--) {
            $move = $done[$i]
            try {
                Record "ActivationRollbackStarted" $move.Destination $move.Source $move.Original
                if ($move.Package) { MoveDirectory $move.Destination $move.Source }
                else { [IO.File]::Move((FileSystemPath $move.Destination), (FileSystemPath $move.Source)) }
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
        if ($part -cnotmatch '^[a-zA-Z0-9!][a-zA-Z0-9 _.!-]{0,149}$' -or $part -ne $part.Trim() -or
            $part.EndsWith('.') -or $part.Split('.')[0].TrimEnd(' ') -match '^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])$') {
            throw 'Unsafe package path.'
        }
        $result = Join-Path $result $part
        if ((Test-Path -LiteralPath (FileSystemPath $result)) -and ((Get-Item -LiteralPath (FileSystemPath $result) -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Linked package paths are unsupported.'
        }
    }
    return $result
}

function FlatMemberRole([string]$Main, [string]$Target, [string]$ResourceRoot) {
    if ($Main -cnotmatch '^[a-zA-Z0-9!][a-zA-Z0-9 _.!-]{0,149}$' -or $Main -inotmatch '\.(dll|modcomponent)$') { return $null }
    $parts = $Target.Split('/')
    if ($Target -ceq $Main) { return 'EntryPoint' }
    if ($Main -imatch '\.modcomponent$') { return $null }
    $extension = [IO.Path]::GetExtension($Target)
    if ($parts.Count -eq 1) {
        if ($extension -ieq '.modcomponent') { return 'Resource' }
        return $null
    }
    if ($parts[0] -ine [IO.Path]::GetFileNameWithoutExtension($Main)) {
        if ($ResourceRoot -and $parts[0] -ceq $ResourceRoot -and
            $extension -in @('.json','.txt','.md','.png','.jpg','.jpeg','.bundle','.unity3d')) { return 'Resource' }
        return $null
    }
    if ($extension -ieq '.dll') { return 'Library' }
    if ($extension -in @('.modcomponent','.raw','.json','.txt','.md','.png','.jpg','.jpeg','.bundle','.unity3d','')) { return 'Resource' }
    return $null
}

function PackageUserDataNames($Package, [switch]$IncludeKnownModData) {
    [IO.Path]::ChangeExtension($Package.Main, '.json')
    if (!$IncludeKnownModData) { return }
    # These mods write this user data beside their DLL after installation.
    if ($Package.Folder -ieq 'UltrawideFixes' -and $Package.Main -ieq 'UltrawideFixes.dll') {
        'UltrawideFixes.defaults'
    }
    if ($Package.Folder -ieq 'SmartEat' -and $Package.Main -ieq 'SmartEat.dll') {
        'PreferredFoods.txt'
    }
}

function CheckOwnedPackage($Package, [string]$Directory, [switch]$AllowSettings, [switch]$IncludeKnownModData) {
    $paths = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $folders = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($file in $Package.Files) {
        $target = PackagePath $file.Relative $Directory
        if (!$paths.Add($target) -or !(Test-Path -LiteralPath (FileSystemPath $target) -PathType Leaf) -or (Digest $target) -ne $file.Hash) {
            throw "Package file changed or went missing: $($file.Relative)"
        }
        $parent = Split-Path -LiteralPath $target
        while ($parent -ne $Directory) {
            [void]$folders.Add($parent)
            $parent = Split-Path -LiteralPath $parent
        }
    }
    $userData = [Collections.Generic.List[string]]::new()
    if ($AllowSettings) {
        foreach ($relative in @(PackageUserDataNames $Package -IncludeKnownModData:$IncludeKnownModData)) {
            $expected = PackagePath $relative $Directory
            if ((Test-Path -LiteralPath (FileSystemPath $expected) -PathType Leaf) -and $paths.Add($expected)) {
                $userData.Add($expected)
            }
        }
    }
    foreach ($parent in @($Directory) + @($folders)) {
        foreach ($item in Get-ChildItem -LiteralPath (FileSystemPath $parent) -Force) {
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
                (!$paths.Contains((LogicalPath $item.FullName)) -and !$folders.Contains((LogicalPath $item.FullName)))) {
                $packageName = [IO.Path]::GetFileName($Directory)
                throw "The $packageName package directory contains unowned files: $($item.Name)"
            }
        }
    }
    return $userData.ToArray()
}

function RemovePreparedDirectory([string]$Path, [string]$Parent) {
    RequireChild $Path $Parent
    if (Test-Path -LiteralPath (FileSystemPath $Path) -PathType Container) {
        Remove-Item -LiteralPath (FileSystemPath $Path) -Force -Recurse
    }
}

function AssertInstallManifest($job) {
    $manifest = $job.Manifest
    # Plans made by older builds use the same verified install path without this description.
    if ($null -eq $manifest) { return }
    if ($manifest.SchemaVersion -ne 1 -or $manifest.PackageId -cnotmatch '^[A-F0-9]{64}$') {
        throw 'Preflight: invalid package manifest identity.'
    }
    if ($job.OriginalManifest -and $job.OriginalManifest.PackageId -cne $manifest.PackageId) {
        throw 'Preflight: the replacement belongs to a different mod.'
    }
    $publishedTag = GetPublishedReleaseTag $job
    if ($manifest.Source) {
        $publisher = $manifest.Source
        $releaseHash = if ($job.Package) { $job.Package.ArchiveHash } else { $job.Hash }
        if ($publisher.Repository -cnotmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$' -or
            !$publisher.CatalogId -or $publisher.RepositoryId -le 0 -or $publisher.ReleaseId -le 0 -or
            $publisher.AssetId -le 0 -or !$publisher.Asset -or $publisher.Tag -cne $publishedTag -or
            $publisher.Digest -cnotmatch '^[A-F0-9]{64}$' -or $publisher.Digest -cne $releaseHash -or
            ($job.Repository -and ($job.Repository -ine $publisher.Repository -or $job.ReleaseAsset -ine $publisher.Asset))) {
            throw 'Preflight: the verified release receipt does not match the package.'
        }
    }
    if ($manifest.Plugin -eq $true -and ($job.Package -or $manifest.Members.Count -ne 1 -or
        $manifest.Members[0].Target -cnotmatch '^[a-zA-Z0-9!][a-zA-Z0-9 _.!-]{0,149}$' -or
        $manifest.Members[0].Target -inotmatch '\.dll$' -or $manifest.Members[0].Target -ieq 'TldModManager.dll')) {
        throw 'Preflight: invalid plugin manifest target.'
    }
    if (($manifest.Variant -and $manifest.Variant -cnotin @('DLC','NoDLC') -and $manifest.Variant -cnotmatch '^Folder:[A-Za-z0-9!][A-Za-z0-9 _.!-]{0,149}$') -or
        ($job.Kind -eq 'InstallFlatPackage' -and [string]$manifest.Variant -cne [string]$job.Package.Variant)) {
        throw 'Preflight: invalid package variant receipt.'
    }
    if ($manifest.ResourceRoot -or $job.Package.ResourceRoot) {
        if ($job.Kind -ne 'InstallFlatPackage' -or [string]$manifest.ResourceRoot -cne [string]$job.Package.ResourceRoot -or
            $manifest.ResourceRoot -cnotmatch '^[a-zA-Z0-9!][a-zA-Z0-9 _.!-]{0,149}$' -or
            $manifest.ArchiveHash -cnotmatch '^[A-F0-9]{64}$' -or $manifest.ArchiveHash -cne $job.Package.ArchiveHash) {
            throw 'Preflight: invalid declared resource directory.'
        }
    }
    $expected = @{}
    if ($job.Package) {
        foreach ($file in $job.Package.Files) {
            $target = if ($job.Kind -eq 'InstallFlatPackage') { $file.Relative } else { $job.Package.Folder + '/' + $file.Relative }
            if ($expected.ContainsKey($target)) { throw 'Preflight: duplicate package target.' }
            $role = if ($job.Kind -eq 'InstallFlatPackage') { FlatMemberRole $job.Package.Main $file.Relative $manifest.ResourceRoot }
                elseif ($file.Relative -ceq $job.Package.Main) { 'EntryPoint' } else { 'Resource' }
            if (!$role) { throw 'Preflight: unsupported package member.' }
            $expected[$target] = @{ Role=$role; Hash=$file.Hash; Staged=$file.Staged }
        }
    } else {
        $expected.Add([IO.Path]::GetFileName($job.Destination), @{ Role='EntryPoint'; Hash=$job.Hash; Staged=$job.Staged })
    }
    foreach ($member in $manifest.Members) {
        $entry = $expected[$member.Target]
        if (!$entry -or $member.Role -cne $entry.Role -or $member.Hash -cne $entry.Hash -or
            $member.Size -ne ([IO.FileInfo]::new($entry.Staged)).Length) {
            throw 'Preflight: package manifest member does not match the install plan.'
        }
        $expected.Remove($member.Target)
    }
    if ($expected.Count -ne 0) { throw 'Preflight: incomplete package manifest.' }
}

function PackageReceiptJson($package) {
    $receipt = [ordered]@{Folder=$package.Folder;Main=$package.Main;Version=$package.Version;ArchiveHash=$package.ArchiveHash;Files=@(foreach ($f in $package.Files) {
        [ordered]@{Relative=$f.Relative;Hash=$f.Hash}
    })}
    if ($package.PublishedTag) { $receipt.PublishedTag = $package.PublishedTag }
    $receipt | ConvertTo-Json -Depth 5
}

function PackageManifestPath($manifest) {
    $directory = Join-Path $root 'PackageStore'
    RequireChild $directory $root
    $bytes = PackageManifestBytes $manifest
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $entry = @($manifest.Members | Where-Object Role -CEQ 'EntryPoint')
        if ($entry.Count -ne 1) { throw 'A package manifest needs one entry point.' }
        $key = [Text.Encoding]::UTF8.GetBytes($entry[0].Target.ToUpperInvariant() + "`n" + $entry[0].Hash)
        $prefix = [BitConverter]::ToString($sha.ComputeHash($key)).Replace('-','')
        $digest = [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','')
    }
    finally { $sha.Dispose() }
    return (Join-Path $directory ($prefix + '-' + $digest + '.json'))
}

function AssertOriginalManifest($manifest, $package, [string]$main, [string]$digest) {
    if (!$manifest) { return }
    $layout = $null
    if ($package) {
        $directory = Split-Path -Parent $main
        $layout = @{
            Folder=$package.Folder; Main=$package.Main; ArchiveHash=$package.ArchiveHash
            Files=@(foreach ($file in $package.Files) {
                @{Relative=$file.Relative; Hash=$file.Hash; Staged=(PackagePath $file.Relative $directory)}
            })
        }
    }
    AssertInstallManifest @{ Manifest=$manifest; Package=$layout; Destination=$main; Staged=$main; Hash=$digest }
}

function FlatOwnershipPath($job) {
    $inventory = Join-Path $root 'PackageInventory'
    RequireChild $inventory $root
    return (PackagePath ('flat-' + $job.Package.Main + '.json') $inventory)
}

function FlatArchiveDirectory($job) {
    if ($job.ArchiveId -cnotmatch '^[a-f0-9]{32}$') { throw 'Invalid flat package backup identifier.' }
    $base = Join-Path $root 'FlatBackups'
    RequireChild $base $root
    return (PackagePath $job.ArchiveId $base)
}

function FlatActivationMembers($job, [string]$mods) {
    $disabled = Join-Path $root 'Disabled\Mods'
    $from = if ($job.Enable -eq $true) { $disabled } else { $mods }
    $to = if ($job.Enable -eq $true) { $mods } else { $disabled }
    if ($job.Kind -in @('ActivateGeneratedPackage','ArchiveGeneratedPackage')) {
        if ($job.Main -ieq 'TldModManager.dll' -or $job.Main -inotmatch '\.dll$' -or
            $job.Members.Count -lt 2 -or $job.Members.Count -gt 128) { throw 'Invalid generated package.' }
        $archive = if ($job.Kind -eq 'ArchiveGeneratedPackage') { FlatArchiveDirectory $job } else { $null }
        $seen = @{}
        $members = @(foreach ($member in $job.Members) {
            $name = [IO.Path]::GetFileName($member.Source)
            $parent = Split-Path -Parent $member.Source
            if (($name -cne $job.Main -and $name -inotmatch '\.modcomponent$') -or $seen.ContainsKey($name) -or
                $parent -notin @($mods,$disabled) -or $member.Source -ne (PackagePath $name $parent) -or
                (!$archive -and $member.Destination -ne (PackagePath $name $to)) -or $member.Hash -cnotmatch '^[A-F0-9]{64}$') {
                throw 'Invalid generated package member.'
            }
            $seen[$name] = $member
            if ($archive) { @{Source=$member.Source; Destination=(PackagePath $name $archive); Hash=$member.Hash} }
            else { $member }
        })
        if (!$seen.ContainsKey($job.Main)) { throw 'Generated package entry point is missing.' }
        if ($archive) {
            $files = @(foreach ($name in $seen.Keys) {
                @{Relative=$name; Hash=$seen[$name].Hash; Staged=$seen[$name].Source}
            })
            AssertInstallManifest @{ Kind='InstallFlatPackage'; Package=@{Main=$job.Main; Files=$files;
                ArchiveHash=$job.Manifest.ArchiveHash}; Manifest=$job.Manifest; Hash=$seen[$job.Main].Hash }
        }
        return $members
    }
    if ($job.Kind -eq 'ArchiveFlatPackage') {
        $from = if ($job.Disabled -eq $true) { $disabled } else { $mods }
        $to = FlatArchiveDirectory $job
    } elseif ($job.Kind -eq 'RestoreFlatPackage') {
        $from = FlatArchiveDirectory $job
        $to = if ($job.Disabled -eq $true) { $disabled } else { $mods }
    }
    if ($job.Main -ieq 'TldModManager.dll' -or $job.Main -inotmatch '\.(dll|modcomponent)$') { throw 'Invalid flat package entry point.' }
    $owner = if ($job.Kind -eq 'RestoreFlatPackage') { PackagePath 'ownership.json' $from }
        else { FlatOwnershipPath @{Package=@{Main=$job.Main}} }
    if ((Digest $owner) -ne $job.OwnerHash) { throw 'Flat package ownership changed.' }
    $manifest = Get-Content -LiteralPath (FileSystemPath $owner) -Raw | ConvertFrom-Json
    if ($manifest.SchemaVersion -ne 1 -or $manifest.PackageId -cnotmatch '^[A-F0-9]{64}$' -or
        @($manifest.Members | Where-Object Role -CEQ 'EntryPoint').Count -ne 1 -or
        (($job.Main -imatch '\.modcomponent$') -and ($manifest.Members.Count -ne 1 -or !$manifest.Content)) -or
        (($job.Main -imatch '\.dll$') -and ($manifest.Members.Count -lt 2 -or $manifest.Content)) -or $manifest.Members.Count -gt 128) {
        throw 'Invalid flat package ownership.'
    }
    if ($manifest.ResourceRoot -and ($manifest.ResourceRoot -cnotmatch '^[a-zA-Z0-9!][a-zA-Z0-9 _.!-]{0,149}$' -or
        $manifest.ArchiveHash -cnotmatch '^[A-F0-9]{64}$')) { throw 'Invalid declared resource directory.' }
    $seen = @{}
    $publishing = $job.Kind -eq 'RestoreFlatPackage' -or ($job.Kind -eq 'ActivateFlatPackage' -and $job.Enable -eq $true)
    foreach ($file in @($manifest.Members | Sort-Object { if (($_.Role -ceq 'EntryPoint') -eq $publishing) { 1 } else { 0 } })) {
        $role = FlatMemberRole $job.Main $file.Target $manifest.ResourceRoot
        if (!$role -or $file.Role -cne $role -or $seen.ContainsKey($file.Target) -or
            $file.Hash -cnotmatch '^[A-F0-9]{64}$') { throw 'Invalid flat package member.' }
        $seen[$file.Target] = $true
        @{Relative=$file.Target; Source=(PackagePath $file.Target $from); Destination=(PackagePath $file.Target $to); Hash=$file.Hash}
    }
}

function PackageManifestBytes($manifest) {
    return ,(RecoveryTextBytes (ConvertTo-Json -InputObject $manifest -Depth 6 -Compress))
}

function PluginOwnershipPath($manifest) {
    $folder = Join-Path $root 'PackageInventory'
    RequireChild $folder $root
    $prefix = if ($manifest.Plugin -eq $true) { 'plugin-' } else { 'single-' }
    return (PackagePath ($prefix + $manifest.Members[0].Target + '.json') $folder)
}

function HasStandaloneOwnership($manifest) {
    return ($manifest -and $manifest.Members.Count -eq 1 -and $manifest.Members[0].Role -ceq 'EntryPoint' -and
        $manifest.Members[0].Target -inotmatch '[/\\]' -and $manifest.Members[0].Target -imatch '\.dll$' -and
        $manifest.Members[0].Target -ine 'TldModManager.dll')
}

function CapturePluginOwnership($manifest) {
    $owner = PluginOwnershipPath $manifest
    $record = PackageManifestPath $manifest
    $hash = Digest $record
    $capture = Join-Path $recoveryDirectory ([Guid]::NewGuid().ToString('N') + '.plugin-owner')
    CaptureSource $owner $capture $hash
}

function PublishStandaloneOwnership($manifest, $original) {
    if (!(HasStandaloneOwnership $manifest)) { return }
    $owner = PluginOwnershipPath $manifest
    $record = PackageManifestPath $manifest
    $hash = Digest $record
    if ((Test-Path -LiteralPath (FileSystemPath $owner) -PathType Leaf) -and (Digest $owner) -eq $hash) { return }
    $folder = Split-Path -Parent $owner
    New-Item -ItemType Directory -Force -Path (FileSystemPath $folder) | Out-Null
    $temporary = Join-Path $folder ([Guid]::NewGuid().ToString('N') + '.draft')
    try {
        CopyDurable $record $temporary
        if ((Digest $temporary) -ne $hash) { throw 'Standalone ownership copy verification failed.' }
        if ($original.Plugin -eq $true) { CapturePluginOwnership $original }
        Record 'StandaloneOwnershipPublishStarted' $temporary $owner $hash
        AssertGameStopped
        if ($manifest.Plugin -ne $true -and (Test-Path -LiteralPath (FileSystemPath $owner) -PathType Leaf)) {
            $capture = Join-Path $recoveryDirectory ([Guid]::NewGuid().ToString('N') + '.single-owner')
            [IO.File]::Replace((FileSystemPath $temporary), (FileSystemPath $owner), (FileSystemPath $capture))
        } else { [IO.File]::Move((FileSystemPath $temporary), (FileSystemPath $owner)) }
        if ((Digest $owner) -ne $hash) { throw 'Standalone ownership verification failed.' }
        Record 'StandaloneOwnershipVerified' '' $owner $hash
    } finally {
        if (Test-Path -LiteralPath (FileSystemPath $temporary)) { Remove-Item -LiteralPath (FileSystemPath $temporary) }
    }
}

function PublishPackageManifest($manifest) {
    if (!$manifest) { return }
    $path = PackageManifestPath $manifest
    $directory = Split-Path -Parent $path
    RequireChild $path $directory
    $expected = [IO.Path]::GetFileNameWithoutExtension($path).Split('-')[1]
    if (!(Test-Path -LiteralPath (FileSystemPath $path))) {
        New-Item -ItemType Directory -Force -Path (FileSystemPath $directory) | Out-Null
        $draft = Join-Path $directory ([Guid]::NewGuid().ToString('N') + '.tmp')
        try {
            $bytes = PackageManifestBytes $manifest
            $stream = [IO.File]::Open((FileSystemPath $draft),'CreateNew','Write','None')
            try { $stream.Write($bytes,0,$bytes.Length); $stream.Flush($true) }
            finally { $stream.Dispose() }
            if ((Digest $draft) -ne $expected) { throw 'Package manifest staging verification failed.' }
            Record 'PackageManifestPublishStarted' $draft $path $expected
            AssertGameStopped
            [IO.File]::Move((FileSystemPath $draft),(FileSystemPath $path))
        } finally {
            if (Test-Path -LiteralPath (FileSystemPath $draft)) { Remove-Item -LiteralPath (FileSystemPath $draft) }
        }
    }
    if ((Digest $path) -ne $expected) { throw 'Package manifest verification failed.' }
    Record 'PackageManifestVerified' '' $path $expected
}

function ExistingPackageSettings($job) {
    $digest = [string]$job.Package.ExistingDirectory.SettingsHash
    if (!$digest) { return }
    $name = [IO.Path]::ChangeExtension($job.Package.Main, '.json')
    if ($digest -cnotmatch '^[A-F0-9]{64}$' -or ($job.Package.Files | Where-Object Relative -EQ $name)) {
        throw 'Invalid preserved package settings.'
    }
    $path = PackagePath $name $job.Destination
    if (!(Test-Path -LiteralPath (FileSystemPath $path) -PathType Leaf) -or (Digest $path) -cne $digest) {
        throw 'The existing package settings changed after review.'
    }
    return $path
}

function CheckPackageInstallDestination($job, [string]$Mods) {
    $package = $job.Package
    if ($package.Folder.Contains('/') -or (PackagePath $package.Folder $Mods) -ne $job.Destination) {
        throw 'Invalid package destination.'
    }
    RequireChild $job.Destination $Mods
    $inventory = Join-Path $root 'PackageInventory'
    RequireChild $inventory $root
    $receipt = PackagePath ($package.Folder + '.json') $inventory
    $disabledMods = Join-Path $root 'Disabled\Mods'
    $otherRoot = if ($Mods -eq $disabledMods) { [string]$batch.Mods } else { $disabledMods }
    RequireChild $otherRoot (Split-Path -Parent $otherRoot)
    if ((Test-Path -LiteralPath (FileSystemPath $receipt)) -or (Test-Path -LiteralPath (FileSystemPath (PackagePath $package.Folder $otherRoot)))) {
        throw 'The opposite package location or its ownership record is occupied.'
    }
    if (!$package.ExistingDirectory) {
        if (Test-Path -LiteralPath (FileSystemPath $job.Destination)) { throw 'The install destination is occupied.' }
        return
    }
    if ($job.Kind -ne 'Install' -or !(Test-Path -LiteralPath (FileSystemPath $job.Destination) -PathType Container)) {
        throw 'The existing package folder changed after review.'
    }
    $settings = ExistingPackageSettings $job
    foreach ($entry in Get-ChildItem -LiteralPath (FileSystemPath $job.Destination) -Force) {
        if ((LogicalPath $entry.FullName) -ine $settings) {
            throw "The existing package folder contains an unowned entry: $($entry.Name)"
        }
    }
    return $settings
}

function InstallPackageDirectory($job, [string]$Mods, [string]$currentSettings, [string]$currentSettingsHash) {
    $package = $job.Package
    $preserved = CheckPackageInstallDestination $job $Mods
    $inventory = Join-Path $root 'PackageInventory'
    New-Item -ItemType Directory -Path (FileSystemPath $inventory) -Force | Out-Null
    $receipt = PackagePath ($package.Folder + '.json') $inventory
    $work = Join-Path $Mods ('.' + [Guid]::NewGuid().ToString('N'))
    $draftReceipt = Join-Path $inventory ('.' + [Guid]::NewGuid().ToString('N') + '.tmp')
    RequireChild $work $Mods
    RequireChild $draftReceipt $inventory
    New-Item -ItemType Directory -Path (FileSystemPath $work) | Out-Null
    try {
        foreach ($file in $package.Files) {
            RequireChild $file.Staged (Join-Path $root 'Staging')
            if ((Digest $file.Staged) -ne $file.Hash) { throw 'A staged package file failed SHA-256 verification.' }
            $target = PackagePath $file.Relative $work
            New-Item -ItemType Directory -Path (FileSystemPath (Split-Path -LiteralPath $target)) -Force | Out-Null
            [IO.File]::Copy((FileSystemPath $file.Staged), (FileSystemPath $target))
            if ((Digest $target) -ne $file.Hash) { throw 'A package copy failed SHA-256 verification.' }
        }
        if (!$preserved -and !$currentSettings -and $package.Settings) {
            $currentSettings = $package.Settings.Staged
            $currentSettingsHash = $package.Settings.Hash
            RequireChild $currentSettings (Join-Path $root 'Staging')
        }
        if ($currentSettings) {
            $settingsTarget = PackagePath ([IO.Path]::ChangeExtension($package.Main, '.json')) $work
            if ((Digest $currentSettings) -ne $currentSettingsHash) { throw 'Package settings failed SHA-256 verification.' }
            [IO.File]::Copy((FileSystemPath $currentSettings), (FileSystemPath $settingsTarget))
            if ((Digest $settingsTarget) -ne $currentSettingsHash) { throw 'Package settings copy failed SHA-256 verification.' }
        }
        $main = PackagePath $package.Main $work
        if ((Digest $main) -ne $job.Hash) { throw 'The mod DLL failed SHA-256 verification.' }
        PackageReceiptJson $package | Set-Content -LiteralPath (FileSystemPath $draftReceipt) -Encoding UTF8
        [void](CheckPackageInstallDestination $job $Mods)
        AssertGameStopped
        if ($package.ExistingDirectory) {
            # Publish into the existing directory without rewriting the live settings file.
            # The recovery snapshot already covers each destination. Publish the entry DLL last.
            $members = @($package.Files | Where-Object Relative -CNE $package.Main | ForEach-Object Relative)
            if ($currentSettings) { $members += [IO.Path]::ChangeExtension($package.Main, '.json') }
            $members += $package.Main
            foreach ($relative in $members) {
                RequireChild $job.Destination $Mods
                $source = PackagePath $relative $work
                $target = PackagePath $relative $job.Destination
                $parent = Split-Path -Parent $target
                New-Item -ItemType Directory -Path (FileSystemPath $parent) -Force | Out-Null
                RequireChild $target $parent
                Record 'PackageMemberPublishStarted' $source $target (Digest $source)
                AssertGameStopped
                [IO.File]::Move((FileSystemPath $source), (FileSystemPath $target))
            }
            [void](CheckOwnedPackage $package $job.Destination -AllowSettings:([bool]($preserved -or $currentSettings)))
            if ($preserved) {
                [void](ExistingPackageSettings $job)
            } elseif ($currentSettings) {
                $installedSettings = PackagePath ([IO.Path]::GetFileName($settingsTarget)) $job.Destination
                if ((Digest $installedSettings) -cne $currentSettingsHash) {
                    throw 'Restored package settings changed during publication.'
                }
            }
        } else {
            MoveDirectory $work $job.Destination
        }
        Record 'PackageReceiptPublishStarted' $draftReceipt $receipt (Digest $draftReceipt)
        AssertGameStopped
        [IO.File]::Move((FileSystemPath $draftReceipt), (FileSystemPath $receipt))
    } finally {
        RemovePreparedDirectory $work $Mods
        if (Test-Path -LiteralPath (FileSystemPath $draftReceipt)) { Remove-Item -LiteralPath (FileSystemPath $draftReceipt) }
    }
}

function RemovePackageDirectory($job, [string]$Mods, [string]$backupRoot, [switch]$IncludeKnownModData) {
    $package = $job.Package
    $source = PackagePath $package.Folder $Mods
    if ((PackagePath $package.Main $source) -ne $job.Source) {
        $source = PackagePath $package.Folder (Join-Path $root 'Disabled\Mods')
    }
    if ($package.Folder.Contains('/') -or (PackagePath $package.Main $source) -ne $job.Source) { throw 'Invalid owned package location.' }
    if ((Digest $job.Source) -ne $job.Original) { throw 'The installed mod changed before removal.' }
    $userData = @(CheckOwnedPackage $package $source -AllowSettings -IncludeKnownModData:$IncludeKnownModData)
    $inventory = Join-Path $root 'PackageInventory'
    RequireChild $inventory $root
    $receipt = PackagePath ($package.Folder + '.json') $inventory
    $backup = Join-Path $backupRoot ([Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path (FileSystemPath $backup) -Force | Out-Null
    $backupReceipt = Get-Content -LiteralPath (FileSystemPath $receipt) -Raw | ConvertFrom-Json
    $receiptHash = Digest $receipt
    $settingsName = [IO.Path]::ChangeExtension($package.Main, '.json')
    $userDataHashes = @{}
    foreach ($path in $userData) {
        $name = [IO.Path]::GetFileName($path)
        $userDataHashes[$name] = Digest $path
    }
    if ($userDataHashes.ContainsKey($settingsName)) {
        $backupReceipt | Add-Member -NotePropertyName SettingsHash -NotePropertyValue $userDataHashes[$settingsName] -Force
    }
    if ($IncludeKnownModData -and $userDataHashes.Count) {
        $backupReceipt | Add-Member -NotePropertyName UserDataHashes -NotePropertyValue $userDataHashes -Force
    }
    $backupReceipt | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (FileSystemPath (Join-Path $backup 'package.json')) -Encoding UTF8
    Set-Content -LiteralPath (FileSystemPath (Join-Path $backup 'sha256.txt')) -Value $job.Original -Encoding Ascii
    $archived = Join-Path $backup $package.Folder
    Record 'PackageArchiveStarted' $source $archived $job.Original
    AssertGameStopped
    MoveDirectory $source $archived
    try {
        $archivedData = @(CheckOwnedPackage $package $archived -AllowSettings -IncludeKnownModData:$IncludeKnownModData)
        if ((Digest (PackagePath $package.Main $archived)) -ne $job.Original) { throw 'Archived package DLL changed.' }
        if ($archivedData.Count -ne $userDataHashes.Count) { throw 'Archived package user data changed.' }
        foreach ($path in $archivedData) {
            if ((Digest $path) -ne $userDataHashes[[IO.Path]::GetFileName($path)]) {
                throw 'Archived package user data changed.'
            }
        }
        Record 'PackageArchiveVerified' $source $archived $job.Original
        CaptureSource $receipt (Join-Path $backup 'ownership.original') $receiptHash
    }
    catch {
        if (!$script:gameStartedDuringApply -and !(Test-Path -LiteralPath (FileSystemPath $source))) { MoveDirectory $archived $source }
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
        $backupReceipt = Get-Content -LiteralPath (FileSystemPath (Join-Path $backup 'package.json')) -Raw | ConvertFrom-Json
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
        if (!$script:journalFailed -and !$script:gameStartedDuringApply -and !(Test-Path -LiteralPath (FileSystemPath $oldRoot))) {
            $receipt = Join-Path (Join-Path $root 'PackageInventory') ($old.Package.Folder + '.json')
            MoveDirectory (Join-Path $backup $old.Package.Folder) $oldRoot
            [IO.File]::Copy((FileSystemPath (Join-Path $backup 'package.json')), (FileSystemPath $receipt), $false)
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
        if (Test-Path -LiteralPath (FileSystemPath $path)) { Remove-Item -LiteralPath (FileSystemPath $path) }
    }
}
function PublishSourceReceipt($job) {
    if ($job.Repository -match '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') {
        try {
            $sources = Join-Path $root 'InstallSources'
            RequireChild $sources $root
            New-Item -ItemType Directory -Force -Path (FileSystemPath $sources) | Out-Null
            $receipt = Join-Path $sources ($job.Hash + '.txt')
            RequireChild $receipt $sources
            if (Test-Path -LiteralPath (FileSystemPath $receipt)) {
                AssertEquivalentSourceReceipt (ReadSourceReceipt $receipt) $job
                Record 'SourceReceiptVerified' '' $receipt (Digest $receipt)
                return
            }
            $metadata = @(SourceReceiptLines $job)
            $receiptDraft = Join-Path $sources ([Guid]::NewGuid().ToString('N') + '.draft')
            Set-Content -LiteralPath (FileSystemPath $receiptDraft) -Value $metadata -Encoding UTF8
            try {
                $receiptHash = Digest $receiptDraft
                if (Test-Path -LiteralPath (FileSystemPath $receipt)) {
                    AssertEquivalentSourceReceipt (ReadSourceReceipt $receipt) $job
                    $receiptHash = Digest $receipt
                } else {
                    Record 'SourceReceiptPublishStarted' $receiptDraft $receipt $receiptHash
                    AssertGameStopped
                    [IO.File]::Move((FileSystemPath $receiptDraft),(FileSystemPath $receipt))
                }
                if ((Digest $receipt) -ne $receiptHash) { throw 'Publisher receipt verification failed.' }
                Record 'SourceReceiptVerified' '' $receipt $receiptHash
            } finally {
                if (Test-Path -LiteralPath (FileSystemPath $receiptDraft)) { Remove-Item -LiteralPath (FileSystemPath $receiptDraft) }
            }
        } catch { throw "Publisher receipt could not be committed: $_" }
    }
}

function ApplyInstall($job, [string]$Mods, [string]$settings, [string]$settingsHash) {
    $temporary = $null
    try {
        if ($job.Package) { InstallPackageDirectory $job $Mods $settings $settingsHash } else {
        $locations = StandaloneRoots $Mods $job.Manifest
        RequireChild $job.Destination $locations.Active
        AssertPluginInstallTarget $Mods $job.Destination $job.Manifest
        RequireChild $job.Staged (Join-Path $root 'Staging')
        if ([IO.Path]::GetFileName($job.Destination) -eq 'TldModManager.dll') { throw 'The manager cannot be installed through this operation.' }
        if ((Test-Path -LiteralPath (FileSystemPath $job.Destination)) -or (Test-Path -LiteralPath (FileSystemPath (Join-Path $locations.Disabled ([IO.Path]::GetFileName($job.Destination)))))) { throw 'The installation destination is occupied.' }
        if ((Digest $job.Staged) -ne $job.Hash) { throw 'The staged DLL failed SHA-256 verification.' }
        $temporary = $job.Destination + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
        New-Item -ItemType Directory -Force -Path (FileSystemPath $locations.Active) | Out-Null
        CopyDurable $job.Staged $temporary
        if ((Digest $temporary) -ne $job.Hash) { throw 'Installation copy verification failed.' }
        AssertGameStopped
        [IO.File]::Move((FileSystemPath $temporary), (FileSystemPath $job.Destination))
        }
        PublishSourceReceipt $job
        PublishPackageManifest $job.Manifest
        PublishStandaloneOwnership $job.Manifest $null
        Log "Installed SHA-256 $($job.Hash) to $($job.Destination)"

    } finally {
        if ($temporary -and (Test-Path -LiteralPath (FileSystemPath $temporary))) { Remove-Item -LiteralPath (FileSystemPath $temporary) }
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
                New-Item -ItemType Directory -Path (FileSystemPath $rollback) -Force | Out-Null
                if ($item.Package) {
                    # Mixed recovery rolls back only the files published into a pre-existing folder.
                    if ($item.Package.ExistingDirectory) { continue }
                    $remove = [pscustomobject]@{Package=$item.Package; Source=(PackagePath $item.Package.Main $item.Destination); Original=$item.Hash}
                    [void](RemovePackageDirectory $remove $Mods $rollback)
                } else {
                    $captured = Join-Path $rollback ([Guid]::NewGuid().ToString('N') + '.original')
                    CaptureSource $item.Destination $captured $item.Hash
                    if ($item.Manifest.Plugin -eq $true) { CapturePluginOwnership $item.Manifest }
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
            [void](RemovePackageDirectory $job $Mods $packageBackups -IncludeKnownModData)
        PublishPackageManifest $job.OriginalManifest
            return
        }
        $parent = [IO.Path]::GetDirectoryName($job.Source)
        $locations = StandaloneRoots $Mods $job.OriginalManifest $job.Source $job.Original
        $allowed = if ($parent -eq $locations.Active) { $locations.Active } else { $locations.Disabled }
        RequireChild $job.Source $allowed
        if ([IO.Path]::GetFileName($job.Source) -eq 'TldModManager.dll') { throw 'The manager cannot be uninstalled.' }
        if ((Digest $job.Source) -ne $job.Original) { throw 'The installed DLL changed since uninstall was scheduled.' }
        $uninstalled = Join-Path $root 'Uninstalled'
        RequireChild $uninstalled $root
        $archive = WriteBackup $job $uninstalled
        CaptureSource $job.Source (Join-Path $archive 'captured.original') $job.Original
        PublishPackageManifest $job.OriginalManifest
        if ($job.OriginalManifest.Plugin -eq $true) { CapturePluginOwnership $job.OriginalManifest }
        Log "Uninstalled $($job.Source)"

}

function ApplyUninstallGroup($job, [string]$Mods) {
    ApplyActivationGroup $job.Moves $Mods
    try { ApplyUninstall $job.Removal $Mods }
    catch {
        $failure = $_
        if (!$script:journalFailed -and !$script:gameStartedDuringApply -and (Test-Path -LiteralPath (FileSystemPath $job.Removal.Source))) {
            $reverse = @(foreach ($move in $job.Moves) {
                [pscustomobject]@{Source=$move.Destination;Destination=$move.Source;Original=$move.Original;Version=$move.Version;Package=$move.Package;OriginalManifest=$move.OriginalManifest}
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
            if (!(Test-Path -LiteralPath (FileSystemPath $location))) { continue }
            $main = $location
            if ($move.Package) {
                if ($move.Package.Folder -ne $name -or $move.Package.Main -eq 'TldModManager.dll') { throw 'Invalid package identity.' }
                $receipt = PackagePath ($name + '.json') (Join-Path $root 'PackageInventory')
                $owned = Get-Content -LiteralPath (FileSystemPath $receipt) -Raw | ConvertFrom-Json
                if ($owned.Folder -ne $name -or $owned.Main -ne $move.Package.Main) { throw 'Package ownership changed.' }
                [void](CheckOwnedPackage $owned $location -AllowSettings)
                $main = PackagePath $owned.Main $location
            }
            if ((Digest $main) -ne $move.Original) { throw "Recovery stopped: hash mismatch at $location" }
            $location
        })
        $backupFolder = Join-Path $root 'Backups'
        RequireChild $backupFolder $root
        $matching = @(if (!$move.Package -and (Test-Path -LiteralPath (FileSystemPath $backupFolder))) {
            foreach ($file in Get-ChildItem -LiteralPath (FileSystemPath $backupFolder) -File -Filter ($name + '.*_' + $move.Original + '_*.bak')) {
                RequireChild (LogicalPath $file.FullName) $backupFolder
                if ((Digest (LogicalPath $file.FullName)) -eq $move.Original) { (LogicalPath $file.FullName) }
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
    Remove-Item -LiteralPath (FileSystemPath $Plan)
}

function FileOperationPhases([string[]]$phases) {
    $phases | Where-Object { $_ -cnotin @('RestartDelegated','ExplorerLauncherStarted','WaitingForSteamExit',
        'SteamLaunchStarting','SteamLaunchRequested','GameProcessObserved','MainMenuReady','RestartFailed','RestartUnconfirmed','ReleaseMetadataPrepared') }
}

function TestPreflightOnly([string[]]$phases) {
    return $phases.Count -gt 0 -and @($phases | Where-Object { $_ -cne 'PreflightFailed' }).Count -eq 0
}

function RequestSteamRestart {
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
        if ($script:journalFailed) { throw }
        Record 'RestartFailed' -Detail $_.Exception.Message
        Log "Could not delegate Steam restart: $_"
        exit 2
    }
}

function Wait-SteamReady {
    $steam = Get-Process steam -ErrorAction SilentlyContinue | Where-Object Path | Select-Object -First 1
    if (!$steam) { throw 'Steam is not running. Start the game from the Steam Library.' }
    $processLog = Join-Path (Split-Path -LiteralPath $steam.Path) 'logs\gameprocess_log.txt'
    $deadline = [DateTime]::UtcNow.AddSeconds(90)
    do {
        $state = $null
        try {
            $state = Get-Content -LiteralPath (FileSystemPath $processLog) -Tail 1200 -ErrorAction Stop |
                Where-Object { $_ -match 'AppID 305620 adding PID |Remove 305620 from running list' } |
                Select-Object -Last 1
        } catch [IO.IOException] {}
        if ($state -match 'Remove 305620 from running list' -and
            !(Get-Process tld -ErrorAction SilentlyContinue)) { return $processLog }
        Start-Sleep -Milliseconds 750
    } while ([DateTime]::UtcNow -lt $deadline)
    throw 'Steam has not cleared the previous game session. Start the game from the Steam Library once Play is available.'
}

function SteamTrackedGame([string]$LogPath, [long]$Offset, [string]$Expected) {
    # Only consider new Steam records for this launch. A crash handler also belongs to this AppID.
    if ($Offset -lt 0) { return $false }
    try {
        $file = [IO.File]::Open((FileSystemPath $LogPath), 'Open', 'Read', 'ReadWrite,Delete')
        try {
            if ($file.Length -le $Offset -or $file.Length - $Offset -gt 1MB) { return $false }
            $file.Position = $Offset
            $reader = [IO.StreamReader]::new($file)
            try {
                $matched = 0
                while ($null -ne ($line = $reader.ReadLine())) {
                    if ($line -match 'Remove 305620 from running list') { return $false }
                    if ($line -match 'AppID 305620 adding PID (\d+) as a tracked process "+([^"]+?\.exe)"' -and
                        $Matches[2] -eq $Expected) {
                        if ($matched -and $matched -ne [int]$Matches[1]) { return $false }
                        $matched = [int]$Matches[1]
                    }
                    if ($line -match 'AppID 305620 no longer tracking PID (\d+),' -and $matched -eq [int]$Matches[1]) {
                        return $false
                    }
                }
                return $matched
            } finally { $reader.Dispose() }
        } finally { $file.Dispose() }
    } catch [IO.IOException] { return $false }
      catch [UnauthorizedAccessException] { return $false }
}

function RestartCandidateReason([long]$Started, [long]$Requested, [string]$Path, [string]$Expected) {
    if (!$Started) { return 'start time unavailable' }
    if ($Started -lt $Requested) { return 'previous session' }
    if (!$Path) { return 'executable path unavailable' }
    if ($Path -ne $Expected) { return 'executable path mismatch' }
    return 'executable path matched'
}

function Wait-RestartConfirmation([string]$Expected, [long]$Requested, [string]$LogPath, [long]$Offset) {
    $ready = Join-Path $root 'MainMenuReady.txt'
    RequireChild $ready $root
    $deadline = [DateTime]::UtcNow.AddSeconds(45)
    $seen = @{}
    $tracked = $null
    $process = $null
    $reason = 'no game process found'
    do {
        $candidates = if ($tracked) { @($process) } else { @(Get-Process -Name tld -ErrorAction SilentlyContinue) }
        if (!$candidates.Count -and !$seen.Count) {
            Log "Restart $id - no game process found"
            $seen['none'] = $true
        }
        if (!$tracked -and !$candidates.Count) {
            $steamPid = SteamTrackedGame $LogPath $Offset $Expected
            if ($steamPid) { $candidates = @(Get-Process -Id $steamPid -ErrorAction SilentlyContinue) }
        }
        foreach ($candidate in $candidates) {
            if ($candidate.ProcessName -ne 'tld') { continue }
            $started = 0L
            $path = $null
            $diagnostic = ''
            try { $started = $candidate.StartTime.ToUniversalTime().Ticks }
            catch { $diagnostic = $_.Exception.Message }
            try { $path = $candidate.Path }
            catch { $diagnostic += $_.Exception.Message }
            $session = "$($candidate.Id)|$started"
            $reason = RestartCandidateReason $started $Requested $path $Expected
            if ($seen[$session] -ne $reason) {
                Log "Restart $id - PID=$($candidate.Id) startUtcTicks=$started path='$path' expected='$Expected' reason=$reason $diagnostic"
                $seen[$session] = $reason
            }
            if ($tracked -and $tracked -ne $session) { continue }
            if ($reason -eq 'executable path unavailable') {
                if (!$tracked -and (SteamTrackedGame $LogPath $Offset $Expected) -ne $candidate.Id) { continue }
            } elseif ($reason -ne 'executable path matched') { continue }
            if (!$tracked) {
                $tracked = $session
                $process = $candidate
                $deadline = [DateTime]::UtcNow.AddMinutes(3)
                Record 'GameProcessObserved' "$($candidate.Id)" "$started" -Detail $reason
            }
            try {
                if ([IO.File]::Exists((FileSystemPath $ready)) -and [IO.FileInfo]::new((FileSystemPath $ready)).Length -le 64 -and
                    [IO.File]::ReadAllText((FileSystemPath $ready)) -ceq $tracked) {
                    Record 'MainMenuReady' "$($candidate.Id)" "$started"
                    return $true
                }
            } catch [IO.IOException] {
                # The Manager publishes atomically. Retry a contended read.
            }
        }
        if ($tracked -and $process.HasExited) {
            Record 'RestartFailed' -Detail 'The game exited before the Manager confirmed the main menu.'
            Log "Restart $id - session $tracked exited before main menu confirmation."
            return $false
        }
        Start-Sleep -Milliseconds 500
    } while ([DateTime]::UtcNow -lt $deadline)
    if ($tracked) { $reason = "no matching main menu acknowledgement for $tracked" }
    Record 'RestartUnconfirmed' -Detail $reason
    Log "Restart $id - Steam launch not confirmed: $reason"
    return $false
}

if ($Mode -eq 'Launch') {
    $requested = 0L
    try {
        $worker = Get-Process -Id $WorkerPid -ErrorAction SilentlyContinue
        if ($worker -and $worker.StartTime.ToUniversalTime().Ticks -eq $WorkerStarted -and
            !$worker.WaitForExit(30000)) { throw 'Transaction helper did not exit.' }
        RequireChild $Plan $root
        RequireChild $journal $root
        $phases = @(Get-Content -LiteralPath (FileSystemPath $journal) | ForEach-Object {
            $phase = (ConvertFrom-Json -InputObject $_ -ErrorAction Stop).Phase
            if ($phase -isnot [string] -or !$phase) { throw 'The transaction journal contains an invalid phase.' }
            $phase
        })
        $filePhases = @(FileOperationPhases $phases)
        $verified = $filePhases.Count -gt 0 -and $filePhases[-1] -ceq 'FilesVerified' -and !(Test-Path -LiteralPath (FileSystemPath $Plan))
        $deferred = (TestPreflightOnly $filePhases) -and (Test-Path -LiteralPath (FileSystemPath $Plan) -PathType Leaf) -and
            !(Test-Path -LiteralPath (FileSystemPath (Join-Path $root ($id + '.recovery'))))
        if ($phases[-1] -cne 'RestartDelegated' -or !($verified -or $deferred)) {
            throw 'The transaction did not authorize restart.'
        }
        $parent = Get-CimInstance -ClassName Win32_Process -Filter "ProcessId = $PID"
        $explorer = Get-Process -Id $parent.ParentProcessId -ErrorAction Stop
        if ($explorer.Name -ne 'explorer') { throw 'The restart process was not launched by Explorer.' }
        Record 'ExplorerLauncherStarted' "$PID" "$($explorer.Id)"
        Record 'WaitingForSteamExit'
        $steamLog = Wait-SteamReady
        $offset = -1L
        try { $offset = (Get-Item -LiteralPath (FileSystemPath $steamLog) -ErrorAction Stop).Length }
        catch { Log "Restart $id - Steam log snapshot unavailable: $_" }
        Record 'SteamLaunchStarting'
        $beforeLaunch = [DateTime]::UtcNow.Ticks
        Start-Process 'steam://rungameid/305620' -ErrorAction Stop
        $requested = $beforeLaunch
        Record 'SteamLaunchRequested'
        if (Wait-RestartConfirmation $GameExe $requested $steamLog $offset) { exit 0 }
        exit 2
    } catch {
        if ($script:journalFailed) { throw }
        $result = if ($requested) { 'RestartUnconfirmed' } else { 'RestartFailed' }
        Record $result -Detail $_.Exception.Message
        Log "Restart $id - $result - $_"
        exit 2
    }
}

if ($WaitForGamePid -gt 0 -and $Mode -in @('Complete','Rollback','Retry','Cancel')) {
    $previousGame = Get-Process -Id $WaitForGamePid -ErrorAction SilentlyContinue
    if ($previousGame -and ($previousGame.Name -ne 'tld' -or !$previousGame.WaitForExit(120000))) {
        throw 'Recovery stopped while waiting for the game to exit.'
    }
}

function FlatRepairOriginals($job) {
    $owner = FlatOwnershipPath $job
    if ($job.RepairOwnerHash -cnotmatch '^[A-F0-9]{64}$' -or (Digest $owner) -ne $job.RepairOwnerHash) {
        throw 'The installed package ownership changed before repair.'
    }
    $record = Get-Content -LiteralPath (FileSystemPath $owner) -Raw | ConvertFrom-Json
    AssertInstallManifest @{ Kind='InstallFlatPackage'; Package=$job.Package; Manifest=$record }
    if ($record.PackageId -cne $job.Manifest.PackageId -or $record.Version -cne $job.Package.Version -or
        @($job.RepairOriginals).Count -ne $job.Package.Files.Count) {
        throw 'The backup does not match the managed package being repaired.'
    }
    $originals = @{}
    foreach ($original in $job.RepairOriginals) {
        if (!$original.Relative -or $originals.ContainsKey($original.Relative) -or
            ($original.Hash -ne '' -and $original.Hash -cnotmatch '^[A-F0-9]{64}$')) {
            throw 'Invalid package repair snapshot.'
        }
        $originals.Add($original.Relative, [string]$original.Hash)
    }
    return $originals
}

function ReadRepairOwnership([string]$path, [string]$ownership) {
    RequireChild $path $ownership
    if ((Get-Item -LiteralPath (FileSystemPath $path) -Force).Length -gt 256KB) { throw 'Package ownership record is too large.' }
    $record = Get-Content -LiteralPath (FileSystemPath $path) -Raw | ConvertFrom-Json
    $name = [IO.Path]::GetFileNameWithoutExtension($path)
    $members = @{}
    if ($record.Members) {
        $entry = @($record.Members | Where-Object Role -CEQ 'EntryPoint')
        if ($record.SchemaVersion -ne 1 -or $record.PackageId -cnotmatch '^[A-F0-9]{64}$' -or $entry.Count -ne 1) {
            throw 'Invalid managed package ownership.'
        }
        $main = $entry[0].Target
        $plugin = $record.Plugin -eq $true
        $prefix = if ($plugin) { 'plugin-' } elseif ($name -ieq ('flat-' + $main)) { 'flat-' } else { 'single-' }
        if ($name -ine ($prefix + $main) -or ($prefix -ne 'flat-' -and $record.Members.Count -ne 1)) {
            throw 'Invalid package ownership filename.'
        }
        $files = $record.Members
    } else {
        if (!$record.Folder -or $record.Folder -ine $name -or !$record.Main -or $record.Main.Contains('/') -or !$record.Files) {
            throw 'Invalid folder package ownership.'
        }
        $main = $record.Folder + '/' + $record.Main
        $plugin = $false
        $files = @($record.Files | ForEach-Object { @{ Target=($record.Folder + '/' + $_.Relative); Hash=$_.Hash } })
    }
    if ($files.Count -lt 1 -or $files.Count -gt 128 -or [IO.Path]::GetFileName($main) -ieq 'TldModManager.dll') {
        throw 'Invalid repair ownership scope.'
    }
    foreach ($file in $files) {
        if (!$file.Target -or $members.ContainsKey($file.Target) -or $file.Hash -cnotmatch '^[A-F0-9]{64}$') {
            throw 'Invalid package ownership member.'
        }
        $members.Add($file.Target, $file.Hash)
    }
    if (!$members.ContainsKey($main)) { throw 'Package ownership has no entry point.' }
    return @{ Main=$main; Plugin=$plugin; Members=$members }
}

function ReadPackageRepair($job, [string]$mods) {
    $ownership = Join-Path $root 'PackageInventory'
    RequireChild $ownership $root
    $name = [string]$job.RepairReceipt
    if (!$name -or $name.Contains('/') -or $name -inotmatch '\.json$') { throw 'Invalid package ownership reference.' }
    $receipt = PackagePath $name $ownership
    if ($job.RepairOwnerHash -cnotmatch '^[A-F0-9]{64}$' -or (Digest $receipt) -cne $job.RepairOwnerHash) {
        throw 'Package ownership changed before repair.'
    }
    $owned = ReadRepairOwnership $receipt $ownership
    $locations = StandaloneRoots $mods @{Plugin=$owned.Plugin}
    if ($owned.Main -ine $job.Package.Main -or $job.Package.Files.Count -lt 1 -or
        $job.Package.Files.Count -gt $owned.Members.Count -or @($job.RepairOriginals).Count -ne $job.Package.Files.Count) {
        throw 'Invalid package repair scope.'
    }
    $originals = @{}
    foreach ($original in $job.RepairOriginals) {
        if (!$original.Relative -or $originals.ContainsKey($original.Relative) -or
            ($original.Hash -ne '' -and $original.Hash -cnotmatch '^[A-F0-9]{64}$')) {
            throw 'Invalid package repair snapshot.'
        }
        $originals.Add($original.Relative, [string]$original.Hash)
    }
    $targets = @{}
    foreach ($file in $job.Package.Files) {
        $relative = [string]$file.Relative
        $fileName = [IO.Path]::GetFileName($relative)
        $mainSettings = [IO.Path]::GetFileNameWithoutExtension($owned.Main) + '.json'
        if ($relative -ine $owned.Main -and ($relative -imatch '(^|/)(userdata|config|settings|saves|savegames)/' -or
            $fileName -imatch '\.(cfg|ini|toml|yaml|yml|sav|save|savegame|defaults)$' -or $fileName -ieq $mainSettings -or
            $fileName -imatch '(^|\.)(config|settings)\.json$')) {
            throw 'A package repair cannot modify a user data file.'
        }
        if (!$owned.Members.ContainsKey($relative) -or $file.Hash -cne $owned.Members[$relative] -or
            !$originals.ContainsKey($relative) -or $originals[$relative] -ceq $file.Hash -or $targets.ContainsKey($relative)) {
            throw 'The staged file is outside the required package repair scope.'
        }
        $target = PackagePath $relative $locations.Active
        if ((Test-Path -LiteralPath (FileSystemPath $target) -PathType Container) -or
            (Test-Path -LiteralPath (FileSystemPath (PackagePath $relative $locations.Disabled)))) {
            throw 'A package repair target is occupied or disabled.'
        }
        $targets.Add($relative, $target)
    }
    foreach ($otherPath in @(Get-ChildItem -LiteralPath (FileSystemPath $ownership) -Filter '*.json' -File -ErrorAction Stop)) {
        if ((LogicalPath $otherPath.FullName) -ieq $receipt) { continue }
        $other = ReadRepairOwnership (LogicalPath $otherPath.FullName) $ownership
        if ($other.Plugin -ne $owned.Plugin) { continue }
        foreach ($relative in $targets.Keys) {
            if ($other.Members.ContainsKey($relative)) { throw 'A required repair target is also owned by another package.' }
        }
    }
    return @{ Originals=$originals; Targets=$targets }
}

function TestBatchPreflight {
    $mods = [IO.Path]::GetFullPath($batch.Mods)
    $disabled = Join-Path $root 'Disabled\Mods'
    $state = @{}
    function ReadState([string]$path) {
        if ($state.ContainsKey($path)) { return $state[$path] }
        if (Test-Path -LiteralPath (FileSystemPath $path) -PathType Leaf) { return (Digest $path) }
        return $null
    }
    function AssertNoFlatOwnership([string]$path) {
        if (!$path) { return }
        $file = [IO.Path]::GetFileName($path)
        $owner = Join-Path (Join-Path $root 'PackageInventory') ('flat-' + $file + '.json')
        if (Test-Path -LiteralPath (FileSystemPath $owner)) { throw 'Preflight: use a package-wide operation for this managed multi-file package.' }
    }
    function CheckStage([string]$path, [string]$hash, [string]$originalName) {
        RequireChild $path (Join-Path $root 'Staging')
        $size = (Get-Item -LiteralPath (FileSystemPath $path) -Force).Length
        $limit = switch ([IO.Path]::GetExtension($originalName).ToLowerInvariant()) {
            '.dll' { $packageSizePolicy.dllBytes; break }
            '.modcomponent' { $packageSizePolicy.archiveBytes; break }
            default { $packageSizePolicy.expandedBytes }
        }
        if ($size -le 0 -or $size -gt $limit) {
            throw "Preflight: staged package member '$originalName' exceeds the size policy (maximum $limit bytes)."
        }
        if ((Digest $path) -ne $hash) { throw 'Preflight: staged SHA-256 mismatch.' }
        return [long]$size
    }
    function CheckJob($job) {
        switch ($job.Kind) {
            'ActivationGroup' { foreach ($move in $job.Moves) { CheckMove $move }; return }
            { $_ -in 'ActivateFlatPackage','ActivateGeneratedPackage','ArchiveGeneratedPackage','ArchiveFlatPackage','RestoreFlatPackage' } {
                $owner = FlatOwnershipPath @{Package=@{Main=$job.Main}}
                if ($job.Kind -in @('ArchiveFlatPackage','ArchiveGeneratedPackage') -and (Test-Path -LiteralPath (FileSystemPath (FlatArchiveDirectory $job)))) {
                    throw 'Flat backup destination is occupied.'
                }
                if ($job.Kind -eq 'RestoreFlatPackage' -and ((Test-Path -LiteralPath (FileSystemPath $owner)) -or (ReadState $owner))) {
                    throw 'Flat package ownership is already present.'
                }
                foreach ($member in @(FlatActivationMembers $job $mods)) {
                    if ((ReadState $member.Source) -ne $member.Hash) { throw 'Package source changed.' }
                    if ($job.Kind -eq 'ActivateGeneratedPackage' -and $member.Source -eq $member.Destination) {
                        $other = if ($job.Enable -eq $true) { $disabled } else { $mods }
                        if (Test-Path -LiteralPath (FileSystemPath (PackagePath ([IO.Path]::GetFileName($member.Source)) $other))) {
                            throw 'Generated component has an occupied alternate location.'
                        }
                        continue
                    }
                    if ((ReadState $member.Destination) -or (Test-Path -LiteralPath (FileSystemPath $member.Destination))) {
                        throw 'Package destination is occupied.'
                    }
                    if ($job.Kind -eq 'RestoreFlatPackage') {
                        $other = if ($job.Disabled -eq $true) { $mods } else { $disabled }
                        if (Test-Path -LiteralPath (FileSystemPath (PackagePath $member.Relative $other))) {
                            throw 'The opposite activation location is occupied.'
                        }
                    }
                    if ($job.Kind -ne 'RestoreFlatPackage') { $state[$member.Source] = $null }
                    $state[$member.Destination] = $member.Hash
                }
                if ($job.Kind -eq 'ArchiveFlatPackage') { $state[$owner] = $null }
                return
            }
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
        if ($job.Kind -eq 'RepairPackage') {
            $repair = ReadPackageRepair $job $mods
            $total = 0L
            foreach ($file in $job.Package.Files) {
                $total += CheckStage $file.Staged $file.Hash $file.Relative
                if ($total -gt $packageSizePolicy.expandedBytes) { throw 'Preflight: repair exceeds the expanded package size limit.' }
                $target = $repair.Targets[$file.Relative]
                if ($state.ContainsKey($target) -or [string](ReadState $target) -cne $repair.Originals[$file.Relative]) {
                    throw 'Preflight: a package repair target changed after review.'
                }
                $state[$target] = $file.Hash
            }
            return
        }
        if ($job.Package -and $job.Kind -ne 'Uninstall') {
            $total = 0L
            foreach ($file in $job.Package.Files) { $total += CheckStage $file.Staged $file.Hash $file.Relative }
            if ($job.Package.Settings) {
                $total += CheckStage $job.Package.Settings.Staged $job.Package.Settings.Hash $job.Package.Settings.Relative
            }
            $maximum = if ($job.Package.SplitRelease -eq $true) { $packageSizePolicy.archiveBytes } else { $packageSizePolicy.expandedBytes }
            if ($total -gt $maximum) { throw 'Preflight: package members exceed the combined size limit.' }
        } elseif ($job.Staged) { [void](CheckStage $job.Staged $job.Hash ([IO.Path]::GetFileName($job.Destination))) }
        AssertInstallManifest $job
        if ($job.Kind -eq 'InstallFlatPackage') {
            if (!$job.Manifest -or (($job.Package.Main -imatch '\.modcomponent$') -and ($job.Package.Files.Count -ne 1 -or !$job.Manifest.Content)) -or
                (($job.Package.Main -imatch '\.dll$') -and ($job.Package.Files.Count -lt 2 -or $job.Manifest.Content)) -or
                $job.Package.Files.Count -gt 128 -or $job.Package.Settings -or
                $job.Package.Main -ieq 'TldModManager.dll' -or $job.Package.Main -inotmatch '\.(dll|modcomponent)$' -or
                @($job.Package.Files | Where-Object Relative -CEQ $job.Package.Main).Count -ne 1) {
                throw 'Preflight: malformed flat package.'
            }
            $owner = FlatOwnershipPath $job
            if ($job.RepairOwnerHash) {
                $originals = FlatRepairOriginals $job
                foreach ($file in $job.Package.Files) {
                    $target = PackagePath $file.Relative $mods
                    if (!$originals.ContainsKey($file.Relative) -or [string](ReadState $target) -cne $originals[$file.Relative] -or
                        (Test-Path -LiteralPath (FileSystemPath $target) -PathType Container) -or
                        (Test-Path -LiteralPath (FileSystemPath (PackagePath $file.Relative $disabled)))) {
                        throw 'Preflight: a package repair target changed or is occupied.'
                    }
                    $state[$target] = $file.Hash
                }
                return
            }
            if (ReadState $owner) { throw 'Preflight: flat package ownership already exists.' }
            if ((Test-Path -LiteralPath (FileSystemPath $owner)) -and !$state.ContainsKey($owner)) {
                throw 'Preflight: flat ownership destination is occupied.'
            }
            $state[$owner] = $job.Package.Main
            if ($job.Package.AdoptExistingPath) {
                $activePath = PackagePath $job.Package.Main $mods
                $disabledPath = PackagePath $job.Package.Main $disabled
                $target = $job.Package.AdoptExistingPath
                $other = if ($target -ieq $activePath) { $disabledPath } else { $activePath }
                if (!$job.Manifest.Content -or $job.Package.Files.Count -ne 1 -or
                    $target -ine $job.Destination -or $target -notin @($activePath,$disabledPath) -or
                    (ReadState $target) -cne $job.Hash -or (Test-Path -LiteralPath (FileSystemPath $other))) {
                    throw 'Preflight: the manual ModComponent or its destination changed.'
                }
                return
            }
            foreach ($file in $job.Package.Files) {
                $target = PackagePath $file.Relative $mods
                if ((ReadState $target) -or ((Test-Path -LiteralPath (FileSystemPath $target)) -and !$state.ContainsKey($target)) -or
                    (Test-Path -LiteralPath (FileSystemPath (PackagePath $file.Relative $disabled)))) {
                    throw 'Preflight: flat package destination is occupied.'
                }
                $state[$target] = $file.Hash
            }
            return
        }
        if ($job.Kind -eq 'Install') {
            if ($job.Package) {
                [void](CheckPackageInstallDestination $job $mods)
                if ($state.ContainsKey($job.Destination)) { throw 'Preflight: duplicate package install destination.' }
                $state[$job.Destination] = $job.Hash
                return
            }
            $locations = StandaloneRoots $mods $job.Manifest
            RequireChild $job.Destination $locations.Active
            AssertPluginInstallTarget $mods $job.Destination $job.Manifest
            if ($job.Manifest.Plugin -eq $true -and (Test-Path -LiteralPath (FileSystemPath (Join-Path $locations.Disabled ([IO.Path]::GetFileName($job.Destination)))))) {
                throw 'Preflight: disabled plugin destination is occupied.'
            }
            if ($job.Manifest.Plugin -eq $true) {
                $owner = PluginOwnershipPath $job.Manifest
                if ((ReadState $owner) -or (Test-Path -LiteralPath (FileSystemPath $owner))) { throw 'Plugin ownership destination is occupied.' }
                $state[$owner] = $job.Hash
            }
            if ((ReadState $job.Destination) -or
                ((Test-Path -LiteralPath (FileSystemPath $job.Destination)) -and !$state.ContainsKey($job.Destination))) {
                throw 'Preflight: install destination is occupied.'
            }
            $state[$job.Destination] = $job.Hash
            return
        }
        AssertNoFlatOwnership $job.Source
        $previous = $null
        if ($job.Package) {
            $folder = Split-Path -Parent $job.Source
            $previous = if ($job.Previous) { $job.Previous } else { $job.Package }
            $originalFolder = if ($state.ContainsKey($job.Source)) { $state[$job.Source + '|origin'] } else { $folder }
            if (!$originalFolder) { throw 'Preflight: package source missing.' }
            [void](CheckOwnedPackage $previous $originalFolder -AllowSettings -IncludeKnownModData:($job.Kind -eq 'Uninstall'))
        } else {
            $locations = StandaloneRoots $mods $job.OriginalManifest $job.Source $job.Original
            RequireChild $job.Source $(if ((Split-Path -Parent $job.Source) -eq $locations.Active) { $locations.Active } else { $locations.Disabled })
        }
        if ((ReadState $job.Source) -ne $job.Original) { throw 'Preflight: installed SHA-256 mismatch.' }
        $actualSource = if ($state.ContainsKey($job.Source + '|origin')) { $state[$job.Source + '|origin'] } else { $job.Source }
        if ($job.Package -and $state.ContainsKey($job.Source + '|origin')) {
            $actualSource = PackagePath $previous.Main $actualSource
        }
        AssertOriginalManifest $job.OriginalManifest $previous $actualSource $job.Original
        if ($job.Kind -eq 'Uninstall' -and $job.OriginalManifest.Plugin -eq $true) {
            $state[(PluginOwnershipPath $job.OriginalManifest)] = $null
        }
        if ($job.Kind -ne 'Uninstall') {
            if ($job.Package) { $locations = StandaloneRoots $mods $null }
            if ($job.Staged -and ($job.Manifest.Plugin -eq $true) -ne ($job.OriginalManifest.Plugin -eq $true)) {
                throw 'A standalone replacement cannot change the plugin role.'
            }
            RequireChild $job.Destination $(if ((Split-Path -Parent $job.Destination) -eq $locations.Active) { $locations.Active } else { $locations.Disabled })
            if ($job.OriginalManifest.Plugin -eq $true -and [IO.Path]::GetFileName($job.Source) -ne [IO.Path]::GetFileName($job.Destination)) {
                throw 'A plugin replacement cannot change its installed filename.'
            }
            if ($job.Destination -ne $job.Source -and (ReadState $job.Destination)) { throw 'Preflight: destination occupied.' }
            $state[$job.Destination] = $job.Hash
        }
        if ($job.Kind -eq 'ReplacePackage') {
            $state[$job.Source] = $job.Hash
        } elseif ($job.Destination -ne $job.Source) { $state[$job.Source] = $null }
    }
    function CheckMove($move) {
        AssertNoFlatOwnership $move.Source
        $locations = StandaloneRoots $mods $move.OriginalManifest $move.Source $move.Original
        $from = Split-Path -Parent $move.Source
        $to = if ($from -eq $locations.Active) { $locations.Disabled } else { $locations.Active }
        RequireChild $move.Source $(if ($from -eq $locations.Active) { $locations.Active } else { $locations.Disabled })
        RequireChild $move.Destination $to
        $source = $move.Source
        $destination = $move.Destination
        if ($move.Package) {
            [void](CheckOwnedPackage $move.Package $source -AllowSettings)
            $source = PackagePath $move.Package.Main $source
            $destination = PackagePath $move.Package.Main $destination
            $state[$destination + '|origin'] = $move.Source
        }
        if ((ReadState $source) -ne $move.Original -or (Test-Path -LiteralPath (FileSystemPath $move.Destination)) -or (ReadState $destination)) {
            throw 'Preflight: activation source or destination changed.'
        }
        AssertOriginalManifest $move.OriginalManifest $move.Package $source $move.Original
        if (!$move.Package) { $state[$destination + '|origin'] = $source }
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
    if ($parent -in @((Join-Path (Split-Path -Parent $mods) 'Plugins'),(Join-Path $root 'Disabled\Plugins'))) {
        $pluginLocations = StandaloneRoots $mods @{Plugin=$true}
        if ([IO.Path]::GetFileName($path) -inotmatch '\.dll$' -or [IO.Path]::GetFileName($path) -ieq 'TldModManager.dll') {
            throw 'Invalid recovery plugin file.'
        }
        RequireChild $path $parent
        return
    }
    $disabled = Join-Path $root 'Disabled\Mods'
    $ownership = Join-Path $root 'PackageInventory'
    $store = Join-Path $root 'PackageStore'
    $flatBackup = Join-Path $root 'FlatBackups'
    $backupPrefix = $flatBackup.TrimEnd('\') + '\'
    if ($path.StartsWith($backupPrefix,[StringComparison]::OrdinalIgnoreCase)) {
        RequireChild $flatBackup $root
        $parts = $path.Substring($backupPrefix.Length).Split('\',2)
        if ($parts.Count -ne 2 -or $parts[0] -cnotmatch '^[a-f0-9]{32}$') { throw 'Invalid flat backup path.' }
        $backup = Join-Path $flatBackup $parts[0]
        RequireChild $backup $flatBackup
        if ((PackagePath ($parts[1].Replace('\','/')) $backup) -ne $path) { throw 'Invalid backup member path.' }
        return
    }
    if ($parent -eq $store) {
        RequireChild $store $root
        if ([IO.Path]::GetFileName($path) -cnotmatch '^[A-F0-9]{64}-[A-F0-9]{64}\.json$') { throw 'Invalid package manifest path.' }
        RequireChild $path $store
        return
    }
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

function GetPublishedReleaseTag($job) {
    $tags = @($job.PublishedTag, $job.Manifest.PublishedTag, $job.Package.PublishedTag | Where-Object { $_ } |
        Sort-Object -Unique -CaseSensitive)
    if ($tags.Count -gt 1 -or ($tags.Count -eq 1 -and
        ($tags[0] -isnot [string] -or $tags[0].Length -gt 200 -or $tags[0] -match '[\x00-\x20\x7f]'))) {
        throw 'The transaction and package manifest identify different or invalid release tags.'
    }
    if ($tags.Count -eq 1) { return $tags[0] }
}

function SourceReceiptLines($job) {
    $job.Repository
    if ($job.ReleaseAsset) {
        $job.ReleaseAsset; [string]$job.TagPrefix; [string]$job.Prereleases; [string]$job.AliasTag
        $tag = GetPublishedReleaseTag $job
        if ($tag) {
            $tag
            $releaseHash = if ($job.Package) { $job.Package.ArchiveHash } else { $job.Hash }
            if ($releaseHash -cmatch '^[A-F0-9]{64}$' -and $job.Manifest) {
                $releaseHash
                $job.Manifest.PackageId
            }
        }
    }
}

function ReadSourceReceipt([string]$path) {
    RequireChild $path (Join-Path $root 'InstallSources')
    if ((Get-Item -LiteralPath (FileSystemPath $path)).Length -gt 4096) { throw 'Publisher receipt is too large.' }
    [IO.File]::ReadAllLines((FileSystemPath $path))
}

function AssertEquivalentSourceReceipt([string[]]$existing, $job) {
    $planned = @(SourceReceiptLines $job)
    # A legacy repository-only receipt can only match a repository-only plan.
    if ($existing.Count -eq 4) { $existing += '' }
    $conflict = "A different publisher receipt already exists for $($job.ReleaseAsset)."
    if ($existing[0] -ine $planned[0]) { throw $conflict }
    if ($planned.Count -eq 1 -and $existing.Count -eq 1) { return }
    if ($planned.Count -notin @(5,6,8) -or $existing.Count -notin @(5,6,8) -or $existing[1] -cne $planned[1]) { throw $conflict }
    $oldTag = [string]$existing[5]
    $newTag = [string]$planned[5]
    $oldReleaseHash = [string]$existing[6]
    $newReleaseHash = [string]$planned[6]
    if ($existing.Count -eq 8 -and (!$oldTag -or $oldReleaseHash -cnotmatch '^[A-F0-9]{64}$' -or
        $oldReleaseHash -cne $newReleaseHash -or $existing[7] -cnotmatch '^[A-F0-9]{64}$' -or
        $existing[7] -cne $planned[7])) { throw $conflict }
    if ($oldTag -and $newTag -and $oldTag -cne $newTag) { throw $conflict }
    if (!$oldTag -and $existing[4] -and $newTag -and $existing[4] -cne $newTag) { throw $conflict }

    # For a legacy single DLL, the receipt filename already binds the identical payload hash.
    # Archive receipts also need the release hash because distinct archives may contain the same DLL.
    $samePayload = if ($job.Package) { $oldReleaseHash -and $oldReleaseHash -ceq $newReleaseHash }
        else { $newReleaseHash -and $job.ReleaseAsset -imatch '\.dll$' }
    $oldSelectorMatches = $oldTag -or ($existing[4] -and $existing[4] -ceq $newTag) -or
        (!$existing[4] -and $newTag.StartsWith([string]$existing[2], [StringComparison]::OrdinalIgnoreCase))
    $aliasMatches = $existing[4] -ceq $planned[4] -or (!$planned[4] -and $existing[4] -ceq $newTag) -or
        (!$existing[4] -and $planned[4] -ceq $oldTag -and (!$newTag -or $newTag -ceq $oldTag))
    $exactRelease = $newTag -and $newTag -ine 'latest' -and $samePayload -and $oldSelectorMatches
    if ($exactRelease -and $aliasMatches) { return }

    # Keep the original selector checks when there is no exact, verified release match.
    if ($existing[2] -cne $planned[2] -or $existing[3] -cne $planned[3]) { throw $conflict }
    if ($aliasMatches) { return }
    if ($existing[4] -and !$planned[4] -and !$newTag) {
        $failure = [IO.IOException]::new($conflict + ' The transaction needs verified release metadata.')
        $failure.Data['NeedsReleaseEvidence'] = $true
        throw $failure
    }
    throw $conflict
}

function GetRecoveryStates($leaves) {
    $mods = [IO.Path]::GetFullPath($batch.Mods)
    $disabled = Join-Path $root 'Disabled\Mods'
    $states = @{}
    function GetState([string]$path) {
        $path = [IO.Path]::GetFullPath($path)
        RequireRecoveryPath $path $mods
        if (!$states.ContainsKey($path)) {
            $hash = if (Test-Path -LiteralPath (FileSystemPath $path)) { Digest $path } else { '' }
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
    function PlanPackageManifest($manifest) {
        if (!$manifest) { return }
        $record = GetState (PackageManifestPath $manifest)
        SetReceipt $record (PackageManifestBytes $manifest) -RejectConflict
    }
    function PackageMembers($package, [string]$directory, [switch]$IncludeKnownModData) {
        foreach ($file in $package.Files) { GetState (PackagePath $file.Relative $directory) }
        foreach ($relative in @(PackageUserDataNames $package -IncludeKnownModData:$IncludeKnownModData)) {
            if (!($package.Files | Where-Object Relative -eq $relative)) { GetState (PackagePath $relative $directory) }
        }
    }
    function Ownership($package) {
        GetState (PackagePath ($package.Folder + '.json') (Join-Path $root 'PackageInventory'))
    }
    function AddPackage($job, [string]$settingsHash) {
        if ($job.Package.ExistingDirectory) {
            $preserved = CheckPackageInstallDestination $job $mods
            if ($preserved -and (GetState $preserved).Before -cne $job.Package.ExistingDirectory.SettingsHash) {
                throw 'The existing package settings changed before the recovery snapshot.'
            }
            if ($preserved) { $settingsHash = $job.Package.ExistingDirectory.SettingsHash }
        }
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
                PlanPackageManifest $move.OriginalManifest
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
                foreach ($member in @(PackageMembers $job.Package (Split-Path -Parent $job.Source) -IncludeKnownModData)) {
                    SetState $member ''
                }
                SetState (Ownership $job.Package) ''
            } else { SetState (GetState $job.Source) '' }
        } elseif ($job.Kind -eq 'ArchiveGeneratedPackage') {
            $archived = GetState (PackagePath 'ownership.json' (FlatArchiveDirectory $job))
            SetReceipt $archived (PackageManifestBytes $job.Manifest) -RejectConflict
            foreach ($file in @(FlatActivationMembers $job $mods)) {
                SetState (GetState $file.Source) ''
                SetState (GetState $file.Destination) $file.Hash
            }
        } elseif ($job.Kind -eq 'ActivateGeneratedPackage') {
            foreach ($file in @(FlatActivationMembers $job $mods)) {
                if ($file.Source -ne $file.Destination) {
                    SetState (GetState $file.Source) ''
                    SetState (GetState $file.Destination) $file.Hash
                } else { [void](GetState $file.Source) }
            }
        } elseif ($job.Kind -in @('ActivateFlatPackage','ArchiveFlatPackage','RestoreFlatPackage')) {
            $owner = GetState (FlatOwnershipPath @{Package=@{Main=$job.Main}})
            if ($job.Kind -ne 'ActivateFlatPackage') {
                $archived = GetState (PackagePath 'ownership.json' (FlatArchiveDirectory $job))
                if ($job.Kind -eq 'ArchiveFlatPackage') {
                    SetState $archived $job.OwnerHash
                    SetState $owner ''
                } else { SetState $owner $job.OwnerHash }
            }
            foreach ($file in @(FlatActivationMembers $job $mods)) {
                $original = GetState $file.Source
                if ($job.Kind -ne 'RestoreFlatPackage') { SetState $original '' }
                SetState (GetState $file.Destination) $file.Hash
            }
        } elseif ($job.Kind -eq 'RepairPackage') {
            $repair = ReadPackageRepair $job $mods
            foreach ($file in $job.Package.Files) {
                $entry = GetState ($repair.Targets[$file.Relative])
                if ($entry.Before -cne $repair.Originals[$file.Relative]) { throw 'A repair target changed before the recovery snapshot.' }
                SetState $entry $file.Hash
            }
        } elseif ($job.Kind -eq 'InstallFlatPackage') {
            if (!$job.RepairOwnerHash) {
                SetReceipt (GetState (FlatOwnershipPath $job)) (PackageManifestBytes $job.Manifest) -RejectConflict
            }
            foreach ($file in $job.Package.Files) {
                $target = if ($job.Package.AdoptExistingPath) { $job.Package.AdoptExistingPath }
                    else { PackagePath $file.Relative $mods }
                SetState (GetState $target) $file.Hash
            }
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
        } elseif ($job.Staged) {
            if ($job.Source -ne $job.Destination) { SetState (GetState $job.Source) '' }
            SetState (GetState $job.Destination) $job.Hash
        } else { return }
        if ($job.Repository -match '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') {
            if ($job.Hash -cnotmatch '^[A-F0-9]{64}$') { throw 'Invalid install digest.' }
            $receipt = GetState (Join-Path (Join-Path $root 'InstallSources') ($job.Hash + '.txt'))
            if ($receipt.Before) {
                AssertEquivalentSourceReceipt (ReadSourceReceipt $receipt.Path) $job
            } elseif ($receipt.SourceLines) {
                AssertEquivalentSourceReceipt $receipt.SourceLines $job
            } else {
                $lines = @(SourceReceiptLines $job)
                SetReceipt $receipt (RecoveryTextBytes ($lines -join [Environment]::NewLine)) -RejectConflict
                $receipt.SourceLines = $lines
            }
        }
        PlanPackageManifest $job.OriginalManifest
        PlanPackageManifest $job.Manifest
        if ($job.Kind -eq 'Uninstall' -and $job.OriginalManifest.Plugin -eq $true) {
            SetState (GetState (PluginOwnershipPath $job.OriginalManifest)) ''
        } elseif (HasStandaloneOwnership $job.Manifest) {
            SetReceipt (GetState (PluginOwnershipPath $job.Manifest)) (PackageManifestBytes $job.Manifest)
        }
    }
    return $states.Values
}

function SaveRecoveryManifest {
    if ($id -cnotmatch '^[0-9a-f]{32}$') { return }
    $leaves = @(GetRecoveryLeaves $batch.Operations)
    $first = $batch.Operations[0]
    $migration = $first.OriginalManifest -or @($first.Moves | Where-Object OriginalManifest).Count -gt 0
    if ($leaves.Count -lt 2 -and !$first.Package -and !$first.Manifest -and !$migration -and
        $batch.Operations[0].Kind -notin @('InstallGroup','UninstallGroup','ActivateFlatPackage','ActivateGeneratedPackage','ArchiveGeneratedPackage','ArchiveFlatPackage','RestoreFlatPackage')) { return }
    $states = @(GetRecoveryStates $leaves)
    if (!$states.Count) { return }
    RequireChild $recoveryDirectory $root
    New-Item -ItemType Directory -Path (FileSystemPath $recoveryDirectory) | Out-Null
    function SaveCopy([string]$source, [string]$hash) {
        if (!$hash) { return }
        $target = Join-Path $recoveryDirectory ($hash + '.payload')
        if (!(Test-Path -LiteralPath (FileSystemPath $target))) {
            CopyDurable $source $target
            if ((Digest $target) -ne $hash) { throw 'Recovery snapshot hash mismatch.' }
        }
    }
    foreach ($state in $states) {
        SaveCopy $state.Path $state.Before
        if ($state.Payload) {
            $file = Join-Path $recoveryDirectory ($state.PayloadHash + '.payload')
            if (!(Test-Path -LiteralPath (FileSystemPath $file))) {
                $output = [IO.File]::Open((FileSystemPath $file),'CreateNew','Write','None')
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
    $stream = [IO.File]::Open((FileSystemPath $draft), 'CreateNew', 'Write', 'None')
    try { $stream.Write($bytes,0,$bytes.Length); $stream.Flush($true) } finally { $stream.Dispose() }
    [IO.File]::Move((FileSystemPath $draft),(FileSystemPath $recoveryManifest))
    Record 'RecoverySnapshotVerified' $Plan $recoveryManifest (Digest $recoveryManifest)
}

function Invoke-MixedRecovery([string]$action) {
    RequireChild $recoveryDirectory $root
    RequireChild $recoveryManifest $recoveryDirectory
    $manifest = Get-Content -LiteralPath (FileSystemPath $recoveryManifest) -Raw | ConvertFrom-Json
    if ($manifest.PlanHash -ne (Digest $Plan)) { throw 'Recovery plan changed.' }
    $snapshotHash = Digest $recoveryManifest
    $sealed = Get-Content -LiteralPath (FileSystemPath $journal) | ForEach-Object {
        try { ConvertFrom-Json $_ -ErrorAction Stop } catch {}
    } | Where-Object { $_.Phase -eq 'RecoverySnapshotVerified' -and $_.Hash -eq $snapshotHash } | Select-Object -First 1
    if (!$sealed) { throw 'Recovery snapshot has no verified journal record.' }
    $mods = [IO.Path]::GetFullPath($batch.Mods)
    $preservedDirectories = @{}
    foreach ($job in @(GetRecoveryLeaves $batch.Operations | Where-Object { $_.Package.ExistingDirectory })) {
        RequireChild $job.Destination $mods
        if (!(Test-Path -LiteralPath (FileSystemPath $job.Destination) -PathType Container)) {
            throw 'The pre-existing package folder changed after the transaction began.'
        }
        [void](ExistingPackageSettings $job)
        $preservedDirectories[$job.Destination] = $true
    }
    $repairTargets = @{}
    foreach ($job in @(GetRecoveryLeaves $batch.Operations | Where-Object Kind -EQ 'RepairPackage')) {
        $repair = ReadPackageRepair $job $mods
        foreach ($target in $repair.Targets.Values) { $repairTargets[$target] = $true }
    }
    $disabled = Join-Path $root 'Disabled\Mods'
    $changes = @()
    $knownPaths = @{}
    $packageDirectories = @{}
    foreach ($file in $manifest.Files) {
        RequireRecoveryPath $file.Path $mods
        $knownPaths[$file.Path] = $true
        # Repair snapshots cover the changed files only. Recovery never replaces their directory.
        if ($repairTargets.ContainsKey($file.Path)) { continue }
        foreach ($base in @($mods,$disabled)) {
            $prefix = $base.TrimEnd('\') + '\'
            if (!$file.Path.StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase)) { continue }
            $relative = $file.Path.Substring($prefix.Length).Split('\')
            if ($relative.Length -gt 1) { $packageDirectories[(Join-Path $base $relative[0])] = $true }
        }
    }
    $inspectedDirectories = [Collections.Generic.List[string]]::new()
    function InspectPackageDirectory([string]$directory) {
        if (!(Test-Path -LiteralPath (FileSystemPath $directory))) { return }
        $item = Get-Item -LiteralPath (FileSystemPath $directory) -Force
        if (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe recovery package directory.' }
        foreach ($child in Get-ChildItem -LiteralPath (FileSystemPath $directory) -Force) {
            if ($child.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked recovery package entries are unsupported.' }
            if ($child.PSIsContainer) { InspectPackageDirectory (LogicalPath $child.FullName) }
            elseif (!$knownPaths.ContainsKey((LogicalPath $child.FullName))) { throw "Unowned recovery package content: $((LogicalPath $child.FullName))" }
        }
        $inspectedDirectories.Add($directory)
    }
    foreach ($directory in $packageDirectories.Keys) { InspectPackageDirectory $directory }
    foreach ($file in $manifest.Files) {
        RequireRecoveryPath $file.Path $mods
        $actual = if (Test-Path -LiteralPath (FileSystemPath $file.Path)) { Digest $file.Path } else { '' }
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
            New-Item -ItemType Directory -Force -Path (FileSystemPath $parent) | Out-Null
            $temporary = Join-Path $recoveryDirectory ([Guid]::NewGuid().ToString('N') + '.recovery-stage')
            CopyDurable (Join-Path $recoveryDirectory ($change.Wanted + '.payload')) $temporary
            if ((Digest $temporary) -ne $change.Wanted) { throw 'Recovery staging hash mismatch.' }
            Record 'RecoveryPublishStarted' $temporary $path $change.Wanted
            AssertGameStopped
            [IO.File]::Move((FileSystemPath $temporary),(FileSystemPath $path))
            if ((Digest $path) -ne $change.Wanted) { throw 'Recovered file hash mismatch.' }
        }
        Record 'RecoveryPathVerified' $path '' $change.Wanted
    }
    foreach ($file in $manifest.Files) {
        $wanted = if ($action -eq 'Rollback') { $file.Before } else { $file.After }
        $actual = if (Test-Path -LiteralPath (FileSystemPath $file.Path)) { Digest $file.Path } else { '' }
        if ($actual -ne $wanted) { throw "Final recovery state changed: $($file.Path)" }
    }
    foreach ($directory in $inspectedDirectories) {
        if (!$preservedDirectories.ContainsKey($directory) -and (Test-Path -LiteralPath (FileSystemPath $directory) -PathType Container) -and
            !(Get-ChildItem -LiteralPath (FileSystemPath $directory) -Force | Select-Object -First 1)) {
            AssertGameStopped
            [IO.Directory]::Delete((FileSystemPath $directory), $false)
        }
    }
    Record ('MixedRecoveryVerified:' + $action)
    Remove-Item -LiteralPath (FileSystemPath $Plan)
}

function AssertRecoveryPlan {
    RequireChild $Plan $root
    RequireChild $journal $root
    RequireChild $recoveryDirectory $root
    $game = Split-Path -Parent (Split-Path -Parent $root)
    if ($id -cnotmatch '^[0-9a-f]{32}$' -or $batch.Id -cne $id -or
        $root -ine (Join-Path $game 'UserData\TldModManager') -or
        [IO.Path]::GetFullPath($batch.Mods) -ine (Join-Path $game 'Mods') -or
        !$batch.Operations.Count) { throw 'Invalid transaction plan or game root.' }
}

function ReadTransactionReport([switch]$CancellationOnly) {
    $result = [ordered]@{ Status='RecoveryRequired'; CanRetry=$false; CanCancel=$false; CanRecover=$false; NeedsReleaseEvidence=$false; Detail='' }
    try {
        AssertRecoveryPlan
        if (!(Test-Path -LiteralPath (FileSystemPath $journal) -PathType Leaf)) { throw 'The transaction journal is missing.' }
        if ((Get-Item -LiteralPath (FileSystemPath $journal)).Length -gt 16MB) { throw 'The transaction journal exceeds the inspection limit.' }
        $events = @(Get-Content -LiteralPath (FileSystemPath $journal) | ForEach-Object {
            $event = ConvertFrom-Json -InputObject $_ -ErrorAction Stop
            if ($event.Phase -isnot [string] -or !$event.Phase) { throw 'The transaction journal contains an invalid phase.' }
            $event
        })
        if (!$events.Count) { throw 'The transaction journal is empty.' }
        $phases = @(FileOperationPhases @($events | ForEach-Object Phase))
        if (!$phases.Count) { throw 'The journal does not establish a safe transaction state.' }
        if ($phases[-1] -in @('FilesVerified','RecoveryVerified:Complete','MixedRecoveryVerified:Complete',
            'RecoveryVerified:Rollback','MixedRecoveryVerified:Rollback')) {
            $result.Status = 'Completed'
            $result.Detail = if ($phases[-1].EndsWith(':Rollback')) { 'Rollback finished and the final file state was verified.' }
                else { 'The helper recorded successful file verification.' }
            return $result
        }
        if (TestPreflightOnly $phases) {
            if (Test-Path -LiteralPath (FileSystemPath $recoveryDirectory)) { throw 'A recovery directory already exists. The plan requires manual review.' }
            $result.Status = 'PreflightFailed'
            # Archiving a plan that never began does not require the invalid package to pass preflight.
            $result.CanCancel = $true
            if ($CancellationOnly) { return $result }
            TestBatchPreflight
            [void](GetRecoveryStates @(GetRecoveryLeaves $batch.Operations))
            $result.CanRetry = $true
            $result.Detail = 'The current destinations, staging files and receipts passed validation.'
            return $result
        }
        if ($phases -contains 'BatchStarted' -or @($phases | Where-Object { $_ -match '^(Mixed)?RecoveryStarted:' }).Count) {
            if (Test-Path -LiteralPath (FileSystemPath $recoveryManifest) -PathType Leaf) {
                [void](Invoke-MixedRecovery 'Inspect')
            } else {
                $activation = @(Invoke-ActivationRecovery 'Inspect')
                if (!$activation.Count -or @($activation | Where-Object { $_.SourcePresent -eq $_.DestinationPresent }).Count) {
                    throw 'Activation paths have missing or duplicate files.'
                }
            }
            $result.Status = 'InterruptedOperation'
            $result.CanRecover = $true
            return $result
        }
        throw 'The journal does not establish a safe transaction state.'
    } catch {
        $result.NeedsReleaseEvidence = $result.Status -eq 'PreflightFailed' -and $_.Exception.Data['NeedsReleaseEvidence'] -eq $true
        $result.Detail = $_.Exception.Message
        return $result
    }
}

function PrepareRetryReleaseMetadata([string]$evidencePath) {
    $status = ReadTransactionReport
    if ($status.Status -ne 'PreflightFailed' -or !$status.NeedsReleaseEvidence) { return $status }
    if (!$evidencePath -or (Get-Item -LiteralPath (FileSystemPath $evidencePath)).Length -gt 256KB) { throw 'Invalid release evidence file.' }
    $evidence = Get-Content -LiteralPath (FileSystemPath $evidencePath) -Raw | ConvertFrom-Json
    $originalHash = Digest $Plan
    if ($evidence.PlanHash -cne $originalHash -or !$evidence.Releases -or $evidence.Releases.Count -gt 128) {
        throw 'Release evidence does not match the pending transaction.'
    }
    $changed = 0
    foreach ($job in @(GetRecoveryLeaves $batch.Operations)) {
        if (!$job.Repository -or !$job.ReleaseAsset -or !$job.Manifest -or $job.AliasTag -or (GetPublishedReleaseTag $job)) { continue }
        $hash = if ($job.ReleaseAsset -imatch '\.(zip|rar|7z)$') { $job.Package.ArchiveHash } else { $job.Hash }
        if ($hash -cnotmatch '^[A-F0-9]{64}$') { continue }
        $receipt = Join-Path (Join-Path $root 'InstallSources') ($job.Hash + '.txt')
        if (!(Test-Path -LiteralPath (FileSystemPath $receipt) -PathType Leaf)) { continue }
        try { AssertEquivalentSourceReceipt (ReadSourceReceipt $receipt) $job; continue }
        catch { if (!$_.Exception.Data['NeedsReleaseEvidence']) { throw } }
        $matches = @($evidence.Releases | Where-Object {
            $_.Repository -ieq $job.Repository -and $_.Asset -ceq $job.ReleaseAsset -and $_.Hash -ceq $hash -and
            $_.Version -ceq $job.Manifest.Version -and $_.Prerelease -eq ($job.Prereleases -eq $true)
        })
        if ($matches.Count -ne 1 -or !$matches[0].Tag) { continue }
        $job | Add-Member -NotePropertyName PublishedTag -NotePropertyValue $matches[0].Tag -Force
        $job.Manifest | Add-Member -NotePropertyName PublishedTag -NotePropertyValue $matches[0].Tag -Force
        AssertEquivalentSourceReceipt (ReadSourceReceipt $receipt) $job
        $changed++
    }
    if (!$changed) { return $status }
    TestBatchPreflight
    [void](GetRecoveryStates @(GetRecoveryLeaves $batch.Operations))
    if ((Digest $Plan) -cne $originalHash) { throw 'The pending transaction changed during preparation.' }
    $draft = Join-Path $root ($id + '.' + [Guid]::NewGuid().ToString('N') + '.draft')
    $backup = Join-Path $root ($id + '.before-release-metadata.' + [Guid]::NewGuid().ToString('N') + '.bak')
    RequireChild $draft $root
    RequireChild $backup $root
    try {
        $bytes = RecoveryTextBytes (ConvertTo-Json -InputObject $batch -Depth 40)
        $file = [IO.File]::Open((FileSystemPath $draft),'CreateNew','Write','None')
        try { $file.Write($bytes,0,$bytes.Length); $file.Flush($true) } finally { $file.Dispose() }
        [IO.File]::Replace((FileSystemPath $draft), (FileSystemPath $Plan), (FileSystemPath $backup))
        if ((Digest $backup) -cne $originalHash) { throw 'The original transaction backup failed verification.' }
        Record 'ReleaseMetadataPrepared' $backup $Plan (Digest $Plan) ('Original SHA-256 ' + $originalHash)
        return (ReadTransactionReport)
    } finally {
        if (Test-Path -LiteralPath (FileSystemPath $draft)) { Remove-Item -LiteralPath (FileSystemPath $draft) }
    }
}

if ($Mode -eq 'InspectTransaction') {
    ConvertTo-Json -Compress -InputObject (ReadTransactionReport)
    exit 0
}

if ($Mode -eq 'Inspect') {
    if (Test-Path -LiteralPath (FileSystemPath $recoveryManifest)) { Invoke-MixedRecovery $Mode }
    else { Invoke-ActivationRecovery $Mode }
    exit 0
}
try {
    $lock = [IO.File]::Open((FileSystemPath (Join-Path $root 'transaction.lock')), 'OpenOrCreate', 'ReadWrite', 'None')
} catch {
    Write-Error 'Another Mod Manager transaction holds the file-operation lock.'
    exit 1
}
try {
if ($Mode -eq 'PrepareRetry') {
    ConvertTo-Json -Compress -InputObject (PrepareRetryReleaseMetadata $ReleaseEvidence)
    exit 0
}
if ($Mode -in @('Retry','Cancel')) {
    AssertGameStopped
    $report = ReadTransactionReport -CancellationOnly:($Mode -eq 'Cancel')
    if ($Mode -eq 'Cancel') {
        if (!$report.CanCancel) { throw "This transaction cannot be cancelled safely. $($report.Detail)" }
        $archive = Join-Path $root ($id + '.cancelled.json')
        RequireChild $archive $root
        [IO.File]::Move((FileSystemPath $Plan), (FileSystemPath $archive))
        Record 'Cancelled' $Plan $archive
        Log "Cancelled transaction $id before applying files. Staging and backups were retained."
        exit 0
    }
    if (!$report.CanRetry) { throw "This transaction cannot be retried safely. $($report.Detail)" }
}
if ($Mode -in @('Complete','Rollback')) {
    if (Test-Path -LiteralPath (FileSystemPath $recoveryManifest)) { Invoke-MixedRecovery $Mode }
    else { Invoke-ActivationRecovery $Mode }
    exit 0
}
    $game = Get-Process -Id $batch.GamePid -ErrorAction SilentlyContinue
    if ($game -and $game.StartTime -and $game.StartTime.ToUniversalTime().Ticks.ToString() -eq $batch.Started) {
        if (-not $game.WaitForExit(120000)) { throw 'Timed out waiting for the game to exit.' }
    }
    if (Get-Process tld -ErrorAction SilentlyContinue) { throw 'The game is still running.' }
try { TestBatchPreflight }
catch {
    Record 'PreflightFailed' -Detail $_.Exception.Message
    Log "Preflight failed: $_"
    if ($batch.Restart -and !(Test-Path -LiteralPath (FileSystemPath $recoveryDirectory))) { RequestSteamRestart }
    exit 1
}
try { SaveRecoveryManifest }
catch { Record 'PreflightFailed' -Detail $_.Exception.Message; Log "Preflight failed: $_"; exit 1 }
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
    if ($job.Kind -in @('ArchiveFlatPackage','ArchiveGeneratedPackage','RestoreFlatPackage')) {
        $archive = FlatArchiveDirectory $job
        $receipt = FlatOwnershipPath @{Package=@{Main=$job.Main}}
        $archived = PackagePath 'ownership.json' $archive
        $uninstall = $job.Kind -ne 'RestoreFlatPackage'
        $generated = $job.Kind -eq 'ArchiveGeneratedPackage'
        $members = @(FlatActivationMembers $job $batch.Mods)
        if (!$generated) {
            $members += if ($uninstall) { @{Source=$receipt; Destination=$archived; Hash=$job.OwnerHash} }
                else { @{Source=$archived; Destination=$receipt; Hash=$job.OwnerHash} }
        }
        foreach ($member in $members) {
            if ((Digest $member.Source) -ne $member.Hash) { throw 'Flat package source SHA-256 changed.' }
            New-Item -ItemType Directory -Force -Path (FileSystemPath (Split-Path -Parent $member.Destination)) | Out-Null
            $temporary = $member.Destination + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
            try {
                CopyDurable $member.Source $temporary
                if ((Digest $temporary) -ne $member.Hash) { throw 'Flat package copy verification failed.' }
                Record 'FlatArchivePublishStarted' $temporary $member.Destination $member.Hash
                AssertGameStopped
                [IO.File]::Move((FileSystemPath $temporary),(FileSystemPath $member.Destination))
                if ((Digest $member.Destination) -ne $member.Hash) { throw 'Flat package destination SHA-256 mismatch.' }
                Record 'FlatArchiveCopyVerified' $member.Source $member.Destination $member.Hash
            } finally {
                if (Test-Path -LiteralPath (FileSystemPath $temporary)) { Remove-Item -LiteralPath (FileSystemPath $temporary) }
            }
        }
        if ($generated) {
            $manifest = Get-Content -LiteralPath (FileSystemPath $recoveryManifest) -Raw | ConvertFrom-Json
            $saved = @($manifest.Files | Where-Object Path -EQ $archived)
            if ($saved.Count -ne 1 -or $saved[0].After -cnotmatch '^[A-F0-9]{64}$') { throw 'Generated backup ownership snapshot is invalid.' }
            $payload = Join-Path $recoveryDirectory ($saved[0].After + '.payload')
            $temporary = $archived + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
            try {
                CopyDurable $payload $temporary
                if ((Digest $temporary) -ne $saved[0].After) { throw 'Generated backup ownership verification failed.' }
                AssertGameStopped
                [IO.File]::Move((FileSystemPath $temporary),(FileSystemPath $archived))
            } finally {
                if (Test-Path -LiteralPath (FileSystemPath $temporary)) { Remove-Item -LiteralPath (FileSystemPath $temporary) }
            }
            if ((Digest $archived) -ne $saved[0].After) { throw 'Generated backup ownership verification failed.' }
            Record 'FlatArchiveReceiptVerified' '' $archived $saved[0].After
        }
        if ($uninstall) {
            foreach ($member in $members) {
                if ((Digest $member.Destination) -ne $member.Hash) { throw 'Flat backup changed before original capture.' }
                $capture = Join-Path $recoveryDirectory ([Guid]::NewGuid().ToString('N') + '.original')
                CaptureSource $member.Source $capture $member.Hash
            }
        }
        Record ("OperationVerified:" + $job.Kind)
        continue
    }
    if ($job.Kind -in @('ActivateFlatPackage','ActivateGeneratedPackage')) {
        foreach ($member in @(FlatActivationMembers $job $batch.Mods)) {
            if ($member.Source -eq $member.Destination) {
                if ((Digest $member.Source) -ne $member.Hash) { throw 'An existing package member changed.' }
                continue
            }
            if ((Digest $member.Source) -ne $member.Hash) { throw 'Flat activation source SHA-256 changed.' }
            New-Item -ItemType Directory -Force -Path (FileSystemPath (Split-Path -Parent $member.Destination)) | Out-Null
            Record 'FlatActivationStarted' $member.Source $member.Destination $member.Hash
            AssertGameStopped
            [IO.File]::Move((FileSystemPath $member.Source),(FileSystemPath $member.Destination))
            if ((Digest $member.Destination) -ne $member.Hash) { throw 'Flat activation destination SHA-256 mismatch.' }
            Record 'FlatActivationVerified' $member.Source $member.Destination $member.Hash
        }
        Record ("OperationVerified:" + $job.Kind)
        continue
    }
    if ($job.Kind -in @('InstallFlatPackage','RepairPackage')) {
        $repair = if ($job.Kind -eq 'RepairPackage') { ReadPackageRepair $job $batch.Mods }
        $repairOriginals = if ($repair) { $repair.Originals } elseif ($job.RepairOwnerHash) { FlatRepairOriginals $job }
        foreach ($file in @($job.Package.Files | Sort-Object { if ($_.Relative -ceq $job.Package.Main) { 1 } else { 0 } })) {
            if ($job.Package.AdoptExistingPath) {
                AssertGameStopped
                if ((Digest $job.Package.AdoptExistingPath) -ne $file.Hash) { throw 'Manual ModComponent changed before import.' }
                Record 'FlatPackageMemberVerified' '' $job.Package.AdoptExistingPath $file.Hash
                continue
            }
            $target = if ($repair) { $repair.Targets[$file.Relative] } else { PackagePath $file.Relative $batch.Mods }
            $temporary = $target + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
            try {
                if ((Digest $file.Staged) -ne $file.Hash) { throw 'Flat package staging SHA-256 mismatch.' }
                New-Item -ItemType Directory -Force -Path (FileSystemPath (Split-Path -Parent $target)) | Out-Null
                CopyDurable $file.Staged $temporary
                if ((Digest $temporary) -ne $file.Hash) { throw 'Flat package copy verification failed.' }
                if ($repairOriginals) {
                    $original = $repairOriginals[$file.Relative]
                    if ($original -eq $file.Hash) {
                        if ((Digest $target) -ne $original) { throw 'The package repair target changed.' }
                        continue
                    }
                    if ($original) {
                        $captured = Join-Path $recoveryDirectory ([Guid]::NewGuid().ToString('N') + '.original')
                        CaptureSource $target $captured $original
                    }
                }
                Record 'FlatPackagePublishStarted' $temporary $target $file.Hash
                AssertGameStopped
                [IO.File]::Move((FileSystemPath $temporary), (FileSystemPath $target))
                if ((Digest $target) -ne $file.Hash) { throw 'Flat package final verification failed.' }
                Record 'FlatPackageMemberVerified' '' $target $file.Hash
            } finally {
                if (Test-Path -LiteralPath (FileSystemPath $temporary)) { Remove-Item -LiteralPath (FileSystemPath $temporary) }
            }
        }
        if ($repairOriginals) {
            Record ("OperationVerified:" + $job.Kind)
            continue
        }
        PublishPackageManifest $job.Manifest
        PublishSourceReceipt $job
        $owner = FlatOwnershipPath $job
        $ownerFolder = Split-Path -Parent $owner
        New-Item -ItemType Directory -Force -Path (FileSystemPath $ownerFolder) | Out-Null
        $temporary = Join-Path $ownerFolder ([Guid]::NewGuid().ToString('N') + '.draft')
        try {
            $bytes = PackageManifestBytes $job.Manifest
            $stream = [IO.File]::Open((FileSystemPath $temporary), 'CreateNew', 'Write', 'None')
            try { $stream.Write($bytes, 0, $bytes.Length); $stream.Flush($true) } finally { $stream.Dispose() }
            $ownerHash = Digest $temporary
            Record 'FlatOwnershipPublishStarted' $temporary $owner $ownerHash
            AssertGameStopped
            [IO.File]::Move((FileSystemPath $temporary), (FileSystemPath $owner))
            if ((Digest $owner) -ne $ownerHash) { throw 'Flat package ownership verification failed.' }
            Record 'FlatOwnershipVerified' '' $owner $ownerHash
        } finally {
            if (Test-Path -LiteralPath (FileSystemPath $temporary)) { Remove-Item -LiteralPath (FileSystemPath $temporary) }
        }
        Record 'OperationVerified:InstallFlatPackage'
        continue
    }
    if ($job.Kind -eq 'ReplacePackage') {
        ReplacePackageDirectory $job $batch.Mods
        PublishPackageManifest $job.OriginalManifest
        PublishPackageManifest $job.Manifest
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
    if ($job.Source -ne $job.Destination -and (Test-Path -LiteralPath (FileSystemPath $job.Destination))) { throw 'The destination is occupied.' }
    if ($job.Staged -and (Digest $job.Staged) -ne $job.Hash) { throw 'The staged DLL failed SHA-256 verification.' }
    $folder = Join-Path $root 'Backups'
    New-Item -ItemType Directory -Force -Path (FileSystemPath $folder) | Out-Null
    $backup = Join-Path $folder ('{0}.{1}_{2}_{3}.bak' -f [IO.Path]::GetFileName($job.Source),(BackupVersion $job.Version),$job.Original,[Guid]::NewGuid().ToString('N'))
    Record "BackupStarted" $job.Source $backup $job.Original
    CopyDurable $job.Source $backup
    if ((Digest $backup) -ne $job.Original) { throw 'Backup verification failed.' }
    Record "BackupVerified" $job.Source $backup $job.Original
    Log "Backup $backup"
    if ($job.Staged -or $job.Source -ne $job.Destination) {
        New-Item -ItemType Directory -Force -Path (FileSystemPath (Split-Path -LiteralPath $job.Destination)) | Out-Null
        $temporary = $job.Destination + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
        $candidate = if ($job.Staged) { $job.Staged } else { $backup }
        CopyDurable $candidate $temporary
        if ((Digest $temporary) -ne (Digest $candidate)) { throw 'Destination copy verification failed.' }
        $captured = Join-Path $folder ([Guid]::NewGuid().ToString('N') + '.original')
        CaptureSource $job.Source $captured $job.Original
        AssertGameStopped
        [IO.File]::Move((FileSystemPath $temporary), (FileSystemPath $job.Destination))
        $modified = $true
    }
    $installedHash = Digest $job.Destination
    $expectedHash = if ($job.Staged) { $job.Hash } else { $job.Original }
    if ($installedHash -ne $expectedHash) { throw 'Installed DLL failed final SHA-256 verification.' }
    PublishPackageManifest $job.OriginalManifest
    PublishPackageManifest $job.Manifest
    PublishStandaloneOwnership $job.Manifest $job.OriginalManifest
    if ($job.Staged) { PublishSourceReceipt $job }
    Record ("OperationVerified:" + $job.Kind) $job.Source $job.Destination $installedHash
    Log "Applied SHA-256 $installedHash to $($job.Destination)"
} catch {
    if ($script:journalFailed) { throw }
    $anyFailed = $true
    Log "Failed: $_"
    if (!$script:gameStartedDuringApply -and $backup -and $captured -and (Test-Path -LiteralPath (FileSystemPath $captured))) {
        try {
            if (-not (Test-Path -LiteralPath (FileSystemPath $job.Source))) {
                [IO.File]::Copy((FileSystemPath $captured), (FileSystemPath $job.Source), $false)
            }
        } catch { Log "Automatic recovery failed: $_. Retained source: $captured" }
    }
    $anyFailed = $true
} finally {
    if ($temporary -and (Test-Path -LiteralPath (FileSystemPath $temporary))) { Remove-Item -LiteralPath (FileSystemPath $temporary) }
}
if ($anyFailed) { break }
}
if ($anyFailed) { Record 'BatchFailed'; exit 1 }
Record 'FilesVerified'
foreach ($job in $batch.Operations) {
    try {
        if ($job.Kind -eq 'InstallGroup') {
            foreach ($item in $job.Installs) { DiscardInstallPayload $item }
        } elseif ($job.Staged -or $job.Kind -in @('Install','ReplacePackage','InstallFlatPackage','RepairPackage')) {
            DiscardInstallPayload $job
        }
    } catch { Log "Verified transaction staging cleanup failed: $_" }
}
Remove-Item -LiteralPath (FileSystemPath $Plan)
if ($batch.Restart) { RequestSteamRestart }
} finally { $lock.Dispose() }
