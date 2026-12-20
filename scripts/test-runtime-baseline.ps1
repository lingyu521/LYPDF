#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
# Validate the actual x64 payloads. Report maintenance findings independently of build reproducibility.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [string]$PackagesDirectory = $env:NUGET_PACKAGES,
    [switch]$SharedDesktopRuntime,
    [switch]$RequireServiced
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$CandidateDirectory = (Resolve-Path -LiteralPath $CandidateDirectory).Path
$patch = ([xml](Get-Content -Raw -LiteralPath (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.LYPdfRuntimePatch
$lock = Get-Content -Raw -LiteralPath (Join-Path $root 'src/PdfViewer.WinUI/packages.lock.json') | ConvertFrom-Json -AsHashtable
$winSdk = @($lock.dependencies.Values | Where-Object { $_.Contains('Microsoft.WindowsAppSDK') } | ForEach-Object { $_['Microsoft.WindowsAppSDK'].resolved } |
    Where-Object { $_ } | Select-Object -Unique)
if ($patch -notmatch '^10\.0\.[0-9]+$' -or $winSdk.Count -ne 1) { throw 'Invalid runtime lock.' }
$winSdk = $winSdk[0]
$runtime = Get-Content -Raw -LiteralPath (Join-Path $CandidateDirectory 'redist/windows-app-runtime-manifest.json') | ConvertFrom-Json
$framework = ([version]$runtime.version).ToString(2)
if ($runtime.frameworkName -cne "Microsoft.WindowsAppRuntime.$framework" -or
    ([version]$runtime.version).Major -ne ([version]$winSdk).Major -or
    (([version]$winSdk).Major -eq 1 -and $framework -ne ([version]$winSdk).ToString(2)) -or
    $runtime.architecture -cne 'x64') {
    throw 'Review Windows App Runtime installer dependency and detection logic for the selected SDK.'
}
if (!$PackagesDirectory) { $PackagesDirectory = Join-Path $HOME '.nuget/packages' }
$pack = Join-Path $PackagesDirectory "microsoft.netcore.app.runtime.win-x64/$patch/runtimes/win-x64/native"
$expected = [ordered]@{}
foreach ($name in @('coreclr.dll','clrjit.dll','hostfxr.dll','hostpolicy.dll','System.Private.CoreLib.dll')) {
    $folder = if ($name -eq 'System.Private.CoreLib.dll') { Join-Path $pack '../lib/net10.0' } else { $pack }
    $expected[$name] = (Get-FileHash -LiteralPath (Join-Path $folder $name)).Hash
}
$hosts = @('LYPDF.WinUI','Automation/LYPDF.Mcp','Automation/worker/LYPDF.Automation.Worker','Automation/cad-worker/LYPDF.Cad.Worker')
foreach ($app in $hosts) {
    $prefix = Join-Path $CandidateDirectory $app
    $config = (Get-Content -LiteralPath "$prefix.runtimeconfig.json" -Raw | ConvertFrom-Json -AsHashtable).runtimeOptions
    $shared = $SharedDesktopRuntime -and $app -eq 'LYPDF.WinUI'
    $deps = Get-Content -LiteralPath "$prefix.deps.json" -Raw | ConvertFrom-Json -AsHashtable
    if ($shared) {
        $version = @($config['framework'])
        if ($config.Contains('includedFrameworks') -or $version.Count -ne 1 -or $version[0].name -cne 'Microsoft.NETCore.App' -or
            ($deps.libraries.Keys -like 'runtimepack.Microsoft.NETCore.App.Runtime.*')) {
            throw "Expected framework-dependent desktop: $app."
        }
    } else {
        $version = @($config['includedFrameworks'] | Where-Object name -ceq 'Microsoft.NETCore.App')
        if (!$deps.libraries.Contains("runtimepack.Microsoft.NETCore.App.Runtime.win-x64/$patch")) {
            throw "Missing pinned runtime pack for $app."
        }
    }
    if ($version.Count -ne 1 -or $version[0].version -cne $patch -or
        ($app -eq 'LYPDF.WinUI' -and !$deps.libraries.Contains("Microsoft.WindowsAppSDK/$winSdk"))) {
        throw "Runtime configuration or dependency mismatch for $app."
    }
    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead("$prefix.exe"))
    try {
        $reader.BaseStream.Position = 60
        $reader.BaseStream.Position = $reader.ReadInt32()
        if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne 0x8664) { throw "Expected Windows x64: $app" }
    } finally { $reader.Dispose() }
    foreach ($entry in $expected.GetEnumerator()) {
        $file = Join-Path (Split-Path -Parent $prefix) $entry.Key
        if ($shared) {
            if (Test-Path -LiteralPath $file) { throw "Unexpected private runtime component: $file" }
            continue
        }
        if ((Get-FileHash -LiteralPath $file).Hash -ne $entry.Value) { throw "Mismatched runtime component: $file" }
    }
}
# Point-in-time minimums. A later servicing release requires a fresh review.
$reviewed = '2026-12-20'
$minimumNet = '10.0.16'
$minimumSdk = '2.7.2'
$findings = @(
    if ([version]$patch -lt [version]$minimumNet) { "Bundled .NET $patch is older than $minimumNet." }
    if ([version]$winSdk -lt [version]$minimumSdk) { "Windows App SDK $winSdk needs migration to a serviced channel (reviewed $minimumSdk)." }
)
if ($findings.Count -and $RequireServiced) { throw ($findings -join ' ') }
$result = [ordered]@{ reviewed=$reviewed; runtime=$patch; windowsAppSdk=$winSdk; windowsAppRuntime=$runtime.version
    x64Hosts=$hosts.Count; nativeFilesChecked=($expected.Count * $hosts.Count); findings=$findings }
if ($SharedDesktopRuntime) {
    $result['desktopSharedFramework'] = "Microsoft.NETCore.App $patch win-x64"
    $result['nativeFilesChecked'] -= $expected.Count
}
$result
