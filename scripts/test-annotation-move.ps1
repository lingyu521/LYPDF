#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$FixturePdf,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [switch]$Baseline,
    [switch]$Quick,
    [switch]$Reverse
)

$ErrorActionPreference = 'Stop'
$candidate = (Resolve-Path -LiteralPath $CandidateDirectory).Path
$fixture = (Resolve-Path -LiteralPath $FixturePdf).Path
$directory = [IO.Path]::GetFullPath($EvidenceDirectory)
if (Test-Path -LiteralPath $directory) { throw 'Use a new evidence directory.' }
[void][IO.Directory]::CreateDirectory($directory)
$workingPdf = Join-Path $directory '批注拖动样本.pdf'
$fixtureHash = (Get-FileHash -LiteralPath $fixture).Hash
Copy-Item -LiteralPath $fixture -Destination $workingPdf

$launch = @{
    FilePath = Join-Path $candidate 'LYPDF.WinUI.exe'
    WorkingDirectory = $candidate
    ArgumentList = @('--new-window', '--selftest-ui-document-commands', ('"{0}"' -f $workingPdf))
    PassThru = $true
    WindowStyle = 'Hidden'
    Environment = @{
        LYPDF_DOCUMENT_COMMANDS_FIXTURES = $directory
        LYPDF_ANNOTATION_MOVE_PROBE = '1'
        LYPDF_MOVE_PROBE_RETAINED = $(if ($Baseline) {'0'} else {'1'})
        LYPDF_MOVE_PROBE_QUICK = $(if ($Quick) {'1'} else {'0'})
        LYPDF_MOVE_PROBE_REVERSE = $(if ($Reverse) {'1'} else {'0'})
    }
}
[ordered]@{
    Mode = $(if ($Baseline) {'baseline'} else {'candidate'})
    Quick = [bool]$Quick
    Reverse = [bool]$Reverse
    FixtureSha256 = $fixtureHash
    DesktopSha256 = (Get-FileHash -LiteralPath (Join-Path $candidate 'LYPDF.WinUI.dll')).Hash
    CoreSha256 = (Get-FileHash -LiteralPath (Join-Path $candidate 'PdfViewer.Core.dll')).Hash
    NativeSha256 = (Get-FileHash -LiteralPath (Join-Path $candidate 'LYpdfium.dll')).Hash
    Windows = [Environment]::OSVersion.Version.ToString()
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $directory 'environment.json') -Encoding utf8

$process = Start-Process @launch
try {
    if (!$process.WaitForExit(480000)) { throw 'Annotation move probe exceeded its time limit.' }
    $code = $process.ExitCode
} finally {
    if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }
    $process.Dispose()
}
if ((Get-FileHash -LiteralPath $fixture).Hash -ne $fixtureHash) { throw 'Source fixture changed.' }
$proof = Join-Path $directory 'annotation-move.json'
$result = Get-Content -LiteralPath $proof -Raw | ConvertFrom-Json
if ($code -ne 0 -or !$result.Passed -or $result.Cases.Count -ne 8 -or !$result.Saved.Passed) {
    throw "Annotation move probe failed. $($result.Error)"
}
Write-Output $proof
