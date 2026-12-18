[CmdletBinding()]
param([string]$TargetGameDir, [string]$TargetDocsDir)
. "$PSScriptRoot\common.ps1"

Write-Host 'TS3 CoreBridge  |  SimFluidity v1.2  |  Uninstall' -ForegroundColor Cyan
$folders = Resolve-InstallFolders $TargetGameDir $TargetDocsDir $true
$bin = $folders.Bin
$receipt = Join-Path $bin $receiptFile
$cache = Join-Path $bin 'CoreBridgeCache'
Assert-PlainPath $receipt
if (![IO.File]::Exists($receipt)) {
    Write-Host 'No installation receipt found. Nothing was removed. For manual installs, see README.txt.'
    return
}
$record = [IO.File]::ReadAllText($receipt, $utf8) | ConvertFrom-Json
if ($record.Product -notin @('TS3 CoreBridge SimFluidity v1.0','TS3 CoreBridge SimFluidity v1.2') -or $record.Bin -ne $bin -or
    $record.Player -ne $folders.Player -or $record.InstalledProxy -isnot [bool]) {
    throw 'The installation record does not match these folders. Select the original game and player folders.'
}
$map = Get-PayloadMap $folders
Assert-PlainPath $cache
foreach ($entry in $record.Files) {
    if (!$map.Contains($entry.Key) -or $entry.SHA256 -notmatch '^[0-9a-f]{64}$' -or
        ($entry.Key -eq 'version.dll' -and !$record.InstalledProxy)) { throw 'Unexpected entry in the installation receipt.' }
    Assert-PlainPath $map[$entry.Key]
}
if ($folders.Prompt -and (Read-Host 'Remove the recorded SimFluidity installation? [y/N]') -notmatch '^(y|yes)$') {
    Write-Host 'Cancelled. No files changed.'
    return
}
$kept = @()
$mods = Join-Path $folders.Player 'Mods'
foreach ($entry in $record.Files) {
    $path = $map[$entry.Key]
    if (![IO.File]::Exists($path)) { continue }
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $entry.SHA256) {
        $kept += $path
        Write-Warning "Keeping modified file  $path"
        continue
    }
    if ($entry.Key -eq 'Resource.cfg') {
        # This file is shared with mods added after setup, including nested packages.
        $others = @(Get-ChildItem -LiteralPath $mods -Force | Where-Object { $_.Name -notin 'Resource.cfg','Packages' })
        if ($others.Count -or ([IO.Directory]::Exists("$mods\Packages") -and
            [IO.Directory]::GetFileSystemEntries("$mods\Packages").Length)) {
            Write-Host 'Keeping Resource.cfg because other mod files are present.'
            continue
        }
    }
    [IO.File]::Delete($path)
    Write-Host "Removed  $path"
}
if ([IO.Directory]::Exists($cache)) {
    foreach ($file in (Get-ChildItem -LiteralPath $cache -File -Force)) {
        if ($file.Name -match $cachePattern -and $file.Name -notin $record.CacheBefore -and
            !($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            [IO.File]::Delete($file.FullName)
            Write-Host "Cleared  $($file.Name)"
        }
    }
    if (!$record.CacheExisted) { Remove-EmptyFolder $cache }
}
$allowed = @("$bin\CoreBridge.Patcher\refs", "$bin\CoreBridge.Patcher", "$mods\Packages", $mods, $folders.Player)
if ($folders.Player -like '*\Electronic Arts\The Sims 3') {
    $allowed += [IO.Path]::GetDirectoryName($folders.Player)
    $parent = [IO.Path]::GetDirectoryName($allowed[-1])
    if ([IO.Path]::GetFileName($parent) -eq 'Documents') { $allowed += $parent }
}
foreach ($dir in $allowed) {
    if ($dir -in $record.CreatedFolders) { Remove-EmptyFolder $dir }
}
[IO.File]::Delete($receipt)
Write-Host 'Uninstallation finished. Saves were left untouched.' -ForegroundColor Green
if ($kept.Count) { Write-Warning 'Review the modified files listed above before reinstalling.' }
