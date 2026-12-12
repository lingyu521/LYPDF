#Requires -Version 7.0
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [string]$DrawingsDirectory = $env:LYPDF_TEST_DRAWINGS
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($DrawingsDirectory) -or !(Test-Path -LiteralPath $DrawingsDirectory -PathType Container)) {
    throw 'Pass -DrawingsDirectory or set LYPDF_TEST_DRAWINGS to a valid fixture directory.'
}
$EvidenceDirectory = [IO.Path]::GetFullPath($EvidenceDirectory)
[void][IO.Directory]::CreateDirectory($EvidenceDirectory)
$drawings = @(Get-ChildItem -LiteralPath $DrawingsDirectory -File -Filter '*.pdf' | Sort-Object Name)
if ($drawings.Count -ne 4) { throw "Expected four engineering drawings in $DrawingsDirectory." }
$fixtures = @(
    foreach ($drawing in $drawings) {
        $copy = Join-Path $EvidenceDirectory $drawing.Name
        Copy-Item -LiteralPath $drawing.FullName -Destination $copy
        $hash = (Get-FileHash -LiteralPath $drawing.FullName).Hash
        if ((Get-FileHash -LiteralPath $copy).Hash -ne $hash) { throw "Sample copy differs: $copy" }
        [pscustomobject]@{ name = $drawing.Name; original = $drawing.FullName; copy = $copy; sha256 = $hash }
    }
)

$application = Join-Path $CandidateDirectory 'LYPDF.WinUI.exe'
$result = Join-Path $EvidenceDirectory 'render-lifecycle.json'
if (Test-Path -LiteralPath $result) { throw "Verification result already exists: $result" }
$launch = @{
    FilePath = $application
    WorkingDirectory = $CandidateDirectory
    PassThru = $true
    WindowStyle = 'Hidden'
    ArgumentList = @('--new-window', '--selftest-ui-render-lifecycle', ('"{0}"' -f $fixtures[0].copy))
    Environment = @{ LYPDF_RENDER_LIFECYCLE_FIXTURES = $EvidenceDirectory }
    RedirectStandardOutput = Join-Path $EvidenceDirectory 'viewer.stdout.log'
    RedirectStandardError = Join-Path $EvidenceDirectory 'viewer.stderr.log'
}
$process = Start-Process @launch
try {
    if (!$process.WaitForExit(140000)) { throw "Lifecycle test timed out. See $EvidenceDirectory." }
    $exitCode = $process.ExitCode
} finally {
    if (!$process.HasExited) {
        $process.Kill()
        $process.WaitForExit()
    }
    $process.Dispose()
}
if (!(Test-Path -LiteralPath $result)) { throw "Lifecycle test produced no result (exit $exitCode). See $EvidenceDirectory." }
$proof = Get-Content -LiteralPath $result -Raw | ConvertFrom-Json
if ($exitCode -ne 0 -or !$proof.Passed) { throw "Lifecycle test failed. $($proof.Error) See $result." }
foreach ($fixture in $fixtures) {
    foreach ($path in @($fixture.original, $fixture.copy)) {
        if ((Get-FileHash -LiteralPath $path).Hash -ne $fixture.sha256) { throw "Fixture was modified: $path" }
    }
}
$fixtures | Select-Object name,sha256 | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $EvidenceDirectory 'fixture-sha256.json') -Encoding utf8
"LIFECYCLE_VERIFIED=$result"
