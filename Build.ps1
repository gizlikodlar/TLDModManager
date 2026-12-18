param(
    [string]$GameDir = (Join-Path ${env:ProgramFiles(x86)} 'Steam\steamapps\common\TheLongDark'),
    [string]$RuntimeDir = "$env:ProgramFiles\dotnet\shared\Microsoft.NETCore.App\6.0.36",
    [string]$Compiler,
    [string]$ModSettingsDll = (Join-Path $GameDir 'Mods\ModSettings.dll'),
    [string]$PackageSizePolicy = (Join-Path $PSScriptRoot 'assets\package-size-policy.json')
)

$ErrorActionPreference = 'Stop'
if (-not $Compiler) {
    $sdk = dotnet --list-sdks | Select-Object -Last 1
    if ($sdk -notmatch '^(\S+) \[(.+)\]$') { throw 'Install a .NET SDK or supply -Compiler with the path to csc.dll.' }
    $Compiler = Join-Path $Matches[2] (Join-Path $Matches[1] 'Roslyn\bincore\csc.dll')
}
$interop = Join-Path $GameDir 'MelonLoader\Il2CppAssemblies'
$loader = Join-Path $GameDir 'MelonLoader\net6'
$refs = @(
    'System.IO.Compression.dll', 'System.IO.FileSystem.DriveInfo.dll', 'System.Private.CoreLib.dll', 'System.Diagnostics.Process.dll', 'System.ComponentModel.Primitives.dll', 'System.Security.Cryptography.Algorithms.dll', 'System.Security.Cryptography.Primitives.dll', 'System.Net.Primitives.dll', 'System.Runtime.dll', 'System.Console.dll', 'System.Collections.dll', 'System.Collections.Concurrent.dll',
    'System.Runtime.InteropServices.dll', 'System.Text.Json.dll', 'System.Text.RegularExpressions.dll', 'System.Net.Http.dll', 'System.Private.Uri.dll', 'System.Threading.Tasks.dll', 'System.Memory.dll', 'netstandard.dll'
) | ForEach-Object { Join-Path $RuntimeDir $_ }
$refs += @('MelonLoader.dll', 'Il2CppInterop.Runtime.dll', '0Harmony.dll', 'Mono.Cecil.dll') |
    ForEach-Object { Join-Path $loader $_ }
if (-not (Test-Path -LiteralPath $ModSettingsDll -PathType Leaf)) {
    throw 'Pass -ModSettingsDll for the optional settings integration build reference.'
}
$refs += $ModSettingsDll
$refs += @('Assembly-CSharp.dll', 'Il2Cppmscorlib.dll', 'UnityEngine.CoreModule.dll', 'UnityEngine.IMGUIModule.dll', 'UnityEngine.ImageConversionModule.dll', 'UnityEngine.TextRenderingModule.dll', 'UnityEngine.PhysicsModule.dll', 'UnityEngine.InputLegacyModule.dll') |
    ForEach-Object { Join-Path $interop $_ }



$output = Join-Path $PSScriptRoot 'dist'

New-Item -ItemType Directory -Force -Path $output | Out-Null
$PackageSizePolicy = (Resolve-Path -LiteralPath $PackageSizePolicy).Path
$catalogPolicy = Join-Path $PSScriptRoot '..\catalog-local\package-size-policy.json'
if ((Test-Path -LiteralPath $catalogPolicy) -and
    (Get-Content -LiteralPath $catalogPolicy -Raw).Trim() -cne (Get-Content -LiteralPath $PackageSizePolicy -Raw).Trim()) {
    throw 'The Manager package size policy differs from the catalog policy.'
}
$helperSource = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'assets\ApplyPackage.ps1'))
$helperPolicy = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([IO.File]::ReadAllText($PackageSizePolicy)))
$compiledHelper = Join-Path $output 'ApplyPackage.ps1'
[IO.File]::WriteAllText($compiledHelper, $helperSource.Replace('__EMBEDDED_PACKAGE_SIZE_POLICY__', $helperPolicy))
$sharpCompress = Join-Path $PSScriptRoot 'vendor\SharpCompress\lib\net6.0\SharpCompress.dll'
$sharpCompressHash = (Get-FileHash -LiteralPath $sharpCompress).Hash
if ($sharpCompressHash -cne '4ED555EF000A542C3C068BA9C100BFDDBE835490C4C85AFA5FAEC8BA9CDD8B10') {
    throw 'Unexpected SharpCompress 0.50.12 binary.'
}
$refs += @($sharpCompress, (Join-Path $RuntimeDir 'System.Runtime.Loader.dll'),
    (Join-Path $RuntimeDir 'Microsoft.Win32.Primitives.dll'), (Join-Path $RuntimeDir 'System.Linq.dll'),
    (Join-Path $RuntimeDir 'System.Diagnostics.TraceSource.dll'), (Join-Path $RuntimeDir 'System.Reflection.Metadata.dll'),
    (Join-Path $RuntimeDir 'System.Collections.Immutable.dll'))
$referenceOptions = $refs | ForEach-Object { "/reference:$_" }
$source = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Filter '*.cs' | ForEach-Object FullName)
$lucide = Join-Path $PSScriptRoot 'assets\lucide'
$resources = @('menu', 'download', 'refresh-cw', 'lock', 'settings', 'folder-open', 'github', 'search', 'archive-restore', 'chevron-right', 'chevron-down', 'x', 'arrow-left', 'dialog-warning', 'dialog-shield', 'dialog-error') | ForEach-Object {
    "/resource:$(Join-Path $lucide "$_.png"),Lucide.$_.png"
}
$resources += "/resource:$sharpCompress,Manager.Dependency.SharpCompress.$sharpCompressHash"
$resources += "/resource:$(Join-Path $PSScriptRoot 'vendor\SharpCompress\LICENSE.txt'),SharpCompress.LICENSE"
$resources += "/resource:$(Join-Path $lucide 'LICENSE'),Lucide.LICENSE"
$resources += "/resource:$compiledHelper,ApplyPackage.ps1"
$resources += "/resource:$PackageSizePolicy,PackageSizePolicy.json"
$managerAssets = Join-Path $PSScriptRoot 'assets\manager'
$resources += Get-ChildItem -LiteralPath $managerAssets -Filter '*.png' | ForEach-Object {
    "/resource:$($_.FullName),Manager.$($_.Name)"
}
$resources += "/resource:$(Join-Path $managerAssets 'changelog.json'),Manager.Changelog.json"
& dotnet $Compiler /nologo /noconfig /nostdlib+ /target:library /warnaserror+ "/out:$output\TldModManager.dll" @referenceOptions @resources @source
if ($LASTEXITCODE -ne 0) { throw "Compilation failed with exit code $LASTEXITCODE." }
Get-Item -LiteralPath "$output\TldModManager.dll"




