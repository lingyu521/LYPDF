#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
# Display checks use unrotated sheets with red signature appearances.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$InputPdf,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [Parameter(Mandatory)][ValidateRange(1,256)][int]$ExpectedSignatures,
    [Parameter(Mandatory)][ValidateRange(1,10000)][int]$ExpectedVisible
)
$ErrorActionPreference='Stop'
$exe=(Resolve-Path -LiteralPath (Join-Path $CandidateDirectory 'LYPDF.WinUI.exe')).Path
$root=(New-Item -ItemType Directory -Path $EvidenceDirectory).FullName
$copy=Join-Path $root 'sample.pdf'
$before=(Get-FileHash -LiteralPath $InputPdf).Hash
Copy-Item -LiteralPath $InputPdf -Destination $copy
$envTest=@{LYPDF_DOCUMENT_COMMANDS_FIXTURES=$root; LYPDF_SIGNATURE_DISPLAY_PROBE="$ExpectedSignatures"}
$launch=@{
    FilePath=$exe; WorkingDirectory=$CandidateDirectory; WindowStyle='Hidden'; PassThru=$true
    ArgumentList=@('--new-window','--selftest-ui-document-commands',('"{0}"' -f $copy))
    Environment=$envTest
    RedirectStandardOutput="$root/stdout.log"; RedirectStandardError="$root/stderr.log"
}
$proc=Start-Process @launch
try {
    if (!$proc.WaitForExit(120000)) { throw 'Signature display probe timed out.' }
    $report=Get-Content -LiteralPath "$root/signature-display.json" -Raw | ConvertFrom-Json
    if ($proc.ExitCode -or !$report.Passed -or $report.SignatureCount -ne $ExpectedSignatures -or
        $report.visible -ne $ExpectedVisible) { throw "Unexpected display result. $($report.error) See $root." }
    $report | Select-Object Passed,SignatureCount,visible
} finally {
    if (!$proc.HasExited) { $proc.Kill($true) }
    $proc.Dispose()
    foreach ($file in $copy,$InputPdf) {
        if ((Get-FileHash -LiteralPath $file).Hash -ne $before) { throw 'Signature test file changed.' }
    }
}
