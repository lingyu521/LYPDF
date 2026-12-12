# Checks and runs the Microsoft installer already verified and staged by Setup.
# Exit 0 ready; 10 missing (CheckOnly); 11 administrator required; 3010 restart;
# 2 invalid package/pin; 3 installer failure; 4 runtime still unavailable.
param(
    [string]$ManifestPath = (Join-Path $PSScriptRoot 'vcredist-manifest.json'),
    [string]$RedistPath = (Join-Path $PSScriptRoot 'VC_redist.x64.exe'),
    [switch]$CheckOnly
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'vcredist-common.ps1')
try {
    $pin = Read-VcManifest $ManifestPath
    $state = Get-VcRuntimeState $pin
    Write-Host "[VCRuntime] required=$($pin.requiredRuntimeVersion) installed=$($state.installed) decision=$($state.decision)"
    foreach ($entry in $state.files.GetEnumerator()) { Write-Host "[VCRuntime] $($entry.Key)=$($entry.Value)" }
    if ($state.decision -eq 'ready') { exit 0 }
    if ($CheckOnly) { exit 10 }
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        Write-Host '[VCRuntime] Missing shared runtime requires an administrator installation.'
        exit 11
    }
    Assert-VcPackage $RedistPath $pin
    Write-Host '[VCRuntime] Microsoft package hash and signature verified.'
    $process = Start-Process -FilePath $RedistPath -ArgumentList '/install', '/quiet', '/norestart' -PassThru -WindowStyle Hidden
    if (-not $process.WaitForExit(300000)) { Write-Host '[VCRuntime] Microsoft installer is still running.'; exit 5 }
    $after = Get-VcRuntimeState $pin
    $result = Get-VcExitDecision $process.ExitCode ($after.decision -eq 'ready')
    Write-Host "[VCRuntime] installer exit=$($process.ExitCode) post-check=$($after.decision) result=$result"
    if ($result -eq 'restart') { exit 3010 }
    if ($result -eq 'ready') { exit 0 }
    if ($process.ExitCode -eq 0) { exit 4 }
    exit 3
} catch {
    Write-Host "[VCRuntime] $($_.Exception.Message)"
    exit 2
}
