#Requires -Version 7.0
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$script = Join-Path (Split-Path -Parent $PSScriptRoot) 'aggregate-process-cold.ps1'
$tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('dxm-process-cold-test-' + [Guid]::NewGuid().ToString('N'))

function Assert-True([bool]$condition, [string]$message) {
    if (-not $condition) {
        throw $message
    }
}

function New-Case([string]$name) {
    $path = Join-Path $tempRoot $name
    New-Item -ItemType Directory -Force -Path $path | Out-Null
    return $path
}

function Write-Product([string]$path, [long]$ticks, [long]$frequency, [int]$index, [int]$count) {
    Set-Content -LiteralPath $path -Value "DXM_PROCESS_COLD_FIRST_DISPATCH_V1 firstDispatchTicks=$ticks frequency=$frequency launchIndex=$index launchCount=$count" -Encoding utf8
}

try {
    $valid = New-Case 'valid'
    Write-Product (Join-Path $valid 'player.log') 100 1000000 1 3
    $repeat2 = Join-Path $valid 'same-player-repeats/run-02'
    $repeat3 = Join-Path $valid 'same-player-repeats/run-03'
    New-Item -ItemType Directory -Force -Path $repeat2, $repeat3 | Out-Null
    Write-Product (Join-Path $repeat2 'repeat-02-player.log') 200 1000000 2 3
    Write-Product (Join-Path $repeat3 'repeat-03-player.log') 300 1000000 3 3
    $output = & $script -ArtifactsPath $valid -OutputPath (Join-Path $valid 'distribution.json')
    $line = @($output | Where-Object { $_ -like 'DXM_PROCESS_COLD_DISTRIBUTION_V1*' })
    Assert-True ($line.Count -eq 1) 'expected one distribution line'
    Assert-True ($line[0] -match 'count=3 launchCount=3 medianTicks=200 p95Ticks=300 p99Ticks=N/A meanIntervalTicks=N/A calibration=insufficient-samples') "unexpected distribution: $($line[0])"
    Assert-True (Test-Path -LiteralPath (Join-Path $valid 'distribution.json')) 'expected a distribution JSON file'

    $xml = New-Case 'xml'
    Set-Content -LiteralPath (Join-Path $xml 'results.xml') -Value @'
<test-run>
  <output><![CDATA[DXM_PROCESS_COLD_FIRST_DISPATCH_V1 firstDispatchTicks=100 frequency=1000000 launchIndex=1 launchCount=3]]></output>
  <output><![CDATA[DXM_PROCESS_COLD_FIRST_DISPATCH_V1 firstDispatchTicks=200 frequency=1000000 launchIndex=2 launchCount=3]]></output>
  <output><![CDATA[DXM_PROCESS_COLD_FIRST_DISPATCH_V1 firstDispatchTicks=300 frequency=1000000 launchIndex=3 launchCount=3]]></output>
</test-run>
'@ -Encoding utf8
    $output = & $script -ArtifactsPath $xml
    $line = @($output | Where-Object { $_ -like 'DXM_PROCESS_COLD_DISTRIBUTION_V1*' })
    Assert-True ($line.Count -eq 1) 'expected one XML distribution line'
    Assert-True ($line[0] -match 'count=3 launchCount=3 medianTicks=200 p95Ticks=300 p99Ticks=N/A meanIntervalTicks=N/A calibration=insufficient-samples') "unexpected XML distribution: $($line[0])"

    $five = New-Case 'five'
    $fiveXml = '<test-run>'
    foreach ($index in 1..5) {
        $ticks = $index * 100
        $fiveXml += "<output><![CDATA[DXM_PROCESS_COLD_FIRST_DISPATCH_V1 firstDispatchTicks=$ticks frequency=1000000 launchIndex=$index launchCount=5]]></output>"
    }
    $fiveXml += '</test-run>'
    Set-Content -LiteralPath (Join-Path $five 'results.xml') -Value $fiveXml -Encoding utf8
    $fiveJsonPath = Join-Path $five 'distribution.json'
    $output = & $script -ArtifactsPath $five -OutputPath $fiveJsonPath -SourceRevision 'test-sha' -UnityVersion '6000.6.0f1'
    $line = @($output | Where-Object { $_ -like 'DXM_PROCESS_COLD_DISTRIBUTION_V1*' })
    Assert-True ($line.Count -eq 1) 'expected one five-sample distribution line'
    Assert-True ($line[0] -match 'count=5 launchCount=5 .*p99Ticks=500 meanIntervalTicks=\[161,439\] calibration=eligible source=test-sha unity=6000.6.0f1') "unexpected five-sample distribution: $($line[0])"
    $fiveJson = Get-Content -LiteralPath $fiveJsonPath -Raw | ConvertFrom-Json
    Assert-True ($fiveJson.schemaVersion -eq 4) 'expected schema version 4'
    Assert-True ($fiveJson.sampleCount -eq 5 -and $fiveJson.buildCount -eq 5) 'expected five samples/builds'
    Assert-True ($fiveJson.minimumCalibratedSamples -eq 5 -and $fiveJson.calibrationStatus -eq 'eligible') 'expected calibrated status'
    Assert-True ($fiveJson.sourceRevision -eq 'test-sha' -and $fiveJson.unityVersion -eq '6000.6.0f1') 'expected source/Unity metadata'
    Assert-True ($fiveJson.meanTicks -eq 300 -and $fiveJson.meanIntervalLowTicks -eq 161 -and $fiveJson.meanIntervalHighTicks -eq 439) 'expected mean interval'
    Assert-True (@($fiveJson.observations).Count -eq 5) 'expected five retained raw observations'
    for ($observationIndex = 0; $observationIndex -lt 5; ++$observationIndex) {
        $observation = @($fiveJson.observations)[$observationIndex]
        Assert-True ($observation.launchIndex -eq ($observationIndex + 1)) 'raw observations must be ordered by launch index'
        Assert-True ($observation.firstDispatchTicks -eq (($observationIndex + 1) * 100)) 'raw observation ticks must be retained'
        Assert-True ($observation.frequency -eq 1000000) 'raw observation frequency must be retained'
        $canonical = "DXM_PROCESS_COLD_FIRST_DISPATCH_V1 firstDispatchTicks=$($observation.firstDispatchTicks) frequency=$($observation.frequency) launchIndex=$($observation.launchIndex) launchCount=5"
        $sha = [System.Security.Cryptography.SHA256]::Create()
        try {
            $expectedHash = (($sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($canonical)) | ForEach-Object { $_.ToString('x2') }) -join '')
        } finally {
            $sha.Dispose()
        }
        Assert-True ($observation.observationSha256 -eq $expectedHash) "raw observation hash must match: $($observation.source)"
    }

    $redaction = New-Case 'redaction-stability'
    $redactionXml = '<test-run host="10.1.2.3">'
    foreach ($index in 1..3) {
        $ticks = $index * 100
        $redactionXml += "<output><![CDATA[DXM_PROCESS_COLD_FIRST_DISPATCH_V1 firstDispatchTicks=$ticks frequency=1000000 launchIndex=$index launchCount=3]]></output>"
    }
    $redactionXml += '</test-run>'
    Set-Content -LiteralPath (Join-Path $redaction 'results.xml') -Value $redactionXml -Encoding utf8
    $beforePath = Join-Path $redaction 'before.json'
    & $script -ArtifactsPath $redaction -OutputPath $beforePath | Out-Null
    $before = Get-Content -LiteralPath $beforePath -Raw | ConvertFrom-Json
    $beforeFileHash = (Get-FileHash -LiteralPath (Join-Path $redaction 'results.xml') -Algorithm SHA256).Hash
    Set-Content -LiteralPath (Join-Path $redaction 'results.xml') -Value ($redactionXml -replace '10\.1\.2\.3', '[redacted:ipv4-address]') -Encoding utf8
    $afterFileHash = (Get-FileHash -LiteralPath (Join-Path $redaction 'results.xml') -Algorithm SHA256).Hash
    Assert-True ($beforeFileHash -ne $afterFileHash) 'the redaction fixture must change the retained file bytes'
    $afterPath = Join-Path $redaction 'after.json'
    & $script -ArtifactsPath $redaction -OutputPath $afterPath | Out-Null
    $after = Get-Content -LiteralPath $afterPath -Raw | ConvertFrom-Json
    Assert-True (@($before.observations).Count -eq @($after.observations).Count) 'redaction must not change the observation count'
    for ($observationIndex = 0; $observationIndex -lt 3; ++$observationIndex) {
        Assert-True (@($before.observations)[$observationIndex].observationSha256 -eq @($after.observations)[$observationIndex].observationSha256) 'redaction outside the marker must not change the observation binding'
    }

    $even = New-Case 'even-median'
    foreach ($entry in @(@(1, 100), @(2, 103))) {
        $build = Join-Path $even ('build-{0:D2}' -f $entry[0])
        New-Item -ItemType Directory -Force -Path $build | Out-Null
        Write-Product (Join-Path $build 'results.xml') $entry[1] 1000000 $entry[0] 2
    }
    $output = & $script -ArtifactsPath $even
    $line = @($output | Where-Object { $_ -like 'DXM_PROCESS_COLD_DISTRIBUTION_V1*' })
    Assert-True ($line.Count -eq 1) 'expected one even-count distribution line'
    Assert-True ($line[0] -match 'medianTicks=101 ') "an even-count median must floor the midpoint: $($line[0])"

    $leadingZero = New-Case 'leading-zero-marker'
    Set-Content -LiteralPath (Join-Path $leadingZero 'player.log') -Value 'DXM_PROCESS_COLD_FIRST_DISPATCH_V1 firstDispatchTicks=0100 frequency=1000000 launchIndex=1 launchCount=1' -Encoding utf8
    $failed = $false
    try { & $script -ArtifactsPath $leadingZero | Out-Null } catch { $failed = $true }
    Assert-True $failed 'a leading-zero marker must fail the canonical producer pattern'

    $wrongBuild = New-Case 'wrong-build-source'
    $wrongBuild02 = Join-Path $wrongBuild 'build-02'
    New-Item -ItemType Directory -Force -Path $wrongBuild02 | Out-Null
    Write-Product (Join-Path $wrongBuild02 'results.xml') 100 1000000 1 1
    $failed = $false
    try { & $script -ArtifactsPath $wrongBuild -RequireResultSources | Out-Null } catch { $failed = $true }
    Assert-True $failed 'a launch must be sourced from its own build-NN results file'

    $requireLog = New-Case 'require-results-log-source'
    Write-Product (Join-Path $requireLog 'player.log') 100 1000000 1 1
    $failed = $false
    try { & $script -ArtifactsPath $requireLog -RequireResultSources | Out-Null } catch { $failed = $true }
    Assert-True $failed 'a log-sourced observation must fail when retained result sources are required'

    $requireXml = New-Case 'require-results-xml-source'
    $requireBuild = Join-Path $requireXml 'build-01'
    New-Item -ItemType Directory -Force -Path $requireBuild | Out-Null
    Write-Product (Join-Path $requireBuild 'results.xml') 100 1000000 1 1
    $output = & $script -ArtifactsPath $requireXml -RequireResultSources
    Assert-True (@($output | Where-Object { $_ -like 'DXM_PROCESS_COLD_DISTRIBUTION_V1*' }).Count -eq 1) 'a build-NN results source must satisfy the retained-result requirement'

    $conflict = New-Case 'conflict'
    Set-Content -LiteralPath (Join-Path $conflict 'player.log') -Value 'DXM_PROCESS_COLD_FIRST_DISPATCH_V1 firstDispatchTicks=100 frequency=1000000 launchIndex=1 launchCount=1' -Encoding utf8
    Set-Content -LiteralPath (Join-Path $conflict 'results.xml') -Value '<output>DXM_PROCESS_COLD_FIRST_DISPATCH_V1 firstDispatchTicks=999 frequency=1000000 launchIndex=1 launchCount=1</output>' -Encoding utf8
    $failed = $false
    try { & $script -ArtifactsPath $conflict | Out-Null } catch { $failed = $true }
    Assert-True $failed 'conflicting duplicate observations must fail'

    $zeroFrequency = New-Case 'zero-frequency'
    Set-Content -LiteralPath (Join-Path $zeroFrequency 'player.log') -Value 'DXM_PROCESS_COLD_FIRST_DISPATCH_V1 firstDispatchTicks=5 frequency=0 launchIndex=1 launchCount=1' -Encoding utf8
    $failed = $false
    try { & $script -ArtifactsPath $zeroFrequency | Out-Null } catch { $failed = $true }
    Assert-True $failed 'zero clock frequency must fail'

    $malformed = New-Case 'malformed'
    Set-Content -LiteralPath (Join-Path $malformed 'player.log') -Value 'DXM_PROCESS_COLD_FIRST_DISPATCH_V1 firstDispatchTicks=abc frequency=1000000 launchIndex=1 launchCount=1' -Encoding utf8
    $failed = $false
    try { & $script -ArtifactsPath $malformed | Out-Null } catch { $failed = $true }
    Assert-True $failed 'malformed observation must fail'

    $duplicate = New-Case 'duplicate'
    Write-Product (Join-Path $duplicate 'player.log') 100 1000000 1 2
    $repeat = Join-Path $duplicate 'same-player-repeats/run-02'
    New-Item -ItemType Directory -Force -Path $repeat | Out-Null
    Write-Product (Join-Path $repeat 'repeat-02-player.log') 200 1000000 1 2
    $failed = $false
    try { & $script -ArtifactsPath $duplicate | Out-Null } catch { $failed = $true }
    Assert-True $failed 'duplicate launch index must fail'

    $gap = New-Case 'gap'
    Write-Product (Join-Path $gap 'player.log') 100 1000000 1 3
    $repeat = Join-Path $gap 'same-player-repeats/run-03'
    New-Item -ItemType Directory -Force -Path $repeat | Out-Null
    Write-Product (Join-Path $repeat 'repeat-03-player.log') 300 1000000 3 3
    $failed = $false
    try { & $script -ArtifactsPath $gap | Out-Null } catch { $failed = $true }
    Assert-True $failed 'a missing launch index must fail'

    $frequency = New-Case 'frequency'
    Write-Product (Join-Path $frequency 'player.log') 100 1000000 1 2
    $repeat = Join-Path $frequency 'same-player-repeats/run-02'
    New-Item -ItemType Directory -Force -Path $repeat | Out-Null
    Write-Product (Join-Path $repeat 'repeat-02-player.log') 200 2000000 2 2
    $failed = $false
    try { & $script -ArtifactsPath $frequency | Out-Null } catch { $failed = $true }
    Assert-True $failed 'mixed clock frequency must fail'

    $missing = New-Case 'missing'
    $failed = $false
    try { & $script -ArtifactsPath $missing | Out-Null } catch { $failed = $true }
    Assert-True $failed 'missing observations must fail'

    Write-Output 'process-cold distribution tests passed'
}
finally {
    if (Test-Path -LiteralPath $tempRoot) {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force
    }
}
