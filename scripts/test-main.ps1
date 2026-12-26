#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
[CmdletBinding()]
param(
    [string]$NuGetSource,
    [string]$PackagesDirectory,
    [string]$EvidenceDirectory
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (!$EvidenceDirectory) {
    $EvidenceDirectory = Join-Path $root ("artifacts/verification/main-" + [guid]::NewGuid().ToString('N'))
}
$work = (New-Item -ItemType Directory -Path $EvidenceDirectory).FullName
"MAIN_CHECK_DIR=$work"

function Invoke-LyPdfCheck([string]$Tool, [string[]]$ToolArgs, [string]$LogName) {
    & $Tool @ToolArgs 2>&1 | Tee-Object -FilePath (Join-Path $work "$LogName.log") | Write-Host
    if ($LASTEXITCODE -ne 0) { throw "$LogName failed ($LASTEXITCODE). See $work." }
}

Push-Location -LiteralPath $root
try {
    Invoke-LyPdfCheck python @('-B', 'scripts/check-project.py', '--output', "$work/structure.json") 'structure'
    Invoke-LyPdfCheck python @('-B', 'scripts/test_handbook.py') 'handbook'
    Invoke-LyPdfCheck python @('-B', 'scripts/test_distribution_scope.py') 'distribution'
    foreach ($tree in 'scripts', 'native', 'installer') {
        foreach ($file in Get-ChildItem -LiteralPath $tree -Filter '*.ps1' -Recurse -File) {
            $errors = $null
            [void][System.Management.Automation.Language.Parser]::ParseFile($file.FullName, [ref]$null, [ref]$errors)
            if ($errors) { throw "PowerShell parse error in $($file.Name): $($errors[0].Message)" }
        }
    }
    # This is a managed build. The release stage verifies the actual native binaries.
    & ./scripts/verify-build-inputs.ps1 -SkipActiveNative | ConvertTo-Json |
        Set-Content -LiteralPath "$work/inputs.json" -Encoding utf8
    $lock = Get-Content -LiteralPath ./build-inputs.lock.json -Raw | ConvertFrom-Json -AsHashtable
    $digest = (Get-FileHash -LiteralPath ./build-inputs.lock.json -Algorithm SHA256).Hash
    & ./scripts/verify-native-hashes.ps1 -NativeHashes $lock.native.sha256 -LockSha256 $digest
    $lock.native.sha256['LYpdfium.dll'] = 'test-mismatch'
    try {
        & ./scripts/verify-native-hashes.ps1 -NativeHashes $lock.native.sha256 -LockSha256 $digest
        throw 'Mismatched native identity was accepted.'
    } catch {
        if ($_.Exception.Message -cne 'Native lock mismatch: LYpdfium.dll') { throw }
    }
    $restore = @('restore', 'LYPDF.slnx', '--locked-mode', '-m:1', '-nr:false')
    if ($NuGetSource) { $restore += @('--source', $NuGetSource) }
    if ($PackagesDirectory) { $restore += @('--packages', $PackagesDirectory) }
    Invoke-LyPdfCheck dotnet $restore 'restore'
    Invoke-LyPdfCheck dotnet @('build', 'LYPDF.slnx', '--no-restore', '-c', 'Release', '-m:1', '-nr:false',
        '-p:UseSharedCompilation=false') 'build'
    & ./scripts/run-offline-tests.ps1 -EvidenceDirectory "$work/unit"
    & ./scripts/test-update-tags.ps1
    & ./scripts/test-inno-payload-entries.ps1 -EvidenceDirectory "$work/installer-files"
    "MAIN_CHECK_PASSED=$work"
} finally {
    Pop-Location
}
