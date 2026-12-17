# launch_isolated.ps1 — Launches The Sims 3 (workspace copy) with an isolated user profile
# Protects your real Documents\Electronic Arts\The Sims 3 from any experimental mod/save changes.
#
# Usage:
#   .\tools\launch_isolated.ps1 -Profile clean
#   .\tools\launch_isolated.ps1 -Profile benchmark
#
# NOTE: On Windows, SHGetFolderPathW(CSIDL_PERSONAL) reads the registry Shell Folders key
# unless intercepted by CoreBridge.Native (IAT hook on SHELL32!SHGetFolderPathW @ 0x00F957BC).
# This script sets TS3_COREBRIDGE_PROFILE_DIR so CoreBridge.Native redirects Documents cleanly
# into workspace\_test_profile\<Profile>\Documents without touching the Windows registry.

param(
    [ValidateSet("clean", "benchmark", "custom")]
    [string]$Profile = "clean",
    [switch]$DryRun
)

$ErrorActionPreference = "Stop"
$workspace = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$profileRoot = Join-Path $workspace "_test_profile\$Profile"
$docsDir = Join-Path $profileRoot "Documents"
$simsDocs = Join-Path $docsDir "Electronic Arts\The Sims 3"
$modsDir = Join-Path $simsDocs "Mods\Packages"

New-Item -ItemType Directory -Force -Path $modsDir | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $simsDocs "Saves") | Out-Null

# Ensure a clean Resource.cfg exists in the isolated Mods folder
$resCfg = Join-Path $simsDocs "Mods\Resource.cfg"
if (-not (Test-Path $resCfg)) {
@"
Priority 500
PackedFile Packages/*.package
PackedFile Packages/*/*.package
PackedFile Packages/*/*/*.package
Priority 501
DirectoryFiles Files/... autoupdate
"@ | Set-Content -Path $resCfg -Encoding ASCII
}

$exe = & "$PSScriptRoot\get_game_executable.ps1" -Bin (Join-Path $workspace 'The Sims 3\Game\Bin')
$env:TS3_COREBRIDGE_PROFILE_DIR = $docsDir
$env:TS3_COREBRIDGE_PROFILE_NAME = $Profile

Write-Host "[ISOLATED] Profile      : $Profile"
Write-Host "[ISOLATED] Redirect Dir : $docsDir"
Write-Host "[ISOLATED] Target Exe   : $exe"

if ($DryRun) {
    Write-Host "[DRY-RUN] Verified isolated profile layout. Real Documents untouched."
    exit 0
}

Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe)
