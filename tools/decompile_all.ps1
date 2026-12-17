# decompile_all.ps1 — Batch decompile all extracted Sims 3 CLR 2.0 assemblies using ilspycmd
$ErrorActionPreference = "Stop"

$ilspy = "C:\Users\gus\.dotnet\tools\ilspycmd.exe"
$dllDir = (Resolve-Path "extracted\dlls").Path
$outRoot = Join-Path (Get-Location).Path "decompiled\cs"
New-Item -ItemType Directory -Force -Path $outRoot | Out-Null

$assemblies = @(
    "SimIFace.dll",
    "ScriptCore.dll",
    "Sims3Metadata.dll",
    "UI.dll",
    "Sims3StoreObjects.dll",
    "Sims3GameplayObjects.dll",
    "Sims3GameplaySystems.dll"
)

foreach ($asm in $assemblies) {
    $dllPath = Join-Path $dllDir $asm
    $name = [System.IO.Path]::GetFileNameWithoutExtension($asm)
    $outDir = Join-Path $outRoot $name
    if (Test-Path $outDir) {
        Remove-Item -Recurse -Force $outDir
    }
    New-Item -ItemType Directory -Force -Path $outDir | Out-Null
    Write-Host "[DECOMPILE] $asm -> $outDir ..."
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    & $ilspy --project --nested-directories -r $dllDir -o $outDir $dllPath
    $sw.Stop()
    $csCount = (Get-ChildItem -Path $outDir -Recurse -Filter "*.cs").Count
    Write-Host "[DONE] $name : $csCount .cs files in $([math]::Round($sw.Elapsed.TotalSeconds, 1))s"
}
