#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
$ErrorActionPreference = 'Stop'
$scriptPath = Join-Path $PSScriptRoot 'get-update-tag.ps1'
$build = 1798000000000
foreach ($case in @(
    @('1.0.0-beta.10','internal-beta','internal-test',$build,$true),
    @('1.0.0','stable','release',$build,$true),
    @('1.0.0','internal-beta','internal-test',$build,$false),
    @('1.0.0-beta.9','stable','release',$build,$false),
    @('1.0.0','stable','internal-test',$build,$false),
    @('1.0.0','stable','release',1,$false),
    @('1.0.0-beta.01','internal-beta','internal-test',$build,$false),
    @('1.01.0','stable','release',$build,$false),
    @('1.0.0-rc.1','stable','release',$build,$false),
    @('1.0.0','unknown','release',$build,$false)
)) {
    $version, $channel, $stage, $number, $valid = $case
    try { $tag = & $scriptPath -Version $version -Channel $channel -Stage $stage -BuildNumber $number }
    catch { if ($valid) { throw }; continue }
    if (!$valid -or $tag -cne "v$version-build.$number") { throw "Unexpected update tag $tag for $channel $stage" }
}
'Stable and beta update tags verified.'
