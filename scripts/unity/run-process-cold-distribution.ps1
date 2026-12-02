#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$UnityVersion,
    [Parameter(Mandatory = $true)][string]$UnityInstallRoot,
    [Parameter(Mandatory = $true)][string]$ArtifactsPath,
    [Parameter(Mandatory = $true)][string]$ProjectPath,
    [Parameter(Mandatory = $true)][string]$CachePath,
    [string]$AssemblyNames = '',
    [string]$LicenseReturnOwner = 'Central',
    [string]$SourceRevision = '',
    [switch]$IsolateProjectPerBuild,
    [ValidateRange(1, 5)][int]$IndependentBuildCount = 3
)

$ErrorActionPreference = 'Stop'
$resolvedSourceRevision = if ([string]::IsNullOrWhiteSpace($SourceRevision)) { $env:GITHUB_SHA } else { $SourceRevision }

<#
    #907: a clean project per launch costs three full IL2CPP codegen/C++ compiles
    (~5 minutes each on the i9-13900KF runner). The first build seeds the project's
    import and Bee/IL2CPP cache; later builds reuse that warm project and remove only
    the generated player output, so each still runs a separate
    BuildPipeline.BuildPlayer and produces a separate player binary and launch, but
    compile artifacts are shared. This measures player-process cold variance over one
    clean compile seed, not build-to-build compile variance. Use
    -IsolateProjectPerBuild when fully clean independent builds are required.
#>
for ($buildIndex = 1; $buildIndex -le $IndependentBuildCount; ++$buildIndex) {
    $suffix = '{0:D2}' -f $buildIndex
    $buildArtifacts = Join-Path $ArtifactsPath "build-$suffix"
    $buildProject = if ($IsolateProjectPerBuild) { "$ProjectPath-build-$suffix" } else { $ProjectPath }
    if (-not $IsolateProjectPerBuild -and $buildIndex -gt 1) {
        $libraryRoot = Join-Path $buildProject 'Library'
        if (-not (Test-Path -LiteralPath $libraryRoot -PathType Container)) {
            throw "Process-cold warm-project reuse expected $libraryRoot from build 1; it is missing."
        }
        $playerBuildRoot = Join-Path $buildProject 'Build'
        if (Test-Path -LiteralPath $playerBuildRoot -PathType Container) {
            Remove-Item -LiteralPath $playerBuildRoot -Recurse -Force
        }
    }
    $buildStopwatch = [System.Diagnostics.Stopwatch]::StartNew()
    try {
        & (Join-Path $PSScriptRoot 'run-ci-tests.ps1') `
            -UnityVersion $UnityVersion `
            -UnityInstallRoot $UnityInstallRoot `
            -TestMode standalone `
            -StandalonePlayerRunCount 1 `
            -StandalonePlayerLaunchIndex $buildIndex `
            -StandalonePlayerLaunchCount $IndependentBuildCount `
            -AssemblyNames $AssemblyNames `
            -ArtifactsPath $buildArtifacts `
            -ProjectPath $buildProject `
            -CachePath $CachePath `
            -LicenseReturnOwner $LicenseReturnOwner `
            -ReleaseCodeOptimization `
            -ReleasePlayerBuild
    } catch {
        Write-Host "::error::Process-cold build $buildIndex/$IndependentBuildCount failed: $($_.Exception.Message)"
        throw
    } finally {
        $buildStopwatch.Stop()
        $seconds = [Math]::Round($buildStopwatch.Elapsed.TotalSeconds, 1)
        Write-Host ("::notice::Process-cold build {0}/{1} completed in {2}s (projectReuse={3})" -f $buildIndex, $IndependentBuildCount, $seconds, (-not $IsolateProjectPerBuild))
    }
}

try {
    & (Join-Path $PSScriptRoot 'aggregate-process-cold.ps1') `
        -ArtifactsPath $ArtifactsPath `
        -OutputPath (Join-Path $ArtifactsPath 'distribution.json') `
        -SourceRevision $resolvedSourceRevision `
        -UnityVersion $UnityVersion `
        -MinimumCalibratedSamples 5 `
        -RequireResultSources
} catch {
    Write-Host "::error::Process-cold aggregation failed: $($_.Exception.Message)"
    throw
}
