#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [string]$Drawing,
    [switch]$DrawingBatch,
    [switch]$UiMatrix,
    [switch]$Pointer
)
$ErrorActionPreference = 'Stop'
if ($DrawingBatch -and !$Drawing) { throw 'DrawingBatch requires a drawing.' }
if ($Pointer) { $UiMatrix = $true }
$work = [IO.Path]::GetFullPath($EvidenceDirectory)
if (Test-Path -LiteralPath $work) { throw 'Choose a new, isolated evidence directory.' }
[void][IO.Directory]::CreateDirectory($work)
$inputFile = Join-Path $work 'flatten-input.pdf'
$objects = @(
    '<< /Type /Catalog /Pages 2 0 R >>',
    '<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R] /Count 3 /MediaBox [0 0 600 800] /Resources << >> >>',
    '<< /Type /Page /Parent 2 0 R /Annots [6 0 R 7 0 R] /Contents 8 0 R >>',
    '<< /Type /Page /Parent 2 0 R /Rotate 90 /Contents 8 0 R >>',
    '<< /Type /Page /Parent 2 0 R /Contents 8 0 R >>',
    '<< /Type /Annot /Subtype /Square /Rect [20 30 80 50] /T (AutoCAD SHX Text) /Contents <FEFF00680069006400640065006E00209632706B95E8> /Border [0 0 0] /F 64 >>',
    '<< /Type /Annot /Subtype /Square /Rect [20 90 80 120] /T (AutoCAD SHX Text) /Contents (visible) /Border [0 0 2] /C [0 0 1] >>',
    "<< /Length 25 >>`nstream`n0 0 0 RG 50 30 90 10 re S`nendstream"
)
$doc = "%PDF-1.7`n"
$xref = "xref`n0 9`n0000000000 65535 f `n"
for ($i=0; $i -lt $objects.Count; $i++) {
    $xref += $doc.Length.ToString('D10') + " 00000 n `n"
    $doc += "$($i+1) 0 obj`n$($objects[$i])`nendobj`n"
}
$doc += $xref + "trailer`n<< /Root 1 0 R /Size 9 >>`nstartxref`n$($doc.Length)`n%%EOF`n"
[IO.File]::WriteAllText($inputFile, $doc, [Text.Encoding]::ASCII)
if ($Drawing) { Copy-Item -LiteralPath $Drawing -Destination (Join-Path $work 'drawing.pdf') }
$exe = Join-Path $CandidateDirectory 'LYPDF.WinUI.exe'
$process = Start-Process -FilePath $exe -WorkingDirectory $CandidateDirectory -PassThru -WindowStyle Hidden `
    -ArgumentList @('--new-window','--selftest-ui-document-commands',('"{0}"' -f $inputFile)) `
    -Environment @{LYPDF_DOCUMENT_COMMANDS_FIXTURES=$work; LYPDF_FLATTEN_PROBE='1'; LYPDF_FLATTEN_UI_MATRIX=[int]$UiMatrix.IsPresent; LYPDF_FLATTEN_POINTER=[int]$Pointer.IsPresent; LYPDF_FLATTEN_DRAWING_BATCH=[int]$DrawingBatch.IsPresent} `
    -RedirectStandardError "$work/stderr.log" -RedirectStandardOutput "$work/stdout.log"
try {
    if (!$process.WaitForExit($(if ($DrawingBatch) { 600000 } elseif ($UiMatrix) { 270000 } else { 165000 }))) { throw "Flatten probe timed out. See $work" }
    $proof = Get-Content -LiteralPath "$work/flatten-proof.json" -Raw | ConvertFrom-Json
    if ($process.ExitCode -ne 0 -or !$proof.Passed) { throw "Flatten probe failed. $($proof.Error) $($proof.Status)" }
    "FLATTEN_PASSED=$work"
} finally {
    if (!$process.HasExited) { $process.Kill($true) }
    $process.Dispose()
}
