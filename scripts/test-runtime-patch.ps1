#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
# Run on an isolated patch-only build, before rebuilding any product assemblies.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PreviousDirectory,
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [string]$PackagesDirectory = $env:NUGET_PACKAGES
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$old = (Resolve-Path -LiteralPath $PreviousDirectory).Path
$new = (Resolve-Path -LiteralPath $CandidateDirectory).Path
function Read-LyPatchJson([string]$File) {
    Get-Content -Raw -LiteralPath $File | ConvertFrom-Json -AsHashtable
}
$before = Read-LyPatchJson "$old/artifact.json"
$after = Read-LyPatchJson "$new/artifact.json"
$verified = & "$PSScriptRoot/test-runtime-baseline.ps1" -CandidateDirectory $new -PackagesDirectory $PackagesDirectory
$from = [version]$before.runtimeBaseline.runtime
$to = [version]$verified.runtime
if ($old -eq $new -or $before.buildId -eq $after.buildId -or $from.ToString(2) -ne $to.ToString(2) -or
    $to -le $from -or $after.runtimeBaseline.runtime -ne $to.ToString() -or
    $before.runtimeBaseline.windowsAppSdk -ne $verified.windowsAppSdk -or
    $before.runtimeBaseline.windowsAppRuntime -ne $verified.windowsAppRuntime -or
    $verified.windowsAppSdk -notlike '1.8.*' -or $verified.windowsAppRuntime -notlike '1.8.*') {
    throw 'Expected a newer patch in the same .NET line with the original Windows App SDK and Runtime 1.8.'
}
$project = ([xml](Get-Content -LiteralPath "$root/src/PdfViewer.WinUI/LYPDF.WinUI.csproj" -Raw)).Project
$minimum = [version]($project.PropertyGroup.TargetPlatformMinVersion | Where-Object { $_ } | Select-Object -First 1)
$installer = (Select-String -LiteralPath "$root/installer/LYPDF.iss" -Pattern '^MinVersion=([0-9.]+)$').Matches
if (!$minimum -or $minimum -gt [version]'10.0.19045.0' -or $installer.Count -ne 1 -or
    [version]$installer[0].Groups[1].Value -gt [version]'10.0.19045.0' -or
    $project.PropertyGroup.WindowsAppSDKSelfContained -notcontains 'false' -or
    $project.PropertyGroup.WindowsAppSdkBootstrapInitialize -notcontains 'true') {
    throw 'Recheck Windows 10 22H2 x64 target and shared Windows App Runtime bootstrap settings.'
}
$hosts = @('LYPDF.WinUI','Automation/LYPDF.Mcp','Automation/worker/LYPDF.Automation.Worker','Automation/cad-worker/LYPDF.Cad.Worker')
foreach ($app in $hosts) {
    $left = (Read-LyPatchJson "$old/$app.deps.json").libraries.Keys
    $right = (Read-LyPatchJson "$new/$app.deps.json").libraries.Keys
    $runtime = 'runtimepack.Microsoft.NETCore.App.Runtime.win-x64/'
    if ($left -notcontains "$runtime$from" -or $right -notcontains "$runtime$to" -or
        (Compare-Object @($left | Where-Object { $_ -ne "$runtime$from" }) @($right | Where-Object { $_ -ne "$runtime$to" }))) {
        throw "Unexpected dependency change in $app."
    }
}
$checks = [ordered]@{}
foreach ($section in 'managedSha256','desktopNativeSha256','uiResourceSha256','assetSha256') {
    $items = $before[$section]
    if (!$items.Count -or $items.Count -ne $after[$section].Count) { throw "Missing $section entries." }
    foreach ($entry in $items.GetEnumerator()) {
        $key = $entry.Key
        if ($after[$section][$key] -ne $entry.Value) { throw "Manifest changed at $key." }
        $relative = switch ($key) {
            'LYPDF.Mcp.dll' { 'Automation/LYPDF.Mcp.dll' }
            'LYPDF.Automation.Worker.dll' { 'Automation/worker/LYPDF.Automation.Worker.dll' }
            'LYPDF.Cad.Worker.dll' { 'Automation/cad-worker/LYPDF.Cad.Worker.dll' }
            default { $key }
        }
        foreach ($folder in $old,$new) {
            if ((Get-FileHash -LiteralPath (Join-Path $folder $relative)).Hash -ne $entry.Value) {
                throw "Payload does not match the manifest at $relative."
            }
        }
    }
    $checks[$section]=$items.Count
}
[ordered]@{
    passed=$true; previous=$before.updateBuildNumber; candidate=$after.updateBuildNumber
    previousPatch=$from.ToString(); currentPatch=$to.ToString(); identical=$checks; runtimeChecks=$verified
    target='Windows 10 22H2 x64'; projectMinimum=$minimum.ToString(); installerMinimum=$installer[0].Groups[1].Value
    targetCheck='Static build and packaging checks only. A Windows 10 device test is separate.'
}
