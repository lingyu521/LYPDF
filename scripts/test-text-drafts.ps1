#Requires -Version 7.6
# SPDX-License-Identifier: GPL-3.0-only
# Run in a fresh pwsh with a compiled Services directory. No PDF or user settings are opened.
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [switch]$CrashWriter
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($EvidenceDirectory)
if (Test-Path -LiteralPath $root) { throw 'Choose a new evidence directory.' }
[void][IO.Directory]::CreateDirectory($root)
foreach ($dll in 'PdfViewer.Core','PdfViewer.Services') {
    [void][Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath "$CandidateDirectory/$dll.dll").Path)
}
$checks = [Collections.Generic.List[string]]::new()
function Assert-DraftCheck([bool]$Passed, [string]$Name) {
    if (!$Passed) { throw "Failed draft check $Name" }
    $checks.Add($Name)
}
function New-DraftFixture([string]$Path) {
    $db = [PdfViewer.DocumentRecoveryStore]::new($Path)
    [PdfViewer.TextDraftStore]::new($Path, $db.Protected)
}
function New-DraftOrigin([string]$Path, [int]$Page=0, [string]$Target=$fingerprint) {
    [PdfViewer.TextDraftOrigin]::new([Guid]::NewGuid(), $Path, (Get-FileHash -LiteralPath $Path).Hash, $Page, 2, 3, 'Object', $Target)
}
function New-DraftValue([string]$Text) {
    [PdfViewer.TextDraftState]::new($Text, 0, $Text.Length, 'Fixed', 120.5, 11, 'TestFont', $true)
}
function Wait-DraftTask($Task) { $Task.WaitAsync([TimeSpan]::FromSeconds(10)).GetAwaiter().GetResult() }
function Test-DraftRefusal([scriptblock]$Action) {
    try { $null = & $Action; return $false } catch { return $true }
}
$source = Join-Path $root 'synthetic-input.fixture'
[IO.File]::WriteAllText($source,'synthetic unchanged source')
$obj = [PdfViewer.PdfContentObject]::new(3, 'Text', [PdfViewer.PdfRect]::new(10,10,24,14), 'initial', 11)
$fingerprint = [PdfViewer.TextDraftOrigin]::Fingerprint($obj)
$origin = New-DraftOrigin $source
$value = New-DraftValue 'stable-draft-42 中文稿'
$store = New-DraftFixture $root
$writer = $store.Begin($origin)
if ($CrashWriter) {
    if ((Wait-DraftTask ($writer.Update($value))) -ne 'Protected') { throw 'Child did not protect draft.' }
    # End the process without any shutdown, checkpoint or close hook.
    [Environment]::Exit(0)
}
$folder = Join-Path $root 'TextDrafts'
$null = Wait-DraftTask ($writer.Update($null))
Assert-DraftCheck (!(Test-Path -LiteralPath $folder)) 'clean editor writes nothing'
$task = $writer.Update((New-DraftValue 'initial typing'))
foreach ($n in 1..100) { $null = $writer.Update((New-DraftValue "revision $n")) }
$last = $writer.Update($value)
Assert-DraftCheck ([object]::ReferenceEquals($task,$last)) 'rapid input shares one worker'
Assert-DraftCheck ((Wait-DraftTask $last) -eq 'Protected') 'last stable input published'
Assert-DraftCheck ($store.FindAvailable().Items.Count -eq 0) 'running owner hidden'
$file = @(Get-ChildItem -LiteralPath $folder -File)
Assert-DraftCheck ($file.Count -eq 1 -and $file[0].Name -match '^[a-f0-9]{32}\.lydraft$') 'atomic single opaque record'
$path = $file[0].FullName
$cipher = [IO.File]::ReadAllBytes($path)
$plain = [Security.Cryptography.ProtectedData]::Unprotect($cipher,$null,'CurrentUser')
$json = [Text.Encoding]::UTF8.GetString($plain)
Assert-DraftCheck (![Text.Encoding]::UTF8.GetString($cipher).Contains('stable-draft-42') -and
    ![Text.Encoding]::UTF8.GetString($cipher).Contains('synthetic-input') -and
    ($json | ConvertFrom-Json).State.Text -ceq $value.Text) 'current-user DPAPI protects text and source'
Assert-DraftCheck ((Wait-DraftTask ($writer.Update($null))) -eq 'Empty' -and !(Test-Path -LiteralPath $path)) 'undo to clean retires draft'
$null = $writer.Update($value)
$null = Wait-DraftTask ($writer.DiscardAsync())
$null = Wait-DraftTask ($writer.Update($value))
Assert-DraftCheck (@(Get-ChildItem -LiteralPath $folder -File).Count -eq 0) 'late input after explicit cancellation ignored'

$typing = $store.Begin($origin)
$clock = [Diagnostics.Stopwatch]::StartNew()
while ($clock.ElapsedMilliseconds -lt 2600 -and !$typing.HasRecord) {
    $null = $typing.Update((New-DraftValue "continued typing $($clock.ElapsedMilliseconds)"))
    Start-Sleep -Milliseconds 80
}
Assert-DraftCheck ($typing.HasRecord) 'sustained input cannot starve the first write'
$null = Wait-DraftTask ($typing.DiscardAsync())

$mutex = [Threading.Mutex]::new($false,'Local\LYPDF.ProtectedPdfStore.v1')
if (!$mutex.WaitOne(5000)) { throw 'Draft policy mutex busy.' }
try {
    $writer = $store.Begin($origin)
    $null = $writer.Update($value)
    $commit = $writer.CommitAsync()
    Start-Sleep -Milliseconds 80
    $discard = $writer.DiscardAsync()
} finally { $mutex.ReleaseMutex(); $mutex.Dispose() }
Assert-DraftCheck ((Wait-DraftTask $discard) -eq 'Empty' -and (Wait-DraftTask $commit) -eq 'Empty' -and
    @(Get-ChildItem -LiteralPath $folder -File).Count -eq 0) 'checkpoint racing a blocked write cannot resurrect it'

$first = $store.Begin($origin)
$second = $store.Begin((New-DraftOrigin $source))
$null = $first.Update($value)
$null = $second.Update((New-DraftValue 'second tab'))
$null = Wait-DraftTask ($first.CommitAsync())
$null = Wait-DraftTask ($second.CommitAsync())
Assert-DraftCheck (@(Get-ChildItem -LiteralPath $folder -File).Count -eq 2 -and
    $store.FindAvailable().Items.Count -eq 0) 'commits awaiting checkpoints stay isolated'
$null = Wait-DraftTask ($second.DiscardAsync())
$null = Wait-DraftTask ($first.ReleaseAsync())
$list = $store.FindAvailable()
$preview = $list.Items[0]
Assert-DraftCheck ($list.Items.Count -eq 1 -and $preview.State.Equals($value)) 'detach recovers text selection size and width'
Assert-DraftCheck ($store.CheckForLocation($preview) -eq 'Verified' -and
    $store.FindAvailable().Items[0].Equals($preview)) 'preview check does not claim or change an older draft'
$other = Join-Path $root 'different.fixture'
[IO.File]::Copy($source,$other)
Assert-DraftCheck (Test-DraftRefusal { $store.Resume((New-DraftOrigin $other),$preview) }) 'different path refused even with same bytes'
Assert-DraftCheck (Test-DraftRefusal { $store.Resume((New-DraftOrigin $source 1),$preview) }) 'other page refused'
$modified = [PdfViewer.PdfContentObject]::new(3,'Text',$obj.Bounds,'changed',11)
Assert-DraftCheck (Test-DraftRefusal { $store.Resume((New-DraftOrigin $source 0 ([PdfViewer.TextDraftOrigin]::Fingerprint($modified))),$preview) }) 'same index changed target refused'
$clean = New-DraftOrigin $source
[IO.File]::AppendAllText($source,' changed outside')
Assert-DraftCheck ($store.CheckForLocation($preview) -eq 'Changed' -and
    $store.FindAvailable().Items[0].Equals($preview)) 'changed original refused before open and draft retained'
Assert-DraftCheck (Test-DraftRefusal { $store.Resume($clean,$preview) }) 'disk replacement after open refused'
[IO.File]::Copy($other,$source,$true)
$claimed = $store.Resume($clean,$preview)
Assert-DraftCheck ($store.CheckForLocation($preview) -eq 'Stale') 'old generation cannot start another location'
Assert-DraftCheck ($claimed.Result -eq 'Protected' -and !$store.DiscardInactive($preview) -and
    (Test-DraftRefusal { $store.Resume($clean,$preview) })) 'one owner after resume and stale delete refused'
$null = Wait-DraftTask ($claimed.DiscardAsync())
Assert-DraftCheck ($store.FindAvailable().Items.Count -eq 0) 'cancel after resume leaves no duplicate'

$excerpt = $origin.WithExcerpt(('X' * 159) + [char]::ConvertFromUtf32(128233))
Assert-DraftCheck ($excerpt.Excerpt.Length -eq 159 -and $excerpt.Matches($origin)) 'excerpt never splits a surrogate pair or participates in matching'
$sample = $store.Begin($origin.WithExcerpt('protected original excerpt'))
$null = $sample.Update($value)
$null = Wait-DraftTask ($sample.ReleaseAsync())
$review = $store.FindAvailable().Items[0]
Assert-DraftCheck ($review.Origin.Excerpt -eq 'protected original excerpt' -and
    $store.CheckForLocation($review) -eq 'Verified' -and $store.DiscardInactive($review)) 'protected excerpt round trip'
$blank = [PdfViewer.TextDraftState]::new('',0,0,'Auto',120.5,11,[System.Management.Automation.Language.NullString]::Value,$false)
$cleared = $store.Begin($origin)
$null = $cleared.Update($blank)
$null = Wait-DraftTask ($cleared.ReleaseAsync())
$empty = $store.FindAvailable().Items[0]
Assert-DraftCheck ($empty.State.Equals($blank) -and $empty.State.Text.Length -eq 0 -and
    $store.DiscardInactive($empty)) 'empty edit retained distinctly from a clean editor'
$noSource = [System.Management.Automation.Language.NullString]::Value
$unsaved = [PdfViewer.TextDraftOrigin]::new([Guid]::NewGuid(),$noSource,$noSource,0,1,3,'Object',$fingerprint)
$untitled = $store.Begin($unsaved)
$null = $untitled.Update($value)
$null = Wait-DraftTask ($untitled.ReleaseAsync())
$textOnly = $store.FindAvailable().Items[0]
Assert-DraftCheck ($textOnly.State.Equals($value) -and !$textOnly.Origin.Matches($unsaved) -and
    (Test-DraftRefusal { $store.Resume($unsaved,$textOnly) }) -and $store.DiscardInactive($textOnly)) 'untitled draft is retrieval only'

$policy = [PdfViewer.DocumentRecoveryStore]::new($root).Protected
$pending = $store.Begin($origin)
$null = $pending.Update($value)
$policy.Configure([PdfViewer.DocumentProtectionOptions]::new($true,$true,3,14,2048,$true,[string[]]@($source)))
Assert-DraftCheck ((Wait-DraftTask ($pending.CommitAsync())) -eq 'Failed') 'pending write rechecks excluded file'
$policy.Configure([PdfViewer.DocumentProtectionOptions]::new($false,$true,3,14,2048,$true,$null))
$blocked = $store.Begin($origin)
$null = $blocked.Update($value)
Assert-DraftCheck ((Wait-DraftTask ($blocked.CommitAsync())) -eq 'Failed' -and
    @(Get-ChildItem -LiteralPath $folder -File).Count -eq 0) 'disabled policy writes nothing'
$policy.Configure([PdfViewer.DocumentProtectionOptions]::new($true,$true,3,14,2048,$true,$null))
$pressure = $store.Begin($origin)
$null = $pressure.Update($value)
$null = Wait-DraftTask ($pressure.Update($value))
$null = $pressure.Update((New-DraftValue ('X' * 8193)))
Assert-DraftCheck ((Wait-DraftTask ($pressure.CommitAsync())) -eq 'Failed' -and
    @(Get-ChildItem -LiteralPath $folder -File).Count -eq 1) 'failed replacement preserves previous encrypted generation'
$null = Wait-DraftTask ($pressure.DiscardAsync())
$bad = $store.Begin($origin)
$null = $bad.Update((New-DraftValue ('X' * 8193)))
Assert-DraftCheck ((Wait-DraftTask ($bad.CommitAsync())) -eq 'Failed') 'oversized draft refused'
$null = Wait-DraftTask ($bad.DiscardAsync())
$faultRoot = Join-Path $root 'fault'
[void][IO.Directory]::CreateDirectory($faultRoot)
[IO.File]::WriteAllText((Join-Path $faultRoot 'TextDrafts'),'occupied')
$fault = (New-DraftFixture $faultRoot).Begin($origin)
$null = $fault.Update($value)
Assert-DraftCheck ((Wait-DraftTask ($fault.CommitAsync())) -eq 'Failed') 'write fault reported'
Assert-DraftCheck (!$fault.HasRecord) 'failed first write holds no pending record'
$unknown = [Text.Encoding]::UTF8.GetBytes($json.Replace('LYPDF-text-draft-v1','LYPDF-text-draft-v2'))
[IO.File]::WriteAllBytes($path,[Security.Cryptography.ProtectedData]::Protect($unknown,$null,'CurrentUser'))
$corrupt = Join-Path $folder "$([Guid]::NewGuid().ToString('N')).lydraft"
[IO.File]::WriteAllBytes($corrupt,[byte[]](1,2,3))
$seen = $store.FindAvailable()
Assert-DraftCheck ($seen.Items.Count -eq 0 -and $seen.Unreadable -eq 2 -and
    (Test-Path -LiteralPath $path) -and (Test-Path -LiteralPath $corrupt)) 'unknown version and damaged records retained'

$child = Join-Path $root 'child'
& (Join-Path $PSHOME 'pwsh.exe') -NoProfile -File $PSCommandPath -CandidateDirectory $CandidateDirectory -EvidenceDirectory $child -CrashWriter
if ($LASTEXITCODE) { throw 'Child writer failed.' }
$afterCrash = New-DraftFixture $child
$found = $afterCrash.FindAvailable().Items
Assert-DraftCheck ($found.Count -eq 1 -and $found[0].State.Equals($value) -and !$found[0].Released) 'unclosed editor retrieved after process exit'
Assert-DraftCheck ($afterCrash.DiscardInactive($found[0]) -and $afterCrash.FindAvailable().Items.Count -eq 0) 'explicit removal after reopen'
$result = [ordered]@{ passed=$checks.Count; checks=$checks }
$result | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $root 'results.json') -Encoding utf8
"Draft checks passed: $($checks.Count)"
