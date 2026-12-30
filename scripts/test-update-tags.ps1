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
$planner = Join-Path $PSScriptRoot 'get-release-plan.ps1'
$path = [IO.Path]::GetTempFileName()
try {
    foreach ($version in '1.0.0-beta.13','1.0.0-beta.14','1.0.0-beta.100','1.0.1-beta.1','1.0.0') {
        $beta = $version.Contains('-beta.')
        $bridge = $version -ceq '1.0.0-beta.13'
        $record = @{
            version=$version; updateBuildNumber=[long]$build; gitTag="v$version"
            releaseChannel=($beta ? 'internal-beta' : 'stable'); stage=($beta ? 'internal-test' : 'release')
            installer="LYPDF-$version-setup.exe"; updateTag="v$version-build.$build"
        }
        $plan = @(& $planner -Build $record)
        if ($plan.Count -ne ($bridge ? 2 : 1) -or $plan[0].tag -cne $record.updateTag -or
            $plan[0].prerelease -ne $bridge -or ($bridge -and ($plan[1].tag -cne "v$version" -or $plan[1].prerelease))) {
            throw "Unexpected release plan for $version."
        }
        $record.releasePlan = $plan
        $json = $record | ConvertTo-Json -Depth 5
        Set-Content -LiteralPath $path -Value $json
        $null = & $planner -Receipt $path
        foreach ($change in 'duplicate','missing','flag','tag','setup','channel','stringFlag') {
            $bad = $json | ConvertFrom-Json -AsHashtable
            switch ($change) {
                duplicate { $bad.releasePlan += $plan[0] }
                missing { $bad.releasePlan = @($plan | Select-Object -SkipLast 1) }
                flag { $bad.releasePlan[0].prerelease = !$bridge }
                tag { $bad.releasePlan[0].tag = "v$version" }
                setup { $bad.installer = 'unrelated.exe' }
                channel { $bad.releaseChannel = 'other' }
                stringFlag { $bad.releasePlan[0].prerelease = 'false' }
            }
            $bad | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $path
            try { $null = & $planner -Receipt $path } catch { continue }
            throw "Accepted invalid release plan for $version ($change)."
        }
    }
} finally { Remove-Item -LiteralPath $path }
'Stable and beta update tags verified.'
'Bridge and single-release receipts verified.'
