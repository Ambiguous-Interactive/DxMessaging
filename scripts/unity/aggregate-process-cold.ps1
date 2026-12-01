#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$ArtifactsPath,
    [string]$OutputPath = ''
)

$ErrorActionPreference = 'Stop'
if (-not (Test-Path -LiteralPath $ArtifactsPath -PathType Container)) {
    throw "Process-cold artifacts path does not exist: $ArtifactsPath"
}

$logs = @()
$primaryLog = Join-Path $ArtifactsPath 'player.log'
if (Test-Path -LiteralPath $primaryLog -PathType Leaf) {
    $logs += $primaryLog
}
$repeatLogs = @(
    Get-ChildItem -LiteralPath $ArtifactsPath -Recurse -File -Filter 'repeat-*-player.log' -ErrorAction SilentlyContinue |
        ForEach-Object { $_.FullName }
)
$logs += $repeatLogs

$pattern = '^DXM_PROCESS_COLD_FIRST_DISPATCH_V1 firstDispatchTicks=(\d+) frequency=(\d+) launchIndex=(\d+) launchCount=(\d+)$'
$samples = @()
foreach ($log in $logs) {
    $found = @(Select-String -LiteralPath $log -Pattern '^DXM_PROCESS_COLD_FIRST_DISPATCH_V1' -ErrorAction SilentlyContinue)
    foreach ($entry in $found) {
        if ($entry.Line -notmatch $pattern) {
            throw "Malformed process-cold observation in ${log}: $($entry.Line)"
        }
        $samples += [pscustomobject]@{
            Ticks       = [long]$Matches[1]
            Frequency   = [long]$Matches[2]
            LaunchIndex = [int]$Matches[3]
            LaunchCount = [int]$Matches[4]
            Log         = $log
        }
    }
}

if ($samples.Count -eq 0) {
    throw "No process-cold observations were found under $ArtifactsPath"
}

$launchCounts = @($samples | Select-Object -ExpandProperty LaunchCount -Unique)
$frequencies = @($samples | Select-Object -ExpandProperty Frequency -Unique)
$launchIndices = @($samples | Select-Object -ExpandProperty LaunchIndex)
if ($launchCounts.Count -ne 1) {
    throw "Process-cold observations disagree on launchCount: $($launchCounts -join ', ')"
}
if ($frequencies.Count -ne 1) {
    throw "Process-cold observations disagree on clock frequency: $($frequencies -join ', ')"
}
if (@($launchIndices | Select-Object -Unique).Count -ne $launchIndices.Count) {
    throw 'Process-cold observations contain duplicate launch indices.'
}
if ($launchIndices.Count -ne $launchCounts[0]) {
    throw "Expected $($launchCounts[0]) process-cold observations, found $($launchIndices.Count)."
}
$expectedIndices = 1..$launchCounts[0]
$actualIndices = @($launchIndices | Sort-Object)
if (($expectedIndices -join ',') -ne ($actualIndices -join ',')) {
    throw "Process-cold launch indices must be 1..$($launchCounts[0]); found $($actualIndices -join ',')."
}

$sorted = @($samples | Sort-Object -Property Ticks)
$middle = [int][Math]::Floor($sorted.Count / 2)
$median = if (($sorted.Count % 2) -eq 1) {
    $sorted[$middle].Ticks
} else {
    $sorted[$middle - 1].Ticks + [long](($sorted[$middle].Ticks - $sorted[$middle - 1].Ticks) / 2)
}
$rank = [int][Math]::Floor((95 * $sorted.Count + 99) / 100) - 1
if ($rank -lt 0) { $rank = 0 }
if ($rank -ge $sorted.Count) { $rank = $sorted.Count - 1 }
$p95 = $sorted[$rank].Ticks

$result = [ordered]@{
    count       = $sorted.Count
    launchCount = $launchCounts[0]
    frequency   = $frequencies[0]
    medianTicks = $median
    p95Ticks    = $p95
    launchIndices = @($launchIndices | Sort-Object)
    logs        = @($logs)
}
$json = $result | ConvertTo-Json -Depth 5
if (-not [string]::IsNullOrWhiteSpace($OutputPath)) {
    $parent = Split-Path -Parent $OutputPath
    if (-not [string]::IsNullOrWhiteSpace($parent)) {
        New-Item -ItemType Directory -Force -Path $parent | Out-Null
    }
    Set-Content -LiteralPath $OutputPath -Value $json -Encoding utf8
}
Write-Output $json
Write-Output "DXM_PROCESS_COLD_DISTRIBUTION_V1 count=$($result.count) launchCount=$($result.launchCount) medianTicks=$($result.medianTicks) p95Ticks=$($result.p95Ticks) frequency=$($result.frequency)"
