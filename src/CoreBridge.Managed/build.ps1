[CmdletBinding()]
param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = (Resolve-Path (Join-Path $scriptDir "..\..")).Path
$csc20Path = "C:\Windows\Microsoft.NET\Framework\v2.0.50727\csc.exe"
$csc40Path = "C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe"
$refDir = Join-Path $repoRoot "extracted\dlls"
$outDir = Join-Path $repoRoot "build\managed"
$outDll = Join-Path $outDir "CoreBridge.Managed.dll"

$mscorlib = Join-Path $refDir "mscorlib.dll"
$scriptCore = Join-Path $refDir "ScriptCore.dll"
$simIFace = Join-Path $refDir "SimIFace.dll"

foreach ($ref in @($mscorlib, $scriptCore, $simIFace)) {
    if (-not (Test-Path $ref)) {
        throw "Required reference assembly not found: $ref"
    }
}

$csFiles = Get-ChildItem -Path $scriptDir -Filter "*.cs" | Sort-Object Name | ForEach-Object { $_.FullName }
if (-not $csFiles -or $csFiles.Count -eq 0) {
    throw "No C# source files found in $scriptDir"
}

New-Item -ItemType Directory -Force -Path $outDir | Out-Null

$baseArgs = @(
    "/nologo",
    "/noconfig",
    "/nostdlib",
    "/target:library",
    "/optimize+",
    "/warn:4",
    "/out:$outDll",
    "/reference:$mscorlib",
    "/reference:$scriptCore",
    "/reference:$simIFace"
)
if ($Configuration -eq "Debug") {
    $baseArgs += "/debug:pdbonly"
}

$compiled = $false
$usedCompiler = $null

if (Test-Path $csc20Path) {
    try {
        Write-Host "[CoreBridge.Managed] Trying CLR 2.0 compiler: $csc20Path ..."
        $csc20Args = $baseArgs + $csFiles
        & $csc20Path @csc20Args
        if ($LASTEXITCODE -ne 0) {
            throw "csc.exe (v2.0.50727) failed with exit code $LASTEXITCODE"
        }
        $compiled = $true
        $usedCompiler = $csc20Path
    }
    catch [System.Management.Automation.ApplicationFailedException] {
        Write-Warning "[CoreBridge.Managed] Could not launch v2.0.50727\csc.exe ($($_.Exception.Message)). Falling back to v4.0.30319\csc.exe /langversion:ISO-2 with /nostdlib."
    }
}

if (-not $compiled) {
    if (-not (Test-Path $csc40Path)) {
        throw "No usable csc.exe found (tried $csc20Path and $csc40Path)"
    }
    Write-Host "[CoreBridge.Managed] Compiling strict ISO-2 / CLR 2.0 assembly via $csc40Path ..."
    $csc40Args = @("/langversion:ISO-2") + $baseArgs + $csFiles
    & $csc40Path @csc40Args
    if ($LASTEXITCODE -ne 0) {
        throw "csc.exe (v4.0.30319 /langversion:ISO-2) failed with exit code $LASTEXITCODE"
    }
    $usedCompiler = "$csc40Path (/langversion:ISO-2)"
}

if (-not (Test-Path $outDll)) {
    throw "Expected output DLL was not created: $outDll"
}

# Verify PE COR20 header + BSJB CLR 2.0 metadata and absence of v4.0 / System.Core references
$bytes = [System.IO.File]::ReadAllBytes($outDll)
$peOffset = [System.BitConverter]::ToInt32($bytes, 0x3C)
$optOffset = $peOffset + 24
$peMagic = [System.BitConverter]::ToUInt16($bytes, $optOffset)
$comDirOffset = if ($peMagic -eq 0x10B) { $optOffset + 208 } else { $optOffset + 224 }
$comRva = [System.BitConverter]::ToUInt32($bytes, $comDirOffset)
$numSections = [System.BitConverter]::ToUInt16($bytes, $peOffset + 6)
$optHeaderSize = [System.BitConverter]::ToUInt16($bytes, $peOffset + 20)
$secOffset = $optOffset + $optHeaderSize

function Resolve-Rva([uint32]$rva) {
    for ($i = 0; $i -lt $numSections; $i++) {
        $s = $secOffset + ($i * 40)
        $vsz = [System.BitConverter]::ToUInt32($bytes, $s + 8)
        $va = [System.BitConverter]::ToUInt32($bytes, $s + 12)
        $rsz = [System.BitConverter]::ToUInt32($bytes, $s + 16)
        $ra = [System.BitConverter]::ToUInt32($bytes, $s + 20)
        $span = if ($vsz -gt $rsz) { $vsz } else { $rsz }
        if ($rva -ge $va -and $rva -lt ($va + $span)) {
            return [int]($ra + ($rva - $va))
        }
    }
    throw "Failed to map RVA 0x$($rva.ToString('X8')) to file offset"
}

$corOffset = Resolve-Rva $comRva
$corMajor = [System.BitConverter]::ToUInt16($bytes, $corOffset + 4)
$corMinor = [System.BitConverter]::ToUInt16($bytes, $corOffset + 6)
$metaRva = [System.BitConverter]::ToUInt32($bytes, $corOffset + 8)
$metaOffset = Resolve-Rva $metaRva
$bsjbSig = [System.BitConverter]::ToUInt32($bytes, $metaOffset)
if ($bsjbSig -ne 0x424A5342) {
    throw "Invalid CLR metadata signature in $outDll"
}
$verLen = [System.BitConverter]::ToInt32($bytes, $metaOffset + 12)
$bsjbVer = [System.Text.Encoding]::ASCII.GetString($bytes, $metaOffset + 16, $verLen).TrimEnd([char]0)

if ($corMajor -ne 2 -or $bsjbVer -ne "v2.0.50727") {
    throw "Metadata check failed: expected COR20 v2.x / BSJB v2.0.50727, got COR20=$corMajor.$corMinor BSJB='$bsjbVer'"
}

$ascii = [System.Text.Encoding]::ASCII.GetString($bytes)
if ($ascii.IndexOf("v4.0.30319", [System.StringComparison]::Ordinal) -ge 0) {
    throw "Metadata check failed: unexpected v4.0.30319 string in $outDll"
}
if ($ascii.IndexOf("System.Core", [System.StringComparison]::OrdinalIgnoreCase) -ge 0) {
    throw "Metadata check failed: unexpected System.Core reference in $outDll"
}
if ($ascii.IndexOf("System.Private.CoreLib", [System.StringComparison]::OrdinalIgnoreCase) -ge 0) {
    throw "Metadata check failed: unexpected System.Private.CoreLib reference in $outDll"
}

$info = Get-Item $outDll
Write-Host "[CoreBridge.Managed] Built $outDll ($($info.Length) bytes) via $usedCompiler [COR20=$corMajor.$corMinor, BSJB=$bsjbVer]"
