param(
    [Parameter(Mandatory)][string]$Candidate,
    [Parameter(Mandatory)][string]$Evidence,
    [Parameter(Mandatory)][string]$Catalog,
    [Parameter(Mandatory)][string]$ReferencePdf
)
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $Evidence) { throw 'Use a new evidence directory.' }
[void][IO.Directory]::CreateDirectory($Evidence)
Copy-Item -LiteralPath $Catalog -Destination (Join-Path $Evidence 'cross-app-qa.catalog.json')
$startup = Join-Path $Evidence 'reference-a0.pdf'
Copy-Item -LiteralPath $ReferencePdf -Destination $startup
$hash = (Get-FileHash -LiteralPath $startup).Hash
$env:LYPDF_DOCUMENT_COMMANDS_FIXTURES = $Evidence
$env:LYPDF_DRAWING_MULTIFORMAT_PROBE = '1'
$process = Start-Process -FilePath (Join-Path $Candidate 'LYPDF.WinUI.exe') -WorkingDirectory $Candidate -ArgumentList @('--selftest-ui-document-commands', ('"{0}"' -f $startup)) -PassThru
try {
    if (!$process.WaitForExit(45000)) { throw 'Multi-size scheme UI test timed out.' }
    $report = Get-Content -LiteralPath (Join-Path $Evidence 'drawing-multiformat.json') -Raw | ConvertFrom-Json
    $report | ConvertTo-Json -Depth 5
    if (!$report.Passed -or $process.ExitCode -ne 0) { throw 'Multi-size scheme UI test failed.' }
    if ((Get-FileHash -LiteralPath $startup).Hash -ne $hash) { throw 'Reference PDF changed.' }
} finally {
    if (!$process.HasExited) {
        [void]$process.CloseMainWindow()
        [void]$process.WaitForExit(5000)
    }
    $process.Dispose()
    Remove-Item Env:LYPDF_DRAWING_MULTIFORMAT_PROBE,Env:LYPDF_DOCUMENT_COMMANDS_FIXTURES -ErrorAction SilentlyContinue
}
