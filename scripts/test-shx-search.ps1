#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [string]$CasesFile
)
$ErrorActionPreference = 'Stop'
$work = [IO.Path]::GetFullPath($EvidenceDirectory)
if (Test-Path -LiteralPath $work) { throw 'Choose a new, isolated evidence directory.' }
[void][IO.Directory]::CreateDirectory($work)
$inputFile = Join-Path $work 'search-0.pdf'
# No page text. Two identical SHX helpers, one ordinary note and a second page.
$helper = '<< /Type /Annot /Subtype /Square /Rect [60 664 120 680] /Border [0 0 0] /F 64 /T (AutoCAD SHX Text) /Contents (SHX-A1) >>'
$objects = @(
    '<< /Type /Catalog /Pages 2 0 R >>',
    '<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 /MediaBox [0 0 600 800] /Resources << >> >>',
    '<< /Type /Page /Parent 2 0 R /CropBox [20 40 580 760] /Rotate 270 /Annots [5 0 R 6 0 R 7 0 R] >>',
    '<< /Type /Page /Parent 2 0 R /Annots [8 0 R] >>',
    $helper, $helper,
    '<< /Type /Annot /Subtype /Square /Rect [200 320 240 350] /T (Reviewer) /Contents (SHX-A1) >>',
    $helper.Replace('/F 64','/F 128')
)
$doc = "%PDF-1.7`n"
$xref = "xref`n0 9`n0000000000 65535 f `n"
for ($i=0; $i -lt $objects.Count; $i++) {
    $xref += $doc.Length.ToString('D10') + " 00000 n `n"
    $doc += "$($i+1) 0 obj`n$($objects[$i])`nendobj`n"
}
$doc += $xref + "trailer`n<< /Root 1 0 R /Size 9 >>`nstartxref`n$($doc.Length)`n%%EOF`n"
[IO.File]::WriteAllText($inputFile, $doc, [Text.Encoding]::ASCII)
$lists = [Collections.Generic.List[object]]::new()
$lists.Add(@(@{Query='SHX-A1';Count=2;Shx=2},@{Query='a1';Count=2;Shx=2}))
# Optional local JSON array of {Path, Convert, Queries: [{Query, Count, Shx}]}.
if ($CasesFile) {
    foreach ($case in (Get-Content -LiteralPath $CasesFile -Raw | ConvertFrom-Json)) {
        $prefix = if ($case.Convert) { 'convert' } else { 'search' }
        Copy-Item -LiteralPath $case.Path -Destination (Join-Path $work "$prefix-$($lists.Count).pdf")
        $lists.Add(@($case.Queries))
    }
}
# Convert the duplicate helpers on the cropped page. The locked second page stays searchable.
Copy-Item -LiteralPath $inputFile -Destination (Join-Path $work "convert-$($lists.Count).pdf")
$lists.Add(@(@{Query='SHX-A1';Count=2;Shx=1},@{Query='a1';Count=2;Shx=1}))
ConvertTo-Json -InputObject $lists -Depth 6 | Set-Content -LiteralPath "$work/queries.json" -Encoding utf8
$exe = Join-Path $CandidateDirectory 'LYPDF.WinUI.exe'
$process = Start-Process -FilePath $exe -WorkingDirectory $CandidateDirectory -PassThru -WindowStyle Hidden `
    -ArgumentList @('--new-window','--selftest-ui-document-commands',('"{0}"' -f $inputFile)) `
    -Environment @{LYPDF_DOCUMENT_COMMANDS_FIXTURES=$work; LYPDF_SHX_SEARCH_PROBE='1'} `
    -RedirectStandardError "$work/stderr.log" -RedirectStandardOutput "$work/stdout.log"
try {
    if (!$process.WaitForExit(180000)) { throw "SHX search probe timed out. See $work" }
    $proof = Get-Content -LiteralPath "$work/find-proof.json" -Raw | ConvertFrom-Json
    if ($process.ExitCode -ne 0 -or !$proof.Passed) { throw "SHX search probe failed. $($proof.Error) $($proof.Status)" }
    "SHX_SEARCH_PASSED=$work"
} finally {
    if (!$process.HasExited) { $process.Kill($true) }
    $process.Dispose()
}
