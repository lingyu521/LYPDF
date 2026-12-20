#Requires -Version 7.0
# SPDX-License-Identifier: GPL-3.0-only
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Desktop,
    [Parameter(Mandatory)][string]$StaticEngine,
    [Parameter(Mandatory)][string]$LinkerTools,
    [Parameter(Mandatory)][string]$OutputDirectory
)
# Local comparison only. Produce two pinned inputs in a NEW evidence folder.
# No installation, change to the NuGet cache or update of native/active-runtime.json.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$profile = Get-Content -LiteralPath "$PSScriptRoot/inputs.json" -Raw | ConvertFrom-Json -AsHashtable
$source = (Resolve-Path -LiteralPath $Desktop).Path
$work = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path -LiteralPath $work) { throw 'Choose an unused trial folder.' }
function Assert-TrialInput([string]$File, [string]$Expected) {
    if ((Get-FileHash -LiteralPath $File).Hash -cne $Expected) { throw "Trial input differs: $File" }
}
foreach ($entry in $profile.inputs.GetEnumerator()) {
    Assert-TrialInput (Join-Path $source $entry.Key) $entry.Value
}
Assert-TrialInput $StaticEngine $profile.engine

$tools = Join-Path $work 'tools'
[void][IO.Directory]::CreateDirectory($tools)
foreach ($entry in $profile.linker.GetEnumerator()) {
    $copy = Join-Path $tools $entry.Key
    Copy-Item -LiteralPath (Join-Path $LinkerTools $entry.Key) -Destination $copy
    Assert-TrialInput $copy $entry.Value
}
$dotnet = (Get-Command dotnet.exe -CommandType Application | Select-Object -First 1).Source
$shared = Join-Path (Split-Path -Parent $dotnet) 'shared'
$core = (Resolve-Path -LiteralPath "$shared/Microsoft.NETCore.App/10.0.9").Path
$desktopRef = (Resolve-Path -LiteralPath "$shared/Microsoft.WindowsDesktop.App/10.0.9").Path
$linked = Join-Path $work 'linked'
$log = Join-Path $work 'analysis.log'
$projection = 'Microsoft.Windows.SDK.NET.dll'
# Only the SDK projection is eligible for linking. Never stage any of the other
# output assemblies. The desktop and WinUI retain their complete public surface.
& $dotnet "$tools/illink.dll" -x "$PSScriptRoot/preserve.xml" `
    -a "$source/LYPDF.WinUI.dll" all -d $source -d $core -d $desktopRef `
    --trim-mode copy --action copy --action link Microsoft.Windows.SDK.NET `
    --deterministic -out $linked *> $log
if ($LASTEXITCODE -ne 0) { throw "ILLink failed. See $log" }
Assert-TrialInput (Join-Path $linked $projection) $profile.projection
$warnings = @(Select-String -LiteralPath $log -Pattern 'warning IL').Count
if ($warnings) { Write-Warning "$warnings linker warnings recorded in $log. Local trial only." }
$result = Join-Path $work 'paired'
[void][IO.Directory]::CreateDirectory($result)
Copy-Item -LiteralPath (Join-Path $linked $projection) -Destination $result
Copy-Item -LiteralPath $StaticEngine -Destination (Join-Path $result 'LYpdfium.dll')
Assert-TrialInput (Join-Path $result $projection) $profile.projection
Assert-TrialInput (Join-Path $result 'LYpdfium.dll') $profile.engine
"STARTUP_TRIAL_DIR=$result"
