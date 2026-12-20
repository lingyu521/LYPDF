#Requires -Version 7.4
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [string]$FixtureDirectory = $env:LYPDF_TEST_DRAWINGS
)
$ErrorActionPreference='Stop'
if ([string]::IsNullOrWhiteSpace($FixtureDirectory) -or !(Test-Path -LiteralPath $FixtureDirectory -PathType Container)) {
    throw 'Pass -FixtureDirectory or set LYPDF_TEST_DRAWINGS to a valid fixture directory.'
}
if (Test-Path -LiteralPath $EvidenceDirectory) { throw 'Choose a fresh recovery evidence directory.' }
[void][IO.Directory]::CreateDirectory($EvidenceDirectory)
$exe=(Resolve-Path -LiteralPath (Join-Path $CandidateDirectory 'LYPDF.WinUI.exe')).Path
$sample=(Get-ChildItem -LiteralPath $FixtureDirectory -Filter '*.pdf' | Sort-Object Length | Select-Object -First 1).FullName
$baseHash=(Get-FileHash -LiteralPath $sample).Hash
function Check($Condition,[string]$Message){if(!$Condition){throw $Message}}
function Run-EditorProbe([string]$Path,[string]$Mode,[switch]$ForceClose) {
    # Never propagate a recovery session to another launch or an existing editor.
    $environment=@{LYPDF_RECOVERY_FIXTURES=$Path; LYPDF_RECOVERY_MODE=$Mode}
    $p=Start-Process -FilePath $exe -ArgumentList @('--new-window','--selftest-ui-recovery') -WindowStyle Hidden -PassThru -Environment $environment
    $created=$p.StartTime
    try {
        $result=Join-Path $Path "$Mode.result"
        for($i=0;$i -lt 350 -and !(Test-Path -LiteralPath $result) -and !$p.HasExited;$i++){Start-Sleep -Milliseconds 150}
        Check (Test-Path -LiteralPath $result) "Editor did not finish $Mode; exited=$($p.HasExited)"
        $actual=Get-Content -LiteralPath $result -Raw
        Check ($actual -eq 'PASS') "$Mode failed: $actual"
        if ($ForceClose) {
            Check (!$p.HasExited -and $p.Path -eq $exe -and $p.StartTime -eq $created) "Unexpected test process: $Mode"
            $p.Kill()
            Check ($p.WaitForExit(15000)) 'Could not force-terminate test editor'
            Check ($p.ExitCode -ne 0) 'Unexpected exit code for forced shutdown'
        } else {
            Check ($p.WaitForExit(15000) -and $p.ExitCode -eq 0) "Editor failed after completing $Mode"
        }
        "PASS $Mode$(if ($ForceClose) {' (process terminated)'})"
    } finally {
        if (!$p.HasExited -and $p.Path -eq $exe -and $p.StartTime -eq $created) {$p.Kill();[void]$p.WaitForExit(10000)}
        $p.Dispose()
    }
}
function New-Fixture([string]$Name,[string]$File=$sample) {
    $dir=Join-Path $EvidenceDirectory $Name
    [void][IO.Directory]::CreateDirectory($dir)
    Copy-Item -LiteralPath $File -Destination (Join-Path $dir 'source.pdf')
    Copy-Item -LiteralPath $sample -Destination (Join-Path $dir 'occupied.pdf')
    return $dir
}
$add=New-Fixture 'add-and-conflict'
$src=Join-Path $add 'source.pdf'
Run-EditorProbe $add stage -ForceClose
Run-EditorProbe $add offer
Run-EditorProbe $add dismiss-startup
Run-EditorProbe $add offer-dismissed
Check ((Get-FileHash -LiteralPath $src).Hash -eq $baseHash) 'Emergency checkpoint changed the source PDF'
$original=[IO.File]::ReadAllBytes($src)
[IO.File]::AppendAllText($src,[Environment]::NewLine+'% Simulated external change to this test copy')
$externalHash=(Get-FileHash -LiteralPath $src).Hash
Run-EditorProbe $add conflict
Check ((Get-FileHash -LiteralPath $src).Hash -eq $externalHash) 'Conflict handling changed the externally modified copy'
[IO.File]::WriteAllBytes($src,$original)
Run-EditorProbe $add restore
Check ((Get-FileHash -LiteralPath $src).Hash -eq $baseHash) 'Restore overwrote the original PDF'
$out=Join-Path $add 'recovered.pdf'
$recoveredHash=(Get-FileHash -LiteralPath $out).Hash
Check ($recoveredHash -ne $baseHash) 'Recovery copy did not contain edits'
$delete=New-Fixture 'delete' $out
Run-EditorProbe $delete stage-delete -ForceClose
Run-EditorProbe $delete restore-delete
Check ((Get-FileHash -LiteralPath (Join-Path $delete 'source.pdf')).Hash -eq $recoveredHash) 'Deletion recovery overwrote the source'
$locked=New-Fixture 'locked-save'
$lockedSource=Join-Path $locked 'source.pdf'
$hold=[IO.File]::Open($lockedSource,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
try { Run-EditorProbe $locked stage-locked-save -ForceClose } finally { $hold.Dispose() }
Check ((Get-FileHash -LiteralPath $lockedSource).Hash -eq $baseHash) 'Failed save changed the original'
Run-EditorProbe $locked restore
Check ((Get-FileHash -LiteralPath $lockedSource).Hash -eq $baseHash) 'Recovery after failed save changed the original'
$discard=New-Fixture 'discard'
Run-EditorProbe $discard stage-discard
Check ((Get-FileHash -LiteralPath (Join-Path $discard 'source.pdf')).Hash -eq $baseHash) 'Explicit discard changed the PDF'
$save=New-Fixture 'save'
Run-EditorProbe $save stage-save
Check ((Get-FileHash -LiteralPath (Join-Path $save 'source.pdf')).Hash -ne $baseHash) 'Manual save did not commit to the test copy'
$saveAs=New-Fixture 'save-as'
Run-EditorProbe $saveAs stage-save-as
Check ((Get-FileHash -LiteralPath (Join-Path $saveAs 'source.pdf')).Hash -eq $baseHash) 'Save As modified the source'
Check (Test-Path -LiteralPath (Join-Path $saveAs '另存副本.pdf')) 'Save As output was missing'
Check ((Get-FileHash -LiteralPath $sample).Hash -eq $baseHash) 'The supplied drawing was modified'
@{
    Passed=$true; RealWinUiForceClose=$true; AddedAnnotation=$true; DeletedAnnotation=$true
    NestedBookmark=$true; DeletedBookmark=$true; ExternalModificationRejected=$true
    OriginalSha256=$baseHash; RecoveryCopySha256=$recoveredHash; ExistingOutputRejected=$true
    DistinctDestinationErrors=$true; SuggestedNameAvoidsCollision=$true; MissingPdfExtensionIsAdded=$true
    DismissedStartupNoticePersists=$true; DismissedRecordStillRecoverable=$true
    FailedSaveAndForceCloseRecovered=$true; ManualSaveClearsCheckpoint=$true; SaveAsReopensAndPreservesOriginal=$true; ExplicitDiscardClearsCheckpoint=$true; Drawing=$sample
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $EvidenceDirectory 'recovery-proof.json')
'P1 recovery PASS'

