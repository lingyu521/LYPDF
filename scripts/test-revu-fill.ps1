#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [Parameter(Mandatory)][string]$Drawing,
    [Parameter(Mandatory)][string[]]$MarkupIds,
    [Parameter(Mandatory)][ValidatePattern('^[01]+$')][string]$Expected,
    [Nullable[double]]$ExpectedWidth,
    [string[]]$LabelIds,
    [string]$LabelText,
    [Nullable[double]]$LabelWidth
)
$ErrorActionPreference = 'Stop'
$work = [IO.Path]::GetFullPath($EvidenceDirectory)
if ($MarkupIds.Length -ne $Expected.Length -or ($MarkupIds -match '[,\s]|^$') -or
    [Collections.Generic.HashSet[string]]::new($MarkupIds, [StringComparer]::Ordinal).Count -ne $MarkupIds.Length) {
    throw 'Supply one independent state per unique first-page markup name.'
}
if (Test-Path -LiteralPath $work) { throw 'Choose a fresh evidence directory.' }
$exe = (Resolve-Path -LiteralPath (Join-Path $CandidateDirectory 'LYPDF.WinUI.exe')).Path
$digest = (Get-FileHash -LiteralPath $Drawing).Hash
[void][IO.Directory]::CreateDirectory($work)
Copy-Item -LiteralPath $Drawing -Destination "$work/markup-source.pdf"
# Start the commands harness on a disposable copy, never the original.
Copy-Item -LiteralPath "$work/markup-source.pdf" -Destination "$work/test.pdf"
$config = @{
    LYPDF_DOCUMENT_COMMANDS_FIXTURES=$work
    LYPDF_REVU_FILL_PROBE='1'
    LYPDF_REVU_FILL_STATES=$Expected
    LYPDF_REVU_FILL_IDS=($MarkupIds -join ',')
    LYPDF_REVU_FILL_WIDTH=$null
    LYPDF_REVU_LABEL_IDS=$null
    LYPDF_REVU_LABEL_TEXT=$null
    LYPDF_REVU_LABEL_WIDTH=$null
    LYPDF_COMPARE_FILL_PLANS='1'
}
if ($null -ne $ExpectedWidth) { $config.LYPDF_REVU_FILL_WIDTH = $ExpectedWidth.ToString([Globalization.CultureInfo]::InvariantCulture) }
if ($LabelIds) {
    if ($LabelIds.Count -ne 2 -or !$LabelText -or $LabelWidth -le 0) { throw 'Supply the ellipse and text IDs, text and original line width.' }
    $config.LYPDF_REVU_LABEL_IDS = $LabelIds -join ','
    $config.LYPDF_REVU_LABEL_TEXT = $LabelText
    $config.LYPDF_REVU_LABEL_WIDTH = $LabelWidth.ToString([Globalization.CultureInfo]::InvariantCulture)
}
$process = Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe) -PassThru -WindowStyle Hidden `
    -ArgumentList @('--new-window','--selftest-ui-document-commands',('"{0}"' -f "$work\test.pdf")) `
    -Environment $config -RedirectStandardError "$work/stderr.log" -RedirectStandardOutput "$work/stdout.log"
try {
    if (!$process.WaitForExit(240000)) { throw "Revu fill probe timed out. See $work" }
    $proof = Get-Content -LiteralPath "$work/highlight.json" -Raw | ConvertFrom-Json
    if ($process.ExitCode -ne 0 -or !$proof.Passed) { throw "Revu fill probe failed. $($proof.Error)" }
    if ((Get-FileHash -LiteralPath $Drawing).Hash -ne $digest -or
        (Get-FileHash -LiteralPath "$work/markup-source.pdf").Hash -ne $digest) { throw 'Input changed.' }
    "REVU_FILL_PASSED=$work"
} finally {
    if (!$process.HasExited) { $process.Kill($true) }
    $process.Dispose()
}
