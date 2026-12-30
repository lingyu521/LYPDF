#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
# Offline only. Compute the receipt entries, or check a saved receipt against the same rules.
[CmdletBinding()]
param(
    [Parameter(Mandatory,ParameterSetName='Create')][System.Collections.IDictionary]$Build,
    [Parameter(Mandatory,ParameterSetName='Check')][string]$Receipt
)
$ErrorActionPreference = 'Stop'
$check = $PSCmdlet.ParameterSetName -eq 'Check'
if ($check) { $Build = Get-Content -LiteralPath $Receipt -Raw | ConvertFrom-Json -AsHashtable }
$version = $Build.version
$tag = & "$PSScriptRoot/get-update-tag.ps1" -Version $version -Channel $Build.releaseChannel -Stage $Build.stage -BuildNumber $Build.updateBuildNumber
if ($Build.updateTag -cne $tag -or $Build.installer -cne "LYPDF-$version-setup.exe" -or
    $Build.gitTag -cne "v$version" -or $Build.updateBuildNumber -isnot [long]) {
    throw 'Update tag, version, build number or installer mismatch.'
}
$beta = $Build.releaseChannel -ceq 'internal-beta'
$core = [version]($version.Split('-')[0])
$legacy = $beta -and ($core -lt [version]'1.0.0' -or
    ($core -eq [version]'1.0.0' -and [int]($version.Split('.')[-1]) -le 13))
$expected = @(
    [ordered]@{ tag = $tag; prerelease = $legacy }
    if ($version -ceq '1.0.0-beta.13') {
        [ordered]@{ tag = "v$version"; prerelease = $false }
    }
)
if ($check) {
    $actual = $Build.releasePlan
    if ($actual -isnot [array] -or $actual.Count -ne $expected.Count) { throw 'Incorrect release count.' }
    for ($i = 0; $i -lt $expected.Count; $i++) {
        $row = $actual[$i]
        if ($row -isnot [System.Collections.IDictionary] -or $row.Count -ne 2 -or
            $row.tag -isnot [string] -or $row.tag -cne $expected[$i].tag -or
            $row.prerelease -isnot [bool] -or $row.prerelease -ne $expected[$i].prerelease) {
            throw "Invalid release plan entry $i."
        }
    }
}
$expected
