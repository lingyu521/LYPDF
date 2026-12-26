#Requires -Version 7.4
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [string]$FixtureDirectory = $env:LYPDF_TEST_DRAWINGS,
    [switch]$SaveSafety,
    [switch]$Protection,
    [switch]$FullDocuments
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
        if ($ForceClose -and $Mode -eq 'stage' -and $FullDocuments -and (Split-Path -Leaf $Path) -eq 'offline') {
            # The edit journal is committed first. Offline replay also needs its paired original.
            $entries = @(Get-ChildItem -LiteralPath "$Path/journal" -File -Filter '*.lyrecover')
            Check ($entries.Count -eq 1) 'Expected one edit journal before the offline interruption'
            $paired = Join-Path "$Path/journal/Snapshots" ($entries[0].BaseName + '.lybase')
            $until = [DateTime]::UtcNow.AddSeconds(30)
            while (!$p.HasExited -and !(Test-Path -LiteralPath $paired -PathType Leaf) -and [DateTime]::UtcNow -lt $until) {
                Start-Sleep -Milliseconds 40
            }
            Check ((Test-Path -LiteralPath $paired -PathType Leaf) -and (Get-Item -LiteralPath $paired).Length -gt 0) 'No completed paired original for offline replay'
        }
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
if ($Protection) {
    foreach ($kind in 'retry','batch','conflict','cancel','newfail','warning') {
        $folder=New-Fixture $kind
        [IO.File]::WriteAllText("$folder/version-test.fixture","disposable")
        if ($kind -eq 'retry') {
            Run-EditorProbe $folder full-stage-retry -ForceClose
            Run-EditorProbe $folder full-local
            Check ((Get-FileHash "$folder/source.pdf").Hash -eq $baseHash) 'Automatic PDF write'
        } else {
            Run-EditorProbe $folder "full-$kind"
        }
    }
    Check ((Get-FileHash $sample).Hash -eq $baseHash) 'Fixture changed'
    @{Passed=$true; Desktop=(Get-FileHash "$CandidateDirectory/LYPDF.WinUI.dll").Hash; Retry=$true; Batch=$true; Conflict=$true; Cancel=$true; Occupied=$true; Warning=$true} |
        ConvertTo-Json | Set-Content "$EvidenceDirectory/protection-proof.json" -Encoding utf8
    'PROTECTION_PASS'
    exit 0
}
if ($FullDocuments) {
    # Use the isolated three-page sample described in the publishing guide.
    $proof = [System.Collections.Generic.List[object]]::new()
    foreach ($kind in 'new','pages','tabs','image','locked','offline','history','blocked','policy','save-new','undo','shift','preblank','paired','older','rotate') {
        $folder = New-Fixture $kind
        [IO.File]::WriteAllText("$folder/version-test.fixture", "disposable")
        $kill = $kind -in 'new','pages','tabs','image','locked','offline','shift','preblank','paired','older'
        $stage = if ($kind -eq 'offline') { 'stage' } elseif ($kill) { "full-stage-$kind" } else { "full-$kind" }
        Run-EditorProbe $folder $stage -ForceClose:$kill
        if ($kill) {
            Check ((Get-FileHash -LiteralPath "$folder/source.pdf").Hash -eq $baseHash) "Unexpected original write $kind"
            if ($kind -in 'pages','tabs','offline') {
                # Only the disposable copy can be moved. Do not change any share or real user document.
                $from = (Resolve-Path -LiteralPath "$folder/source.pdf").Path
                $evidenceRoot = (Resolve-Path -LiteralPath $EvidenceDirectory).Path
                Check ($from.StartsWith($evidenceRoot + '\') -and !(Get-Item -LiteralPath $from).LinkType) 'Unsafe source path'
                Move-Item -LiteralPath $from -Destination "$folder/kept.pdf" -ErrorAction Stop
                if ($kind -eq 'tabs') { [IO.File]::WriteAllText($from, "external replacement") }
            }
            if ($kind -in 'offline','preblank') { Run-EditorProbe $folder 'full-local' }
            elseif ($kind -in 'paired','older') { Run-EditorProbe $folder "full-review-$kind" }
            else { Run-EditorProbe $folder 'full-restore' }
            if ($kind -eq 'tabs') {
                Check ((Get-Content -LiteralPath "$folder/source.pdf" -Raw) -eq 'external replacement') 'External version changed'
                Check (Test-Path -LiteralPath "$folder/other-tab.pdf") 'Inactive tab missing'
            }
            if ($kind -in 'pages','offline') { Check (!(Test-Path -LiteralPath "$folder/source.pdf")) 'Original path silently recreated' }
        }
        if ($kind -notin 'policy','undo') { Check (Test-Path -LiteralPath "$folder/recovered.pdf") "Missing output $kind" }
        if ($kind -eq 'history') { Check ((Get-FileHash -LiteralPath "$folder/recovered.pdf").Hash -eq $baseHash) 'Backup bytes changed' }
        Check (!(Get-ChildItem -LiteralPath $folder -Filter '.lypdf-*' -File -Force)) 'Orphan output beside original'
        $proof.Add(@{Case=$kind;ForcedExit=$kill;Passed=$true})
    }
    Check ((Get-FileHash -LiteralPath $sample).Hash -eq $baseHash) 'Fixture changed'
    @{Passed=$true; Cases=$proof; Desktop=(Get-FileHash -LiteralPath "$CandidateDirectory/LYPDF.WinUI.dll").Hash} |
        ConvertTo-Json -Depth 5 | Set-Content -LiteralPath "$EvidenceDirectory/full-proof.json" -Encoding utf8
    'FULL_DOCUMENT_PASS'
    exit 0
}
if ($SaveSafety) {
    # Every editor runs on a fresh private copy. Never disconnect a real device.
    $proof = [System.Collections.Generic.List[object]]::new()
    foreach ($kind in 'rapid','save-cancel','journal-blocked','store-locked','tabs') {
        $folder = New-Fixture $kind
        Run-EditorProbe $folder "stage-$kind" -ForceClose
        Check ((Get-FileHash -LiteralPath "$folder/source.pdf").Hash -eq $baseHash) "$kind modified source"
        Check (@(Get-ChildItem -LiteralPath "$folder/journal" -Filter '*.lyrecover').Count -eq 1) "$kind missing checkpoint"
        if ($kind -eq 'store-locked') {
            $entry = Get-ChildItem -LiteralPath "$folder/journal" -Filter '*.lyrecover'
            Check (!(Get-Content -LiteralPath $entry.FullName -Raw).Contains('unsaved-second')) 'Bad checkpoint replaced last good version'
        }
        if ($kind -eq 'tabs') {
            # The successful second-tab save deliberately changed occupied.pdf.
            Check ((Get-FileHash -LiteralPath "$folder/occupied.pdf").Hash -ne $baseHash) 'Other tab did not commit'
        }
        Run-EditorProbe $folder restore
        Check ((Get-FileHash -LiteralPath "$folder/source.pdf").Hash -eq $baseHash) "$kind restore modified source"
        $proof.Add(@{Case=$kind;Recovered=$true;ForcedExit=$true})
    }
    foreach ($kind in 'backup','publish','conflict') {
        $folder = New-Fixture "rename-$kind"
        $mode = if ($kind -eq 'publish') {'stage-publish'} else {'stage-backup'}
        Run-EditorProbe $folder $mode -ForceClose
        $records = @(Get-ChildItem -LiteralPath "$folder/journal/Saves" -Filter '*.lysave')
        Check ($records.Count -eq 1) "$kind missing intent"
        $backup = @(Get-ChildItem -LiteralPath $folder -Filter '.lypdf-replaced-*.pdf' -Force)
        Check ($backup.Count -eq 1 -and (Get-FileHash -LiteralPath $backup[0].FullName).Hash -eq $baseHash) 'Original backup missing'
        $target = "$folder/source.pdf"
        if ($kind -eq 'publish') {
            $candidate = $target
            $blocks = @()
            try {
                foreach ($file in $candidate,$backup[0].FullName) {
                    $blocks += [IO.File]::Open($file,'Open','Read','None')
                }
                [IO.File]::WriteAllText("$folder/version-test.fixture", "disposable")
                Run-EditorProbe $folder review-offline
                Check ((Get-FileHash -LiteralPath "$folder/prior.pdf").Hash -eq $baseHash) 'Original version mismatch while offline'
            } finally { foreach ($handle in $blocks) { $handle.Dispose() } }
        } else {
            Check (!(Test-Path -LiteralPath $target)) 'Expected the interruption between the two renames'
            $stage = @(Get-ChildItem -LiteralPath $folder -Filter '.lypdf-*.tmp' -Force)
            Check ($stage.Count -eq 1) 'New version missing'
            $candidate = $stage[0].FullName
            if ($kind -eq 'conflict') {
                [IO.File]::Copy($sample, $target)
                [IO.File]::AppendAllText($target,"`n% external revision")
            }
        }
        $other = if (Test-Path -LiteralPath $target) {(Get-FileHash -LiteralPath $target).Hash} else {''}
        $expected = (Get-FileHash -LiteralPath $candidate).Hash
        Run-EditorProbe $folder "review-$kind"
        Check ((Get-FileHash -LiteralPath "$folder/recovered.pdf").Hash -eq $expected -and $expected -ne $baseHash) 'Wrong verified copy'
        Check ((Get-FileHash -LiteralPath $candidate).Hash -eq $expected) 'Candidate was changed'
        Check ((Get-FileHash -LiteralPath $backup[0].FullName).Hash -eq $baseHash) 'Backup was changed'
        if ($other) { Check ((Get-FileHash -LiteralPath $target).Hash -eq $other) 'Target was replaced' }
        else { Check (!(Test-Path -LiteralPath $target)) 'Review filled a missing target' }
        $proof.Add(@{Case=$kind;ForcedExit=$true;OriginalPreserved=$true;CandidatePreserved=$true;VerifiedCopy=$expected})
    }
    # The original came back, but the staged version went missing.
    # Move only the two files in this fresh fixture. Neither move can overwrite.
    $fallback = New-Fixture 'fallback'
    Run-EditorProbe $fallback stage-backup -ForceClose
    $old = @(Get-ChildItem -LiteralPath $fallback -Filter '.lypdf-replaced-*.pdf' -Force)
    $new = @(Get-ChildItem -LiteralPath $fallback -Filter '.lypdf-*.tmp' -Force)
    Check ($old.Count -eq 1 -and $new.Count -eq 1 -and (Get-FileHash -LiteralPath $old[0].FullName).Hash -eq $baseHash) 'Invalid fallback fixture'
    [IO.File]::Move($old[0].FullName, "$fallback/source.pdf")
    [IO.File]::Move($new[0].FullName, "$fallback/held.tmp")
    Run-EditorProbe $fallback review-fallback
    Run-EditorProbe $fallback restore
    Check ((Get-FileHash -LiteralPath "$fallback/source.pdf").Hash -eq $baseHash) 'Fallback modified its original'
    $proof.Add(@{Case='missing-stage';Recovered=$true;ForcedExit=$true})
    Check ((Get-FileHash -LiteralPath $sample).Hash -eq $baseHash) 'Original sample was changed'
    @{Passed=$true;Cases=$proof;LockedReview=$true;Reopened=$true} | ConvertTo-Json -Depth 4 |
        Set-Content -LiteralPath "$EvidenceDirectory/save-safety-proof.json"
    'SAVE_SAFETY_PASS'
    return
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

