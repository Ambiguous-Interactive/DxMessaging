#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$ArtifactsPath,
    [string]$OutputPath = '',
    [string]$SourceRevision = '',
    [string]$UnityVersion = '',
    [ValidateRange(1, 100)][int]$MinimumCalibratedSamples = 5,
    [switch]$RequireResultSources
)

$ErrorActionPreference = 'Stop'
if (-not (Test-Path -LiteralPath $ArtifactsPath -PathType Container)) {
    throw "Process-cold artifacts path does not exist: $ArtifactsPath"
}

$sources = @()
$primaryLog = Join-Path $ArtifactsPath 'player.log'
if (Test-Path -LiteralPath $primaryLog -PathType Leaf) {
    $sources += [pscustomobject]@{ Path = $primaryLog; Kind = 'log' }
}
Get-ChildItem -LiteralPath $ArtifactsPath -Recurse -File -Filter 'repeat-*-player.log' -ErrorAction SilentlyContinue |
    ForEach-Object { $sources += [pscustomobject]@{ Path = $_.FullName; Kind = 'log' } }
$resultFiles = @(
    Get-ChildItem -LiteralPath $ArtifactsPath -Recurse -File -Filter '*.xml' -ErrorAction SilentlyContinue |
        ForEach-Object { $_.FullName }
)
foreach ($resultFile in $resultFiles) {
    $sources += [pscustomobject]@{ Path = $resultFile; Kind = 'result' }
}

$pattern = '^DXM_PROCESS_COLD_FIRST_DISPATCH_V1 firstDispatchTicks=(0|[1-9][0-9]*) frequency=(0|[1-9][0-9]*) launchIndex=(0|[1-9][0-9]*) launchCount=(0|[1-9][0-9]*)$'
$samples = @()
$seen = @{}
foreach ($source in $sources) {
    $lines = @()
    if ($source.Kind -eq 'result') {
        $text = Get-Content -LiteralPath $source.Path -Raw -ErrorAction SilentlyContinue
        if (-not [string]::IsNullOrEmpty($text)) {
            foreach ($match in [regex]::Matches($text, 'DXM_PROCESS_COLD_FIRST_DISPATCH_V1[^\r\n<]*')) {
                $value = $match.Value.Trim()
                if ($value.EndsWith(']]>')) {
                    $value = $value.Substring(0, $value.Length - 3).TrimEnd()
                }
                $lines += $value
            }
        }
    } else {
        $lines = @(Select-String -LiteralPath $source.Path -Pattern '^DXM_PROCESS_COLD_FIRST_DISPATCH_V1' -ErrorAction SilentlyContinue | ForEach-Object { $_.Line })
    }
    foreach ($line in $lines) {
        if ($line -notmatch $pattern) {
            throw "Malformed process-cold observation in $($source.Path): $($line)"
        }
        $launchIndex = [int]$Matches[3]
        $frequency = [long]$Matches[2]
        if ($frequency -le 0) {
            throw "Invalid process-cold clock frequency in $($source.Path): $frequency"
        }
        $observation = [pscustomobject]@{
            Ticks       = [long]$Matches[1]
            Frequency   = $frequency
            LaunchIndex = $launchIndex
            LaunchCount = [int]$Matches[4]
            Log         = $source.Path
        }
        if ($seen.ContainsKey($launchIndex)) {
            $prior = $seen[$launchIndex]
            if (
                $prior.Ticks -ne $observation.Ticks -or
                $prior.Frequency -ne $observation.Frequency -or
                $prior.LaunchCount -ne $observation.LaunchCount
            ) {
                throw "Conflicting process-cold observations for launchIndex $launchIndex."
            }
            continue
        }
        $seen[$launchIndex] = $observation
        $samples += $observation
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
if ($RequireResultSources) {
    foreach ($sample in $samples) {
        $segments = @($sample.Log.Replace('\', '/') -split '/')
        $relative = if ($segments.Count -lt 2) { '' } else { $segments[-2..-1] -join '/' }
        $expected = 'build-{0:D2}/results.xml' -f $sample.LaunchIndex
        if ($relative -cne $expected) {
            throw "Process-cold observation source must be ${expected}: $($sample.Log)"
        }
    }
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
function Get-Sha256Hex([byte[]]$bytes) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $hash = $sha.ComputeHash($bytes)
    } finally {
        $sha.Dispose()
    }
    return (($hash | ForEach-Object { $_.ToString('x2') }) -join '')
}
function Get-ObservationSha256([long]$ticks, [long]$frequency, [int]$launchIndex, [int]$launchCount) {
    $canonical = "DXM_PROCESS_COLD_FIRST_DISPATCH_V1 firstDispatchTicks=$ticks frequency=$frequency launchIndex=$launchIndex launchCount=$launchCount"
    return Get-Sha256Hex ([System.Text.Encoding]::UTF8.GetBytes($canonical))
}
$rawObservations = @(
    $samples | Sort-Object -Property LaunchIndex | ForEach-Object {
        [ordered]@{
            launchIndex        = $_.LaunchIndex
            firstDispatchTicks = $_.Ticks
            frequency          = $_.Frequency
            source             = $_.Log
            observationSha256  = Get-ObservationSha256 $_.Ticks $_.Frequency $_.LaunchIndex $_.LaunchCount
        }
    }
)
$middle = [int][Math]::Floor($sorted.Count / 2)
$median = if (($sorted.Count % 2) -eq 1) {
    $sorted[$middle].Ticks
} else {
    $sorted[$middle - 1].Ticks + [long][Math]::Floor(($sorted[$middle].Ticks - $sorted[$middle - 1].Ticks) / 2)
}
$rank = [int][Math]::Floor((95 * $sorted.Count + 99) / 100) - 1
if ($rank -lt 0) { $rank = 0 }
if ($rank -ge $sorted.Count) { $rank = $sorted.Count - 1 }
$p95 = $sorted[$rank].Ticks

$calibrated = $sorted.Count -ge $MinimumCalibratedSamples
$p99 = $null
$meanTicks = $null
$meanIntervalLowTicks = $null
$meanIntervalHighTicks = $null
if ($calibrated) {
    $rank99 = [int][Math]::Floor((99 * $sorted.Count + 99) / 100) - 1
    if ($rank99 -lt 0) { $rank99 = 0 }
    if ($rank99 -ge $sorted.Count) { $rank99 = $sorted.Count - 1 }
    $p99 = $sorted[$rank99].Ticks
    $sum = 0.0
    foreach ($sample in $sorted) { $sum += [double]$sample.Ticks }
    $mean = $sum / $sorted.Count
    $sumSquares = 0.0
    foreach ($sample in $sorted) {
        $delta = [double]$sample.Ticks - $mean
        $sumSquares += $delta * $delta
    }
    $variance = if ($sorted.Count -gt 1) { $sumSquares / ($sorted.Count - 1) } else { 0.0 }
    $standardError = [Math]::Sqrt($variance / $sorted.Count)
    $meanTicks = [long][Math]::Round($mean)
    $meanIntervalLowTicks = [long][Math]::Round($mean - 1.96 * $standardError)
    $meanIntervalHighTicks = [long][Math]::Round($mean + 1.96 * $standardError)
}

$result = [ordered]@{
    schemaVersion           = 4
    sourceRevision          = $SourceRevision
    unityVersion            = $UnityVersion
    sampleCount             = $sorted.Count
    buildCount              = $launchCounts[0]
    minimumCalibratedSamples = $MinimumCalibratedSamples
    calibrationStatus       = if ($calibrated) { 'eligible' } else { 'insufficient-samples' }
    frequency               = $frequencies[0]
    medianTicks             = $median
    p95Ticks                = $p95
    p99Ticks                = $p99
    meanTicks               = $meanTicks
    meanIntervalLowTicks    = $meanIntervalLowTicks
    meanIntervalHighTicks   = $meanIntervalHighTicks
    launchIndices           = @($launchIndices | Sort-Object)
    sources                 = @($samples | ForEach-Object { $_.Log })
    observations            = $rawObservations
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
$p99Text = if ($null -eq $result.p99Ticks) { 'N/A' } else { $result.p99Ticks }
$intervalText = if ($null -eq $result.meanIntervalLowTicks) { 'N/A' } else { "[$($result.meanIntervalLowTicks),$($result.meanIntervalHighTicks)]" }
Write-Output "DXM_PROCESS_COLD_DISTRIBUTION_V1 count=$($result.sampleCount) launchCount=$($result.buildCount) medianTicks=$($result.medianTicks) p95Ticks=$($result.p95Ticks) p99Ticks=$p99Text meanIntervalTicks=$intervalText calibration=$($result.calibrationStatus) source=$($result.sourceRevision) unity=$($result.unityVersion) frequency=$($result.frequency)"
