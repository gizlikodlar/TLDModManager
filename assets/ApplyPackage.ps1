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

foreach ($job in $batch.Operations) {
$backup = $null
$temporary = $null
$modified = $false
try {

    $game = Get-Process -Id $batch.GamePid -ErrorAction SilentlyContinue
    if ($game -and $game.StartTime.ToUniversalTime().Ticks.ToString() -eq $batch.Started) {
        if (-not $game.WaitForExit(120000)) { throw 'Timed out waiting for the game to exit.' }
    }
    if (Get-Process tld -ErrorAction SilentlyContinue) { throw 'The game is still running.' }
    if ($job.Kind -eq 'Install') {
        RequireChild $job.Destination $batch.Mods
        RequireChild $job.Staged (Join-Path $root 'Staging')
        if ([IO.Path]::GetFileName($job.Destination) -eq 'TldModManager.dll') { throw 'The manager cannot be installed through this operation.' }
        if ((Test-Path -LiteralPath $job.Destination) -or (Test-Path -LiteralPath (Join-Path $root ('Disabled\Mods\' + [IO.Path]::GetFileName($job.Destination))))) { throw 'The installation destination is occupied.' }
        if ((Digest $job.Staged) -ne $job.Hash) { throw 'The staged DLL failed SHA-256 verification.' }
        $temporary = $job.Destination + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
        Copy-Item -LiteralPath $job.Staged -Destination $temporary
        if ((Digest $temporary) -ne $job.Hash) { throw 'Installation copy verification failed.' }
        [IO.File]::Move($temporary, $job.Destination)
        if ($job.Repository -match '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') {
            try {
                $sources = Join-Path $root 'InstallSources'
                RequireChild $sources $root
                New-Item -ItemType Directory -Force -Path $sources | Out-Null
                $receipt = Join-Path $sources ($job.Hash + '.txt')
                RequireChild $receipt $sources
                Set-Content -LiteralPath $receipt -Value $job.Repository -Encoding Ascii
            } catch { Log "File installed, but its repository receipt could not be recorded: $_" }
        }
        Log "Installed SHA-256 $($job.Hash) to $($job.Destination)"
        continue
    }
    if ($job.Kind -eq 'Uninstall') {
        $parent = [IO.Path]::GetDirectoryName($job.Source)
        $allowed = if ($parent -eq $batch.Mods) { $batch.Mods } else { Join-Path $root 'Disabled\Mods' }
        RequireChild $job.Source $allowed
        if ([IO.Path]::GetFileName($job.Source) -eq 'TldModManager.dll') { throw 'The manager cannot be uninstalled.' }
        if ((Digest $job.Source) -ne $job.Original) { throw 'The installed DLL changed since uninstall was scheduled.' }
        $uninstalled = Join-Path $root 'Uninstalled'
        RequireChild $uninstalled $root
        WriteBackup $job $uninstalled
        Remove-Item -LiteralPath $job.Source
        Log "Uninstalled $($job.Source)"
        continue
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


