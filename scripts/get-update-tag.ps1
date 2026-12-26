#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
# Shared by the installer receipt and the offline release contract check.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$Channel,
    [Parameter(Mandatory)][string]$Stage,
    [Parameter(Mandatory)][long]$BuildNumber
)
$ErrorActionPreference = 'Stop'
$beta = $Channel -ceq 'internal-beta' -and $Stage -ceq 'internal-test'
$stable = $Channel -ceq 'stable' -and $Stage -ceq 'release'
if (!$beta -and !$stable) { throw 'Unexpected release channel or stage.' }
$pattern = if ($beta) { '\A([0-9]+\.[0-9]+\.[0-9]+)-beta\.([1-9][0-9]*)\z' } else { '\A([0-9]+\.[0-9]+\.[0-9]+)\z' }
if ($Version -cnotmatch $pattern) { throw 'Product version does not match its update channel.' }
$core = [version]$Matches[1]
if ($core.ToString(3) -cne $Matches[1] -or ($beta -and [int]$Matches[2] -lt 1) -or
    $BuildNumber -lt 1000000000000 -or $BuildNumber -gt 9999999999999) {
    throw 'Expected a canonical version and a 13-digit UTC build number.'
}
"v$Version-build.$BuildNumber"
