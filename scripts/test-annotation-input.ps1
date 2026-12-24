#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$EvidenceDirectory
)
$ErrorActionPreference = 'Stop'
$work = [IO.Path]::GetFullPath($EvidenceDirectory)
if (Test-Path -LiteralPath $work) { throw 'Choose a new evidence directory.' }
[void][IO.Directory]::CreateDirectory($work)
$fixture = Join-Path $work 'annotation-fixture.pdf'
# The red square is a PDF annotation with an independent appearance. No red ink in page content.
$text = 'BT /F1 17 Tf 32 752 Td (ANNOTATION EDITOR TEST) Tj ET'
$mark = '1 0 0 rg 0 0 100 80 re f'
$objects = @(
    '<< /Type /Catalog /Pages 2 0 R >>'
    '<< /Type /Pages /Count 1 /Kids [3 0 R] >>'
    '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 800] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> /Annots [6 0 R] >>'
    "<< /Length $($text.Length) >>`nstream`n$text`nendstream"
    '<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>'
    '<< /Type /Annot /Subtype /Square /Rect [430 40 530 120] /F 4 /NM (visibility-fixture) /IC [1 0 0] /AP << /N 7 0 R >> >>'
    "<< /Type /XObject /Subtype /Form /BBox [0 0 100 80] /Resources << >> /Length $($mark.Length) >>`nstream`n$mark`nendstream"
)
$pdf = "%PDF-1.7`n"
$xref = "xref`n0 $($objects.Count + 1)`n0000000000 65535 f `n"
for ($i = 0; $i -lt $objects.Count; $i++) {
    $xref += $pdf.Length.ToString('D10') + " 00000 n `n"
    $pdf += "$($i + 1) 0 obj`n$($objects[$i])`nendobj`n"
}
$pdf += $xref + "trailer`n<< /Root 1 0 R /Size $($objects.Count + 1) >>`nstartxref`n$($pdf.Length)`n%%EOF`n"
[IO.File]::WriteAllText($fixture, $pdf, [Text.Encoding]::ASCII)
$start = @{
    FilePath = Join-Path $CandidateDirectory 'LYPDF.WinUI.exe'
    WorkingDirectory = $CandidateDirectory
    ArgumentList = @('--new-window','--selftest-ui-document-commands',('"{0}"' -f $fixture))
    WindowStyle = 'Hidden'
    Environment = @{ LYPDF_DOCUMENT_COMMANDS_FIXTURES=$work; LYPDF_ANNOTATION_INPUT_PROBE='1'; LYPDF_ANNOTATION_APPEARANCE_PROBE='1' }
}
$p = Start-Process @start -PassThru
try {
    if (!$p.WaitForExit(90000)) { throw 'Annotation input probe timed out.' }
    $r = Get-Content -LiteralPath "$work/annotation-input.json" -Raw | ConvertFrom-Json
    if ($p.ExitCode -ne 0 -or !$r.Passed) { throw "Annotation input failed. $($r.Error)" }
    "ANNOTATION_INPUT_PASSED=$work $($r.checks.Count) checks"
} finally {
    if (!$p.HasExited) { $p.Kill() }
    $p.Dispose()
}
