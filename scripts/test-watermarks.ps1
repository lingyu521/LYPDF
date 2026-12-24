#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [Parameter(Mandatory)][string]$Source,
    [string]$CleanControl,
    [string]$BatchFixture,
    [switch]$CheckThemes,
    [int]$TimeoutSeconds = 360
)
$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path -LiteralPath (Join-Path $CandidateDirectory 'LYPDF.WinUI.exe')).Path
$root = [IO.Path]::GetFullPath($EvidenceDirectory)
if (Test-Path -LiteralPath $root) { throw 'Use a new evidence directory.' }
[void][IO.Directory]::CreateDirectory($root)
$inputFile = Join-Path $root 'source.pdf'
$originalHash = (Get-FileHash -LiteralPath $Source).Hash
Copy-Item -LiteralPath $Source -Destination $inputFile
if ($BatchFixture) {
    $batch = Join-Path $root 'batch'
    foreach ($dir in 'first','second') {
        [void][IO.Directory]::CreateDirectory((Join-Path $batch $dir))
        Copy-Item -LiteralPath $BatchFixture -Destination (Join-Path $batch "$dir/repeat.pdf")
    }
    if ($CleanControl) { Copy-Item -LiteralPath $CleanControl -Destination (Join-Path $batch 'control.pdf') }
    [IO.File]::WriteAllText((Join-Path $batch 'invalid.pdf'),'intentionally invalid input')
}
$options = @{
    FilePath = $exe
    WorkingDirectory = Split-Path -Parent $exe
    PassThru = $true
    WindowStyle = 'Hidden'
    ArgumentList = @('--new-window','--selftest-ui-render-lifecycle',('"{0}"' -f $inputFile))
    Environment = @{ LYPDF_RENDER_LIFECYCLE_FIXTURES = $root; LYPDF_WATERMARK_REVIEW_PROBE = '1' }
    RedirectStandardOutput = Join-Path $root 'stdout.log'
    RedirectStandardError = Join-Path $root 'stderr.log'
}
if ($CheckThemes) { $options.Environment.LYPDF_WATERMARK_THEMES = '1' }
$process = Start-Process @options
try {
    if (!$process.WaitForExit($TimeoutSeconds*1000)) { throw "Watermark test timed out. See $root" }
    $report = Get-Content -LiteralPath (Join-Path $root 'watermark.json') -Raw | ConvertFrom-Json
    $report | ConvertTo-Json
    if ($process.ExitCode -ne 0 -or !$report.Passed) { throw 'Watermark interaction failed.' }
    if ($BatchFixture -and (@($report.steps -like 'batch Written*').Count -ne 2 -or
        @($report.steps -like 'batch Failed*').Count -ne 1 -or
        ($CleanControl -and @($report.steps -like 'batch Skipped*').Count -ne 1))) { throw 'Batch outcomes differ.' }
    foreach ($path in $Source,$inputFile) {
        if ((Get-FileHash -LiteralPath $path).Hash -ne $originalHash) { throw "Source changed: $path" }
    }
} finally {
    if (!$process.HasExited) { $process.Kill($true) }
    $process.Dispose()
}
