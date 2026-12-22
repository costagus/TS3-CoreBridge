[CmdletBinding()]
param([switch]$PrepareProfile, [ValidateSet('Control','Timing','UI')][string]$Launch)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. "$root\tools\release_v1\scripts\common.ps1"
$stage = "$root\build\simler90-audit\stage"
$src = "$root\src\CoreBridge.Patcher"
$exe = "$src\bin\Release\net8.0\CoreBridge.Patcher.exe"
$package = "$root\mods-de-outros\simler90GameplayCoreMod-UPDATE242-Retail.package"
$expected = 'B17C42768D04A791EF43A96364CA4E28C9B59922C2AFAE508380129EA00576F0'
if ((Get-FileHash -LiteralPath $package).Hash -ne $expected) { throw 'Unexpected UPDATE242 package.' }
Assert-PlainPath $stage
$utf8 = [Text.UTF8Encoding]::new($false)
function Save-Plan($value, $path) {
    Assert-PlainPath $path
    [IO.File]::WriteAllText($path,($value | ConvertTo-Json -Depth 15),$utf8)
}
foreach ($case in 'Control','Timing','UI') {
    $dir = "$stage\$case\CoreBridge"
    Assert-PlainPath "$dir\modules"
    [void][IO.Directory]::CreateDirectory("$dir\modules")
    $base = Get-Content "$src\CoreBridge\base.json" -Raw | ConvertFrom-Json
    $base.enabledModules = @('casindex','fastload')
    $base.enabled = $case -ne 'Control'
    $base.cache.enabled = $false
    $base.foreignGameplayPolicy = 'skip'
    Save-Plan $base "$dir\base.json"
    foreach ($id in $base.enabledModules) {
        $module = Get-Content "$src\CoreBridge\modules\$id.json" -Raw | ConvertFrom-Json
        foreach ($key in $module.options.PSObject.Properties.Name) {
            $module.options.$key = ($key -eq 'timing') -or ($case -eq 'UI' -and $key -in @(
                'inactiveCategorySkip','hairIconEarlyExit','presetIndexReuse','presetFilterReuse','clothingRowReuse',
                'forceStaticLoading','shortenLoadDismissal','shortenCasExitMinimum'))
        }
        Save-Plan $module "$dir\modules\$id.json"
    }
    & $exe resolve "$dir\base.json" "$dir\resolved.json"
    if ($LASTEXITCODE) { throw "Patcher resolve failed for $case" }
    $plan = Get-Content "$dir\resolved.json" -Raw | ConvertFrom-Json
    $plan.probes = @($plan.probes | Where-Object assembly -in 'UI.dll','ScriptCore.dll')
    if ($plan.probes.Count -ne 40 -or $plan.skipIntroMovies -or $plan.skipUnusedInteractiveData -or
        $plan.bodyTypeIndex -or $plan.ageGenderIndex -or $plan.routePlanStormBreaker) { throw "Unexpected plan for $case" }
    Save-Plan $plan "$stage\$case.json"
    Write-Host "$stage\$case.json"
}

$profile = "$root\_test_profile\simler90-242"
$docs = "$profile\Documents"
$mods = "$docs\Electronic Arts\The Sims 3\Mods"
$packages = "$mods\Packages"
$local = "$packages\$(Split-Path -Leaf $package)"
if ($PrepareProfile) {
    Assert-PlainPath $profile
    if (Test-Path $profile) { throw 'Use a fresh profile. Existing files will not be changed.' }
    [void][IO.Directory]::CreateDirectory($packages)
    [IO.File]::Copy($package,$local)
    [IO.File]::Copy("$root\build\managed\CoreBridge.Managed.package","$packages\CoreBridge.Managed.package")
    [IO.File]::Copy("$root\tools\release_v1\Resource.cfg","$mods\Resource.cfg")
}
if (!$Launch) { return }

# Use only the disposable runtime from the Wave 2 staging script.
$runtime = "$root\build\fastload-dev\benchmark\wave2\runtime"
$bin = "$runtime\Game\Bin"
Assert-PlainPath $local
Assert-PlainPath "$bin\TS3W.exe"
if (!(Test-Path "$runtime\.prepared") -or (Get-FileHash $local).Hash -ne $expected -or
    (Get-FileHash "$bin\TS3W.exe").Hash -ne '10b2423e2368e161774462b0ef1960231ad0af298d564a7bb6a6e78c5e880609') {
    throw 'Prepare the isolated 1.67 runtime and profile first.'
}
foreach ($file in 'CoreBridge.Native.asi','version.dll') {
    Assert-PlainPath "$bin\$file"
    if ((Get-FileHash "$bin\$file").Hash -ne (Get-FileHash "$root\build\native-x86\$file").Hash) {
        throw "Unexpected sandbox $file"
    }
}
if (Get-Process TS3,TS3W,Sims3Launcher,Sims3LauncherW -ErrorAction SilentlyContinue) { throw 'Close the game and launcher first.' }
$start = [Diagnostics.ProcessStartInfo]::new("$bin\TS3W.exe")
$start.WorkingDirectory = $bin
$start.UseShellExecute = $false
$start.EnvironmentVariables['TS3_COREBRIDGE_PROFILE_DIR'] = $docs
$start.EnvironmentVariables['TS3_COREBRIDGE_PROFILE_NAME'] = 'simler90-242'
$start.EnvironmentVariables['TS3_COREBRIDGE_MANIFEST'] = "$stage\$Launch.json"
$start.EnvironmentVariables['TS3_COREBRIDGE_PATCHER_EXE'] = $exe
$start.EnvironmentVariables['TS3_COREBRIDGE_REF_DIR'] = "$root\extracted\dlls"
$start.EnvironmentVariables['TS3_COREBRIDGE_CACHE_DIR'] = "$stage\cache-$Launch"
[void][Diagnostics.Process]::Start($start)
