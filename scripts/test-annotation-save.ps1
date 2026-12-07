#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$FixtureDirectory,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [ValidateRange(1,10)][int]$Repeats = 5,
    [switch]$Reverse,
    [switch]$Assets
)

$ErrorActionPreference = 'Stop'
$candidate = (Resolve-Path -LiteralPath $CandidateDirectory).Path
$source = (Resolve-Path -LiteralPath $FixtureDirectory).Path
$evidence = [IO.Path]::GetFullPath($EvidenceDirectory)
if (Test-Path -LiteralPath $evidence) { throw 'Use a new evidence directory.' }
[void][IO.Directory]::CreateDirectory($evidence)
$hashes = [ordered]@{}
$names = if ($Assets) {
    'flat-010.pdf','detail-003.pdf','vector-010.pdf'
} else {
    'mix-200.pdf','mix-500.pdf','mix-1000.pdf','rect-200.pdf','rect-500.pdf','rect-1000.pdf'
}
foreach ($name in $names) {
    $inputFile = Join-Path $source $name
    $hashes[$name] = (Get-FileHash -LiteralPath $inputFile).Hash
    Copy-Item -LiteralPath $inputFile -Destination $evidence
}

[ordered]@{
    Fixtures = $hashes
    DesktopSha256 = (Get-FileHash -LiteralPath (Join-Path $candidate 'LYPDF.WinUI.dll')).Hash
    CoreSha256 = (Get-FileHash -LiteralPath (Join-Path $candidate 'PdfViewer.Core.dll')).Hash
    NativeSha256 = (Get-FileHash -LiteralPath (Join-Path $candidate 'LYpdfium.dll')).Hash
    SkiaSha256 = (Get-FileHash -LiteralPath (Join-Path $candidate 'skia.dll')).Hash
    Windows = [Environment]::OSVersion.Version.ToString()
    Reverse = [bool]$Reverse
    Repetitions = $Repeats
    Assets = [bool]$Assets
} | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $evidence 'environment.json') -Encoding utf8

$launch = @{
    FilePath = Join-Path $candidate 'LYPDF.WinUI.exe'
    WorkingDirectory = $candidate
    ArgumentList = @('--new-window', '--selftest-ui-document-commands', ('"{0}"' -f (Join-Path $evidence $names[0])))
    WindowStyle = 'Hidden'
    PassThru = $true
    Environment = @{
        LYPDF_DOCUMENT_COMMANDS_FIXTURES = $evidence
        LYPDF_ANNOTATION_SAVE_PROBE = $(if ($Assets) {'0'} else {'1'})
        LYPDF_ANNOTATION_ASSET_PROBE = $(if ($Assets) {'1'} else {'0'})
        LYPDF_ANNOTATION_SAVE_REVERSE = $(if ($Reverse) {'1'} else {'0'})
        LYPDF_ANNOTATION_SAVE_REPEATS = [string]$Repeats
    }
}
$process = Start-Process @launch
try {
    if (!$process.WaitForExit(720000)) { throw 'Annotation save test exceeded its time limit.' }
    $code = $process.ExitCode
} finally {
    if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }
    $process.Dispose()
}
foreach ($name in $hashes.Keys) {
    if ((Get-FileHash -LiteralPath (Join-Path $source $name)).Hash -ne $hashes[$name]) {
        throw "Source PDF changed: $name"
    }
}
$path = Join-Path $evidence $(if ($Assets) {'annotation-assets.json'} else {'annotation-save.json'})
$result = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
if ($code -ne 0 -or !$result.Passed -or $result.Cases.Count -ne $names.Count) {
    throw "Annotation save test failed: $($result.Error)"
}
Write-Output $path
