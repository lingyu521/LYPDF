# Exit 0 ready; 10 missing (CheckOnly); 3010 restart; 2 invalid pin/probe;
# 3 installer failure; 4 runtime still unavailable; 5 installer still running.
param(
    [string]$ManifestPath = (Join-Path $PSScriptRoot 'windows-app-runtime-manifest.json'),
    [string]$InstallerPath = (Join-Path $PSScriptRoot 'WindowsAppRuntimeInstall-x64.exe'),
    [switch]$CheckOnly
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'vcredist-common.ps1')

function Find-WindowsAppRuntime($Pin) {
    $familyName = "$($Pin.frameworkName)_$($Pin.publisherId)"
    Get-AppxPackage -Name $Pin.frameworkName -PackageTypeFilter Framework |
        Where-Object {
            $_.PackageFamilyName -ceq $familyName -and $_.Architecture -eq 'X64' -and
            $_.Status -eq 'Ok' -and [version]$_.Version -ge [version]$Pin.minimumFrameworkVersion
        } | Sort-Object Version -Descending | Select-Object -First 1
}

try {
    Import-Module (Join-Path $PSHOME 'Modules\Appx\Appx.psd1') -ErrorAction Stop
    $pin = Get-Content -LiteralPath $ManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($pin.schemaVersion -ne 1 -or $pin.architecture -cne 'x64' -or
        $pin.filename -cne 'WindowsAppRuntimeInstall-x64.exe' -or
        $pin.sha256 -notmatch '^[a-fA-F0-9]{64}$' -or $pin.bytes -le 0 -or
        $pin.frameworkName -cnotmatch '^Microsoft\.WindowsAppRuntime\.\d+\.\d+$' -or
        $pin.publisherId -cne '8wekyb3d8bbwe') {
        throw 'Invalid pinned Windows App Runtime identity.'
    }
    $framework = Find-WindowsAppRuntime $pin
    if ($framework) {
        Write-Host "[WindowsAppRuntime] ready $($framework.PackageFullName)"
        exit 0
    }
    Write-Host "[WindowsAppRuntime] missing $($pin.frameworkName) x64 >= $($pin.minimumFrameworkVersion)"
    if ($CheckOnly) { exit 10 }

    Assert-MicrosoftRuntimeInstaller $InstallerPath $pin
    Write-Host '[WindowsAppRuntime] Microsoft package hash and signature verified.'
    $process = Start-Process -FilePath $InstallerPath -ArgumentList '--quiet' -PassThru -WindowStyle Hidden
    if (-not $process.WaitForExit(300000)) { Write-Host '[WindowsAppRuntime] Microsoft installer is still running.'; exit 5 }
    Write-Host "[WindowsAppRuntime] installer exit=$($process.ExitCode)"
    if ($process.ExitCode -eq 3010) { exit 3010 }
    if ($process.ExitCode -ne 0) { exit 3 }
    $framework = Find-WindowsAppRuntime $pin
    if (!$framework) { Write-Host '[WindowsAppRuntime] no suitable framework after installation.'; exit 4 }
    Write-Host "[WindowsAppRuntime] ready $($framework.PackageFullName)"
    exit 0
} catch {
    Write-Host "[WindowsAppRuntime] $($_.Exception.Message)"
    exit 2
}
