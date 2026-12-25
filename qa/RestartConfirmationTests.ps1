param(
    [string]$Helper = (Join-Path $PSScriptRoot '..\assets\ApplyPackage.ps1'),
    [string]$BatchSource,
    [string]$CleanProfile,
    [string]$ExistingProfile
)
$ErrorActionPreference = 'Stop'
$tokens = $errors = $null
$tree = [Management.Automation.Language.Parser]::ParseFile((Resolve-Path $Helper).Path, [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw $errors[0] }
# Load only the observer functions. Never start Steam or execute a plan during this test.
foreach ($node in $tree.FindAll({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] }, $false)) {
    if ($node.Name -in 'RestartCandidateReason','SteamTrackedGame','Wait-RestartConfirmation','FileOperationPhases',
        'ExtendedPath','FileSystemPath','RequireChild') { . ([scriptblock]::Create($node.Extent.Text)) }
}
function Check([bool]$condition, [string]$name) {
    if (!$condition) { throw $name }
    Write-Output "PASS $name"
}
# Optional integration evidence from two isolated runs of the same 20-DLL install.
# Read only the specified fixtures, never follow destination paths supplied by the journal.
if ($BatchSource -or $CleanProfile -or $ExistingProfile) {
    $sources = @(Get-ChildItem -LiteralPath $BatchSource -File -Filter '*.dll')
    Check ($sources.Count -eq 20 -and (Resolve-Path $CleanProfile).Path -ne (Resolve-Path $ExistingProfile).Path) '20 source DLLs and distinct profiles'
    foreach ($profile in $CleanProfile, $ExistingProfile) {
        $mods = Join-Path $profile 'Mods'
        $data = Join-Path $profile 'UserData\TldModManager'
        $journal = @(Get-ChildItem -LiteralPath $data -File -Filter '*.journal')
        Check ($journal.Count -eq 1 -and (Test-Path -LiteralPath (Join-Path $data 'Sources.json')) -eq ($profile -eq $ExistingProfile)) 'single batch and expected profile'
        $entries = @(Get-Content -LiteralPath $journal[0].FullName | ConvertFrom-Json)
        $verified = @($entries | Where-Object Phase -eq 'OperationVerified:Install')
        Check ($entries[-1].Phase -eq 'FilesVerified' -and $entries.Phase -notcontains 'BatchFailed' -and
            $verified.Count -eq 20 -and @($entries.Phase -eq 'PackageManifestVerified').Count -eq 20 -and
            @($entries.Phase -eq 'StandaloneOwnershipVerified').Count -eq 20) 'all 20 file and ownership records verified'
        foreach ($source in $sources) {
            $target = Join-Path $mods $source.Name
            if ($verified.Destination -notcontains $target -or
                (Get-FileHash -LiteralPath $source.FullName).Hash -ne (Get-FileHash -LiteralPath $target).Hash) {
                throw "Missing or altered batch member: $($source.Name)"
            }
        }
        Check (@(Get-ChildItem -LiteralPath $mods -File -Filter '*.dll').Count -eq 20) 'exactly 20 matching DLLs on disk'
    }
}
function Record($Phase,$Source,$Destination,$Detail) { $script:events += $Phase }
function Log($Message) { $script:messages += $Message }
function Get-Process($Name,$Id) { if ($Id -or !$script:missName) { $script:candidate } }
$root = Join-Path ([IO.Path]::GetTempPath()) ([Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($root) | Out-Null
$id = [Guid]::NewGuid().ToString('N')
$expected = 'C:\Games\Steam\steamapps\common\TheLongDark\tld.exe'
$log = Join-Path $root 'gameprocess_log.txt'
$ready = Join-Path $root 'MainMenuReady.txt'
$timestamp = [DateTime]::UtcNow
$requestedAt = $timestamp.AddSeconds(-1).Ticks
$candidate = [pscustomobject]@{ Id=412; ProcessName='tld'; StartTime=$timestamp; Path=$expected; HasExited=$false }
$line = "AppID 305620 adding PID 412 as a tracked process """"$expected"""" Other"
try {
    Check ((RestartCandidateReason 0 10 $expected $expected) -eq 'start time unavailable') 'unavailable time'
    Check ((RestartCandidateReason 9 10 $expected $expected) -eq 'previous session') 'stale session'
    Check ((RestartCandidateReason 11 10 '' $expected) -eq 'executable path unavailable') 'unreadable path'
    Check ((RestartCandidateReason 11 10 'D:\tld.exe' $expected) -eq 'executable path mismatch') 'other game copy'
    Check ((RestartCandidateReason 11 10 $expected.ToUpperInvariant() $expected) -eq 'executable path matched') 'Windows case'
    [IO.File]::WriteAllText($log, $line)
    $offset = (Get-Item $log).Length
    Check (!(SteamTrackedGame $log $offset $expected)) 'previous log record ignored'
    foreach ($bad in @($line.Replace('305620','12345'),$line.Replace($expected,'D:\tld.exe'),"$line`nAppID 305620 no longer tracking PID 412,", "$line`nRemove 305620 from running list")) {
        [IO.File]::WriteAllText($log, $bad)
        Check (!(SteamTrackedGame $log 0 $expected)) 'invalid or closed Steam session'
    }
    [IO.File]::WriteAllText($log, $line)
    [IO.File]::WriteAllText($ready, "412|$($timestamp.Ticks)")
    foreach ($mode in 'direct','no-path','no-name') {
        $script:events = @()
        $script:messages = @()
        $script:missName = $mode -eq 'no-name'
        $candidate.Path = if ($mode -eq 'direct') { $expected } else { $null }
        Check ((Wait-RestartConfirmation $expected $requestedAt $log 0) -and
            ($events -join ',') -eq 'GameProcessObserved,MainMenuReady' -and $messages[-1].Contains($id)) "restart $mode with exact session"
    }
    $script:events = @()
    $candidate.HasExited = $true
    [IO.File]::WriteAllText($ready, '412|1')
    Check (!(Wait-RestartConfirmation $expected $requestedAt $log 0) -and
        ($events -join ',') -eq 'GameProcessObserved,RestartFailed') 'early exit and stale acknowledgement for reused PID'
    $script:events = @()
    $script:missName = $false
    $script:candidate = $null
    Check (!(Wait-RestartConfirmation $expected $requestedAt $log $offset) -and
        ($events -join ',') -eq 'RestartUnconfirmed') 'unobserved launch remains inconclusive'
    Check ((@(FileOperationPhases @('PreflightFailed','RestartUnconfirmed')) -join ',') -eq 'PreflightFailed') 'recovery preserves preflight'
} finally {
    [IO.File]::Delete($ready)
    [IO.File]::Delete($log)
    [IO.Directory]::Delete($root)
}
