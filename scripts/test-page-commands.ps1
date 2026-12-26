#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
# Windows x64. Only disposable copies inside a new evidence directory are edited.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$InputPdf,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [ValidateSet('delete','insert','blank','paste','widget','history','return-base')][string[]]$Commands=@('delete','insert','blank'),
    [int]$TimeoutSeconds=240,
    [switch]$Dirty,
    [switch]$AtTarget,
    [string]$ImportPdf
)
$ErrorActionPreference='Stop'
$exe=(Resolve-Path -LiteralPath (Join-Path $CandidateDirectory 'LYPDF.WinUI.exe')).Path
$source=(Resolve-Path -LiteralPath $InputPdf).Path
$hash=(Get-FileHash -LiteralPath $source).Hash
$root=(New-Item -ItemType Directory -Path $EvidenceDirectory).FullName
foreach($command in $Commands) {
    $dir=(New-Item -ItemType Directory -Path (Join-Path $root $command)).FullName
    $work=Join-Path $dir 'working.pdf'
    Copy-Item -LiteralPath $source -Destination $work
    (Get-Item -LiteralPath $work).IsReadOnly=$false
    [IO.File]::WriteAllText("$dir/disposable.fixture",'test')
    if ($command -eq 'insert' -and $ImportPdf) {
        Copy-Item -LiteralPath $ImportPdf -Destination "$dir/import.pdf"
    } elseif ($command -in 'insert','history') {
        $pdf="%PDF-1.7`n"
        $xref="xref`n0 4`n0000000000 65535 f `n"
        $objects=@('<< /Type /Catalog /Pages 2 0 R >>','<< /Type /Pages /Count 1 /Kids [3 0 R] >>','<< /Type /Page /Parent 2 0 R /MediaBox [0 0 538 421] /Resources << >> >>')
        for ($i=0; $i -lt 3; $i++) {
            $xref+=$pdf.Length.ToString('D10')+" 00000 n `n"
            $pdf+="$($i+1) 0 obj`n$($objects[$i])`nendobj`n"
        }
        $pdf+=$xref+"trailer`n<< /Root 1 0 R /Size 4 >>`nstartxref`n$($pdf.Length)`n%%EOF`n"
        [IO.File]::WriteAllText("$dir/import.pdf",$pdf,[Text.Encoding]::ASCII)
    }
    $options=@{
        FilePath=$exe; WorkingDirectory=$CandidateDirectory; WindowStyle='Hidden'; PassThru=$true
        ArgumentList=@('--new-window','--selftest-ui-document-commands',('"{0}"' -f $work))
        Environment=@{LYPDF_DOCUMENT_COMMANDS_FIXTURES=$dir; LYPDF_PAGE_COMMAND_PROBE=$command; LYPDF_PAGE_COMMAND_DIRTY=[string][int]$Dirty.IsPresent; LYPDF_PAGE_COMMAND_CURRENT=[string][int]$AtTarget.IsPresent}
        RedirectStandardOutput="$dir/stdout.log"; RedirectStandardError="$dir/stderr.log"
    }
    $proc=Start-Process @options
    try {
        if(!$proc.WaitForExit($TimeoutSeconds*1000)) {throw "Timeout: $command"}
        $report=Get-Content -LiteralPath "$dir/page-command.json" -Raw | ConvertFrom-Json
        $report | ConvertTo-Json -Depth 4 -Compress
        if($proc.ExitCode -ne 0 -or !$report.Passed -or $report.mode -ne $command) {throw "Failed: $command $($report.Error)"}
    } finally {
        if(!$proc.HasExited){$proc.Kill($true)}
        $proc.Dispose()
        if ((Get-FileHash -LiteralPath $source).Hash -ne $hash) {throw 'Input changed'}
    }
}
