#Requires -Version 7.4
[CmdletBinding()]
param([Parameter(Mandatory)][string]$SourceDirectory)

$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $SourceDirectory).Path
$entry = Join-Path $source 'fpdfsdk/fpdf_content_edit.cpp'
$text = [IO.File]::ReadAllText($entry)
$anchor = '#include "fpdfsdk/lypdf_annotation_replies.inc"'
if ([regex]::Matches($text, [regex]::Escape($anchor)).Count -ne 1) {
    throw 'The LYpdfium source does not have the expected annotation extension entry.'
}
$lineEnding = if ($text.Contains("`r`n")) { "`r`n" } else { "`n" }
$base = $text
foreach ($name in 'lypdf_annotation_save.inc','lypdf_annotation_assets.inc','lypdf_annotation_cloud_border.inc','lypdf_annotation_interop.inc','lypdf_annotation_freetext.inc','lypdf_annotation_hatch.inc','lypdf_annotation_curves.inc') {
    $original = Join-Path $PSScriptRoot "patches/$name"
    $target = Join-Path $source "fpdfsdk/$name"
    if (!(Test-Path -LiteralPath $target) -or
        (Get-FileHash -LiteralPath $original).Hash -ne (Get-FileHash -LiteralPath $target).Hash) {
        Copy-Item -LiteralPath $original -Destination $target -Force
    }
    $next = '#include "fpdfsdk/' + $name + '"'
    if (!$text.Contains($next)) { $text = $text.Replace($anchor, $anchor + $lineEnding + $next) }
    $anchor = $next
}
if ($text -cne $base) { [IO.File]::WriteAllText($entry, $text) }

$signatureEntry = Join-Path $source 'fpdfsdk/fpdf_signature.cpp'
$signatureText = [IO.File]::ReadAllText($signatureEntry)
if (!$signatureText.Contains('CollectSignatures(CPDF_Document* doc)') -and
    !$signatureText.Contains('class SignatureCollector')) {
    throw 'The LYpdfium source does not have the expected signature inventory extension.'
}
$name = 'lypdf_unsigned_edit_copy.inc'
$original = Join-Path $PSScriptRoot "patches/$name"
$target = Join-Path $source "fpdfsdk/$name"
if (!(Test-Path -LiteralPath $target) -or
    (Get-FileHash -LiteralPath $original).Hash -ne (Get-FileHash -LiteralPath $target).Hash) {
    Copy-Item -LiteralPath $original -Destination $target -Force
}
$include = '#include "fpdfsdk/' + $name + '"'
if (!$signatureText.Contains($include)) {
    [IO.File]::AppendAllText($signatureEntry, [Environment]::NewLine + $include + [Environment]::NewLine)
}

$annotationEntry = Join-Path $source 'fpdfsdk/fpdf_annot.cpp'
$annotationText = [IO.File]::ReadAllText($annotationEntry)
$support = [regex]::Match($annotationText, '(?m)^FPDFAnnot_IsSupportedSubtype\(FPDF_ANNOTATION_SUBTYPE subtype\) \{[\s\S]*?^\}')
if (!$support.Success -or !$support.Value.Contains('    case FPDF_ANNOT_LINK:')) {
    throw 'The LYpdfium source does not have the expected annotation creation switch.'
}
if (!$support.Value.Contains('    case FPDF_ANNOT_LINE:')) {
    $newline = if ($support.Value.Contains("`r`n")) { "`r`n" } else { "`n" }
    $updated = $support.Value.Replace('    case FPDF_ANNOT_LINK:', '    case FPDF_ANNOT_LINE:' + $newline + '    case FPDF_ANNOT_LINK:')
    $annotationText = $annotationText.Remove($support.Index, $support.Length).Insert($support.Index, $updated)
    [IO.File]::WriteAllText($annotationEntry, $annotationText)
}
