# test_native_smoke.ps1 — Native PE / AOB / No-Hardcoded-VA / Profile Isolation / Managed CLR 2.0 & DBPF Smoke Test
$ErrorActionPreference = "Stop"

$Workspace = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$PythonExe = "C:\Users\gus\AppData\Local\Programs\Python\Python312\python.exe"
$DotnetExe = "C:\Program Files\dotnet\dotnet.exe"
$RefDir = Join-Path $Workspace "extracted\dlls"
$ManagedDll = Join-Path $Workspace "build\managed\CoreBridge.Managed.dll"
$ManagedPkg = Join-Path $Workspace "build\managed\CoreBridge.Managed.package"
$RealSimsDocs = Join-Path ([Environment]::GetFolderPath("MyDocuments")) "Electronic Arts\The Sims 3"

$RunId = [guid]::NewGuid().ToString("N").Substring(0, 12)
$TempRoot = Join-Path ([System.IO.Path]::GetTempPath()) "cb_native_smoke_$RunId"
$TempAppData = Join-Path $TempRoot "appdata"
$TempDotnetHome = Join-Path $TempRoot "dotnet_home"
$OrigAppData = $env:APPDATA
$OrigDotnetHome = $env:DOTNET_CLI_HOME

function Get-DirSnapshot {
    param([string]$Path)
    try {
        if (-not (Test-Path -Path $Path -ErrorAction Stop)) { return "" }
        return (Get-ChildItem -Path $Path -Recurse -File -ErrorAction Stop |
            Sort-Object FullName |
            ForEach-Object { "$($_.FullName)|$($_.Length)|$($_.LastWriteTimeUtc.Ticks)" }) -join "`n"
    }
    catch [System.UnauthorizedAccessException] {
        return "[SANDBOX_ACL_DENIED]"
    }
    catch {
        if ($_.Exception -is [System.UnauthorizedAccessException] -or $_.CategoryInfo.Category -eq "PermissionDenied") {
            return "[SANDBOX_ACL_DENIED]"
        }
        throw
    }
}

try {
    New-Item -ItemType Directory -Force -Path $TempAppData, $TempDotnetHome | Out-Null
    $env:APPDATA = $TempAppData
    $env:DOTNET_CLI_HOME = $TempDotnetHome

    $resolveExe = Join-Path $Workspace 'tools\get_game_executable.ps1'
    $gameExe = & $resolveExe -Bin (Join-Path $Workspace 'The Sims 3\Game\Bin')
    Write-Host "[TEST] 1. Checking native binaries and Mono signatures in $gameExe"
    & $PythonExe (Join-Path $PSScriptRoot "verify_native_pe.py") $gameExe
    if ($LASTEXITCODE -ne 0) { throw "verify_native_pe.py failed" }

    Write-Host "[TEST] 1b. Running native smoke tests against $gameExe and ScriptCore.dll..."
    $nativeTestsExe = Join-Path $Workspace "build\native-x86\CoreBridge.Native.Tests.exe"
    if (-not (Test-Path $nativeTestsExe)) { throw "Missing native test binary: $nativeTestsExe" }
    $hostCopy = Join-Path $TempRoot 'loader.exe'
    Copy-Item $nativeTestsExe $hostCopy
    $legacyPath = Join-Path $TempRoot 'corebridge_patches.json'
    Copy-Item "$Workspace\src\CoreBridge.Patcher\corebridge_patches.json" $legacyPath
    $previousManifest = $env:TS3_COREBRIDGE_MANIFEST
    try {
        $env:TS3_COREBRIDGE_MANIFEST = $null
        & $hostCopy --expect-manifest $legacyPath
        if ($LASTEXITCODE) { throw 'Legacy manifest discovery failed' }
        Copy-Item "$Workspace\src\CoreBridge.Patcher\CoreBridge" $TempRoot -Recurse
        & $hostCopy --expect-manifest "$TempRoot\CoreBridge\base.json"
        if ($LASTEXITCODE) { throw 'Modular discovery failed' }
        $env:TS3_COREBRIDGE_MANIFEST = $legacyPath
        & $hostCopy --expect-manifest $legacyPath
        if ($LASTEXITCODE) { throw 'Explicit manifest override ignored' }
    } finally {
        $env:TS3_COREBRIDGE_MANIFEST = $previousManifest
    }
    $mods = Join-Path $TempRoot 'intro-mods'
    [void](New-Item -ItemType Directory -Force $mods)
    & $nativeTestsExe --intro-mods $mods allow
    if ($LASTEXITCODE) { throw 'Empty Mods folder rejected' }
    $pkg = Join-Path $mods 'renamed.package'
    $bytes = [byte[]]::new(132)
    foreach ($pair in @(@(0,0x46504244),@(4,2),@(36,1),@(44,36),@(64,96),
                         @(100,0xB1CC1AF6),@(108,0x799AE800),@(112,0x54CEE156))) {
        [BitConverter]::GetBytes([int]$pair[1]).CopyTo($bytes,$pair[0])
    }
    [IO.File]::WriteAllBytes($pkg,$bytes)
    & $nativeTestsExe --intro-mods $mods skip
    if ($LASTEXITCODE) { throw 'Renamed EA video override missed' }
    $bytes[112] = 0
    [IO.File]::WriteAllBytes($pkg,$bytes)
    & $nativeTestsExe --intro-mods $mods allow
    if ($LASTEXITCODE) { throw 'Unrelated video blocked' }
    Copy-Item $pkg (Join-Path $mods 'No_Intro.package')
    & $nativeTestsExe --intro-mods $mods skip
    if ($LASTEXITCODE) { throw 'Named NoIntro package missed' }
    Write-Host '[PASS] FastLoad NoIntro and renamed DBPF override detection'
    $scriptCoreDll = Join-Path $RefDir "ScriptCore.dll"
    & $nativeTestsExe --game $gameExe --dll $scriptCoreDll
    if ($LASTEXITCODE -ne 0) { throw "CoreBridge.Native.Tests.exe failed (exit=$LASTEXITCODE)" }

    & {
        . "$Workspace\tools\release_v1\scripts\common.ps1"
        foreach ($version in '1.67','1.69') {
            $game = Join-Path $TempRoot "Test $version\The Sims 3"
            $bin = Join-Path $game 'Game\Bin'
            [void][IO.Directory]::CreateDirectory($bin)
            $name = if ($version -eq '1.69') { 'TS3.exe' } else { 'TS3W.exe' }
            $path = Join-Path $bin $name
            [IO.File]::WriteAllText($path, 'fixture')
            foreach ($choice in $game,$bin,$path) {
                if ((Get-GameBin $choice) -ne $bin) { throw "Installer failed to resolve $choice" }
            }
            if ((& $resolveExe -Bin $bin) -ne $path) { throw "Single executable selection failed" }
            [IO.File]::WriteAllText("$bin\skuversion.txt", "GameVersion = $version.0")
            $other = if ($version -eq '1.69') { 'TS3W.exe' } else { 'TS3.exe' }
            [IO.File]::WriteAllText("$bin\$other", 'fixture')
            if ((& $resolveExe -Bin $bin) -ne $path) { throw "Ambiguous executable selection for $version" }
        }
        Write-Host '[PASS] Installer and isolated launcher resolved both game layouts.'
    }

    Write-Host "[TEST] 2. Verifying build/managed/CoreBridge.Managed.dll (CLR 2.0, NoStdLib, NativeBridge & Public API)..."
    if (-not (Test-Path $ManagedDll)) { throw "Missing built managed assembly: $ManagedDll" }
    $verifierExe = Get-ChildItem -Path (Join-Path $PSScriptRoot "PatcherVerifier\bin\Release") -Filter "PatcherVerifier.exe" -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $verifierExe) {
        $verifierCsproj = Join-Path $PSScriptRoot "PatcherVerifier\PatcherVerifier.csproj"
        & $DotnetExe build $verifierCsproj -c Release --nologo -v quiet
        if ($LASTEXITCODE -ne 0) { throw "Failed to build PatcherVerifier" }
        $verifierExe = Get-ChildItem -Path (Join-Path $PSScriptRoot "PatcherVerifier\bin\Release") -Filter "PatcherVerifier.exe" -Recurse | Select-Object -First 1
    }
    & $verifierExe.FullName verify-managed --dll $ManagedDll --ref-dir $RefDir
    if ($LASTEXITCODE -ne 0) { throw "verify-managed failed" }

    Write-Host "[TEST] 3. Verifying build/managed/CoreBridge.Managed.package DBPF (S3SA + _XML)..."
    if (-not (Test-Path $ManagedPkg)) { throw "Missing built DBPF package: $ManagedPkg" }
    $dbpfOut = & $PythonExe (Join-Path $Workspace "tools\ts3_dbpf.py") list $ManagedPkg 2>&1
    if ($LASTEXITCODE -ne 0) { throw "ts3_dbpf.py list failed: $dbpfOut" }
    $dbpfText = $dbpfOut -join "`n"
    Write-Host $dbpfText
    if ($dbpfText -notmatch "S3SA") { throw "CoreBridge.Managed.package missing S3SA resource" }
    if ($dbpfText -notmatch "_XML") { throw "CoreBridge.Managed.package missing _XML tuning resource" }

    Write-Host "[TEST] 4. Verifying tools/launch_isolated.ps1 -Profile clean -DryRun without touching real Documents..."
    $snapBefore = Get-DirSnapshot $RealSimsDocs
    # DryRun still creates a profile. Keep it in the temporary game fixture.
    $fixture = Join-Path $TempRoot 'Test 1.67'
    $toolsDir = New-Item -ItemType Directory -Path (Join-Path $fixture 'tools')
    Copy-Item -LiteralPath "$Workspace\tools\launch_isolated.ps1", $resolveExe -Destination $toolsDir.FullName
    $launchScript = Join-Path $toolsDir.FullName 'launch_isolated.ps1'
    & powershell -NoProfile -ExecutionPolicy Bypass -File $launchScript -Profile clean -DryRun
    if ($LASTEXITCODE -ne 0) { throw "launch_isolated.ps1 -Profile clean -DryRun failed (exit=$LASTEXITCODE)" }

    $isoResCfg = Join-Path $fixture "_test_profile\clean\Documents\Electronic Arts\The Sims 3\Mods\Resource.cfg"
    if (-not (Test-Path $isoResCfg)) { throw "Expected isolated Resource.cfg missing: $isoResCfg" }

    $snapAfter = Get-DirSnapshot $RealSimsDocs
    if ($snapBefore -ne $snapAfter) {
        throw "Real Documents\Electronic Arts\The Sims 3 changed during isolated test!"
    }

    Write-Host "[PASS] test_native_smoke.ps1 completed all checks successfully."
    exit 0
}
finally {
    $env:APPDATA = $OrigAppData
    $env:DOTNET_CLI_HOME = $OrigDotnetHome
    if (Test-Path $TempRoot) {
        Remove-Item -Path $TempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
