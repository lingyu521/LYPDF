#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
[CmdletBinding()]
param([Parameter(Mandatory)][string]$SourceDirectory)

$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $SourceDirectory).Path
$bin = Join-Path $source 'out/Release'
$reports = [IO.Directory]::CreateDirectory((Join-Path $source 'validation')).FullName
$sdk = if ($env:WINDOWSSDKDIR) { $env:WINDOWSSDKDIR } else { Join-Path ${env:ProgramFiles(x86)} 'Windows Kits/10' }
$mt = Get-ChildItem -Path "$sdk/bin/10.*/x64/mt.exe" -File | Sort-Object { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1
if (!$mt) { throw 'A Windows SDK with x64 mt.exe is required for reference tests.' }

# Upstream expects Windows-1252 and the default ANSI form font. Only disposable
# test hosts get this locale. Keep the original tests, DLLs and OS settings intact.
$locale = Join-Path $PSScriptRoot 'tests/reference-locale.manifest'
function Invoke-ReferenceSuite([string]$Name, [string]$Report, [string]$Filter) {
    $original = Join-Path $bin "$Name.exe"
    $copy = Join-Path $bin "$Name-$([Guid]::NewGuid().ToString('N')).exe"
    $manifest = "$copy.manifest"
    Copy-Item -LiteralPath $original -Destination $copy
    try {
        & $mt.FullName -nologo "-inputresource:$copy;#1" "-out:$manifest"
        if ($LASTEXITCODE) { throw "Cannot extract $Name manifest" }
        & $mt.FullName -nologo -manifest $manifest $locale "-outputresource:$copy;#1"
        if ($LASTEXITCODE) { throw "Cannot merge $Name manifest" }
        $file = Join-Path $reports "$Report.json"
        $options = @("--gtest_output=json:$file")
        if ($Filter) { $options += "--gtest_filter=$Filter" }
        & $copy @options
        if ($LASTEXITCODE) { throw "Native suite failed: $Report" }
        $result = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
        if (!$result.tests -or $result.errors -or $result.failures) { throw "Invalid test results: $Report" }
    } finally {
        Remove-Item -LiteralPath $copy -Force
        if (Test-Path -LiteralPath $manifest) { Remove-Item -LiteralPath $manifest -Force }
    }
}
Invoke-ReferenceSuite pdfium_unittests 'all-unit-tests' ''
Invoke-ReferenceSuite pdfium_embeddertests 'embedder-tests' 'FPDFEditPageEmbedderTest.*:FPDFAnnotEmbedderTest.*:FPDFSaveEmbedderTest.*:PDFEditPatternTest.*'
