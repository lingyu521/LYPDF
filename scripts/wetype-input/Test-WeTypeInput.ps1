#Requires -Version 7.4
[CmdletBinding(DefaultParameterSetName='Launch')]
param(
    [Parameter(Mandatory,ParameterSetName='Launch')][string]$ReaderExe,
    [Parameter(Mandatory,ParameterSetName='Launch')][string]$SamplePdf,
    [Parameter(Mandatory,ParameterSetName='Attach')][uint32]$TargetPid,
    [Parameter(Mandatory)][ValidateSet('xaml','native','sta')][string]$Editor,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [ValidateSet('Annotation','Search','Draft')][string]$Surface = 'Annotation',
    [ValidateSet('Text','Arrow','Cloud','RectCloud')][string]$AnnotationKind = 'Text',
    [switch]$CheckSelectAll,
    [switch]$UseInstalledWeType,
    [ValidateSet('Level','Slab','Outdoor','ArrowNote','Elevations')][string]$DraftKind = 'Level',
    [ValidateSet('Submit','Escape')][string]$SearchAction = 'Submit',
    [ValidateSet('None','CancelComposition','AfterSpace')][string]$BlurCase = 'None',
    [ValidateSet('Physical','Guarded')][string]$InputMode = 'Physical'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$evidence = [IO.Path]::GetFullPath($EvidenceDirectory)
$launch = $PSCmdlet.ParameterSetName -eq 'Launch'
if ($launch -and (Test-Path -LiteralPath $evidence)) { throw 'Use a fresh output directory.' }
$driverFile = Join-Path $evidence 'wetype-ab-driver.json'
if (Test-Path -LiteralPath $driverFile) { throw 'This run already has a result.' }
if ($launch) { [void][IO.Directory]::CreateDirectory($evidence) }
$search = $Surface -eq 'Search'
$draft = $Surface -eq 'Draft'
if ($draft -and $Editor -ne 'sta') { throw 'Draft requires the sta editor.' }
$blur = $BlurCase -ne 'None'
if (($CheckSelectAll -or $AnnotationKind -ne 'Text') -and ($search -or $draft -or $blur -or !$launch)) { throw 'Callout and selection tests require a fresh annotation.' }
if ($CheckSelectAll -and ($Editor -ne 'sta' -or $InputMode -ne 'Guarded')) { throw 'Selection test requires guarded STA input.' }
if ($blur -and ($search -or $Editor -ne 'sta' -or $InputMode -ne 'Guarded')) { throw 'Blur requires Annotation or Draft, sta and Guarded input.' }
if ($search -and $Editor -ne 'sta') { throw 'The interactive search comparison uses the independent STA editor.' }
$filePrefix = if ($search) { 'wetype-search-live' } else { 'wetype-live' }
$readyPath = Join-Path $evidence "$filePrefix-ready.json"
$statePath = Join-Path $evidence "$filePrefix-state.json"
$resultPath = Join-Path $evidence "$filePrefix-result.json"
$interop = Join-Path $PSScriptRoot 'WeTypeLiveInterop.cs'
if (-not ('WeTypeLiveInterop' -as [type])) { Add-Type -Path $interop }
$test = [ordered]@{
    InputMode = $InputMode
    RequestedEditor = $Editor
    Surface = $Surface
    AnnotationKind = $AnnotationKind
    BlurCase = $BlurCase
    StartedUtc = [DateTime]::UtcNow.ToString('o')
    WindowsBuild = [Environment]::OSVersion.Version.Build
    CandidateObserved = $null
    SpacePressedInTestEditor = $false
    TextAfterSpace = $null
    SpaceSelectedExpectedText = $null
    AnnotationCommitted = $null
    SavedAndReopened = $null
    Passed = $false
}
$target = $null
$focus = $null
$baseline = $false
$armed = $false
$expectNative = $Editor -ne 'xaml'
$expectSta = $Editor -eq 'sta'
$sampleHash = $null

function Read-ProbeJson([string]$Path) {
    $stream = $null
    $reader = $null
    try {
        $share = [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete
        $stream = [IO.File]::Open($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, $share)
        $reader = [IO.StreamReader]::new($stream)
        $reader.ReadToEnd() | ConvertFrom-Json -AsHashtable
    }
    catch [IO.IOException] { $null }
    catch [ArgumentException] { $null }
    finally {
        if ($reader) { $reader.Dispose() }
        if ($stream) { $stream.Dispose() }
    }
}
function Read-ProbeResult {
    $result = Read-ProbeJson $resultPath
    if ($result) {
        $test.Reader = $result
        if ($search) {
            $test.ExpectedActionCompleted = $result.ExpectedActionCompleted
            $test.SearchInvoked = $result.SearchInvoked
        } else {
            $test.AnnotationCommitted = $result.AnnotationCommitted
            $test.SavedAndReopened = $result.SavedAndReopened
        }
    }
    return $result
}
function Get-TestEditorFocus($state) {
    if (!$state -or !$state.ActiveWeType -or !$state.Foreground -or !$state.EditorFocused -or $state.Native -ne $expectNative) { return }
    if ($expectSta -and !$search -and $state.ContainsKey('BackdropPresented') -and !$state.BackdropPresented) { return }
    $now = [WeTypeLiveInterop]::GetFocusSnapshot()
    if ($now.ProcessId -ne $target.Id -or $now.FocusedProcessId -ne $target.Id -or $now.FocusedWindow -eq 0 -or
        $now.LanguageId -ne 0x0804 -or
        ($expectNative -and $now.FocusedClass -ine 'Edit')) { return }
    if ($expectSta) {
        if (!$state.Sta -or !$state.DetachedTopLevel -or $state.PopupOwnerHwnd -ne 0 -or $state.UiThreadId -ne $ready.UiThreadId -or
            ![WeTypeLiveInterop]::IsDetachedStaTestEditor($now,[uint32]$target.Id,$ready.OwnerHwnd,
                $ready.UiThreadId,$state.EditorThreadId,$state.PopupHwnd,$state.EditorHwnd)) { return }
    } elseif ($now.Window -ne $ready.OwnerHwnd) { return }
    return $now
}
function Get-TestUiaEvidence($now) {
    # Observe only the native control already identified by the in-process session and validated with Win32.
    $element = [Windows.Automation.AutomationElement]::FromHandle([IntPtr]$now.FocusedWindow)
    $current = $element.Current
    $focused = [Windows.Automation.AutomationElement]::FocusedElement
    $hasExactFocus = $null -ne $focused -and [Windows.Automation.Automation]::Compare($element, $focused)
    $evidence = [ordered]@{
        ProcessId = $current.ProcessId
        NativeWindowHandle = ([int64]$current.NativeWindowHandle -band 0xffffffffL)
        Class = $current.ClassName
        ControlType = $current.ControlType.ProgrammaticName
        HasKeyboardFocus = $current.HasKeyboardFocus
        MatchesFocusedElement = $hasExactFocus
        Verified = $false
    }
    $evidence.Verified = $evidence.ProcessId -eq $target.Id -and $evidence.NativeWindowHandle -eq $now.FocusedWindow -and
        $now.FocusedClass -ieq 'Edit' -and $evidence.Class -ieq 'Edit' -and
        $evidence.ControlType -in 'ControlType.Edit','ControlType.Pane' -and $evidence.HasKeyboardFocus -and $hasExactFocus
    return $evidence
}
function Get-VisibleCandidate {
    foreach ($p in @(Get-Process -Name wetype_renderer -ErrorAction SilentlyContinue)) {
        if ($p.SessionId -ne $target.SessionId) { continue }
        foreach ($c in [WeTypeLiveInterop]::GetCandidates([uint32]$p.Id)) {
            if ($c.Visible -and !$c.Cloaked -and $c.OnMonitor -and $c.Width -gt 0 -and $c.Height -gt 0) { return $c }
        }
    }
}
function Check-Candidate {
    $c = Get-VisibleCandidate
    if ($c -and $baseline) {
        $test.CandidateObserved = $true
        if (!$test.Contains('Candidate')) {
            $test.Candidate = $c
            $test.CandidateUtc = [DateTime]::UtcNow.ToString('o')
        }
    } elseif (!$c) {
        $script:baseline = $true
        if ($null -eq $test.CandidateObserved) { $test.CandidateObserved = $false }
    }
}
function Send-GuardedKey([ushort]$key, [bool]$control = $false) {
    $current = Get-TestEditorFocus (Read-ProbeJson $statePath)
    if (!$current -or $current.Window -ne $focus.Window -or $current.FocusedWindow -ne $focus.FocusedWindow) {
        throw 'Test editor lost foreground, WeType or exact focus. Stopped before sending the next key.'
    }
    [WeTypeLiveInterop]::SendKey([uint32]$target.Id,$focus.Window,$focus.FocusedWindow,$key,$control,$expectNative)
}
function Record-Draft($state) {
    if (!$state -or !$test.SpacePressedInTestEditor) { return }
    $test.TextAfterSpace = $state.DraftText
    if ($state.DraftText -ceq '你好' -and $state.Composing -ne $true) {
        $test.SpaceSelectedExpectedText = $true
    }
}

try {
    if ($expectSta) {
        Add-Type -AssemblyName UIAutomationClient
        Add-Type -AssemblyName UIAutomationTypes
    }
    if ($launch) {
        $exe = Get-Item -LiteralPath $ReaderExe
        $pdf = Get-Item -LiteralPath $SamplePdf
        if ($exe.Name -ine 'LYPDF.WinUI.exe' -or $pdf.Extension -ine '.pdf') { throw 'Specify a LYPDF.WinUI.exe and a PDF sample.' }
        $sampleHash = (Get-FileHash -LiteralPath $pdf.FullName).Hash
        $fixture = Join-Path $evidence 'wetype-fixture.pdf'
        Copy-Item -LiteralPath $pdf.FullName -Destination $fixture
        $testEnvironment = @{
            LYPDF_DOCUMENT_COMMANDS_FIXTURES = $evidence
            LYPDF_WETYPE_LIVE_EDITOR = $Editor
            LYPDF_WETYPE_ANNOTATION_KIND = $AnnotationKind
            LYPDF_WETYPE_EXPECTED_TEXT = '你好'
            LYPDF_WETYPE_INLINE_LIVE_PROBE = $(if ($search -or $draft) { '0' } else { '1' })
            LYPDF_WETYPE_DRAFT_LIVE_PROBE = $(if ($draft) { '1' } else { '0' })
            LYPDF_WETYPE_DRAFT_KIND = $DraftKind
            LYPDF_WETYPE_SEARCH_LIVE_PROBE = $(if ($search) { '1' } else { '0' })
            LYPDF_WETYPE_SEARCH_ACTION = $SearchAction
            LYPDF_WETYPE_BLUR_CASE = $BlurCase
        }
        if ($UseInstalledWeType) {
            if ($search -or $draft -or $InputMode -ne 'Guarded') { throw 'Choose guarded annotation input to select the installed test profile.' }
            $tip = (Get-WinUserLanguageList).InputMethodTips | Where-Object { $_ -like '0804:{86598FB9-66A2-463E-B9C2-AEB906D477AD}{*}' } | Select-Object -First 1
            if (!$tip) { throw 'No enabled WeType profile. The test did not change the installed input methods.' }
            $testEnvironment.LYPDF_WETYPE_TEST_PROFILE = $tip.Substring($tip.LastIndexOf('{'))
        }
        $start = @{
            FilePath = $exe.FullName
            WorkingDirectory = $exe.DirectoryName
            PassThru = $true
            ArgumentList = @('--new-window','--selftest-ui-document-commands',('"{0}"' -f $fixture))
            Environment = $testEnvironment
        }
        if ($InputMode -eq 'Guarded') { $start.WindowStyle = 'Hidden' }
        $target = Start-Process @start
        $test.FixtureSha256 = $sampleHash
    } else {
        $target = Get-Process -Id $TargetPid
        if ($target.ProcessName -ne 'LYPDF.WinUI') { throw 'Attach requires an isolated LYPDF.WinUI.exe.' }
    }
    $test.ReaderExe = $target.Path
    $test.ReaderSha256 = (Get-FileHash -LiteralPath $target.Path).Hash
    $test.TargetPid = $target.Id
    Write-Host "Test PID: $($target.Id); editor: $Editor. Select WeType Chinese mode in this test window."
    if ($InputMode -eq 'Physical') {
        $completionKey = if (!$search) { 'Ctrl+Enter' } elseif ($SearchAction -eq 'Submit') { 'Enter' } else { 'Escape' }
        Write-Host "When READY, type nihao, pause 2 seconds, press Space for ~0.3 seconds, pause 2 seconds, press $completionKey. Keep the test window active."
    }
    $stop = [Environment]::TickCount64 + 120000
    do {
        $ready = Read-ProbeJson $readyPath
        if ($ready) { break }
        if ($target.HasExited -or [Environment]::TickCount64 -ge $stop) { throw 'The requested test did not open its annotation editor.' }
        Start-Sleep -Milliseconds 60
    } while ($true)
    if ($ready.Pid -ne $target.Id -or $ready.RequestedEditor -ne $Editor -or $ready.OwnerHwnd -eq 0) {
        throw 'PID, mode or HWND in the ready file do not match this test.'
    }
    if ($search -and $ready.SearchAction -ne $SearchAction) { throw 'Search result directory belongs to a different action.' }
    if ($blur -and (!$ready.Seeded -or $ready.BlurCase -ne $BlurCase -or $ready.FinishRequest -cnotmatch '^wetype-blur-[0-9a-f]{32}\.request$')) {
        throw 'This test does not have the matching private blur handshake and seeded annotation.'
    }
    $test.Ready = $ready
    if ($UseInstalledWeType) { $stop = [Environment]::TickCount64 + 10000 }
    do {
        $state = Read-ProbeJson $statePath
        $focus = Get-TestEditorFocus $state
        if ($focus) {
            if ($expectSta) {
                $test.HostIdentity = $state
                try { $test.Uia = Get-TestUiaEvidence $focus }
                catch { $test.Uia = @{ Verified = $false; Error = $_.Exception.Message } }
                if (!$test.Uia.Verified) {
                    if ($target.HasExited -or [Environment]::TickCount64 -ge $stop) { throw 'UI Automation could not confirm the focused STA edit control.' }
                    Start-Sleep -Milliseconds 100
                    continue
                }
            }
            Check-Candidate
            if ($baseline) { break }
        }
        if ($target.HasExited -or [Environment]::TickCount64 -ge $stop) { throw 'No verified foreground test editor with active WeType and a clear candidate baseline.' }
        Start-Sleep -Milliseconds 60
    } while ($true)
    $test.Focus = $focus
    if ($CheckSelectAll) {
        $test.NativeCaret = $focus.EditorOwnsCaret -and $focus.CaretHeight -gt 0 -and $focus.CaretBlinking
    }
    $armed = $true
    Write-Host 'READY'
    if ($InputMode -eq 'Guarded') {
        if ($blur -and [WeTypeLiveInterop]::ReadFocusedFixtureEdit([uint32]$target.Id,$focus.Window,$focus.FocusedWindow) -cne '原文') {
            throw 'Native editor did not contain the previously saved annotation.'
        }
        foreach ($letter in 'NIHAO'.ToCharArray()) {
            Send-GuardedKey ([uint16]$letter)
            Start-Sleep -Milliseconds 140
        }
        $until = [Environment]::TickCount64 + 4000
        do {
            if (!(Get-TestEditorFocus (Read-ProbeJson $statePath))) { throw 'The probe lost focus while awaiting the candidate.' }
            Check-Candidate
            if ($test.CandidateObserved) { break }
            Start-Sleep -Milliseconds 50
        } while ([Environment]::TickCount64 -lt $until)
        $test.BeforeSpace = Read-ProbeJson $statePath
        if ($blur) {
            if (!$test.CandidateObserved -or !(Get-VisibleCandidate)) { throw 'No current real WeType candidate: blur not requested.' }
            if ($BlurCase -eq 'AfterSpace') {
                Send-GuardedKey 0x20
                $test.SpacePressedInTestEditor = $true
                $test.SpaceTick = [Environment]::TickCount64
                $until = $test.SpaceTick + 2000
                # Observe native selection and candidate dismissal independently of the app's worker snapshot.
                do {
                    $value = [WeTypeLiveInterop]::ReadFocusedFixtureEdit([uint32]$target.Id,$focus.Window,$focus.FocusedWindow)
                    if ($value -ceq '原文你好' -and !(Get-VisibleCandidate)) {
                        $test.SpaceSelectedExpectedText = $true
                        $test.TextAfterSpace = $value
                        $test.NativeCommitTick = [Environment]::TickCount64
                        break
                    }
                    Start-Sleep -Milliseconds 3
                } while ([Environment]::TickCount64 -lt $until)
                if (!$test.SpaceSelectedExpectedText) { throw 'The native field did not confirm the expected committed text after Space.' }
            }
            $test.BlurRequestTick = [Environment]::TickCount64
            [IO.File]::WriteAllText((Join-Path $evidence $ready.FinishRequest),'')
        } else {
            Send-GuardedKey 0x20
            $test.SpacePressedInTestEditor = $true
            $until = [Environment]::TickCount64 + 2500
            do {
                Start-Sleep -Milliseconds 100
                Record-Draft (Read-ProbeJson $statePath)
                if ($test.SpaceSelectedExpectedText) { break }
            } while ([Environment]::TickCount64 -lt $until)
            if ($CheckSelectAll) {
                if (!$test.SpaceSelectedExpectedText) { throw 'No confirmed text to select.' }
                Send-GuardedKey 0x41 $true
                $until = [Environment]::TickCount64 + 2000
                do {
                    Start-Sleep -Milliseconds 50
                    $selection = Read-ProbeJson $statePath
                    $test.SelectAllVerified = $selection.DraftText -ceq '你好' -and $selection.SelectionStart -eq 0 -and $selection.SelectionLength -eq 2
                    if ($test.SelectAllVerified) { break }
                } while ([Environment]::TickCount64 -lt $until)
                if (!$test.SelectAllVerified) { throw 'Ctrl+A did not select exactly the confirmed annotation text.' }
            }
            if (!$search) { Send-GuardedKey 0x0D $true }
            elseif ($SearchAction -eq 'Escape') { Send-GuardedKey 0x1B }
            else { Send-GuardedKey 0x0D }
        }
        $stop = [Environment]::TickCount64 + 20000
    }
    do {
        $result = Read-ProbeResult
        if ($result) { break }
        if ($InputMode -eq 'Physical') {
            $state = Read-ProbeJson $statePath
            $current = Get-TestEditorFocus $state
            if ($current -and $current.FocusedWindow -eq $focus.FocusedWindow) {
                if ([WeTypeLiveInterop]::SpaceDownInEditor([uint32]$target.Id,$focus.Window,$focus.FocusedWindow)) {
                    $test.SpacePressedInTestEditor = $true
                }
                Check-Candidate
                Record-Draft $state
            }
        }
        if ([Environment]::TickCount64 -ge $stop -or $target.HasExited) {
            $result = Read-ProbeResult
            if (!$result) { throw 'The test did not report a committed annotation; see the last draft and exact input status.' }
            break
        }
        Start-Sleep -Milliseconds 25
    } while ($true)
    if ($test.SpacePressedInTestEditor -and $null -eq $test.SpaceSelectedExpectedText) {
        $test.SpaceSelectedExpectedText = $false
    }
    if ($launch) {
        $test.OriginalUnchanged = (Get-FileHash -LiteralPath $pdf.FullName).Hash -eq $sampleHash
        $test.SavedFixtureSha256 = (Get-FileHash -LiteralPath $fixture).Hash
        if (!$test.OriginalUnchanged) { throw 'The source PDF hash changed.' }
        if ($search -and $test.SavedFixtureSha256 -ne $sampleHash) { throw 'A search modified the isolated fixture PDF.' }
    }
    $actionVerified = if ($search) { $result.ExpectedActionCompleted -eq $true } else { $test.SavedAndReopened -eq $true }
    $selectionVerified = if ($BlurCase -eq 'CancelComposition') { !$test.SpacePressedInTestEditor } else { $test.SpaceSelectedExpectedText -eq $true }
    if ($blur) {
        $actionVerified = $actionVerified -and $result.Seeded -and $result.FinishedFromUi -and $result.BlurCase -eq $BlurCase
        if ($result.FinishedFromUi) { $test.RequestToFinishMs = $result.FinishTick - $test.BlurRequestTick }
    }
    $test.Passed = ($result.Passed -eq $true -and (!$expectSta -or ($result.UsedSta -and $test.Uia.Verified)) -and
        $test.CandidateObserved -eq $true -and $selectionVerified -and $actionVerified)
} catch {
    $test.Error = $_.Exception.Message
} finally {
    if ($armed) { $test.LastDraft = Read-ProbeJson $statePath }
    $test.FinishedUtc = [DateTime]::UtcNow.ToString('o')
    $test | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $driverFile -Encoding utf8
    if ($target) { $target.Dispose() }
}
Get-Content -LiteralPath $driverFile -Raw
if (!$test.Passed) { exit 1 }
