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
    [ValidateRange(1, 5)][int]$IndependentBuildCount = 3
)

$ErrorActionPreference = 'Stop'
$resolvedSourceRevision = if ([string]::IsNullOrWhiteSpace($SourceRevision)) { $env:GITHUB_SHA } else { $SourceRevision }
for ($buildIndex = 1; $buildIndex -le $IndependentBuildCount; ++$buildIndex) {
    $suffix = '{0:D2}' -f $buildIndex
    $buildArtifacts = Join-Path $ArtifactsPath "build-$suffix"
    $buildProject = "$ProjectPath-build-$suffix"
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
