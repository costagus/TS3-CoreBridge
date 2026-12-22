[CmdletBinding()]
param([ValidateSet('A','B')][string]$Launch, [switch]$PrepareRuntime)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$src = "$root\src\CoreBridge.Patcher"
$exe = "$src\bin\Release\net8.0\CoreBridge.Patcher.exe"
$stage = "$root\build\fastload-dev\benchmark\wave2"
$utf8 = [Text.UTF8Encoding]::new($false)
if (!(Test-Path $exe)) { throw 'Build CoreBridge.Patcher in Release first.' }

foreach ($case in 'A','B') {
    $dir = "$stage\$case\CoreBridge"
    [void](New-Item -ItemType Directory -Force "$dir\modules")
    $base = Get-Content "$src\CoreBridge\base.json" -Raw | ConvertFrom-Json
    $base.enabledModules = @('fastload')
    $module = Get-Content "$src\CoreBridge\modules\fastload.json" -Raw | ConvertFrom-Json
    foreach ($key in $module.options.PSObject.Properties.Name) {
        $module.options.$key = $key -ne 'skipIntroMovies' -or $case -eq 'B'
    }
    [IO.File]::WriteAllText("$dir\base.json",($base | ConvertTo-Json -Depth 6),$utf8)
    [IO.File]::WriteAllText("$dir\modules\fastload.json",($module | ConvertTo-Json -Depth 6),$utf8)
    & $exe resolve "$dir\base.json" "$stage\$case.json"
    if ($LASTEXITCODE) { throw "Cannot resolve $case" }
    $plan = Get-Content "$stage\$case.json" -Raw | ConvertFrom-Json
    if ($plan.planVersion -notlike '*/fastload@2' -or !$plan.enabled -or ($plan.probes.probeId -join ',') -ne ((@(1..24) + @(55..58)) -join ',')) {
        throw "Unexpected probes for $case"
    }
    foreach ($key in $module.options.PSObject.Properties.Name) {
        if ($key -ne 'timing' -and $plan.$key -ne $module.options.$key) { throw "Bad $key for $case" }
    }
    Write-Host "$stage\$case.json  timing on, managed on, skipIntroMovies=$($case -eq 'B')"
}

$runtime = "$stage\runtime"
$bin = "$runtime\Game\Bin"
$native = "$root\build\native-x86"
$files = 'CoreBridge.Native.asi','version.dll'
if ($PrepareRuntime) {
    if (Test-Path $runtime) { throw "Use a fresh runtime directory. Already exists at $runtime" }
    foreach ($name in $files) {
        if (!(Test-Path "$native\$name")) { throw "Build native x86 Release first ($name)." }
    }
    # Independent copy. No shared writable files or junctions into the installed tree.
    & robocopy "$root\The Sims 3" $runtime /E /XJ /R:0 /W:0 /NFL /NDL /XF CoreBridge.Native.asi version.dll
    if ($LASTEXITCODE -ge 8) { throw "Sandbox copy failed ($LASTEXITCODE)." }
    foreach ($name in $files) { Copy-Item -LiteralPath "$native\$name" -Destination $bin }
    [IO.File]::WriteAllText("$runtime\.prepared", 'wave2', $utf8)
    $global:LASTEXITCODE = 0
}
if (!$Launch) { return }
if (!(Test-Path "$runtime\.prepared")) { throw 'Run with -PrepareRuntime first.' }
foreach ($name in $files) {
    if ((Get-FileHash "$bin\$name").Hash -ne (Get-FileHash "$native\$name").Hash) {
        throw "Stale sandbox $name. Prepare a fresh runtime."
    }
}
if ((Get-FileHash "$bin\TS3W.exe").Hash -ne '10b2423e2368e161774462b0ef1960231ad0af298d564a7bb6a6e78c5e880609') {
    throw 'Wave 2 requires the verified TS3W 1.67 executable.'
}
$docs = "$root\_test_profile\benchmark\Documents"
if (!(Test-Path "$docs\Electronic Arts\The Sims 3\Saves")) { throw 'Missing isolated benchmark profile.' }
$settings = @{
    TS3_COREBRIDGE_PROFILE_DIR = $docs
    TS3_COREBRIDGE_PROFILE_NAME = 'benchmark'
    TS3_COREBRIDGE_MANIFEST = "$stage\$Launch.json"
    TS3_COREBRIDGE_PATCHER_EXE = $exe
    TS3_COREBRIDGE_REF_DIR = "$root\extracted\dlls"
    TS3_COREBRIDGE_CACHE_DIR = "$stage\cache-$Launch"
}
$old = @{}
try {
    foreach ($key in $settings.Keys) {
        $old[$key] = [Environment]::GetEnvironmentVariable($key)
        [Environment]::SetEnvironmentVariable($key,$settings[$key])
    }
    Start-Process -FilePath "$bin\TS3W.exe" -WorkingDirectory $bin
} finally {
    foreach ($key in $old.Keys) { [Environment]::SetEnvironmentVariable($key,$old[$key]) }
}
