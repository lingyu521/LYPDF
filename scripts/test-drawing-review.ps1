#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [string]$PlanA, [string]$PlanB, [string]$PlanSet, [string]$LayerSet,
    [switch]$DuplicateLayers,
    [switch]$EditableTrial
)
$ErrorActionPreference = 'Stop'
$work = [IO.Path]::GetFullPath($EvidenceDirectory)
if (Test-Path -LiteralPath $work) { throw 'Choose a new, isolated evidence directory.' }
[void][IO.Directory]::CreateDirectory($work)

function New-ReviewSheet([string]$Name, [int]$First, [bool]$Pair, [bool]$Duplicates = $false) {
    $kids = if ($Pair) { '/Count 2 /Kids [3 0 R 4 0 R]' } else { '/Count 1 /Kids [3 0 R]' }
    $objects = @(
        '<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [5 0 R 6 0 R] /D << /Order [5 0 R 6 0 R] /BaseState /ON /ON [5 0 R 6 0 R] >> >> >>',
        "<< /Type /Pages $kids /MediaBox [0 0 600 400] /Resources << /Properties << /Walls 5 0 R /Equip 6 0 R >> /XObject << /Fx 9 0 R >> >> >>",
        "<< /Type /Page /Parent 2 0 R /Contents $First 0 R >>",
        '<< /Type /Page /Parent 2 0 R /Contents 8 0 R >>',
        '<< /Type /OCG /Name (Walls) >>',
        '<< /Type /OCG /Name (Equipment) >>'
    )
    $wall = '/OC /Walls BDC 0 G 2 w 40 40 520 320 re S 160 40 m 160 260 l 560 260 l S 40 145 m 330 145 l 330 40 l S 395 360 m 395 260 l S EMC '
    $a = $wall + '/OC /Walls BDC 0 g 80 250 80 80 re f EMC /OC /Equip BDC q 1 0 0 1 390 80 cm /Fx Do Q EMC /OC /Walls BDC 0 g 505 314 3 4 re f EMC /OC /Equip BDC 0 g 512 314 3 4 re f EMC'
    $b = $wall + '/OC /Equip BDC 0 g 270 170 60 60 re f 415 110 50 35 re f EMC'
    if ($Duplicates) {
        # Both pages inherit every resource. Only content membership identifies the right WALL.
        $objects[0] = '<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [5 0 R 6 0 R 10 0 R 11 0 R 12 0 R] /D << /Order [5 0 R 6 0 R 10 0 R 11 0 R 12 0 R] /BaseState /ON /OFF [11 0 R] >> >> >>'
        $objects[1] = $objects[1].Replace('/Count 2 /Kids [3 0 R 4 0 R]','/Count 3 /Kids [3 0 R 4 0 R 14 0 R]')
        $objects[1] = $objects[1].Replace('/Equip 6 0 R','/Equip 6 0 R /Col 10 0 R /Hidden 11 0 R')
        $objects[2] = $objects[2].Replace('/Type /Page','/Type /Page /Annots [13 0 R]')
        $objects[4] = $objects[5] = '<< /Type /OCG /Name (WALL) >>'
        $a = '/OC /Walls BDC 0 g 80 250 80 80 re f EMC /OC /Col BDC 0 g 150 100 40 40 re f EMC /OC /Hidden BDC 0 g 300 100 40 40 re f EMC'
        $b = '/OC /Equip BDC 0 g 415 110 50 35 re f EMC /OC /Col BDC 0 g 120 140 40 40 re f EMC'
    }
    foreach ($content in $a,$b) {
        $objects += "<< /Length $($content.Length) >>`nstream`n$content`nendstream"
    }
    $form = '0 g 10 10 70 60 re f'
    $objects += "<< /Type /XObject /Subtype /Form /BBox [0 0 100 100] /Resources << >> /Length $($form.Length) >>`nstream`n$form`nendstream"
    if ($Duplicates) {
        $objects += @(
            '<< /Type /OCG /Name (Column) >>',
            '<< /Type /OCG /Name (Column) >>',
            '<< /Type /OCG /Name (NoteLayer) >>',
            '<< /Type /Annot /Subtype /Square /Rect [20 20 30 30] /OC 12 0 R /C [1 0 0] >>',
            '<< /Type /Page /Parent 2 0 R >>'
        )
    }
    $size = $objects.Count + 1
    $doc = "%PDF-1.7`n"
    $xref = "xref`n0 $size`n0000000000 65535 f `n"
    for ($i=0; $i -lt $objects.Count; $i++) {
        $xref += $doc.Length.ToString('D10') + " 00000 n `n"
        $doc += "$($i+1) 0 obj`n$($objects[$i])`nendobj`n"
    }
    $doc += $xref + "trailer`n<< /Root 1 0 R /Size $size >>`nstartxref`n$($doc.Length)`n%%EOF`n"
    [IO.File]::WriteAllText((Join-Path $work $Name), $doc, [Text.Encoding]::ASCII)
}
New-ReviewSheet 'set.pdf' 7 $true
New-ReviewSheet 'a.pdf' 7 $false
New-ReviewSheet 'b.pdf' 8 $false
if ($PlanA -and $PlanB) {
    Copy-Item -LiteralPath $PlanA -Destination (Join-Path $work 'real-a.pdf')
    Copy-Item -LiteralPath $PlanB -Destination (Join-Path $work 'real-b.pdf')
}
if ($PlanSet) { Copy-Item -LiteralPath $PlanSet -Destination (Join-Path $work 'real-set.pdf') }
$entry = 'set.pdf'
if ($DuplicateLayers) {
    $entry = 'layers.pdf'
    New-ReviewSheet $entry 7 $true $true
} elseif ($LayerSet) {
    $entry = 'layers.pdf'
    Copy-Item -LiteralPath $LayerSet -Destination (Join-Path $work $entry)
}
$exe = Join-Path $CandidateDirectory 'LYPDF.WinUI.exe'
$p = Start-Process -FilePath $exe -WorkingDirectory $CandidateDirectory -PassThru -WindowStyle Hidden `
    -ArgumentList @('--new-window','--selftest-ui-document-commands',('"{0}"' -f (Join-Path $work $entry))) `
    -Environment @{LYPDF_DOCUMENT_COMMANDS_FIXTURES=$work; LYPDF_REVIEW_PROBE='1';
        LYPDF_DUPLICATE_LAYERS_PROBE=([int]$DuplicateLayers.IsPresent).ToString();
        LYPDF_EDITABLE_REVIEW_TRIAL=([int]$EditableTrial.IsPresent).ToString()} `
    -RedirectStandardError "$work/stderr.log" -RedirectStandardOutput "$work/stdout.log"
try {
    if (!$p.WaitForExit(360000)) { throw "Drawing review test timed out. See $work" }
    $result = Get-Content -LiteralPath "$work/review.json" -Raw | ConvertFrom-Json
    if ($p.ExitCode -ne 0 -or !$result.Passed) { throw "Drawing review test failed. $($result.Error) $($result.Status)" }
    "REVIEW_PASSED=$work $($result.Checks.Count) checks"
} finally {
    if (!$p.HasExited) { $p.Kill($true) }
    $p.Dispose()
}
