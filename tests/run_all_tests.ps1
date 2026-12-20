# run_all_tests.ps1 — Master Phase 1 Black-Box Acceptance & Smoke Test Runner
$ErrorActionPreference = "Stop"

$PythonExe = "C:\Users\gus\AppData\Local\Programs\Python\Python312\python.exe"
$RunId = [guid]::NewGuid().ToString("N").Substring(0, 12)
$TempRoot = Join-Path ([System.IO.Path]::GetTempPath()) "cb_all_tests_$RunId"
$TempAppData = Join-Path $TempRoot "appdata"
$TempDotnetHome = Join-Path $TempRoot "dotnet_home"

$OrigAppData = $env:APPDATA
$OrigDotnetHome = $env:DOTNET_CLI_HOME

$Suites = @(
    @{ Name = "Offline IL-Patcher & SHA-256 Cache"; Kind = "ps1"; Path = (Join-Path $PSScriptRoot "test_patcher_offline.ps1") },
    @{ Name = "Named Pipe -> Companion64 -> HTTP & CSV/JSON E2E"; Kind = "py"; Path = (Join-Path $PSScriptRoot "test_companion_pipe_e2e.py") },
    @{ Name = "Native PE / AOB / Managed CLR 2.0 / Isolation Smoke"; Kind = "ps1"; Path = (Join-Path $PSScriptRoot "test_native_smoke.ps1") }
)

$Results = @()
$AnyFailed = $false

try {
    New-Item -ItemType Directory -Force -Path $TempAppData, $TempDotnetHome | Out-Null
    $env:APPDATA = $TempAppData
    $env:DOTNET_CLI_HOME = $TempDotnetHome

    foreach ($suite in $Suites) {
        Write-Host ""
        Write-Host "=================================================================="
        Write-Host "[SUITE] $($suite.Name)"
        Write-Host "=================================================================="

        $sw = [System.Diagnostics.Stopwatch]::StartNew()
        $rc = 1
        try {
            if ($suite.Kind -eq "ps1") {
                if ($suite.Path -like '*test_patcher_offline.ps1') {
                    $sample = Join-Path $TempRoot 'synthetic_rows.csv'
                    'probeId,callCount','28,5','5500,3','5501,1','5507,1' | Set-Content $sample -Encoding ASCII
                    $summary = & "$PSScriptRoot\..\tools\show_cas_rows.ps1" -Hotspots $sample
                    if ($summary -notlike '*hits=3 misses=2*first-or-changed-sim=1*active-callback=1*') {
                        throw "Row diagnostics mismatch: $summary"
                    }
                    Write-Host '[PASS] Synthetic CAS row counter summary'
                }
                & powershell -NoProfile -ExecutionPolicy Bypass -File $suite.Path
                $rc = $LASTEXITCODE
            } else {
                & $PythonExe $suite.Path
                $rc = $LASTEXITCODE
            }
        }
        catch {
            Write-Host "[ERROR] $($_.Exception.Message)"
            $rc = 1
        }
        $sw.Stop()

        $status = if ($rc -eq 0) { "PASS" } else { "FAIL" }
        if ($rc -ne 0) { $AnyFailed = $true }
        $Results += [PSCustomObject]@{
            Suite = $suite.Name
            Status = $status
            ExitCode = $rc
            ElapsedSec = [math]::Round($sw.Elapsed.TotalSeconds, 2)
        }
    }

    Write-Host ""
    Write-Host "==================== PHASE 1 TEST SUMMARY ========================"
    $Results | Format-Table -AutoSize | Out-String | Write-Host

    if ($AnyFailed) {
        Write-Host "[OVERALL] FAIL — One or more test suites failed."
        exit 1
    }

    Write-Host "[OVERALL] PASS — All Phase 1 acceptance & smoke tests passed."
    exit 0
}
finally {
    $env:APPDATA = $OrigAppData
    $env:DOTNET_CLI_HOME = $OrigDotnetHome
    if (Test-Path $TempRoot) {
        Remove-Item -Path $TempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
