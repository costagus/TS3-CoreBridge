# Package TS3 CoreBridge Configurator (WIP pre-release) without touching any game install.
[CmdletBinding()]
param(
    [string]$Version = '0.1.0-wip'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$templates = "$PSScriptRoot\release_v1"
. "$templates\scripts\common.ps1"

$appDir = "$root\src\CoreBridge.Configurator\bin\Release\net8.0-windows"
$patcherDir = "$root\src\CoreBridge.Patcher\bin\Release\net8.0"
$nativeDir = "$root\build\native-x86"
$managedPkg = "$root\build\managed\CoreBridge.Managed.package"

foreach ($required in @(
    "$appDir\CoreBridge.Configurator.exe",
    "$appDir\CoreBridge.Configurator.dll",
    "$appDir\CoreBridge.Configurator.Core.dll",
    "$appDir\CoreBridge.Configurator.runtimeconfig.json",
    "$appDir\CoreBridge.Configurator.deps.json",
    "$nativeDir\CoreBridge.Native.asi",
    "$nativeDir\version.dll",
    $managedPkg,
    "$patcherDir\CoreBridge.Patcher.exe"
)) {
    if (!(Test-Path -LiteralPath $required -PathType Leaf)) {
        throw "Missing required build output: $required"
    }
}

$pkgName = "TS3_CoreBridge_Configurator_v$Version"
$stageRoot = "$root\build\configurator-wip"
$stageDir = "$stageRoot\$pkgName"
$zipPath = "$root\release\$pkgName.zip"
$shaPath = "$zipPath.sha256"

if (Test-Path $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force }
[void][IO.Directory]::CreateDirectory($stageDir)

# Copy Configurator executable & managed runtime outputs (no pdb/dev clutter)
foreach ($item in Get-ChildItem -LiteralPath $appDir -File) {
    if ($item.Extension -in '.pdb') { continue }
    [IO.File]::Copy($item.FullName, (Join-Path $stageDir $item.Name), $true)
}

# Stage modular Manual_Install payload beside the app
$payload = "$stageDir\Manual_Install"
$bin = "$payload\Game\Bin"
$files = @{
    "$bin\CoreBridge.Native.asi" = "$nativeDir\CoreBridge.Native.asi"
    "$payload\Optional_ASI_Loader\version.dll" = "$nativeDir\version.dll"
    "$payload\Mods\Packages\CoreBridge.Managed.package" = $managedPkg
    "$payload\Resource.cfg" = "$templates\Resource.cfg"
}
foreach ($leaf in $patcherFiles) {
    $srcFile = "$patcherDir\$leaf"
    if (!(Test-Path -LiteralPath $srcFile -PathType Leaf)) { throw "Missing patcher output: $srcFile" }
    $files["$bin\CoreBridge.Patcher\$leaf"] = $srcFile
}
foreach ($entry in $files.GetEnumerator()) {
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $entry.Key))
    [IO.File]::Copy($entry.Value, $entry.Key, $true)
}

# Minimal metadata reference assemblies (no game implementations shipped)
& "$templates\build_metadata.ps1" "$patcherDir\Mono.Cecil.dll" "$bin\CoreBridge.Patcher\refs"

# Copy clean docs & notices
$readmeText = @"
TS3 CoreBridge Configurator v$Version (WIP Pre-Release)
========================================================

STATUS: Work in progress / pre-release. Tested offline (34/34 ConfiguratorTests
and 3/3 core test suites). Interactive testing on a disposable install and
Windows-protected folders is still pending.

PREREQUISITES
- 64-bit Windows
- .NET 8 Desktop Runtime (x64): https://dotnet.microsoft.com/download/dotnet/8.0
- Microsoft Visual C++ Redistributable (x86): https://aka.ms/vs/17/release/vc_redist.x86.exe

ALREADY USING SIMFLUIDITY v1.2.0?
1. Close The Sims 3 and its launcher, then back up your Saves folder.
2. Run Uninstall_SimFluidity.bat from your v1.2.0 folder (preserves saves, CC,
   other mods, and third-party ASI loaders).
3. Extract this ZIP outside your game folder and run CoreBridge.Configurator.exe.
4. Pick a preset:
   - Recommended (Stable): SimFluidity v1.2.0 ON, WIP modules OFF (default)
   - FastLoad Preview (WIP): adds FastLoad managed tweaks
   - CAS Testing (WIP): adds CAS Index rev 4
   - Minimal / Safe Mode: all optimization modules OFF
5. Existing wininet.dll, dinput8.dll, and version.dll loaders are preserved.
   Keep only ONE 32-bit ASI loader.

SIMLER90 / TS3FIXES (UPDATE242)
- Current source recognizes UPDATE242 and leaves all three Simler90 assemblies
  untouched byte-for-byte. Only eligible UI-side optimizations/probes run.
- Live coexistence testing is still pending.

SOURCE & ISSUES
https://github.com/costagus/TS3-CoreBridge
"@
[IO.File]::WriteAllText("$stageDir\README.txt", $readmeText, [Text.UTF8Encoding]::new($false))
[IO.File]::Copy("$templates\THIRD_PARTY_NOTICES.txt", "$stageDir\THIRD_PARTY_NOTICES.txt", $true)

if (Test-Path $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($stageDir, $zipPath, [IO.Compression.CompressionLevel]::Optimal, $true)

$hash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText($shaPath, "$hash  $pkgName.zip`n", [Text.UTF8Encoding]::new($false))

# Verify no forbidden files entered the archive
$zip = [IO.Compression.ZipFile]::OpenRead($zipPath)
try {
    $bad = $zip.Entries | Where-Object { $_.FullName -match 'simler90|Ts3Fixes|Sims3GameplaySystems\.dll|ScriptCore\.dll|UI\.dll|tumblr|templates' -and $_.FullName -notmatch 'refs[\\/]' }
    if ($bad) { throw "Forbidden entries in ZIP: $($bad.FullName -join ', ')" }
    Write-Host "Built $zipPath ($($zip.Entries.Count) entries)"
    Write-Host "SHA-256: $hash"
} finally {
    $zip.Dispose()
}
