param(
    [string]$Python = 'D:\ProgramData\anaconda3\python.exe',
    [string]$SourceDirectory = (Join-Path $PSScriptRoot 'LYpdfium'),
    [int]$Jobs = 8,
    [switch]$RunTests
)
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $SourceDirectory).Path
& (Join-Path $PSScriptRoot 'apply-annotation-patches.ps1') -SourceDirectory $source
& (Join-Path $PSScriptRoot 'apply-render-patches.ps1') -SourceDirectory $source -IncludeTests:$RunTests
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$visualStudio = if (Test-Path -LiteralPath $vswhere) {
    & $vswhere -latest -prerelease -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
}
if (!$visualStudio -or !(Test-Path -LiteralPath (Join-Path $visualStudio 'VC\Auxiliary\Build\vcvarsall.bat'))) {
    throw 'Visual Studio with the x64 C++ build tools is required.'
}
if (!(Test-Path -LiteralPath $Python)) { throw "Python not found: $Python" }
$env:DEPOT_TOOLS_WIN_TOOLCHAIN = '0'
$env:vs2026_install = $visualStudio
$env:GYP_MSVS_OVERRIDE_PATH = $visualStudio
if (Test-Path -LiteralPath 'D:\Windows Kits\10') { $env:WINDOWSSDKDIR = 'D:\Windows Kits\10' }
& (Join-Path $PSScriptRoot 'prepare-fixed-inputs.ps1') -SourceDirectory $source -RunTests:$RunTests
Push-Location -LiteralPath $source
try {
    & '.\buildtools\win\gn.exe' gen 'out\Release' "--script-executable=$Python"
    if ($LASTEXITCODE -ne 0) { throw 'GN generation failed.' }
    $targets = @('lypdfium', 'lypdf_november_tests')
    if ($RunTests) { $targets += @('pdfium_unittests', 'pdfium_embeddertests') }
    & '.\third_party\ninja\ninja.exe' -C 'out\Release' -j $Jobs @targets
    if ($LASTEXITCODE -ne 0) { throw 'Native build failed.' }
    if ($RunTests) {
        & '.\out\Release\lypdf_november_tests.exe' '--gtest_output=json:validation/native-unit-tests.json'
        if ($LASTEXITCODE -ne 0) { throw 'November regression tests failed.' }
        $maintenanceFilter = 'CfxFontTest.LYpdfiumMemoryFontBoundary:fxcodec.LYpdfiumJpxHeaderBounds:CFXDIBBaseTest.*:CFXImageTransformerTest.*:PDFStreamTest.*:StreamAccTest.*:CFX_ReadOnlyContainerStreamTest.*'
        & '.\out\Release\pdfium_unittests.exe' "--gtest_filter=$maintenanceFilter" '--gtest_output=json:validation/maintenance-unit-tests.json'
        if ($LASTEXITCODE -ne 0) { throw 'Stream and image regression tests failed.' }
        & (Join-Path $PSScriptRoot 'run-reference-tests.ps1') -SourceDirectory $source
    }
    Write-Output ('LYPDFIUM_BUILD=' + (Join-Path $source 'out\Release'))
}
finally { Pop-Location }
