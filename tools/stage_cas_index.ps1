# Prepare two flat, content-keyed plans for a v1.2 loader without replacing any installed file.
[CmdletBinding()]
param([ValidateSet('A','B')][string]$Launch)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$bin = Join-Path $root 'The Sims 3\Game\Bin'
$src = Join-Path $root 'src\CoreBridge.Patcher'
$exe = "$src\bin\Release\net8.0\CoreBridge.Patcher.exe"
$stage = Join-Path $root 'build\cas-dev\benchmark'
$utf8 = [Text.UTF8Encoding]::new($false)
$installed = "$bin\corebridge_patches.json"
if (!(Test-Path $exe) -or !(Test-Path $installed)) { throw 'Build the Release patcher and check the installed legacy configuration.' }
$legacy = Get-Content $installed -Raw | ConvertFrom-Json
if (!$legacy.enabled -or $legacy.simFluidityRevision -ne 7) { throw 'Expected an enabled v1.2 preset.' }
$modules = "$stage\CoreBridge\modules"
[void](New-Item -ItemType Directory -Force $modules)
Copy-Item $installed "$stage\corebridge_patches.json"
$base = Get-Content "$src\CoreBridge\base.json" -Raw | ConvertFrom-Json
$base.enabledModules = @('simfluidity','casindex')
[IO.File]::WriteAllText("$stage\CoreBridge\base.json",($base | ConvertTo-Json -Depth 6),$utf8)
[IO.File]::WriteAllText("$modules\simfluidity.json",'{"schemaVersion":1,"id":"simfluidity","revision":1,"options":{}}',$utf8)
$cas = Get-Content "$src\CoreBridge\modules\casindex.json" -Raw | ConvertFrom-Json
if ($cas.revision -ne 4 -or $cas.options.clothingRowReuse -ne $false) { throw 'Expected the opt-in CAS revision 4 preset.' }
$cas.options.timing = $true
foreach ($case in 'A','B') {
    $flags = 'bodyTypeIndex','ageGenderIndex','inactiveCategorySkip','hairIconEarlyExit','presetIndexReuse','presetFilterReuse'
    foreach ($flag in $flags) { $cas.options.$flag = $true }
    $cas.options.clothingRowReuse = $case -eq 'B'
    $flags += 'clothingRowReuse'
    [IO.File]::WriteAllText("$modules\casindex.json",($cas | ConvertTo-Json -Depth 5),$utf8)
    & $exe resolve "$stage\CoreBridge\base.json" "$stage\$case.json"
    if ($LASTEXITCODE) { throw "Resolution failed for $case" }
    $plan = Get-Content "$stage\$case.json" -Raw | ConvertFrom-Json
    if (!$plan.enabled -or @($flags | Where-Object { $plan.$_ -ne $cas.options.$_ }).Count -or
        ($plan.probes.probeId -join ',') -ne (1..54 -join ',')) { throw "Unexpected plan $case" }
    Write-Host "$stage\$case.json  Waves 1-3 on, attached row reuse=$($plan.clothingRowReuse)"
}
if (!$Launch) { return }
if (!(Test-Path "$bin\CoreBridge.Native.asi") -or !(Test-Path "$bin\version.dll")) {
    throw 'Check the isolation loader before starting the benchmark.'
}
$env:TS3_COREBRIDGE_MANIFEST = "$stage\$Launch.json"
$env:TS3_COREBRIDGE_PATCHER_EXE = $exe
$env:TS3_COREBRIDGE_REF_DIR = "$root\extracted\dlls"
$env:TS3_COREBRIDGE_CACHE_DIR = "$stage\cache-attached-$Launch"
& "$PSScriptRoot\launch_isolated.ps1" -Profile benchmark
