#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$UnityVersion,
    [Parameter(Mandatory = $true)][string]$UnityInstallRoot,
    [Parameter(Mandatory = $true)][string]$ArtifactsPath,
    [Parameter(Mandatory = $true)][string]$ProjectPath,
    [Parameter(Mandatory = $true)][string]$CachePath,
    [string]$AssemblyNames = '',
    [string]$LicenseReturnOwner = 'Central'
)

$ErrorActionPreference = 'Stop'
try {
    & (Join-Path $PSScriptRoot 'run-ci-tests.ps1') `
    -UnityVersion $UnityVersion `
    -UnityInstallRoot $UnityInstallRoot `
    -TestMode standalone `
    -StandalonePlayerRunCount 3 `
    -AssemblyNames $AssemblyNames `
    -ArtifactsPath $ArtifactsPath `
    -ProjectPath $ProjectPath `
    -CachePath $CachePath `
        -LicenseReturnOwner $LicenseReturnOwner `
        -ReleaseCodeOptimization `
        -ReleasePlayerBuild
} catch {
    Write-Host "::error::Process-cold run failed: $($_.Exception.Message)"
    throw
}
try {
    & (Join-Path $PSScriptRoot 'aggregate-process-cold.ps1') `
        -ArtifactsPath $ArtifactsPath `
        -OutputPath (Join-Path $ArtifactsPath 'distribution.json')
} catch {
    Write-Host "::error::Process-cold aggregation failed: $($_.Exception.Message)"
    throw
}
