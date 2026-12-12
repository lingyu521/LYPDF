param(
    [Parameter(Mandatory)][string]$Candidate,
    [Parameter(Mandatory)][string]$Fixtures,
    [Parameter(Mandatory)][string]$Evidence
)
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $Evidence) { throw 'Use a new evidence directory.' }
$source = Join-Path $Evidence 'ocr-source'
[void][IO.Directory]::CreateDirectory($source)
Get-ChildItem -LiteralPath $Fixtures -File | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $source }
$startup = Join-Path $source '01.pdf'
$fileHashes = @(Get-ChildItem -LiteralPath $source -File -Filter '*.pdf' | Get-FileHash | Select-Object -ExpandProperty Hash)
$env:LYPDF_DOCUMENT_COMMANDS_FIXTURES = $Evidence
$env:LYPDF_DRAWING_RENAME_PROBE = '1'
$exe = Join-Path $Candidate 'LYPDF.WinUI.exe'
$app = Start-Process -FilePath $exe -ArgumentList @('--selftest-ui-document-commands', ('"{0}"' -f $startup)) -WorkingDirectory $Candidate -PassThru
try {
    if (!$app.WaitForExit(90000)) { throw 'OCR rename UI test timed out.' }
    $report = Join-Path $Evidence 'drawing-rename.json'
    if (!(Test-Path -LiteralPath $report)) { throw "OCR test exited $($app.ExitCode) before writing evidence." }
    $result = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    $result | ConvertTo-Json -Depth 4
    if (!$result.Passed -or $app.ExitCode -ne 0) { throw 'OCR rename UI test failed.' }
    $endHashes = @(Get-ChildItem -LiteralPath $source -File -Filter '*.pdf' | Get-FileHash | Select-Object -ExpandProperty Hash)
    if (Compare-Object $fileHashes $endHashes) { throw 'Source PDF hash changed.' }
} finally {
    if (!$app.HasExited) {
        [void]$app.CloseMainWindow()
        [void]$app.WaitForExit(10000)
    }
    $app.Dispose()
    Remove-Item Env:LYPDF_DOCUMENT_COMMANDS_FIXTURES,Env:LYPDF_DRAWING_RENAME_PROBE -ErrorAction SilentlyContinue
}
