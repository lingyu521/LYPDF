#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [Parameter(Mandatory)][string]$Drawing
)
$ErrorActionPreference = 'Stop'
$work = [IO.Path]::GetFullPath($EvidenceDirectory)
if (Test-Path -LiteralPath $work) {throw 'Use a new evidence directory.'}
$exe = (Resolve-Path -LiteralPath (Join-Path $CandidateDirectory 'LYPDF.WinUI.exe')).Path
[void][IO.Directory]::CreateDirectory($work)
$inputFile = Join-Path $work 'test.pdf'
Copy-Item -LiteralPath $Drawing -Destination $inputFile
$hash = (Get-FileHash -LiteralPath $inputFile).Hash
$launch = @{
    FilePath = $exe
    WorkingDirectory = $CandidateDirectory
    PassThru = $true
    WindowStyle = 'Hidden'
    ArgumentList = @('--new-window','--selftest-ui-document-commands',('"{0}"' -f $inputFile))
    Environment = @{LYPDF_DOCUMENT_COMMANDS_FIXTURES=$work; LYPDF_STYLE_REFRESH_PROBE='1'}
    RedirectStandardError = Join-Path $work 'stderr.log'
    RedirectStandardOutput = Join-Path $work 'stdout.log'
}
$proc = Start-Process @launch
try {
    if (!$proc.WaitForExit(120000)) {throw "Timeout. See $work"}
    $result = Get-Content -LiteralPath "$work/style-refresh.json" -Raw | ConvertFrom-Json
    if ($proc.ExitCode -ne 0 -or !$result.Passed -or !$result.MatchingPixels -or $result.Retained -ne 999 -or
        $result.timings.Count -ne 5 -or (Get-FileHash -LiteralPath $inputFile).Hash -ne $hash) {
        throw "Style refresh failed. $($result.Error)"
    }
    $result | ConvertTo-Json -Depth 4 -Compress
} finally {
    if (!$proc.HasExited) {$proc.Kill($true)}
    $proc.Dispose()
}
