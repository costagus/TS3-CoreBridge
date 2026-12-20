# Shared by the packager and the Windows PowerShell 5.1 installers.
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$patcherFiles = @(
    'CoreBridge.Patcher.exe', 'CoreBridge.Patcher.dll',
    'CoreBridge.Patcher.runtimeconfig.json', 'CoreBridge.Patcher.deps.json',
    'Mono.Cecil.dll', 'Mono.Cecil.Rocks.dll'
)
$referenceFiles = @('refs\SimIFace.dll','refs\UI.dll')
$toggleNames = @(
    'lowLodSleepJitter', 'motiveLerp', 'rainHail', 'offCameraRouteFailSkip',
    'houseboatHelmLeavePortFix', 'boatTurnJigSkip', 'lotReactionsIdleSkip',
    'routeStormBackoff', 'alarmFrameBudget', 'routePlanStormBreaker',
    'routeCallbackFollowerReuse', 'emptyDelayedBuffsSkip', 'emptyOpportunitiesSkip',
    'nonResidentialLotScanSkip', 'boundedEnvironmentScores', 'alarmCatchUp', 'reactionRoomShortCircuit'
)
$utf8 = [Text.UTF8Encoding]::new($false, $true)
$receiptFile = 'CoreBridge.SimFluidity.install.json'
$loaderDlls = @('version.dll','dinput8.dll','wininet.dll')
$loaderNames = $loaderDlls + @('TS3Patch.asi','ApexRadiance.asi','Sims3SettingsSetter.asi')
$cachePattern = '^(?:[0-9a-f]{64}_[0-9a-f]{64}\.dll|corebridge_native\.log|tmp_\d+_\d+\.(?:in|out)\.dll|\.tmp_\d+_[0-9a-f]{32}\.dll)$'

function Assert-ReleaseConfig([byte[]]$Bytes) {
    if ($Bytes.Length -lt 3 -or ($Bytes[0] -eq 239 -and $Bytes[1] -eq 187 -and $Bytes[2] -eq 191)) {
        throw 'The release JSON must be UTF-8 without a byte order mark.'
    }
    $cfg = $utf8.GetString($Bytes) | ConvertFrom-Json
    if ($cfg.simFluidityRevision -ne 7 -or $cfg.lowLodSleepTicks -ne 15 -or
        $cfg.enabled -isnot [bool] -or !$cfg.enabled -or $cfg.probes.Count -ne 24 -or
        ($cfg.probes.probeId -join ',') -ne (1..24 -join ',') -or
        @($cfg.probes | Where-Object { $_.enabled -isnot [bool] -or !$_.enabled }).Count) {
        throw 'Expected revision 7, a 15-tick base and 24 enabled probes.'
    }
    foreach ($name in $toggleNames) {
        if ($cfg.$name -isnot [bool] -or !$cfg.$name) { throw "Expected $name to be enabled." }
    }
    if (@($cfg.PSObject.Properties | Where-Object { $_.Value -is [bool] }).Count -ne 18) {
        throw 'Unexpected release toggle count.'
    }
}

function Get-OptionalRegistryValue([string]$Key, [string]$Name) {
    try { Get-ItemPropertyValue -LiteralPath $Key -Name $Name -ErrorAction Stop }
    catch { return } # Missing storefronts and missing values are both normal.
}

function Get-GameCandidates {
    $roots = @($env:ProgramFiles, [Environment]::GetEnvironmentVariable('ProgramFiles(x86)'))
    $steam = @()
    foreach ($root in $roots) {
        if (!$root) { continue }
        foreach ($company in 'EA Games','Origin Games','Electronic Arts') {
            Join-Path $root "$company\The Sims 3"
        }
        $steam += Join-Path $root 'Steam'
    }
    foreach ($key in 'HKCU:\Software\Valve\Steam','HKLM:\SOFTWARE\WOW6432Node\Valve\Steam','HKLM:\SOFTWARE\Valve\Steam') {
        foreach ($name in 'SteamPath','InstallPath') {
            $path = Get-OptionalRegistryValue $key $name
            if ($path) { $steam += $path }
        }
    }
    foreach ($root in ($steam | Select-Object -Unique)) {
        if (![IO.Directory]::Exists($root)) { continue }
        Join-Path $root 'steamapps\common\The Sims 3'
        $vdf = Join-Path $root 'steamapps\libraryfolders.vdf'
        if ([IO.File]::Exists($vdf)) {
            foreach ($line in (Get-Content -LiteralPath $vdf -Encoding UTF8 -ErrorAction SilentlyContinue)) {
                if ($line -match '^\s*"(?:path|\d+)"\s+"([A-Za-z]:[^"]+)"') {
                    [IO.Path]::Combine($Matches[1].Replace('\\','\'), 'steamapps\common\The Sims 3')
                }
            }
        }
    }
    foreach ($base in 'HKLM:\SOFTWARE','HKLM:\SOFTWARE\WOW6432Node','HKCU:\SOFTWARE') {
        foreach ($key in 'Sims\The Sims 3','Electronic Arts\Sims\The Sims 3','Electronic Arts\The Sims 3',
            'EA Games\The Sims 3','Microsoft\Windows\CurrentVersion\Uninstall\Steam App 47890') {
            foreach ($name in 'Install Dir','InstallDir','InstallLocation') {
                $dir = Get-OptionalRegistryValue "$base\$key" $name
                if ($dir) { $dir }
            }
        }
    }
}

function Get-GameBin([string]$Path) {
    if (!$Path) { return }
    $root = [IO.Path]::GetFullPath($Path.Trim().Trim('"')).TrimEnd('\')
    if ($root -match '\\(?:TS3W?|Sims3LauncherW?)\.exe$') { $root = [IO.Path]::GetDirectoryName($root) }
    if ($root -notmatch '\\Game\\Bin$') { $root = [IO.Path]::Combine($root,'Game\Bin') }
    if ([IO.File]::Exists("$root\TS3W.exe") -or [IO.File]::Exists("$root\TS3.exe")) { return $root }
}

function Select-FolderDialog([string]$Description) {
    try {
        $shell = New-Object -ComObject Shell.Application
        $folder = $shell.BrowseForFolder(0, $Description, 0x240)
        if ($folder -and $folder.Self -and $folder.Self.Path) { return $folder.Self.Path }
    } catch { }
}

function Resolve-InstallFolders([string]$Game, [string]$Docs, [bool]$Removing) {
    $prompt = !$Game -and !$Docs
    if (!$prompt -and (!$Game -or !$Docs)) { throw 'Supply both -TargetGameDir and -TargetDocsDir, or neither.' }
    if ($prompt) {
        $options = @(Get-GameCandidates | ForEach-Object { Get-GameBin $_ } |
            Where-Object { $_ -and (!$Removing -or [IO.File]::Exists("$_\$receiptFile")) } | Sort-Object -Unique)
        if ($options.Count -gt 0) {
            Write-Host 'Detected The Sims 3 installations:'
            for ($i = 0; $i -lt $options.Count; $i++) { Write-Host ("  [{0}] {1}" -f ($i+1),$options[$i]) }
            $choice = Read-Host 'Press Enter for [1], type a number, or paste another Sims 3 folder'
            if ([string]::IsNullOrWhiteSpace($choice)) {
                $Game = $options[0]
            } elseif ($choice -match '^\d+$' -and [int]$choice -ge 1 -and [int]$choice -le $options.Count) {
                $Game = $options[[int]$choice-1]
            } else {
                $Game = $choice
            }
        } else {
            Write-Host 'Could not auto-detect your The Sims 3 installation folder.'
            Write-Host 'Opening folder picker (select the "The Sims 3" folder that contains Game\Bin)...'
            $picked = Select-FolderDialog 'Select your The Sims 3 installation folder (contains Game\Bin)'
            if ($picked) {
                $Game = $picked
            } else {
                $Game = Read-Host 'Paste the full path to your The Sims 3 folder (e.g. C:\Games\The Sims 3)'
            }
        }
        $Docs = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'Electronic Arts\The Sims 3'
        Write-Host "Player folder detected at $Docs"
        $custom = Read-Host 'Press Enter to accept, or paste the player folder containing Mods and Saves'
        if ($custom) { $Docs = $custom }
    }
    $binPath = Get-GameBin $Game
    if (!$binPath) { throw 'Could not find Game\Bin\TS3W.exe or TS3.exe. Select the base game installation.' }
    $profilePath = [IO.Path]::GetFullPath($Docs.Trim().Trim('"')).TrimEnd('\')
    if ([IO.Path]::GetFileName($profilePath) -eq 'Documents') {
        $profilePath = Join-Path $profilePath 'Electronic Arts\The Sims 3'
    }
    if (!$profilePath -or $profilePath -eq $binPath -or $profilePath -match '^[A-Za-z]:$') {
        throw 'Choose a separate Sims 3 player folder.'
    }
    if (Get-Process -Name TS3,TS3W,Sims3Launcher,Sims3LauncherW -ErrorAction SilentlyContinue) {
        throw 'Close The Sims 3 and its launcher, then try again.'
    }
    Write-Host "Game files   $binPath"
    Write-Host "Player files $profilePath"
    return @{ Bin=$binPath; Player=$profilePath; Prompt=$prompt }
}

function Get-PayloadMap($Folders) {
    # Fixed destinations only. Never execute paths supplied by an installation receipt.
    $map = [ordered]@{}
    foreach ($leaf in @('CoreBridge.Native.asi','corebridge_patches.json','version.dll')) {
        $map[$leaf] = Join-Path $Folders.Bin $leaf
    }
    foreach ($leaf in ($patcherFiles + $referenceFiles)) { $map[$leaf] = Join-Path $Folders.Bin "CoreBridge.Patcher\$leaf" }
    $map['CoreBridge.Managed.package'] = Join-Path $Folders.Player 'Mods\Packages\CoreBridge.Managed.package'
    $map['Resource.cfg'] = Join-Path $Folders.Player 'Mods\Resource.cfg'
    return $map
}

function Assert-PlainPath([string]$Path) {
    for ($item = $Path; $item; $item = [IO.Path]::GetDirectoryName($item)) {
        if (Test-Path -LiteralPath $item) {
            $info = Get-Item -LiteralPath $item -Force
            if ($info.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "A link or junction needs manual review. No files will be followed through $item"
            }
        }
    }
}

function Remove-EmptyFolder([string]$Path) {
    if ([IO.Directory]::Exists($Path) -and ![IO.Directory]::GetFileSystemEntries($Path).Length) {
        [IO.Directory]::Delete($Path, $false)
        Write-Host "Removed empty folder  $Path"
    }
}
