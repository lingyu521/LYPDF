#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
# Use only the simulated GitHub handler in a new, isolated preferences directory.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$EvidenceDirectory
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $CandidateDirectory).Path
$exe = Join-Path $root 'LYPDF.WinUI.exe'
$manifest = Get-Content -LiteralPath (Join-Path $root 'artifact.json') -Raw | ConvertFrom-Json
$folder = [IO.Path]::GetFullPath($EvidenceDirectory)
if (Test-Path -LiteralPath $folder) { throw 'Use a new empty directory for the offline update check.' }
$null = New-Item -ItemType Directory -Path $folder
$launch = @{
    FilePath = $exe
    WorkingDirectory = $root
    ArgumentList = @('--new-window','--selftest-ui-update')
    WindowStyle = 'Hidden'
    PassThru = $true
    Environment = @{ LYPDF_UPDATE_FIXTURES = $folder; LYPDF_DOCUMENT_COMMANDS_FIXTURES = $null }
    RedirectStandardOutput = Join-Path $folder 'out.log'
    RedirectStandardError = Join-Path $folder 'err.log'
}
$process = Start-Process @launch
try {
    if (!$process.WaitForExit(90000)) { throw 'Standalone update probe timed out.' }
    $code = $process.ExitCode
} finally {
    if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }
    $process.Dispose()
}
$proof = Join-Path $folder 'update-check.json'
$result = Get-Content -LiteralPath $proof -Raw | ConvertFrom-Json
if ($code -ne 0 -or $result.LivePublicRepository -or $result.LivePrivateRepository) { throw "Standalone offline update probe failed ($code)." }
foreach ($check in 'Passed','AboutIssueLink','HelpCommand','SameVersionNewerBuild','OptInAndThrottle','AnonymousRequests','AccessDeniedHandled','LegacyTokenRemoved',
    'SingleReleaseBeta','StableOnly','IncludeBeta','ChannelPersisted','ChannelSwitchCancellation','StaleDownloadBlocked','StableStartup','NoDowngrade','BilingualThreeThemes') {
    if ($result.$check -ne $true) { throw "Update check failed at $check." }
}
$expected = "https://github.com/lingyu521/LYPDF/releases/tag/v$($manifest.version)-build.$([long]$manifest.updateBuildNumber + 1)"
if ($result.CanonicalBrowserUrl -cne $expected) { throw 'Unexpected simulated update destination.' }
"UPDATE_VERIFIED=$proof"
