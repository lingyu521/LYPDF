#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
[CmdletBinding(DefaultParameterSetName='Review')]
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [Parameter(Mandatory,ParameterSetName='Review')][string]$SourceDrawing,
    [Parameter(Mandatory,ParameterSetName='Review')][string]$TargetDrawing,
    [Parameter(ParameterSetName='Review')][string]$LayerName,
    [Parameter(ParameterSetName='Review')][switch]$ExpectStacking,
    [Parameter(Mandatory,ParameterSetName='Pressure')][ValidateCount(3,3)][string[]]$EditDrawings,
    [Parameter(ParameterSetName='Pressure')][switch]$LargeImages,
    [Parameter(ParameterSetName='Pressure')][ValidateRange(3,30)][int]$Rounds=6
)
$ErrorActionPreference='Stop'
$work=[IO.Path]::GetFullPath($EvidenceDirectory)
if(Test-Path -LiteralPath $work){throw 'Choose a new evidence directory.'}
[void][IO.Directory]::CreateDirectory($work)
$pressure=$PSCmdlet.ParameterSetName -eq 'Pressure'
$inputs=if($pressure){$EditDrawings}else{@($SourceDrawing,$TargetDrawing)}
$hashes=@($inputs|ForEach-Object {(Get-FileHash -LiteralPath $_).Hash})
if($pressure){
    foreach($i in 0..2){
        Copy-Item -LiteralPath $inputs[$i] -Destination "$work/seed-$i.pdf"
        Copy-Item -LiteralPath $inputs[$i] -Destination "$work/edit-0-$i.pdf"
    }
    $entry='edit-0-0.pdf'
    $proof='edit-pressure.json'
}else{
    Copy-Item -LiteralPath $SourceDrawing -Destination "$work/source.pdf"
    Copy-Item -LiteralPath $TargetDrawing -Destination "$work/target.pdf"
    $entry='source.pdf'
    $proof='review.json'
}
$exe=(Resolve-Path -LiteralPath "$CandidateDirectory/LYPDF.WinUI.exe").Path
$envs=@{LYPDF_DOCUMENT_COMMANDS_FIXTURES=$work;LYPDF_EDIT_PRESSURE=[int]$pressure;LYPDF_EDIT_ROUNDS=$Rounds
    LYPDF_LARGE_EDIT_IMAGES=[int]$LargeImages.IsPresent
    LYPDF_WORKFLOW_LAYER=$LayerName
    LYPDF_WORKFLOW_EXPECT_STACKING=[int]$ExpectStacking.IsPresent
    LYPDF_REVIEW_PROBE=[int](!$pressure);LYPDF_REVIEW_WORKFLOW=[int](!$pressure);LYPDF_EDITABLE_REVIEW_TRIAL='0'}
$p=Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe) -PassThru -WindowStyle Hidden `
    -ArgumentList @('--new-window','--selftest-ui-document-commands',('"{0}"' -f (Join-Path $work $entry))) `
    -Environment $envs -RedirectStandardError "$work/stderr.log" -RedirectStandardOutput "$work/stdout.log"
try{
    if(!$p.WaitForExit([Math]::Max(600000,120000*$Rounds))){throw "Test timed out. See $work"}
    $result=Get-Content "$work/$proof" -Raw|ConvertFrom-Json
    if($p.ExitCode -ne 0 -or !$result.Passed){throw "$($result.Error) $($result.Status)"}
    if($pressure -and ($result.closed -ne 3*$Rounds -or $result.saved -ne $result.closed -or
        $result.edits -ne 15*$Rounds -or $result.undos -ne $result.edits -or $result.redos -ne $result.edits -or
        $result.imageCopies -ne 2*$Rounds -or $result.imageReadbacks -ne 3*$Rounds -or $result.cancelledCloses -ne 1)){
        throw 'Incomplete stress test'
    }
    if($LargeImages -and ($result.rasterWidth -ne 2048 -or $result.rasterHeight -ne 2048 -or
        $result.historySteps -ne 64 -or $result.retainedSessions -ne 0)) {
        throw 'Incomplete large image and history checks'
    }
    "WORKFLOW_PASSED=$work"
}finally{
    if(!$p.HasExited -and $p.Path -eq $exe){$p.Kill()}
    $p.Dispose()
    for($i=0;$i -lt $inputs.Length;$i++){
        if((Get-FileHash -LiteralPath $inputs[$i]).Hash -ne $hashes[$i]){throw 'Input drawing changed'}
    }
}
