#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [Parameter(Mandatory)][string]$Drawing,
    # Optional PDF editing compatibility test using a separately licensed local scripting installation.
    [string]$RevuScriptEngine,
    [ValidatePattern('^[A-Za-z0-9_-]{1,80}$')][string]$PeerMarkupId,
    [ValidatePattern('^[0-9]{1,10}$')][string]$PeerText
)
$ErrorActionPreference='Stop'
$work=[IO.Path]::GetFullPath($EvidenceDirectory)
if (Test-Path -LiteralPath $work) { throw 'Select a new evidence folder.' }
if ($RevuScriptEngine -and (!$PeerMarkupId -or !$PeerText -or !(Test-Path -LiteralPath $RevuScriptEngine -PathType Leaf))) {
    throw 'With Revu, provide the engine path, one existing page-one markup ID and a new numeric label.'
}
$exe=(Resolve-Path -LiteralPath "$CandidateDirectory/LYPDF.WinUI.exe").Path
$before=(Get-FileHash -LiteralPath $Drawing).Hash
$ticket=[guid]::NewGuid().ToString('N')
[void][IO.Directory]::CreateDirectory($work)
$inputPath=Join-Path $work 'seed.pdf'
$copy=Join-Path $work "online-$ticket\shared.pdf"
[IO.File]::Copy((Resolve-Path -LiteralPath $Drawing).Path,$inputPath)
$environment=@{
    LYPDF_DOCUMENT_COMMANDS_FIXTURES=$work; LYPDF_SAVE_FAULT_PROBE='1'; LYPDF_SAVE_FAULT_TICKET=$ticket
    LYPDF_SAVE_FAULT_PEER=([int][bool]$RevuScriptEngine).ToString(); LYPDF_EDIT_PRESSURE='0'
}
$launch=@{
    FilePath=$exe; WorkingDirectory=(Split-Path $exe); PassThru=$true; WindowStyle='Hidden'
    ArgumentList=@('--new-window','--selftest-ui-document-commands',('"{0}"' -f $inputPath))
    Environment=$environment; RedirectStandardError="$work/stderr.log"; RedirectStandardOutput="$work/stdout.log"
}
$proc=Start-Process @launch
try {
    $timer=[Diagnostics.Stopwatch]::StartNew()
    $external=$null
    while (!$proc.WaitForExit(250)) {
        if ($timer.Elapsed.TotalMinutes -gt 10) { throw "Save verification timed out at $work" }
        if ($RevuScriptEngine -and !$external -and (Test-Path -LiteralPath "$work/peer.ready")) {
            $saved=(Get-Content -LiteralPath "$work/peer.ready" -Raw).Trim()
            if ((Get-FileHash -LiteralPath $copy).Hash -ne $saved -or
                (Get-Item -LiteralPath $copy).LinkType -or (Get-Item -LiteralPath (Split-Path $copy)).LinkType) {
                throw 'Unexpected peer target.'
            }
            $commands=@(('Open("'+$copy+'")'),'PageCount()',
                ('MarkupSet(1,"'+$PeerMarkupId+'","{''comment'':'''+$PeerText+'''}")'),'Close(true)')
            & $RevuScriptEngine @commands *> "$work/revu.log"
            if ($LASTEXITCODE) { throw 'Revu edit failed.' }
            $external=(Get-FileHash -LiteralPath $copy).Hash
            if ($external -eq $saved) { throw 'Revu revision was unchanged.' }
            $external | Set-Content -LiteralPath "$work/peer.done"
        }
    }
    $proof=Get-Content -LiteralPath "$work/save-faults.json" -Raw | ConvertFrom-Json
    if ($proc.ExitCode -ne 0 -or !$proof.Passed) { throw "$($proof.phase) $($proof.Error) $($proof.Status)" }
    if (!$proof.ReadOnly -or !$proof.Locked -or !$proof.DisconnectedFolder -or !$proof.Retry -or
        !$proof.SameTabHistory -or !$proof.InjectedFullDisk -or !$proof.InjectedLostResponse -or
        !$proof.ConflictSaveAs -or !$proof.Reopened -or $proof.Peer -ne [bool]$RevuScriptEngine -or
        $proof.Unc -ne $work.StartsWith('\\') -or $proof.HashBefore -ne $before -or
        $proof.Preserved -ne (Get-FileHash -LiteralPath "$work/preserved.pdf").Hash -or
        $proof.External -ne (Get-FileHash -LiteralPath $copy).Hash -or
        ($RevuScriptEngine -and $proof.External -ne $external)) {
        throw 'Incomplete save fault verification.'
    }
    "SAVE_FAULTS_VERIFIED=$work"
} finally {
    if (!$proc.HasExited -and $proc.Path -eq $exe) { $proc.Kill(); [void]$proc.WaitForExit(10000) }
    $proc.Dispose()
    if ((Get-FileHash -LiteralPath $Drawing).Hash -ne $before -or (Get-FileHash -LiteralPath $inputPath).Hash -ne $before) {
        throw 'Source or seed changed.'
    }
}
