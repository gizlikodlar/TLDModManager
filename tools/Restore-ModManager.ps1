[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][string]$GameDirectory,
    [Parameter(Mandatory)][string]$BackupName
)

$ErrorActionPreference = 'Stop'
if ($BackupName -notmatch '^TldModManager\.dll\.[0-9]+(?:\.[0-9]+){1,3}_([a-f0-9]{64})_[a-f0-9]{32}\.bak$') {
    throw 'Choose a Mod Manager backup filename from UserData/TldModManager/Backups.'
}
$expected = $Matches[1]
$game = (Resolve-Path -LiteralPath $GameDirectory).Path
$mods = Join-Path $game 'Mods'
$backup = Join-Path $game ('UserData\TldModManager\Backups\' + $BackupName)
$live = Join-Path $mods 'TldModManager.dll'
if (!(Test-Path -LiteralPath (Join-Path $game 'tld.exe') -PathType Leaf) -or
    !(Test-Path -LiteralPath $mods -PathType Container)) {
    throw 'Select the Steam game directory containing tld.exe and Mods.'
}
if (Get-Process tld -ErrorAction SilentlyContinue) { throw 'Close The Long Dark before restoring.' }
if ((Get-FileHash -LiteralPath $backup -Algorithm SHA256).Hash -ne $expected) {
    throw 'Backup SHA-256 does not match its recorded digest.'
}
if (!$PSCmdlet.ShouldProcess($live, "Restore verified backup $BackupName")) { return }

$id = [Guid]::NewGuid().ToString('N')
$candidate = Join-Path $mods "TldModManager.restore.$id.tmp"
$previous = Join-Path $mods "TldModManager.previous.$id.bak"
try {
    [IO.File]::Copy($backup, $candidate)
    if ((Get-FileHash -LiteralPath $candidate -Algorithm SHA256).Hash -ne $expected) {
        throw 'The staged recovery copy failed SHA-256 verification.'
    }
    if (Get-Process tld -ErrorAction SilentlyContinue) { throw 'The Long Dark started during recovery.' }
    if ([IO.File]::Exists($live)) {
        [IO.File]::Replace($candidate, $live, $previous)
    } else {
        [IO.File]::Move($candidate, $live)
    }
    Write-Output "Restored $live (SHA-256 $expected)."
    if ([IO.File]::Exists($previous)) { Write-Output "Previous DLL saved at $previous." }
} finally {
    if ([IO.File]::Exists($candidate)) { [IO.File]::Delete($candidate) }
}
