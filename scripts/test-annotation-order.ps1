#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$OwnedFixture,
    [Parameter(Mandatory)][string]$BluebeamFixture,
    [Parameter(Mandatory)][string]$EvidenceDirectory
)

$ErrorActionPreference = 'Stop'
$candidate = (Resolve-Path -LiteralPath $CandidateDirectory).Path
$owned = (Resolve-Path -LiteralPath $OwnedFixture).Path
$bluebeam = (Resolve-Path -LiteralPath $BluebeamFixture).Path
$evidence = [IO.Path]::GetFullPath($EvidenceDirectory)
if (Test-Path -LiteralPath $evidence) { throw 'Use a new evidence directory.' }
[void][IO.Directory]::CreateDirectory($evidence)
$ownedCopy = Join-Path $evidence 'owned.pdf'
Copy-Item -LiteralPath $owned -Destination $ownedCopy
Copy-Item -LiteralPath $bluebeam -Destination (Join-Path $evidence 'external.pdf')

$ownedHash = (Get-FileHash -LiteralPath $owned).Hash
$bluebeamHash = (Get-FileHash -LiteralPath $bluebeam).Hash
[ordered]@{
    OwnedFixtureSha256 = $ownedHash
    BluebeamFixtureSha256 = $bluebeamHash
    DesktopSha256 = (Get-FileHash -LiteralPath (Join-Path $candidate 'LYPDF.WinUI.dll')).Hash
    CoreSha256 = (Get-FileHash -LiteralPath (Join-Path $candidate 'PdfViewer.Core.dll')).Hash
    NativeSha256 = (Get-FileHash -LiteralPath (Join-Path $candidate 'LYpdfium.dll')).Hash
    Windows = [Environment]::OSVersion.Version.ToString()
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $evidence 'environment.json') -Encoding utf8

$process = Start-Process -FilePath (Join-Path $candidate 'LYPDF.WinUI.exe') -WorkingDirectory $candidate `
    -ArgumentList @('--new-window', '--selftest-ui-document-commands', ('"{0}"' -f $ownedCopy)) `
    -WindowStyle Hidden -PassThru -Environment @{
        LYPDF_DOCUMENT_COMMANDS_FIXTURES = $evidence
        LYPDF_ANNOTATION_ORDER_PROBE = '1'
    }
try {
    if (!$process.WaitForExit(180000)) { throw 'Annotation order check exceeded its time limit.' }
    $code = $process.ExitCode
} finally {
    if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }
    $process.Dispose()
}
if ((Get-FileHash -LiteralPath $owned).Hash -ne $ownedHash -or
    (Get-FileHash -LiteralPath $bluebeam).Hash -ne $bluebeamHash) {
    throw 'An original PDF fixture changed.'
}
$proof = Join-Path $evidence 'annotation-order.json'
if (!(Test-Path -LiteralPath $proof)) { throw "Annotation order check exited with code $code and produced no result." }
$result = Get-Content -LiteralPath $proof -Raw | ConvertFrom-Json
if ($code -ne 0 -or !$result.Passed -or !$result.FixtureClosed -or !$result.WindowClosed) { throw "Annotation order check failed with exit code $code. $($result.Error)" }
Write-Output $proof
