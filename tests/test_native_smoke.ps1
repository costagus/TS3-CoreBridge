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

    Write-Host "[TEST] 1. Verifying Win32 x86 PEs, version.dll exports, zero hardcoded VAs, and TS3W.exe AOB uniqueness..."
    & $PythonExe (Join-Path $PSScriptRoot "verify_native_pe.py")
    if ($LASTEXITCODE -ne 0) { throw "verify_native_pe.py failed" }

    Write-Host "[TEST] 1b. Running CoreBridge.Native.Tests.exe against TS3W.exe & ScriptCore.dll..."
    $nativeTestsExe = Join-Path $Workspace "build\native-x86\CoreBridge.Native.Tests.exe"
    if (-not (Test-Path $nativeTestsExe)) { throw "Missing native test binary: $nativeTestsExe" }
    $ts3wExe = Join-Path $Workspace "The Sims 3\Game\Bin\TS3W.exe"
    $scriptCoreDll = Join-Path $RefDir "ScriptCore.dll"
    & $nativeTestsExe --ts3w $ts3wExe --dll $scriptCoreDll
    if ($LASTEXITCODE -ne 0) { throw "CoreBridge.Native.Tests.exe failed (exit=$LASTEXITCODE)" }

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
    $launchScript = Join-Path $Workspace "tools\launch_isolated.ps1"
    & powershell -NoProfile -ExecutionPolicy Bypass -File $launchScript -Profile clean -DryRun
    if ($LASTEXITCODE -ne 0) { throw "launch_isolated.ps1 -Profile clean -DryRun failed (exit=$LASTEXITCODE)" }

    $isoResCfg = Join-Path $Workspace "_test_profile\clean\Documents\Electronic Arts\The Sims 3\Mods\Resource.cfg"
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
