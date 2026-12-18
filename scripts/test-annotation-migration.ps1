#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$EvidenceDirectory
)
$ErrorActionPreference = 'Stop'
$work = [IO.Path]::GetFullPath($EvidenceDirectory)
if (Test-Path -LiteralPath $work) { throw 'Choose a new, isolated evidence directory.' }
[void][IO.Directory]::CreateDirectory($work)

function New-MigrationSheet([string]$Name, [string]$First, [string]$Second) {
    $objects = @(
        "<< /Type /Catalog /Pages 2 0 R /PageLabels << /Nums [0 << /P ($First) >> 1 << /P ($Second) >>] >> >>",
        '<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] /MediaBox [0 0 595.276 841.89] /Resources << /Font << /F1 5 0 R >> >> >>',
        '<< /Type /Page /Parent 2 0 R /Contents 6 0 R >>',
        '<< /Type /Page /Parent 2 0 R /Contents 7 0 R >>',
        '<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>'
    )
    foreach ($value in $First,$Second) {
        $stream = "BT /F1 12 Tf 490 40 Td ($value) Tj ET`n"
        $objects += "<< /Length $($stream.Length) >>`nstream`n${stream}endstream"
    }
    $doc = "%PDF-1.7`n"
    $xref = "xref`n0 8`n0000000000 65535 f `n"
    for ($i=0; $i -lt $objects.Count; $i++) {
        $xref += $doc.Length.ToString('D10') + " 00000 n `n"
        $doc += "$($i+1) 0 obj`n$($objects[$i])`nendobj`n"
    }
    $doc += $xref + "trailer`n<< /Root 1 0 R /Size 8 >>`nstartxref`n$($doc.Length)`n%%EOF`n"
    [IO.File]::WriteAllText((Join-Path $work $Name), $doc, [Text.Encoding]::ASCII)
}
New-MigrationSheet 'source.pdf' 'A-101' 'A-102'
New-MigrationSheet 'target.pdf' 'A-102' 'A-101'
$exe = Join-Path $CandidateDirectory 'LYPDF.WinUI.exe'
$p = Start-Process -FilePath $exe -WorkingDirectory $CandidateDirectory -PassThru -WindowStyle Hidden `
    -ArgumentList @('--new-window','--selftest-ui-document-commands',('"{0}"' -f (Join-Path $work 'source.pdf'))) `
    -Environment @{LYPDF_DOCUMENT_COMMANDS_FIXTURES=$work; LYPDF_MIGRATION_PROBE='1'} `
    -RedirectStandardError "$work/stderr.log" -RedirectStandardOutput "$work/stdout.log"
try {
    if (!$p.WaitForExit(155000)) { throw "Migration test timed out. See $work" }
    $result = Get-Content -LiteralPath "$work/migration.json" -Raw | ConvertFrom-Json
    if ($p.ExitCode -ne 0 -or !$result.Passed) { throw "Migration test failed. $($result.Error) $($result.Status)" }
    "MIGRATION_PASSED=$work"
} finally {
    if (!$p.HasExited) { $p.Kill($true) }
    $p.Dispose()
}
