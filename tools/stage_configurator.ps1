# Assemble a local test payload beside the WPF build. No installer is run.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$templates = "$PSScriptRoot\release_v1"
. "$templates\scripts\common.ps1"
$app = "$root\src\CoreBridge.Configurator\bin\Release\net8.0-windows"
if (!(Test-Path "$app\CoreBridge.Configurator.exe")) { throw 'Build the Configurator in Release first.' }
$payload = "$app\Manual_Install"
$bin = "$payload\Game\Bin"
$built = "$root\src\CoreBridge.Patcher\bin\Release\net8.0"
Assert-PlainPath $payload
if (Test-Path $payload) { throw 'Move the previous Manual_Install folder aside before restaging.' }
$files = @{
    "$bin\CoreBridge.Native.asi" = "$root\build\native-x86\CoreBridge.Native.asi"
    "$payload\Optional_ASI_Loader\version.dll" = "$root\build\native-x86\version.dll"
    "$payload\Mods\Packages\CoreBridge.Managed.package" = "$root\build\managed\CoreBridge.Managed.package"
    "$payload\Resource.cfg" = "$templates\Resource.cfg"
}
foreach ($leaf in $patcherFiles) { $files["$bin\CoreBridge.Patcher\$leaf"] = "$built\$leaf" }
foreach ($item in $files.Values) {
    if (!(Test-Path -LiteralPath $item -PathType Leaf)) { throw "Missing build output $item" }
}
foreach ($file in $files.GetEnumerator()) {
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $file.Key))
    [IO.File]::Copy($file.Value,$file.Key,$false)
}
& "$templates\build_metadata.ps1" "$built\Mono.Cecil.dll" "$bin\CoreBridge.Patcher\refs"
Write-Host "Staged $payload"
