# Supply both paths for unattended setup. TargetDocsDir is the player folder.
[CmdletBinding()]
param([string]$TargetGameDir, [string]$TargetDocsDir)
. "$PSScriptRoot\common.ps1"

Write-Host 'TS3 CoreBridge  |  SimFluidity v1.2  |  Install' -ForegroundColor Cyan
$folders = Resolve-InstallFolders $TargetGameDir $TargetDocsDir $false
$bin = $folders.Bin
$map = Get-PayloadMap $folders
$receipt = Join-Path $bin $receiptFile
$cache = Join-Path $bin 'CoreBridgeCache'
$source = Join-Path (Split-Path -Parent $PSScriptRoot) 'Manual_Install'
$gameSource = Join-Path $source 'Game\Bin'
Assert-PlainPath $receipt
Assert-PlainPath $cache
if (Test-Path -LiteralPath $receipt) { throw 'An installation receipt exists. Uninstall that copy before installing again.' }

$found = @($loaderNames | Where-Object { Test-Path -LiteralPath (Join-Path $bin $_) })
$dlls = @($found | Where-Object { $_ -in $loaderDlls })
if ($dlls.Count -gt 1) {
    Write-Warning "Multiple possible ASI loaders detected ($($dlls -join ', ')). Verify that only one loads ASI plug-ins. Setup will preserve all files."
}
if ('Sims3SettingsSetter.asi' -in $found) {
    Write-Warning 'Sims3SettingsSetter.asi (S3SS) detected. Use one shared 32-bit ASI loader for both plug-ins. The optional CoreBridge proxy loads CoreBridge only. Coexistence has not been live-tested.'
    if (!$dlls.Count) {
        Write-Warning 'No recognized loader DLL found. Verify your loader before playing. An ASI plug-in alone cannot load either mod.'
    }
}
$proxy = $found.Count -eq 0
if ($proxy) {
    Write-Host 'No loader markers found. Setup will add the optional version.dll proxy.'
} else {
    Write-Host ("Preserving existing DLLs and ASI plug-ins  " + ($found -join ', ')) -ForegroundColor Yellow
    Write-Host 'No version.dll will be installed. Check that your loader runs CoreBridge.Native.asi.'
    $map.Remove('version.dll')
}
if (Test-Path -LiteralPath $map['Resource.cfg']) {
    if (![IO.File]::Exists($map['Resource.cfg'])) { throw 'Resource.cfg is not a regular file.' }
    Write-Host 'Keeping your existing Mods\Resource.cfg. Verify it includes Packages/*.package.'
    $map.Remove('Resource.cfg')
}

$items = @()
foreach ($key in $map.Keys) {
    $dest = $map[$key]
    Assert-PlainPath $dest
    if (Test-Path -LiteralPath $dest) { throw "Setup will not overwrite $dest. Review the previous installation first." }
    $from = switch ($key) {
        'version.dll' { "$source\Optional_ASI_Loader\version.dll" }
        'Resource.cfg' { "$source\Resource.cfg" }
        'CoreBridge.Managed.package' { "$source\Mods\Packages\$key" }
        default {
            if ($key -in ($patcherFiles + $referenceFiles)) { "$gameSource\CoreBridge.Patcher\$key" }
            else { "$gameSource\$key" }
        }
    }
    if (![IO.File]::Exists($from)) { throw "Missing release file. Extract the entire ZIP first. Expected $from" }
    $items += [pscustomobject]@{ Key=$key; Source=$from; Hash=(Get-FileHash -LiteralPath $from -Algorithm SHA256).Hash }
}
Assert-ReleaseConfig ([IO.File]::ReadAllBytes("$gameSource\corebridge_patches.json"))
$runtime = [Environment]::GetEnvironmentVariable('ProgramW6432')
if (!$runtime) { $runtime = $env:ProgramFiles }
if (!(Test-Path -Path "$runtime\dotnet\shared\Microsoft.NETCore.App\8.*")) {
    Write-Warning 'Could not detect .NET 8 Runtime x64 in the default folder. Install it before playing.'
}
foreach ($dll in 'msvcp140.dll','vcruntime140.dll') {
    if (![IO.File]::Exists("$env:SystemRoot\SysWOW64\$dll")) {
        Write-Warning 'Install Microsoft Visual C++ v14 Redistributable (x86) before playing.'
        break
    }
}
if ($folders.Prompt -and (Read-Host 'Install to the folders shown above? [y/N]') -notmatch '^(y|yes)$') {
    Write-Host 'Cancelled. No files changed.'
    return
}
$cacheExisted = [IO.Directory]::Exists($cache)
$previousCache = @()
if ($cacheExisted) { $previousCache = @(Get-ChildItem -LiteralPath $cache -Force -File | Select-Object -ExpandProperty Name) }
$created = @()
$installed = @()
$receiptCreated = $false
try {
    foreach ($item in $items) {
        $dest = $map[$item.Key]
        $dir = [IO.Path]::GetDirectoryName($dest)
        $missing = @()
        while (![IO.Directory]::Exists($dir)) {
            $missing = @($dir) + $missing
            $dir = [IO.Path]::GetDirectoryName($dir)
            if (!$dir) { throw 'The target drive is not available.' }
        }
        foreach ($dir in $missing) {
            [void][IO.Directory]::CreateDirectory($dir)
            $created += $dir
        }
        if ($item.Key -eq 'version.dll') {
            foreach ($marker in $loaderNames) {
                if (Test-Path -LiteralPath (Join-Path $bin $marker)) {
                    throw "Loader configuration changed during setup ($marker). Run setup again."
                }
            }
        }
        [IO.File]::Copy($item.Source, $dest, $false)
        $installed += [pscustomobject]@{ Key=$item.Key; SHA256=$item.Hash }
        if ((Get-FileHash -LiteralPath $dest).Hash -ne $item.Hash) { throw "File verification failed for $dest" }
        Write-Host "Installed  $dest"
    }
    $record = [ordered]@{
        Product='TS3 CoreBridge SimFluidity v1.2'; Bin=$bin; Player=$folders.Player
        InstalledUtc=[DateTime]::UtcNow.ToString('o'); InstalledProxy=$proxy; ExistingMarkers=$found
        Files=$installed; CreatedFolders=$created; CacheExisted=$cacheExisted; CacheBefore=$previousCache
    }
    $bytes = $utf8.GetBytes(($record | ConvertTo-Json -Depth 5))
    $stream = [IO.File]::Open($receipt, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
    $receiptCreated = $true
    try { $stream.Write($bytes,0,$bytes.Length) } finally { $stream.Dispose() }
} catch {
    $problem = $_.Exception.Message
    Write-Warning 'Setup did not finish. Rolling back newly added files.'
    if ($receiptCreated) { [IO.File]::Delete($receipt) }
    foreach ($entry in $installed) {
        $dest = $map[$entry.Key]
        if ([IO.File]::Exists($dest) -and (Get-FileHash -LiteralPath $dest).Hash -eq $entry.SHA256) {
            [IO.File]::Delete($dest)
        }
    }
    [array]::Reverse($created)
    foreach ($dir in $created) { Remove-EmptyFolder $dir }
    throw "Installation failed. $problem"
}
Write-Host "Installation receipt  $receipt"
Write-Host 'Installed. Keep this extracted folder for uninstallation.' -ForegroundColor Green
Write-Host 'After starting the game, check Game\Bin\CoreBridgeCache\corebridge_native.log.'
