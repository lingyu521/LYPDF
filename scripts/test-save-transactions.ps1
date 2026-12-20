#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [Parameter(Mandatory)][string]$OriginalPdf,
    [Parameter(Mandatory)][string]$RevisedPdf,
    [string]$SignedFixtures,
    [switch]$LargeDrawing,
    [ValidateRange(1,10)][int]$Rounds = 3
)
$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path -LiteralPath (Join-Path $CandidateDirectory 'LYPDF.WinUI.exe')).Path
if (Test-Path -LiteralPath $EvidenceDirectory) { throw 'Use a new evidence directory.' }
$root = (New-Item -ItemType Directory -Path $EvidenceDirectory).FullName
$before = (Get-FileHash -LiteralPath $OriginalPdf).Hash
$after = (Get-FileHash -LiteralPath $RevisedPdf).Hash
if ($before -eq $after) { throw 'Supply two different PDF revisions.' }
$cases = @('save', 'blank') + (@('control', 'conflict') * $Rounds)
$results = for ($i = 0; $i -lt $cases.Count; $i++) {
    $case = $cases[$i]
    $directory = (New-Item -ItemType Directory -Path (Join-Path $root "$i-$case")).FullName
    $inputPath = Join-Path $directory 'base.pdf'
    Copy-Item -LiteralPath $OriginalPdf -Destination $inputPath
    Copy-Item -LiteralPath $RevisedPdf -Destination (Join-Path $directory 'external-revision.pdf')
    $environment = @{
        LYPDF_DOCUMENT_COMMANDS_FIXTURES = $directory
        LYPDF_SAVE_ON_EXIT_PROBE = '0'
        LYPDF_EXIT_CONFLICT_PROBE = '0'
        LYPDF_SAVE_AS_PROBE = '0'
        LYPDF_LARGE_DRAWING_PROBE = $(if ($LargeDrawing) { '1' } else { '0' })
        LYPDF_NEW_BLANK_PDF_PROBE = '0'
    }
    $expected = 'save-on-exit.json'
    switch ($case) {
        save {
            $environment.LYPDF_SAVE_AS_PROBE = '1'
            $expected = 'save-as.json'
            if ($SignedFixtures) {
                $signed = @(Get-ChildItem -LiteralPath $SignedFixtures -File -Filter '*-signed.pdf')
                if (!$signed.Count) { throw 'No signature fixtures found.' }
                foreach ($item in $signed) { Copy-Item -LiteralPath $item.FullName -Destination $directory }
            }
        }
        blank { $environment.LYPDF_NEW_BLANK_PDF_PROBE = '1'; $expected = 'new-blank-pdf.json' }
        control { $environment.LYPDF_SAVE_ON_EXIT_PROBE = '1' }
        conflict { $environment.LYPDF_SAVE_ON_EXIT_PROBE = '1'; $environment.LYPDF_EXIT_CONFLICT_PROBE = '1' }
    }
    $launch = @{
        FilePath = $exe
        WorkingDirectory = $CandidateDirectory
        PassThru = $true
        WindowStyle = 'Hidden'
        ArgumentList = @('--new-window', '--selftest-ui-document-commands', ('"{0}"' -f $inputPath))
        Environment = $environment
        RedirectStandardOutput = Join-Path $directory 'stdout.log'
        RedirectStandardError = Join-Path $directory 'stderr.log'
    }
    $proc = Start-Process @launch
    try {
        $processTimeoutMs = if ($LargeDrawing) { 600000 } else { 110000 }
        if (!$proc.WaitForExit($processTimeoutMs)) { throw "Timeout in $case. See $directory." }
        $result = Get-Content -LiteralPath (Join-Path $directory $expected) -Raw | ConvertFrom-Json
        if ($proc.ExitCode -ne 0 -or $result.Passed -ne $true) { throw "Failed $case with exit code $($proc.ExitCode). $($result.Error)" }
        if ((Get-FileHash -LiteralPath $inputPath).Hash -ne $before) { throw 'Original changed.' }
        if ($case -eq 'save' -and $SignedFixtures -and $result.SignedCopies -ne $signed.Count) { throw 'Signed copy check skipped.' }
        if ($case -in @('control', 'conflict') -and ($result.ReopenedEdits -ne $true -or $result.PagesPerSavedDocument -lt 1)) {
            throw 'The reader did not verify output pages, annotations and bookmarks.'
        }
        if ($case -eq 'blank' -and ($result.CreatedPages -ne 3 -or $result.ReopenedPages -ne 4 -or
            !$result.AnnotationsSaved -or !$result.BookmarksSaved)) { throw 'Blank document output did not pass readback.' }
        if ($case -eq 'save' -and (!$result.Reopened -or !$result.Original -or !$result.IdentityConflict -or
            !$result.Menu -or !$result.Cancel -or !$result.Duplicate -or $result.PathAliases -ne 12 -or
            $result.PostCommitWarnings -ne 4 -or !$result.ReusedSnapshot)) { throw 'Save As verification was incomplete.' }
        if ($case -eq 'conflict' -and (!$result.Conflict -or !$result.ExternalPreserved -or !$result.ExitCancelled -or
            (Get-FileHash -LiteralPath (Join-Path $directory '退出测试-后台.pdf')).Hash -ne $after)) {
            throw 'External revision changed.'
        }
        if ($case -eq 'control' -and (!$result.WindowClosed -or $result.InactiveFilesSaved -ne 2)) {
            throw 'Control did not finish both saves.'
        }
        Write-Host "PASS $i $case"
        [ordered]@{ case = $case; evidence = $result }
    } finally {
        if (!$proc.HasExited -and $proc.Path -eq $exe) { $proc.Kill(); [void]$proc.WaitForExit(10000) }
        $proc.Dispose()
    }
}
[ordered]@{
    passed = $true
    desktopSha256 = (Get-FileHash -LiteralPath (Join-Path $CandidateDirectory 'LYPDF.WinUI.dll')).Hash
    original = $before
    revised = $after
    cases = $results
} | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $root 'save-proof.json') -Encoding utf8
