#Requires -Version 7.0
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [string]$DrawingsDirectory = $env:LYPDF_TEST_DRAWINGS,
    [ValidateRange(1, 180)][int]$Minutes = 30,
    [ValidateRange(3, 5)][int]$CopiesPerDrawing = 3,
    [ValidatePattern('^[0-9a-f]{40}$')][string]$SourceCommit
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($DrawingsDirectory) -or !(Test-Path -LiteralPath $DrawingsDirectory -PathType Container)) {
    throw 'Pass -DrawingsDirectory or set LYPDF_TEST_DRAWINGS to a valid fixture directory.'
}
if (Test-Path -LiteralPath $EvidenceDirectory) { throw "Choose a fresh evidence directory: $EvidenceDirectory" }
[void][IO.Directory]::CreateDirectory($EvidenceDirectory)
$drawings = @(Get-ChildItem -LiteralPath $DrawingsDirectory -File -Filter '*.pdf' | Sort-Object Name)
if ($drawings.Count -ne 4) { throw "Expected four engineering drawings in $DrawingsDirectory." }
$fixtures = @(
    foreach ($drawing in $drawings) {
        $hash = (Get-FileHash -LiteralPath $drawing.FullName).Hash
        foreach ($duplicate in 1..$CopiesPerDrawing) {
            $copy = Join-Path $EvidenceDirectory ('{0}-{1}' -f $duplicate, $drawing.Name)
            Copy-Item -LiteralPath $drawing.FullName -Destination $copy
            if ((Get-FileHash -LiteralPath $copy).Hash -ne $hash) { throw "Fixture copy differs: $copy" }
            [pscustomobject]@{ original = $drawing.FullName; copy = $copy; sha256 = $hash }
        }
    }
)
$fixtures | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $EvidenceDirectory 'fixture-sha256.json') -Encoding utf8
$result = Join-Path $EvidenceDirectory 'tab-memory.json'
$manifest = Join-Path $CandidateDirectory 'artifact.json'
$desktop = Join-Path $CandidateDirectory 'LYPDF.WinUI.exe'
[ordered]@{
    sourceCommit = $SourceCommit
    buildId = (Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json).buildId
    artifactSha256 = (Get-FileHash -LiteralPath $manifest).Hash
    executableSha256 = (Get-FileHash -LiteralPath $desktop).Hash
    desktopAssemblySha256 = (Get-FileHash -LiteralPath (Join-Path $CandidateDirectory 'LYPDF.WinUI.dll')).Hash
    fixtureCount = $fixtures.Count
    startedUtc = [DateTime]::UtcNow.ToString('O')
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $EvidenceDirectory 'candidate.json') -Encoding utf8
$launch = @{
    FilePath = $desktop
    WorkingDirectory = $CandidateDirectory
    PassThru = $true
    WindowStyle = 'Hidden'
    ArgumentList = @('--new-window', '--selftest-ui-render-lifecycle', ('"{0}"' -f $fixtures[0].copy))
    Environment = @{
        LYPDF_RENDER_LIFECYCLE_FIXTURES = $EvidenceDirectory
        LYPDF_TAB_MEMORY_MINUTES = [string]$Minutes
        LYPDF_TAB_MEMORY_FIXTURE_COUNT = [string]$fixtures.Count
    }
    RedirectStandardOutput = Join-Path $EvidenceDirectory 'viewer.stdout.log'
    RedirectStandardError = Join-Path $EvidenceDirectory 'viewer.stderr.log'
}
$process = Start-Process @launch
try {
    if (!$process.WaitForExit(($Minutes + 10) * 60000)) { throw "Tab memory test timed out. See $EvidenceDirectory." }
    $exitCode = $process.ExitCode
} finally {
    if (!$process.HasExited) {
        $process.Kill()
        $process.WaitForExit()
    }
    $process.Dispose()
}
if (!(Test-Path -LiteralPath $result)) { throw "No memory test result (exit $exitCode). See $EvidenceDirectory." }
foreach ($fixture in $fixtures) {
    foreach ($path in @($fixture.original, $fixture.copy)) {
        if ((Get-FileHash -LiteralPath $path).Hash -ne $fixture.sha256) { throw "Fixture was modified: $path" }
    }
}
$proof = Get-Content -LiteralPath $result -Raw | ConvertFrom-Json
if ($proof.Error) { throw "Tab memory test failed. $($proof.Error) See $result." }
if ($exitCode -ne 0 -or !$proof.Passed -or $proof.MeasuredSeconds -lt $Minutes * 60 -or $proof.PeakTabs -lt 12 -or
    !$proof.AllDocumentsDisposed -or !$proof.GateReleased -or $proof.RetainedSessions -ne 0 -or $proof.RetainedDocuments -ne 0) {
    $growth = [math]::Round(($proof.LastClosedPrivateBytes - $proof.FirstClosedPrivateBytes) / 1MB, 1)
    $final = [math]::Round(($proof.FinalPrivateBytes - $proof.FirstClosedPrivateBytes) / 1MB, 1)
    $handles = $proof.LastClosedHandles - $proof.FirstClosedHandles
    throw ("Tab memory test failed (exit $exitCode). $($proof.PeakTabs) tabs, $($proof.MeasuredSeconds) s. " +
        "Closed and final growth $growth and $final MiB (limit $($proof.AllowedClosedPrivateGrowth / 1MB) MiB), " +
        "handle growth $handles (limit $($proof.AllowedClosedHandleGrowth)). " +
        "Disposed=$($proof.AllDocumentsDisposed), gate released=$($proof.GateReleased), " +
        "retained sessions/documents=$($proof.RetainedSessions)/$($proof.RetainedDocuments). See $result.")
}
"TAB_MEMORY_VERIFIED=$result"
