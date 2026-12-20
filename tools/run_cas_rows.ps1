# Start a fresh collector for each sample. Export before ending our own process.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('A','B')][string]$Case,
    [switch]$CollectorOnly
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'src\Companion64\bin\Release\net8.0\Companion64.exe'
$label = "attached_$Case" + (Get-Date -Format '_yyyyMMdd_HHmmss')
$reports = Join-Path $root 'build\cas-dev\benchmark\reports'
$url = 'http://127.0.0.1:5064'
if (Get-Process -Name Companion64,TS3W,TS3 -ErrorAction SilentlyContinue) {
    throw 'Close the previous game and Companion64 before recording a new sample.'
}
if ($env:ASPNETCORE_URLS) { throw 'Unset ASPNETCORE_URLS to use the local Companion64 endpoint.' }
if (Get-NetTCPConnection -LocalPort 5064 -State Listen -ErrorAction SilentlyContinue) {
    throw 'Port 5064 is already in use.'
}
[void](New-Item -ItemType Directory -Force -Path $reports)
$collector = Start-Process -FilePath $exe -WorkingDirectory $root -WindowStyle Hidden -PassThru `
    -ArgumentList ('--port 5064 --export-dir "' + $reports + '"')
try {
    $ready = $false
    for ($i = 0; $i -lt 40 -and !$collector.HasExited; $i++) {
        try {
            $ready = (Invoke-RestMethod "$url/health" -TimeoutSec 2).status -eq 'ok'
            if ($ready) { break }
        } catch { Start-Sleep -Milliseconds 250 }
    }
    if (!$ready -or $collector.HasExited) { throw 'Companion64 failed to start.' }
    if (!$CollectorOnly) {
        & "$PSScriptRoot\stage_cas_index.ps1" -Launch $Case
        [void](Read-Host "Run the CAS sequence for $Case, then press Enter to export")
    } else {
        $label = "synthetic_$label"
    }
    if ($collector.HasExited) { throw 'Companion64 exited before export.' }
    [void](Invoke-RestMethod "$url/api/export?label=$label&format=json" -TimeoutSec 30)
    if (!$CollectorOnly -and $Case -eq 'B') {
        & "$PSScriptRoot\show_cas_rows.ps1" -Hotspots "$reports\${label}_hotspots.csv"
    }
    Get-ChildItem -LiteralPath $reports -Filter "$label*" | Select-Object -ExpandProperty FullName
} finally {
    if (!$collector.HasExited) { Stop-Process -InputObject $collector }
}
