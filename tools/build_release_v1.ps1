# Run after the three Release builds in docs/03. The inputs are read-only.
# All distribution files are generated from an explicit allowlist.
[CmdletBinding()]
param()
$root = Split-Path -Parent $PSScriptRoot
$templates = Join-Path $PSScriptRoot 'release_v1'
. "$templates\scripts\common.ps1"
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$release = Join-Path $root 'release'
$name = 'TS3_CoreBridge_SimFluidity_v1.0'
$bundle = Join-Path $release $name
$zip = "$bundle.zip"
$patcher = Join-Path $root 'src\CoreBridge.Patcher'
$built = "$patcher\bin\Release\net8.0"
$manual = 'Manual_Install'
$bin = "$manual\Game\Bin"
$loader = "$manual\Optional_ASI_Loader"
$files = [ordered]@{}
$files["$bin\CoreBridge.Native.asi"] = "$root\build\native-x86\CoreBridge.Native.asi"
$files["$loader\version.dll"] = "$root\build\native-x86\version.dll"
$files["$manual\Mods\Packages\CoreBridge.Managed.package"] = "$root\build\managed\CoreBridge.Managed.package"
foreach ($leaf in $patcherFiles) { $files["$bin\CoreBridge.Patcher\$leaf"] = "$built\$leaf" }
$files["$manual\Resource.cfg"] = "$templates\Resource.cfg"
$files["$loader\READ_ME_FIRST.txt"] = "$templates\optional_loader.txt"
foreach ($leaf in 'README.txt','THIRD_PARTY_NOTICES.txt','scripts\common.ps1',
    'scripts\install_simfluidity.ps1','scripts\uninstall_simfluidity.ps1') {
    $files[$leaf] = "$templates\$leaf"
}
$public = @(
    'MOD_PAGE_EN.md', 'branding\corebridge_logo.svg', 'branding\simfluidity_badge.svg',
    'branding\banner_corebridge_simfluidity_v1.svg', 'branding\benchmark_isla_paradiso.svg',
    'branding\benchmark_v1_1_nraas.svg'
)
function Assert-VectorAsset([string]$Path) {
    $source = [IO.File]::ReadAllText($Path, $utf8)
    $doc = [xml]$source
    if ($doc.DocumentElement.LocalName -ne 'svg' -or
        $doc.DocumentElement.NamespaceURI -ne 'http://www.w3.org/2000/svg' -or
        $doc.SelectSingleNode("//*[local-name()='image' or local-name()='feImage' or local-name()='foreignObject']") -or
        $source -match 'data:|base64') { throw "Expected a standalone vector graphic in $Path" }
    $ids = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($id in $doc.SelectNodes('//@id')) {
        if (!$ids.Add($id.Value)) { throw "Duplicate SVG identifier $($id.Value) in $Path" }
    }
    foreach ($link in $doc.SelectNodes("//@*[local-name()='href']")) {
        if (!$link.Value.StartsWith('#') -or !$ids.Contains($link.Value.Substring(1))) {
            throw "External or unresolved SVG link $($link.Value) in $Path"
        }
    }
    foreach ($paint in [regex]::Matches($source,'url\(([^)]+)\)')) {
        $target = $paint.Groups[1].Value
        if (!$target.StartsWith('#') -or !$ids.Contains($target.Substring(1))) {
            throw "External or unresolved SVG paint or filter $target in $Path"
        }
    }
}
foreach ($source in $files.Values) {
    if (![IO.File]::Exists($source) -or (Get-Item -LiteralPath $source).Length -eq 0) {
        throw "Missing build input  $source"
    }
}
foreach ($leaf in $public) {
    if (![IO.File]::Exists("$templates\$leaf")) { throw "Missing public asset  $leaf" }
    if ($leaf.EndsWith('.svg')) { Assert-VectorAsset "$templates\$leaf" }
}
function Assert-PeMachine([string]$Path, [int]$Machine) {
    $bytes = [IO.File]::ReadAllBytes($Path)
    if ([BitConverter]::ToUInt16($bytes,0) -ne 0x5a4d -or
        [BitConverter]::ToUInt16($bytes,([BitConverter]::ToInt32($bytes,60)+4)) -ne $Machine) {
        throw "Unexpected binary architecture  $Path"
    }
}
Assert-PeMachine $files["$bin\CoreBridge.Native.asi"] 0x14c
Assert-PeMachine $files["$loader\version.dll"] 0x14c
Assert-PeMachine "$built\CoreBridge.Patcher.exe" 0x8664
$dbpf = [IO.File]::ReadAllBytes($files["$manual\Mods\Packages\CoreBridge.Managed.package"])
if ([Text.Encoding]::ASCII.GetString($dbpf,0,4) -ne 'DBPF') { throw 'Invalid Managed package header.' }

# Retain original formatting, numeric types and the probe definitions.
$json = [IO.File]::ReadAllText("$patcher\corebridge_patches.json", $utf8)
$dev = $json | ConvertFrom-Json
if ($dev.lowLodSleepTicks -ne 0) { throw 'Expected the development sleep setting to be off.' }
# The v1.0 installer validates its original revision.
$json = $json -replace '("simFluidityRevision"\s*:\s*)6\b','${1}5'
$json = $json -replace '("lowLodSleepTicks"\s*:\s*)0\b','${1}15'
foreach ($key in $toggleNames) {
    if ($dev.$key -isnot [bool] -or $dev.$key) { throw "Expected $key to be off in the development manifest." }
    $json = $json -replace ('("' + $key + '"\s*:\s*)false\b'),'${1}true'
}
$json = $json.Replace("`r`n","`n")
Assert-ReleaseConfig ($utf8.GetBytes($json))
$generated = [ordered]@{}
$generated["$bin\corebridge_patches.json"] = $json
foreach ($action in 'Install','Uninstall') {
    $scriptName = $action.ToLowerInvariant() + '_simfluidity.ps1'
    $generated["$($action)_SimFluidity.bat"] = (@(
        '@echo off','setlocal', "title TS3 CoreBridge - SimFluidity v1.0 - $action",
        ('"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\' + $scriptName + '" %*'),
        'set "status=%ERRORLEVEL%"','if not "%status%"=="0" echo Setup stopped. Review the message above.',
        'if "%~1"=="" echo Press any key to close this window.',
        'if "%~1"=="" pause >nul','exit /b %status%',''
    ) -join "`r`n")
}
$metadata = @($referenceFiles | ForEach-Object { "$bin\CoreBridge.Patcher\$_" })
$relative = @($files.Keys) + @($generated.Keys) + $metadata
foreach ($leaf in $relative) { Assert-PlainPath "$bundle\$leaf" }
foreach ($leaf in $public) { Assert-PlainPath "$release\$leaf" }
Assert-PlainPath $zip
Assert-PlainPath "$zip.sha256"
& "$templates\build_metadata.ps1" "$built\Mono.Cecil.dll" "$bundle\$bin\CoreBridge.Patcher\refs"
foreach ($leaf in (@($files.Keys) + @($generated.Keys))) {
    $dest = Join-Path $bundle $leaf
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest))
    if ($generated.Contains($leaf)) {
        [IO.File]::WriteAllText($dest, $generated[$leaf], $utf8)
    } else {
        [IO.File]::Copy($files[$leaf],$dest,$true)
    }
}
foreach ($leaf in $public) {
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName("$release\$leaf"))
    [IO.File]::Copy("$templates\$leaf","$release\$leaf",$true)
}
# Stable entry order, separators and timestamps. No recursive inclusion of local files.
$stageZip = Join-Path $release ("$name." + [Guid]::NewGuid().ToString('N') + '.tmp')
try {
    $archive = [IO.Compression.ZipFile]::Open($stageZip,[IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($leaf in $relative) {
            $entry = $archive.CreateEntry($leaf.Replace('\','/'), [IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = [DateTimeOffset]::new(2026,1,1,0,0,0,[TimeSpan]::Zero)
            $stream = $entry.Open()
            try {
                $bytes = [IO.File]::ReadAllBytes("$bundle\$leaf")
                $stream.Write($bytes,0,$bytes.Length)
            } finally { $stream.Dispose() }
        }
    } finally { $archive.Dispose() }
    $archive = [IO.Compression.ZipFile]::OpenRead($stageZip)
    try {
        if ($archive.Entries.Count -ne $relative.Count) { throw 'Archive count mismatch.' }
        foreach ($leaf in $relative) {
            $entry = $archive.GetEntry($leaf.Replace('\','/'))
            $inputStream = $entry.Open()
            $buffer = [IO.MemoryStream]::new()
            try {
                $inputStream.CopyTo($buffer)
                if ($leaf -eq "$bin\corebridge_patches.json") { Assert-ReleaseConfig $buffer.ToArray() }
                $buffer.Position = 0
                if ((Get-FileHash -InputStream $buffer).Hash -ne (Get-FileHash -LiteralPath "$bundle\$leaf").Hash) {
                    throw "Archive verification failed for $leaf"
                }
            } finally { $buffer.Dispose(); $inputStream.Dispose() }
        }
    } finally { $archive.Dispose() }
    if (![IO.File]::Exists($zip)) { [IO.File]::Move($stageZip,$zip) }
    elseif ((Get-FileHash -LiteralPath $stageZip).Hash -ne (Get-FileHash -LiteralPath $zip).Hash) {
        [IO.File]::Copy($stageZip,$zip,$true)
    }
} finally {
    if ([IO.File]::Exists($stageZip)) { [IO.File]::Delete($stageZip) }
}
$digest = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$zip.sha256", "$digest  $name.zip" + [Environment]::NewLine, $utf8)
Write-Host "Verified $($relative.Count) ZIP entries, revision 5, 14 optimizations on, 24 probes, UTF-8 without BOM."
Write-Host "Release  $zip"
Write-Host "SHA-256  $digest"
