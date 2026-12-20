#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$EvidenceDirectory
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($EvidenceDirectory)
if (Test-Path -LiteralPath $root) {throw 'Use an empty new evidence directory.'}
$exe = (Resolve-Path -LiteralPath (Join-Path $CandidateDirectory 'LYPDF.WinUI.exe')).Path

# Both documents have one editable square per page, with distinct positions and notes.
# The second sample reuses the same PDF name across pages.
function New-HistorySquare([string]$Id,[int]$Left,[string]$Note) {
    $spec = @{ Id=$Id;Type='rect';Note=$Note;FillColor=4294953984;IsFillHighlight=$true;
        Pts=@(@{X=$Left;Y=30},@{X=($Left+80);Y=80}) } | ConvertTo-Json -Compress -Depth 5
    $layer = if ($Left -eq 12) {12} else {13}
    "<< /Type /Annot /OC $layer 0 R /Subtype /Square /Rect [$Left 720 $($Left+80) 770] /NM ($Id) /Contents ($Note) /BM /Multiply /IC [1 0.8 0] /PV_Spec ($spec) >>"
}

foreach ($case in 'distinct','repeated') {
    $work = Join-Path $root $case
    [void][IO.Directory]::CreateDirectory($work)
    $inputFile = Join-Path $work 'links.pdf'
    $second = if ($case -eq 'distinct') { 'other' } else { 'item' }
    $objects = @(
        '<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [12 0 R 13 0 R] /D << /Order [12 0 R 13 0 R] /BaseState /ON >> >> /Dests << /pageTwo [4 0 R /FitH 710] >> >>',
        '<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 /MediaBox [0 0 600 800] /Resources << >> >>',
        '<< /Type /Page /Parent 2 0 R /Annots [10 0 R 5 0 R 6 0 R 7 0 R] /Contents 9 0 R >>',
        '<< /Type /Page /Parent 2 0 R /Annots [8 0 R 11 0 R] /Contents 9 0 R >>',
        '<< /Type /Annot /Subtype /Link /Rect [20 700 130 750] /QuadPoints [20 750 130 750 20 725 130 725] /A << /S /URI /URI (https://example.org/original) >> >>',
        '<< /Type /Annot /Subtype /Link /Rect [20 640 130 670] /Dest /pageTwo >>',
        '<< /Type /Annot /Subtype /Link /Rect [20 540 130 570] /A << /S /Named /N /NextPage >> >>',
        '<< /Type /Annot /Subtype /Link /Rect [20 540 130 570] /A << /S /URI /URI (https://example.org/other-page) >> >>',
        "<< /Length 25 >>`nstream`n0 0 0 RG 50 30 90 10 re S`nendstream",
        (New-HistorySquare 'item' 12 'first'),
        (New-HistorySquare $second 27 'second'),
        '<< /Type /OCG /Name (First) >>',
        '<< /Type /OCG /Name (Second) >>'
    )
    $size = $objects.Count+1
    $pdf = "%PDF-1.7`n"
    $xref = "xref`n0 $size`n0000000000 65535 f `n"
    for ($i=0; $i -lt $objects.Count; $i++) {
        $xref += $pdf.Length.ToString('D10') + " 00000 n `n"
        $pdf += "$($i+1) 0 obj`n$($objects[$i])`nendobj`n"
    }
    $pdf += $xref + "trailer`n<< /Root 1 0 R /Size $size >>`nstartxref`n$($pdf.Length)`n%%EOF`n"
    [IO.File]::WriteAllText($inputFile, $pdf, [Text.Encoding]::ASCII)
    $proc = Start-Process -FilePath $exe -WorkingDirectory $CandidateDirectory -WindowStyle Hidden -PassThru `
        -ArgumentList @('--new-window','--selftest-ui-document-commands',('"{0}"' -f $inputFile)) `
        -Environment @{LYPDF_DOCUMENT_COMMANDS_FIXTURES=$work;LYPDF_LINKS_PROBE='1';LYPDF_HISTORY_SAMPLE=$case;LYPDF_COMPARE_FILL_PLANS='1'} `
        -RedirectStandardError "$work/stderr.log" -RedirectStandardOutput "$work/stdout.log"
    try {
        if (!$proc.WaitForExit(100000)) {throw "Timed out on $case"}
        $proof=Get-Content -LiteralPath "$work/pdf-links.json" -Raw|ConvertFrom-Json
        if ($proc.ExitCode -ne 0 -or !$proof.Passed -or $proof.HistorySample -ne $case) {throw "History regression $case $($proof.Error)"}
        "PAGE_HISTORY_PASSED=$case"
    } finally {
        if (!$proc.HasExited) {$proc.Kill($true)}
        $proc.Dispose()
    }
}

