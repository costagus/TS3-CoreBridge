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

    & python "$PSScriptRoot/test_compare_cas_ab.py"
    if ($LASTEXITCODE) { throw 'CAS comparison tests failed' }

    $base = Join-Path $TempRoot 'CoreBridge\base.json'
    Copy-Item "$Workspace\src\CoreBridge.Patcher\CoreBridge" $TempRoot -Recurse
    $cas = Join-Path $TempRoot 'CoreBridge\modules\casindex.json'
    $resolved = Join-Path $TempRoot 'resolved.json'
    $utf8 = [Text.UTF8Encoding]::new($false)
    $legacy = Join-Path $TempRoot 'corebridge_patches.json'
    $casCache = Join-Path $TempRoot 'module-cache'
    function Resolve-TestPlan {
        $run = Invoke-Patcher @('resolve',$base,$resolved)
        if ($run.ExitCode) { throw 'Plan resolution failed' }
        return (Get-Content $resolved -Raw | ConvertFrom-Json)
    }
    foreach ($file in Get-ChildItem "$TempRoot/CoreBridge" -Recurse -Filter '*.json') {
        $raw = [IO.File]::ReadAllBytes($file.FullName)
        if ([BitConverter]::ToString($raw,0,3) -eq 'EF-BB-BF') { throw "BOM in $file" }
        [void][Text.UTF8Encoding]::new($false,$true).GetString($raw)
    }
    $defaults = Resolve-TestPlan
    if ($defaults.probes.Count -ne 24 -or $defaults.clothingRowReuse -or $defaults.presetIndexReuse -or $defaults.presetFilterReuse -or $defaults.bodyTypeIndex -or $defaults.ageGenderIndex -or $defaults.hairIconEarlyExit -or $defaults.inactiveCategorySkip -or $defaults.lowLodSleepTicks) { throw 'Unexpected module defaults' }
    Copy-Item $allOn $legacy
    $merged = Resolve-TestPlan
    if ($merged.alarmCatchUp -or $merged.lowLodSleepTicks) { throw 'Explicit false/zero lost' }
    $sim = Join-Path $TempRoot 'CoreBridge\modules\simfluidity.json'
    [IO.File]::WriteAllText($sim,'{"id":"simfluidity","revision":1,"schemaVersion":1,"options":{}}',$utf8)
    $merged = Resolve-TestPlan
    if (!$merged.alarmCatchUp -or $merged.lowLodSleepTicks -ne 15) { throw 'Legacy options lost' }
    $original = Get-Content $cas -Raw
    [IO.File]::WriteAllText($cas,($original.Replace('"timing": false','"timing": true, "timing": false')),$utf8)
    if (!(Invoke-Patcher @('resolve',$base,$resolved)).ExitCode) { throw 'Duplicate key accepted' }
    $options = $original | ConvertFrom-Json
    $hashes = @()
    if ($options.revision -ne 4) { throw 'Unexpected CAS revision' }
    $options.revision = 3
    [IO.File]::WriteAllText($cas,($options | ConvertTo-Json -Depth 6),$utf8)
    if (!(Invoke-Patcher @('resolve',$base,$resolved)).ExitCode) { throw 'Stale CAS descriptor accepted' }
    $options.revision = 4
    $cases = 'off','timing','bodyTypeIndex','ageGenderIndex','inactiveCategorySkip','hairIconEarlyExit','presetIndexReuse','presetFilterReuse','clothingRowReuse','all'
    foreach ($case in $cases) {
        foreach ($key in $options.options.PSObject.Properties.Name) {
            $options.options.$key = $case -eq 'all' -or $case -eq $key
        }
        [IO.File]::WriteAllText($cas,($options | ConvertTo-Json -Depth 6),$utf8)
        $plan = Resolve-TestPlan
        $hashes += Get-Sha256Lower $resolved
        if ($plan.probes.Count -ne (24 + 30 * [int]$options.options.timing)) { throw 'CAS probe count' }
        foreach ($assembly in 'Sims3GameplaySystems.dll','UI.dll') {
            $output = Join-Path $OutDir2 "$case-$assembly"
            $run = Invoke-Patcher @('patch','--strict','--input',"$RefDir\$assembly",'--manifest',$base,
                '--output',$output,'--cache-dir',$casCache,'--ref-dir',$RefDir)
            if ($run.ExitCode) { throw "Strict patch failed for $case $assembly $($run.Stderr)" }
            if ($assembly -eq 'UI.dll' -and !$options.options.timing -and !$plan.inactiveCategorySkip -and !$plan.hairIconEarlyExit -and !$plan.presetIndexReuse -and !$plan.presetFilterReuse -and !$plan.clothingRowReuse) {
                if ((Get-Sha256Lower $output) -ne (Get-Sha256Lower "$RefDir\$assembly")) { throw 'Unexpected UI rewrite' }
            } elseif ($run.ExitCode -or $run.Stderr) { throw "CAS patch failed for $case $assembly" }
            & $verifierExe.FullName verify-cas --input $output --index $plan.bodyTypeIndex --timing $options.options.timing --age $plan.ageGenderIndex --clothing $plan.inactiveCategorySkip --hair $plan.hairIconEarlyExit --presetIndex $plan.presetIndexReuse --presetFilter $plan.presetFilterReuse --reuse $plan.clothingRowReuse
            if ($LASTEXITCODE) { throw 'CAS verification failed' }
        }
    }
    if (($hashes | Select-Object -Unique).Count -ne $cases.Count -or @(Get-ChildItem $casCache -Filter '*.dll').Count -ne (2 * $cases.Count)) {
        throw 'Module cache collision'
    }
    & $DotnetExe run --project "$PSScriptRoot\EquivalenceTests" -c Release -- --grid "$OutDir2\all-UI.dll"
    if ($LASTEXITCODE) { throw 'Emitted grid equivalence failed' }
    $fastPath = "$TempRoot\CoreBridge\modules\fastload.json"
    $fastOriginal = Get-Content $fastPath -Raw
    $fast = $fastOriginal | ConvertFrom-Json
    $keys = @($fast.options.PSObject.Properties.Name)
    if ($fast.revision -ne 2 -or $keys.Count -ne 6 -or @($keys | Where-Object { $fast.options.$_ }).Count) {
        throw 'Unexpected FastLoad defaults'
    }
    $fast.revision = 1
    [IO.File]::WriteAllText($fastPath,($fast | ConvertTo-Json -Depth 5),$utf8)
    if (!(Invoke-Patcher @('resolve',$base,$resolved)).ExitCode) { throw 'Stale FastLoad revision accepted' }
    $fast.revision = 2
    $allCas = Get-Content $cas -Raw
    [IO.File]::WriteAllText($cas,$original,$utf8)
    foreach ($case in (@('off') + $keys + @('all','mixed'))) {
        if ($case -eq 'mixed') { [IO.File]::WriteAllText($cas,$allCas,$utf8) }
        foreach ($key in $keys) { $fast.options.$key = $case -in 'all','mixed',$key }
        [IO.File]::WriteAllText($fastPath,($fast | ConvertTo-Json -Depth 5),$utf8)
        $plan = Resolve-TestPlan
        if ($plan.planVersion -notmatch '/fastload@2(/|$)' -or
            $plan.skipIntroMovies -ne ($case -in 'skipIntroMovies','all','mixed')) { throw "Bad native flag $case" }
        $expected = 24 + 4 * [int]$fast.options.timing + 30 * [int]($case -eq 'mixed')
        if ($plan.probes.Count -ne $expected -or !$plan.alarmCatchUp) { throw "Bad FastLoad merge $case" }
        foreach ($assembly in 'UI.dll','Sims3GameplaySystems.dll') {
            $out = "$OutDir2\load-$case-$assembly"
            $result = Invoke-Patcher @('patch','--strict','--input',"$RefDir\$assembly",'--manifest',$base,
                '--output',$out,'--ref-dir',$RefDir)
            if ($result.ExitCode) { throw "FastLoad $case $assembly $($result.Stderr)" }
            if ($case -in 'off','skipIntroMovies' -and $assembly -eq 'UI.dll') {
                if ((Get-Sha256Lower $out) -ne (Get-Sha256Lower "$RefDir\UI.dll")) { throw 'FastLoad off rewrote UI' }
            } elseif ($result.Stderr) { throw $result.Stderr }
            & $verifierExe.FullName verify-load --input $out --plan $resolved
            if ($LASTEXITCODE) { throw "FastLoad IL failed for $case $assembly" }
        }
    }
    & $DotnetExe run --project "$PSScriptRoot\EquivalenceTests" -c Release --no-build -- --fastload $OutDir2
    if ($LASTEXITCODE) { throw 'FastLoad emitted equivalence failed' }
    foreach ($flag in $keys | Where-Object { $_ -notin 'timing','skipIntroMovies' }) {
        $changed = "$DefDir\load-$flag.dll"
        & $verifierExe.FullName verify-load --input "$RefDir\UI.dll" --fixture $changed --flag $flag
        if ($LASTEXITCODE) { throw "Bad fixture $flag" }
        $params = @('patch','--input',$changed,'--assembly-name','UI.dll','--manifest',$base,'--ref-dir',$RefDir)
        $partial = Invoke-Patcher ($params + @('--output',"$DefDir\partial-$flag.dll"))
        if ($partial.ExitCode -or $partial.Stderr -notmatch "FastLoad skipped: unexpected layout for $flag" -or
            $partial.Stdout -notmatch 'presetFilterReuse applied') { throw "Failed isolation $flag $($partial.Stderr)" }
        $strictOut = "$DefDir\reject-$flag.dll"
        if (!(Invoke-Patcher ($params + @('--strict','--output',$strictOut))).ExitCode -or (Test-Path $strictOut)) {
            throw "Accepted divergent $flag"
        }
    }
    $changed = "$DefDir\load-model.dll"
    & $verifierExe.FullName verify-load --input $GameplayIn --fixture $changed --flag skipUnusedInteractiveData
    if ($LASTEXITCODE) { throw 'Bad FastLoad gameplay fixture' }
    $foreignOut = "$DefDir\load-foreign.dll"
    $argsLoad = @('patch','--input',$changed,'--assembly-name','Sims3GameplaySystems.dll','--manifest',$base,'--ref-dir',$RefDir)
    $guarded = Invoke-Patcher ($argsLoad + @('--output',$foreignOut))
    if ($guarded.ExitCode -or $guarded.Stderr -notmatch 'policy=skip' -or
        (Get-Sha256Lower $changed) -ne (Get-Sha256Lower $foreignOut)) { throw 'FastLoad bypassed foreign guard' }
    if (!(Invoke-Patcher ($argsLoad + @('--strict','--output',"$DefDir\load-refused.dll"))).ExitCode) {
        throw 'FastLoad accepted a modified model'
    }
    $localMod = Join-Path $Workspace 'mods-de-outros\simler90GameplayCoreMod-UPDATE242-Retail.package'
    if (Test-Path -LiteralPath $localMod -PathType Leaf) {
        $audit = Join-Path $Workspace "build\simler90-audit\$RunId"
        if ((Get-Sha256Lower $localMod) -ne 'b17c42768d04a791ef43a96364ca4e28c9b59922c2afae508380129ea00576f0') {
            throw 'Unexpected UPDATE242 Retail package. Review the inventory before testing.'
        }
        & python -B "$Workspace\tools\ts3_dbpf.py" extract-s3sa $localMod $audit
        if ($LASTEXITCODE -or @(Get-ChildItem $audit -Filter '*.dll').Count -ne 3) { throw 'UPDATE242 extraction failed' }
        $mixed = Get-Content $resolved -Raw | ConvertFrom-Json
        if ($mixed.probes.Count -ne 58) { throw 'Expected the mixed plan' }
        $stock = "$audit\Sims3GameplaySystems.dll"
        foreach ($mode in 'skip','verifyMethods') {
            $mixed.foreignGameplayPolicy = $mode
            $config = "$audit\$mode.json"
            [IO.File]::WriteAllText($config,($mixed | ConvertTo-Json -Depth 12),$utf8)
            $args242 = @('patch','--input',$stock,'--manifest',$config,'--ref-dir',$RefDir,'--cache-dir',$casCache)
            $pass = Invoke-Patcher ($args242 + @('--output',"$audit\$mode.dll",'--diagnostics',"$audit\$mode.log"))
            $log = Get-Content "$audit\$mode.log" -Raw
            if ($pass.ExitCode -or $log -notmatch 'UPDATE242 Retail' -or $log -notmatch 'modified Helm' -or
                $log -notmatch '24, 25, 55' -or (Get-Sha256Lower $stock) -ne (Get-Sha256Lower "$audit\$mode.dll")) {
                throw 'UPDATE242 full-plan pass-through failed'
            }
            $strict242 = Invoke-Patcher ($args242 + @('--strict','--output',"$audit\reject-$mode.dll"))
            if (!$strict242.ExitCode -or $strict242.Stderr -notmatch '18 probe\(s\) skipped' -or
                (Test-Path "$audit\reject-$mode.dll")) { throw 'Strict must report blocked gameplay requests' }
        }
        # Strict can only succeed when the plan requests no writes to the protected image.
        $clean = Get-Content $ManifestPath -Raw | ConvertFrom-Json
        $clean.probes = @($clean.probes | Where-Object assembly -eq 'ScriptCore.dll')
        [IO.File]::WriteAllText("$audit\safe.json",($clean | ConvertTo-Json -Depth 10),$utf8)
        foreach ($name in 'Sims3GameplaySystems','Sims3GameplayObjects','simler90Extras') {
            $copy = "$audit\$name.preserved.dll"
            $check = Invoke-Patcher @('patch','--strict','--input',"$audit\$name.dll",'--output',$copy,'--manifest',"$audit\safe.json")
            if ($check.ExitCode -or $check.Stderr -notmatch 'UPDATE242 Retail' -or
                (Get-Sha256Lower "$audit\$name.dll") -ne (Get-Sha256Lower $copy)) { throw "Changed $name" }
        }
        Write-Host '[PASS] UPDATE242 Retail: three unchanged images, strict exclusions and both policies.'
    } else {
        Write-Host '[SKIP] Optional UPDATE242 Retail package absent.'
    }
    [IO.File]::WriteAllText($fastPath,$fastOriginal,$utf8)
    Write-Host '[PASS] FastLoad individual, mixed, emitted catalog and divergent IL checks.'
    $alarm = "$DefDir\alarm.dll"
    $marked = "$DefDir\simler.dll"
    foreach ($change in 'alarm','simler') {
        & $verifierExe.FullName verify-cas --input $GameplayIn --fixture "$DefDir\$change.dll" --change $change
        if ($LASTEXITCODE) { throw "Cannot prepare $change fixture" }
    }
    $policy = Get-Content $base -Raw | ConvertFrom-Json
    if ($policy.foreignGameplayPolicy -ne 'skip') { throw 'Unsafe default policy' }
    $guardArgs = @('patch','--input',$alarm,'--output',"$DefDir\original.dll",'--manifest',$allOn,'--cache-dir',$casCache)
    $stale = Join-Path $casCache "$(Get-Sha256Lower $alarm)_$(Get-Sha256Lower $allOn).dll"
    Copy-Item $gpOn $stale
    $safe = Invoke-Patcher $guardArgs
    if ($safe.ExitCode -or $safe.Stderr -notmatch 'differs from vanilla' -or $safe.Stderr -notmatch 'alarmCatchUp' -or
        (Get-Sha256Lower "$DefDir\original.dll") -ne (Get-Sha256Lower $alarm)) { throw 'Stale foreign cache reused' }
    Remove-Item -LiteralPath $stale
    $policy.foreignGameplayPolicy = 'verifyMethods'
    [IO.File]::WriteAllText($base,($policy | ConvertTo-Json -Depth 6),$utf8)
    $guardArgs = @('patch','--manifest',$base,'--ref-dir',$RefDir,'--cache-dir',$casCache)
    $safe = Invoke-Patcher ($guardArgs + @('--input',$marked,'--output',"$DefDir\marked.dll",'--diagnostics',"$DefDir\guard.log"))
    if ($safe.ExitCode -or (Get-Content "$DefDir\guard.log" -Raw) -notmatch 'Ts3Fixes' -or
        (Get-Sha256Lower "$DefDir\marked.dll") -ne (Get-Sha256Lower $marked)) { throw 'Marked core mod was rewritten' }
    $safe = Invoke-Patcher ($guardArgs + @('--input',$alarm,'--output',"$DefDir\guarded.dll"))
    if ($safe.ExitCode -or $safe.Stderr -notmatch 'AlarmManager::Simulate' -or
        $safe.Stderr -notmatch 'Skipped probe 1\.' -or $safe.Stdout -match 'alarm(CatchUp|FrameBudget) applied' -or
        $safe.Stdout -notmatch 'bodyTypeIndex applied') { throw 'Unsafe alarm fallback' }
    & $verifierExe.FullName verify-cas --input "$DefDir\guarded.dll" --guarded $alarm
    if ($LASTEXITCODE) { throw 'Foreign IL guard verification failed' }
    Write-Host '[PASS] Gameplay guard, diagnostic log, stale cache and method isolation.'
    foreach ($change in 'age','hair','clothing','presetIndex','presetFilter','reuse','reset') {
        $dll = if ($change -eq 'age') { 'Sims3GameplaySystems.dll' } else { 'UI.dll' }
        $fixture = "$DefDir\$change.dll"
        & $verifierExe.FullName verify-cas --input "$RefDir\$dll" --fixture $fixture --change $change
        if ($LASTEXITCODE) { throw "Bad fixture $change" }
        $argsCas = @('patch','--input',$fixture,'--assembly-name',$dll,'--manifest',$base,'--ref-dir',$RefDir,'--cache-dir',$casCache)
        $partial = Invoke-Patcher ($argsCas + @('--output',"$DefDir\partial-$change.dll"))
        $keep = switch ($change) { reset {'presetFilterReuse'} reuse {'presetFilterReuse'} age {'bodyTypeIndex'} hair {'inactiveCategorySkip'} clothing {'hairIconEarlyExit'} presetIndex {'presetFilterReuse'} presetFilter {'presetIndexReuse'} }
        if ($change -like 'preset*' -and ($partial.Stderr -notmatch "${change}Reuse" -or $partial.Stdout -notmatch 'patched=29, skipped=0')) {
            throw "Unexpected Wave 3 fallback for $change"
        }
        if ($partial.ExitCode -or $partial.Stderr -notmatch 'CAS Index skipped|IL mismatch CAS.OutfitUtils::PartMatchesSim' -or $partial.Stdout -notmatch "$keep applied") {
            throw "Independent fallback failed for $change"
        }
        $reject = Invoke-Patcher ($argsCas + @('--strict','--output',"$DefDir\reject-$change.dll"))
        if (!$reject.ExitCode -or (Test-Path "$DefDir\reject-$change.dll")) { throw "Accepted $change mismatch" }
    }
    $different = Join-Path $DefDir 'different-cas.dll'
    & $verifierExe.FullName verify-cas --input $GameplayIn --fixture $different
    if ($LASTEXITCODE) { throw 'CAS fixture failed' }
    $arguments = @('patch','--input',$different,'--assembly-name','Sims3GameplaySystems.dll',
        '--manifest',$base,'--ref-dir',$RefDir,'--cache-dir',$casCache)
    $fallback = Invoke-Patcher ($arguments + @('--output',"$DefDir\stock-cas.dll"))
    if ($fallback.ExitCode -or $fallback.Stderr -notmatch 'IL mismatch CAS.CASLogic::GetVisibleCASParts' -or
        $fallback.Stdout -notmatch 'alarmCatchUp applied' -or @(Get-ChildItem $casCache -Filter '*.dll').Count -ne (2 * $cases.Count)) {
        throw 'CAS fallback affected SimFluidity or polluted the cache'
    }
    $rejected = Invoke-Patcher ($arguments + @('--strict','--output',"$DefDir\rejected-cas.dll"))
    if (!$rejected.ExitCode -or (Test-Path "$DefDir\rejected-cas.dll")) { throw 'CAS mismatch accepted' }
    & $DotnetExe run --project "$PSScriptRoot\EquivalenceTests" -c Release
    if ($LASTEXITCODE) { throw 'Equivalence tests failed' }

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
