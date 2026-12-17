param([Parameter(Mandatory)][string]$Bin)

$sku = Join-Path $Bin 'skuversion.txt'
$ea = (Test-Path -LiteralPath $sku -PathType Leaf) -and
    (Select-String -LiteralPath $sku -Pattern '^\s*GameVersion\s*=\s*1\.69\.' -Quiet)

# Some Steam installs also contain a small TS3.exe bootstrapper.
$names = if ($ea) { 'TS3.exe' } else { 'TS3W.exe','TS3.exe' }
foreach ($name in $names) {
    $path = Join-Path $Bin $name
    if (Test-Path -LiteralPath $path -PathType Leaf) { return $path }
}
throw "Missing game executable in $Bin (expected $($names -join ' or '))."
