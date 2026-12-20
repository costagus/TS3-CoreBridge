[CmdletBinding()]
param([Parameter(Mandatory)][string]$Hotspots)
$ErrorActionPreference = 'Stop'
$reasons = 'hit','first-or-changed-sim','no-sim','short-input','filtered','career','unknown-input',
    'active-callback','geometry','temp-cell','too-few-rows','missing-row','dead-row','previous-store',
    'owner','moving','hover','dead-child','tail','replay'
$hits = $misses = $calls = 0
$details = foreach ($row in Import-Csv -LiteralPath $Hotspots) {
    $id = [int]$row.probeId
    $count = [int]$row.callCount
    if ($id -eq 28) { $calls += $count }
    if ($id -eq 5500) { $hits += $count }
    if ($id -gt 5500 -and $id -lt 5500 + $reasons.Count -and $count) {
        $misses += $count
        "$($reasons[$id - 5500])=$count"
    }
}
if (!$hits -and !$misses) {
    Write-Warning 'No row counters recorded. Check plan B, the patch log and telemetry.'
    return
}
"clothingRowReuse hits=$hits misses=$misses  $($details -join ', ')"
if ($hits + $misses -ne $calls) { Write-Warning "Incomplete sample. PopulateGrid calls=$calls" }
