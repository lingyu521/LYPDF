#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [string]$DrawingsDirectory = $env:LYPDF_TEST_DRAWINGS,
    [switch]$Quick
)
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($DrawingsDirectory) -or !(Test-Path -LiteralPath $DrawingsDirectory -PathType Container)) {
    throw 'Pass -DrawingsDirectory or set LYPDF_TEST_DRAWINGS to a valid fixture directory.'
}
if (Test-Path -LiteralPath $EvidenceDirectory) { throw "Evidence directory already exists: $EvidenceDirectory" }
[void][IO.Directory]::CreateDirectory($EvidenceDirectory)
$drawings=@(Get-ChildItem -LiteralPath $DrawingsDirectory -File -Filter '*.pdf' | Sort-Object Name)
if ($drawings.Count -ne 4) { throw 'Expected four engineering drawing PDFs in the fixture directory.' }
$fixtures=@(foreach($drawing in $drawings) {
    $copy=Join-Path $EvidenceDirectory $drawing.Name
    Copy-Item -LiteralPath $drawing.FullName -Destination $copy
    [pscustomobject]@{ path=$drawing.FullName; copy=$copy; name=$drawing.Name; sha256=(Get-FileHash -LiteralPath $drawing.FullName).Hash }
})
$manifest=Get-Content -LiteralPath (Join-Path $CandidateDirectory 'artifact.json') -Raw | ConvertFrom-Json
$meta=[ordered]@{
    buildId=$manifest.buildId
    nativeEngine=$manifest.nativeSource
    winUiSha256=(Get-FileHash -LiteralPath (Join-Path $CandidateDirectory 'LYPDF.WinUI.dll')).Hash
    fixtures=@($fixtures | Select-Object name,sha256)
}
$meta | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $EvidenceDirectory 'config.json') -Encoding utf8
$launch=@{
    FilePath=Join-Path $CandidateDirectory 'LYPDF.WinUI.exe'
    WorkingDirectory=$CandidateDirectory
    PassThru=$true
    ArgumentList=@('--new-window','--selftest-ui-zoom-latency',('"{0}"' -f $fixtures[0].copy))
    Environment=@{ LYPDF_ZOOM_LATENCY_FIXTURES=$EvidenceDirectory; LYPDF_ZOOM_LATENCY_QUICK=$(if($Quick){'1'}else{'0'}) }
    RedirectStandardOutput=Join-Path $EvidenceDirectory 'viewer.stdout.log'
    RedirectStandardError=Join-Path $EvidenceDirectory 'viewer.stderr.log'
}
$p=Start-Process @launch
try {
    if (!$p.WaitForExit(250000)) { throw 'Zoom probe exceeded timeout.' }
    $exitCode=$p.ExitCode
} finally {
    if (!$p.HasExited) {$p.Kill(); $p.WaitForExit()}
    $p.Dispose()
}
$resultPath=Join-Path $EvidenceDirectory 'zoom-latency.json'
if (!(Test-Path -LiteralPath $resultPath)) { throw "No zoom probe result. Exit $exitCode. See $EvidenceDirectory." }
$result=Get-Content -LiteralPath $resultPath -Raw | ConvertFrom-Json
if ($exitCode -ne 0 -or !$result.Passed) { throw "Zoom probe failed: $($result.Error)" }
if ($result.entries.Count -ne $(if ($Quick) {8} else {40})) { throw 'Unexpected number of zoom measurements.' }
foreach ($fixture in $fixtures) {
    foreach ($path in @($fixture.path,$fixture.copy)){
        if ((Get-FileHash -LiteralPath $path).Hash -ne $fixture.sha256) { throw "Fixture changed: $path" }
    }
}
"ZOOM_PROOF=$resultPath"
