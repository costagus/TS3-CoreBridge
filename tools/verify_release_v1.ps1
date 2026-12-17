# Exercise only the extracted release in isolated temporary player and game folders.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root = Split-Path -Parent $PSScriptRoot
$zip = Join-Path $root 'release\TS3_CoreBridge_SimFluidity_v1.0.zip'
if ((Get-FileHash -LiteralPath $zip).Hash -ne ([IO.File]::ReadAllText("$zip.sha256") -split '\s+')[0]) {
    throw 'ZIP checksum mismatch.'
}
function Get-TreeFingerprint([string]$Folder) {
    @(Get-ChildItem -LiteralPath $Folder -Force -Recurse | ForEach-Object {
        if ($_.PSIsContainer) { $_.FullName }
        else { $_.FullName + ' ' + (Get-FileHash -LiteralPath $_.FullName).Hash }
    } | Sort-Object) -join '|'
}
$temp = (Resolve-Path -LiteralPath $env:TEMP).ProviderPath.TrimEnd('\')
$id = 'SimFluidity-' + [guid]::NewGuid().ToString('N')
$work = Join-Path $temp $id
[void](New-Item -ItemType Directory -Path $work)
$pkg = Join-Path $work 'Extracted release'
[IO.Compression.ZipFile]::ExtractToDirectory($zip,$pkg)
$manual = "$pkg\Manual_Install"
$binSource = "$manual\Game\Bin"
. "$pkg\scripts\common.ps1"
Assert-ReleaseConfig ([IO.File]::ReadAllBytes("$binSource\corebridge_patches.json"))
if ((Test-Path -LiteralPath "$binSource\version.dll") -or
    (Get-ChildItem -LiteralPath $pkg -Recurse -Filter '*.pdb')) { throw 'Unexpected proxy or debug file.' }

function Invoke-FixtureSetup([string]$Action, [string]$RunningGame) {
    # Model only the temporary installation. Never stop the player's game.
    function Get-Process {
        [CmdletBinding()]
        param([string[]]$Name)
        if ($RunningGame -and $RunningGame -in $Name) {
            [pscustomobject]@{ ProcessName = $RunningGame }
        }
    }
    & "$pkg\scripts\${Action}_simfluidity.ps1" -TargetGameDir $game -TargetDocsDir $docs 6>$null
}

foreach ($scenario in 'clean','version.dll','dinput8.dll','TS3Patch.asi','ApexRadiance.asi','changed proxy') {
    $case = Join-Path $work $scenario
    $game = "$case\The Sims 3"
    $bin = "$game\Game\Bin"
    $cache = "$bin\CoreBridgeCache"
    $docs = "$case\Documents"
    $profile = "$docs\Electronic Arts\The Sims 3"
    $marker = $scenario -in $loaderNames
    [void][IO.Directory]::CreateDirectory($bin)
    $hostName = if ($scenario -in 'clean','version.dll','ApexRadiance.asi') { 'TS3' } else { 'TS3W' }
    [IO.File]::WriteAllText("$bin\$hostName.exe",'Game fixture')
    if ($marker) {
        [void][IO.Directory]::CreateDirectory($cache)
        [void][IO.Directory]::CreateDirectory("$profile\Mods\Packages")
        [void][IO.Directory]::CreateDirectory("$profile\Saves")
        foreach ($path in "$bin\$scenario","$bin\d3d9.dll","$cache\tmp_1_2.in.dll","$cache\user.txt",
                "$profile\Mods\Resource.cfg","$profile\Mods\Packages\Other.package","$profile\Saves\Slot.sims3") {
            [IO.File]::WriteAllText($path,'Keep this unchanged')
        }
        $docs = $profile
    }
    $before = Get-TreeFingerprint $case
    try {
        Invoke-FixtureSetup 'install' $hostName
        throw "Installer accepted a running $hostName"
    } catch {
        if ($_.Exception.Message -notlike 'Close The Sims 3*') { throw }
    }
    if ((Get-TreeFingerprint $case) -cne $before) { throw 'Blocked install changed files.' }
    Invoke-FixtureSetup 'install'
    $record = [IO.File]::ReadAllText("$bin\$receiptFile") | ConvertFrom-Json
    if ($record.InstalledProxy -eq $marker -or ($record.Files.Key -contains 'version.dll') -eq $marker) {
        throw "Incorrect proxy ownership for $scenario"
    }
    if ($marker) {
        if ([IO.File]::ReadAllText("$bin\$scenario") -ne 'Keep this unchanged' -or
            [IO.File]::Exists("$bin\version.dll") -ne ($scenario -eq 'version.dll') -or
            [IO.File]::ReadAllText("$profile\Mods\Resource.cfg") -ne 'Keep this unchanged') {
            throw "Existing files disturbed in $scenario"
        }
    } elseif ((Get-FileHash "$bin\version.dll").Hash -ne (Get-FileHash "$manual\Optional_ASI_Loader\version.dll").Hash -or
        (Get-FileHash "$profile\Mods\Resource.cfg").Hash -ne (Get-FileHash "$manual\Resource.cfg").Hash) {
        throw 'Missing or incorrect loader or Resource.cfg.'
    }
    foreach ($file in (Get-ChildItem -LiteralPath $binSource -File -Recurse)) {
        $leaf = $file.FullName.Substring($binSource.Length)
        if ((Get-FileHash -LiteralPath "$bin$leaf").Hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash) {
            throw "Installed file mismatch for $leaf"
        }
    }
    if ((Get-FileHash "$profile\Mods\Packages\CoreBridge.Managed.package").Hash -ne
        (Get-FileHash "$manual\Mods\Packages\CoreBridge.Managed.package").Hash) { throw 'Incorrect package.' }
    [void][IO.Directory]::CreateDirectory($cache)
    $hash = 'a' * 64
    foreach ($name in "$($hash)_$hash.dll",'corebridge_native.log','tmp_23_42.out.dll') {
        [IO.File]::WriteAllText("$cache\$name",'Test cache')
    }
    if ($scenario -eq 'changed proxy') { [IO.File]::WriteAllText("$bin\version.dll",'Replacement loader') }
    Invoke-FixtureSetup 'uninstall'
    if ($scenario -eq 'changed proxy') {
        if ([IO.File]::ReadAllText("$bin\version.dll") -ne 'Replacement loader') { throw 'Lost replacement loader.' }
        [IO.File]::Delete("$bin\version.dll") # Discard only our replacement fixture before comparing.
    }
    if ((Get-TreeFingerprint $case) -cne $before) { throw "File or folder mismatch after removal in $case" }
    Write-Host "PASS  $scenario  |  proxy ownership, payload, cache and original tree verified"
}
# Keep a failed case for diagnosis. Only remove this run's successful test fixture.
$resolved = (Resolve-Path -LiteralPath $work).ProviderPath
if ([IO.Path]::GetDirectoryName($resolved) -ne $temp -or [IO.Path]::GetFileName($resolved) -ne $id) {
    throw 'Temporary folder mismatch.'
}
Remove-Item -LiteralPath $resolved -Recurse -Force
Write-Host 'All checks passed.'
