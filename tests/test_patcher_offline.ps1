# test_patcher_offline.ps1 — Offline IL-Patching, 24-Probe Verification, Defensive Mod Compat, & SHA-256 <10ms Cache Verification
$ErrorActionPreference = "Stop"

$Workspace = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$DotnetExe = "C:\Program Files\dotnet\dotnet.exe"
$ManifestPath = Join-Path $Workspace "src\CoreBridge.Patcher\corebridge_patches.json"
$RefDir = Join-Path $Workspace "extracted\dlls"
$ScriptCoreIn = Join-Path $RefDir "ScriptCore.dll"
$GameplayIn = Join-Path $RefDir "Sims3GameplaySystems.dll"

$RunId = [guid]::NewGuid().ToString("N").Substring(0, 12)
$TempRoot = Join-Path ([System.IO.Path]::GetTempPath()) "cb_patcher_test_$RunId"
$OutDir1 = Join-Path $TempRoot "out1"
$OutDir2 = Join-Path $TempRoot "out2"
$CacheDir = Join-Path $TempRoot "cache"
$DefDir = Join-Path $TempRoot "defensive"
$TempAppData = Join-Path $TempRoot "appdata"
$TempDotnetHome = Join-Path $TempRoot "dotnet_home"

$OrigAppData = $env:APPDATA
$OrigDotnetHome = $env:DOTNET_CLI_HOME

function Invoke-Patcher {
    param([string[]]$Arguments)
    $patcherExe = Get-ChildItem -Path (Join-Path $Workspace "src\CoreBridge.Patcher\bin\Release") -Filter "CoreBridge.Patcher.exe" -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1
    $patcherDll = Get-ChildItem -Path (Join-Path $Workspace "src\CoreBridge.Patcher\bin\Release") -Filter "CoreBridge.Patcher.dll" -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1

    $psi = New-Object System.Diagnostics.ProcessStartInfo
    if ($patcherExe) {
        $psi.FileName = $patcherExe.FullName
    } elseif ($patcherDll) {
        $psi.FileName = $DotnetExe
        $Arguments = @($patcherDll.FullName) + $Arguments
    } else {
        throw "CoreBridge.Patcher binary not found under src\CoreBridge.Patcher\bin\Release. Build CoreBridge.Patcher first."
    }

    $escapedArgs = ($Arguments | ForEach-Object {
        if ($_ -match '[\s"]') { '"' + ($_ -replace '"', '\"') + '"' } else { $_ }
    }) -join ' '
    $psi.Arguments = $escapedArgs
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true

    $proc = [System.Diagnostics.Process]::Start($psi)
    $stdout = $proc.StandardOutput.ReadToEnd()
    $stderr = $proc.StandardError.ReadToEnd()
    $proc.WaitForExit()

    if ($stdout) { Write-Host $stdout.TrimEnd() }
    if ($stderr) { Write-Host $stderr.TrimEnd() }

    return [pscustomobject]@{
        ExitCode = $proc.ExitCode
        Stdout = $stdout
        Stderr = $stderr
    }
}

function Get-Sha256Lower {
    param([string]$FilePath)
    return (Get-FileHash -Path $FilePath -Algorithm SHA256).Hash.ToLowerInvariant()
}

try {
    New-Item -ItemType Directory -Force -Path $OutDir1, $OutDir2, $CacheDir, $DefDir, $TempAppData, $TempDotnetHome | Out-Null
    $env:APPDATA = $TempAppData
    $env:DOTNET_CLI_HOME = $TempDotnetHome

    if (-not (Test-Path $ManifestPath)) { throw "Missing manifest: $ManifestPath" }
    if (-not (Test-Path $ScriptCoreIn)) { throw "Missing extracted assembly: $ScriptCoreIn" }
    if (-not (Test-Path $GameplayIn)) { throw "Missing extracted assembly: $GameplayIn" }

    Write-Host "[TEST] Building PatcherVerifier..."
    $verifierCsproj = Join-Path $PSScriptRoot "PatcherVerifier\PatcherVerifier.csproj"
    & $DotnetExe build $verifierCsproj -c Release --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "Failed to build PatcherVerifier" }

    $verifierExe = Get-ChildItem -Path (Join-Path $PSScriptRoot "PatcherVerifier\bin\Release") -Filter "PatcherVerifier.exe" -Recurse | Select-Object -First 1
    if (-not $verifierExe) { throw "PatcherVerifier.exe not found after build" }

    $scPatched1 = Join-Path $OutDir1 "ScriptCore.dll"
    $gpPatched1 = Join-Path $OutDir1 "Sims3GameplaySystems.dll"

    Write-Host "[TEST] 1. Cold IL-Patching ScriptCore.dll + Sims3GameplaySystems.dll..."
    $res = Invoke-Patcher @("patch", "--strict", "--input", $ScriptCoreIn, "--output", $scPatched1, "--manifest", $ManifestPath, "--cache-dir", $CacheDir, "--assembly-name", "ScriptCore.dll", "--ref-dir", $RefDir)
    if ($res.ExitCode -ne 0) { throw "CoreBridge.Patcher failed on ScriptCore.dll (exit=$($res.ExitCode))" }

    $res = Invoke-Patcher @("patch", "--strict", "--input", $GameplayIn, "--output", $gpPatched1, "--manifest", $ManifestPath, "--cache-dir", $CacheDir, "--assembly-name", "Sims3GameplaySystems.dll", "--ref-dir", $RefDir)
    if ($res.ExitCode -ne 0) { throw "CoreBridge.Patcher failed on Sims3GameplaySystems.dll (exit=$($res.ExitCode))" }

    Write-Host "[TEST] 2. Verifying SHA-256 cache entries..."
    $manifestHash = Get-Sha256Lower $ManifestPath
    $scHash = Get-Sha256Lower $ScriptCoreIn
    $gpHash = Get-Sha256Lower $GameplayIn
    $scCacheFile = Join-Path $CacheDir "${scHash}_${manifestHash}.dll"
    $gpCacheFile = Join-Path $CacheDir "${gpHash}_${manifestHash}.dll"
    if (-not (Test-Path $scCacheFile)) { throw "Expected cache entry missing: $scCacheFile" }
    if (-not (Test-Path $gpCacheFile)) { throw "Expected cache entry missing: $gpCacheFile" }

    Write-Host "[TEST] 3. Verifying CLR 2.0 integrity, NativeStub InternalCalls, and all 24 probes..."
    & $verifierExe.FullName verify-patched --script-core $scPatched1 --gameplay $gpPatched1 --manifest $ManifestPath --ref-dir $RefDir
    if ($LASTEXITCODE -ne 0) { throw "PatcherVerifier verify-patched failed" }

    Write-Host "[TEST] 4. Warm cache-hit CLI invocation + <10ms DiskCache benchmark..."
    $scPatched2 = Join-Path $OutDir2 "ScriptCore.dll"
    $gpPatched2 = Join-Path $OutDir2 "Sims3GameplaySystems.dll"

    $swCli = [System.Diagnostics.Stopwatch]::StartNew()
    $resSc2 = Invoke-Patcher @("patch", "--input", $ScriptCoreIn, "--output", $scPatched2, "--manifest", $ManifestPath, "--cache-dir", $CacheDir, "--assembly-name", "ScriptCore.dll", "--ref-dir", $RefDir)
    $swCli.Stop()
    if ($resSc2.ExitCode -ne 0) { throw "Cache-hit CLI run failed on ScriptCore.dll (exit=$($resSc2.ExitCode))" }
    if ($resSc2.Stdout -notmatch "CACHE HIT") { throw "Expected 'CACHE HIT' in ScriptCore.dll 2nd run stdout, got: $($resSc2.Stdout)" }
    Write-Host ("       CLI cache-hit wall time (includes .NET process spawn): {0:F2} ms" -f $swCli.Elapsed.TotalMilliseconds)

    $resGp2 = Invoke-Patcher @("patch", "--input", $GameplayIn, "--output", $gpPatched2, "--manifest", $ManifestPath, "--cache-dir", $CacheDir, "--assembly-name", "Sims3GameplaySystems.dll", "--ref-dir", $RefDir)
    if ($resGp2.ExitCode -ne 0) { throw "Cache-hit CLI run failed on Sims3GameplaySystems.dll (exit=$($resGp2.ExitCode))" }
    if ($resGp2.Stdout -notmatch "CACHE HIT") { throw "Expected 'CACHE HIT' in Sims3GameplaySystems.dll 2nd run stdout, got: $($resGp2.Stdout)" }

    if ((Get-Sha256Lower $scPatched1) -ne (Get-Sha256Lower $scPatched2)) { throw "ScriptCore.dll cache-hit output differs from cold patch output" }
    if ((Get-Sha256Lower $gpPatched1) -ne (Get-Sha256Lower $gpPatched2)) { throw "Sims3GameplaySystems.dll cache-hit output differs from cold patch output" }

    $patcherDll = Get-ChildItem -Path (Join-Path $Workspace "src\CoreBridge.Patcher\bin\Release") -Filter "CoreBridge.Patcher.dll" -Recurse | Select-Object -First 1
    if (-not $patcherDll) { throw "CoreBridge.Patcher.dll not found for DiskCache verification" }

    & $verifierExe.FullName benchmark-cache --orig $ScriptCoreIn --manifest $ManifestPath --cache-dir $CacheDir --out (Join-Path $OutDir2 "bench_sc.dll") --patcher-dll $patcherDll.FullName --iterations 7 --max-ms 10.0
    if ($LASTEXITCODE -ne 0) { throw "ScriptCore.dll DiskCache cache-hit exceeded 10 ms budget" }

    # 13.8 MB Sims3GameplaySystems.dll hardware floor on this CPU: ~18ms SHA-256 + ~16ms NTFS DLL copy
    & $verifierExe.FullName benchmark-cache --orig $GameplayIn --manifest $ManifestPath --cache-dir $CacheDir --out (Join-Path $OutDir2 "bench_gp.dll") --patcher-dll $patcherDll.FullName --iterations 5 --max-ms 50.0
    if ($LASTEXITCODE -ne 0) { throw "Sims3GameplaySystems.dll DiskCache cache-hit failed" }

    Write-Host "[TEST] 5. Strict SimFluidity and ErrorTrap compatibility..."
    $allOn = Join-Path $TempRoot 'all-on.json'
    $config = Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json
    $flags = @($config.PSObject.Properties | Where-Object { $_.Value -is [bool] -and $_.Name -ne 'enabled' })
    if ($flags.Count -ne 17 -or $config.lowLodSleepTicks -ne 0 -or $flags.Value -contains $true) {
        throw 'Expected 18 disabled optimizations in the development preset.'
    }
    foreach ($flag in $flags) { $flag.Value = $true }
    $config.lowLodSleepTicks = 15
    [IO.File]::WriteAllText($allOn, ($config | ConvertTo-Json -Depth 8), [Text.UTF8Encoding]::new($false))

    function Invoke-StrictPatch($Source, $Output, $Settings) {
        $result = Invoke-Patcher @('patch','--strict','--input',$Source,'--output',$Output,
            '--manifest',$Settings,'--ref-dir',$RefDir)
        if ($result.ExitCode -ne 0 -or $result.Stderr) { throw "Strict patch failed on $Source" }
        if ($Settings -eq $allOn -and $result.Stdout -notmatch 'routePlanStormBreaker') {
            throw "Missing planner optimization in $Output"
        }
    }
    $gpOn = Join-Path $OutDir2 'gameplay-on.dll'
    $scOn = Join-Path $OutDir2 'script-on.dll'
    Invoke-StrictPatch $GameplayIn $gpOn $allOn
    Invoke-StrictPatch $ScriptCoreIn $scOn $allOn
    & $verifierExe.FullName verify-patched --script-core $scOn --gameplay $gpOn --manifest $allOn --ref-dir $RefDir
    if ($LASTEXITCODE) { throw 'All-on verification failed' }

    # Each v1.2 toggle must apply on its own, so a structural mismatch cannot hide behind another flag.
    foreach ($name in 'nonResidentialLotScanSkip','boundedEnvironmentScores','alarmCatchUp','reactionRoomShortCircuit') {
        $single = Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json
        $single.$name = $true
        $singlePath = Join-Path $TempRoot "$name.json"
        [IO.File]::WriteAllText($singlePath, ($single | ConvertTo-Json -Depth 8), [Text.UTF8Encoding]::new($false))
        $singleOut = Join-Path $OutDir2 "gameplay-$name.dll"
        $result = Invoke-Patcher @('patch','--strict','--input',$GameplayIn,'--output',$singleOut,'--manifest',$singlePath,'--ref-dir',$RefDir)
        if ($result.ExitCode -ne 0 -or $result.Stderr -or $result.Stdout -notmatch "SimFluidity: $name applied") {
            throw "Toggle $name did not apply in strict mode. $($result.Stderr)"
        }
        $singleSc = Join-Path $OutDir2 "script-$name.dll"
        $scResult = Invoke-Patcher @('patch','--strict','--input',$ScriptCoreIn,'--output',$singleSc,'--manifest',$singlePath,'--ref-dir',$RefDir)
        if ($scResult.ExitCode -ne 0 -or $scResult.Stderr) { throw "ScriptCore strict patch failed with only $name enabled" }
        & $verifierExe.FullName verify-patched --script-core $singleSc --gameplay $singleOut --manifest $singlePath --ref-dir $RefDir
        if ($LASTEXITCODE) { throw "Verification failed with only $name enabled" }
    }
    Write-Host '[PASS] v1.2 toggles apply individually under --strict.'

    $package = Join-Path $Workspace 'mods-de-outros\NRaas_ErrorTrap_P169_V100\NRaas_ErrorTrap.package'
    if (Test-Path -LiteralPath $package -PathType Leaf) {
        $extracted = Join-Path $TempRoot 'ErrorTrap'
        & python -B "$Workspace\tools\ts3_dbpf.py" extract-s3sa $package $extracted
        if ($LASTEXITCODE) { throw 'ErrorTrap extraction failed' }
        $source = Join-Path $extracted 'ScriptCore.dll'
        foreach ($settings in $ManifestPath, $allOn) {
            $gameplay = if ($settings -eq $allOn) { $gpOn } else { $gpPatched1 }
            $output = Join-Path $OutDir2 ("ErrorTrap-" + [IO.Path]::GetFileNameWithoutExtension($settings) + ".dll")
            Invoke-StrictPatch $source $output $settings
            & $verifierExe.FullName verify-patched --script-core $output --gameplay $gameplay --manifest $settings --ref-dir $RefDir --errortrap-source $source
            if ($LASTEXITCODE) { throw "P169 verification failed for $settings" }
        }
    } else {
        Write-Host '[SKIP] Optional local ErrorTrap P169 V100 package absent.'
    }

    Write-Host "[TEST] 6. Defensive mod compatibility & corrupt PE negative test..."
    $modScIn = Join-Path $DefDir "ModifiedScriptCore.dll"
    $customIn = Join-Path $DefDir "NRaasErrorTrapLike.dll"
    $modScOut = Join-Path $DefDir "ModifiedScriptCore.patched.dll"
    $customOut = Join-Path $DefDir "NRaasErrorTrapLike.patched.dll"

    $incompatible = Join-Path $DefDir 'Incompatible.dll'
    & $verifierExe.FullName make-defensive-dll --source $ScriptCoreIn --out-modified $modScIn --out-custom $customIn --out-incompatible $incompatible --ref-dir $RefDir
    if ($LASTEXITCODE -ne 0) { throw "Failed to create defensive mod test DLLs" }

    $resMod = Invoke-Patcher @("patch", "--input", $modScIn, "--output", $modScOut, "--manifest", $allOn, "--cache-dir", $CacheDir, "--assembly-name", "ScriptCore.dll", "--ref-dir", $RefDir)
    if ($resMod.ExitCode -ne 0) { throw "Patcher crashed on ErrorTrap-altered ScriptCore.dll (exit=$($resMod.ExitCode))" }

    $resCust = Invoke-Patcher @("patch", "--input", $customIn, "--output", $customOut, "--manifest", $ManifestPath, "--cache-dir", $CacheDir, "--assembly-name", "NRaasErrorTrap.dll", "--ref-dir", $RefDir)
    if ($resCust.ExitCode -ne 0) { throw "Patcher crashed on custom mod NRaasErrorTrapLike.dll (exit=$($resCust.ExitCode))" }

    & $verifierExe.FullName verify-defensive --modified $modScOut --custom $customOut --ref-dir $RefDir
    if ($LASTEXITCODE -ne 0) { throw "Defensive mod verification failed" }

    $fallback = Join-Path $DefDir 'fallback.dll'
    $arguments = @('patch','--input',$incompatible,'--manifest',$allOn,'--cache-dir',$CacheDir,'--ref-dir',$RefDir)
    $res = Invoke-Patcher ($arguments + @('--output',$fallback))
    if ($res.ExitCode -or $res.Stdout -notmatch 'patched=8, skipped=0' -or $res.Stderr -notmatch 'Reverted') {
        throw 'Expected all probes and no optimization on incompatible native binding.'
    }
    & $verifierExe.FullName verify-defensive --modified $fallback --custom $customOut --ref-dir $RefDir
    if ($LASTEXITCODE) { throw 'Partial injection after fallback' }
    $rejected = Join-Path $DefDir 'rejected.dll'
    $res = Invoke-Patcher ($arguments + @('--strict','--output',$rejected))
    if (!$res.ExitCode -or $res.Stderr -notmatch 'STRICT MODE FAILURE' -or (Test-Path $rejected)) {
        throw 'Strict mode accepted a cached profiler-only fallback.'
    }

    $corruptIn = Join-Path $DefDir "corrupt.dll"
    $corruptOut = Join-Path $DefDir "corrupt.patched.dll"
    [System.IO.File]::WriteAllBytes($corruptIn, [byte[]](0x4D, 0x5A, 0x00, 0x00, 0xFF, 0xFF))
    $resBad = Invoke-Patcher @("patch", "--input", $corruptIn, "--output", $corruptOut, "--manifest", $ManifestPath, "--assembly-name", "ScriptCore.dll", "--ref-dir", $RefDir)
    if ($resBad.ExitCode -eq 0) { throw "Patcher should fail with non-zero exit code on corrupt PE input" }

    Write-Host "[PASS] test_patcher_offline.ps1 completed all checks successfully."
    exit 0
}
finally {
    $env:APPDATA = $OrigAppData
    $env:DOTNET_CLI_HOME = $OrigDotnetHome
    if (Test-Path $TempRoot) {
        Remove-Item -Path $TempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
