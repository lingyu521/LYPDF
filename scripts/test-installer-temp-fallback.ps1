#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Setup,
    [Parameter(Mandatory)][string]$EvidenceDirectory
)

$ErrorActionPreference = 'Stop'
$package = (Resolve-Path -LiteralPath $Setup).Path
$evidence = [IO.Path]::GetFullPath($EvidenceDirectory)
if (Test-Path -LiteralPath $evidence) { throw 'Choose a new evidence directory.' }
$registration = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{811F588A-1E61-54F1-B361-DBE3D81ED4FF}_is1'
if (Test-Path -LiteralPath $registration) { throw 'The current-user test scope is occupied.' }
if (Get-Process LYPDF.WinUI -ErrorAction SilentlyContinue | Where-Object { !$_.HasExited }) {
    throw 'A LYPDF viewer is open.'
}

$blocked = Join-Path $evidence '临时目录 禁止写入'
$installed = Join-Path $evidence '隔离安装'
[void][IO.Directory]::CreateDirectory($blocked)
$originalAcl = Get-Acl -LiteralPath $blocked
$lockedAcl = Get-Acl -LiteralPath $blocked
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User
$deny = [Security.AccessControl.FileSystemAccessRule]::new($sid, 'CreateDirectories, CreateFiles',
    'None', 'None', 'Deny')
$lockedAcl.AddAccessRule($deny)
$setupLog = Join-Path $evidence 'setup.log'
$proofPath = Join-Path $evidence 'temp-fallback.json'
$os = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
$proof = [ordered]@{
    Passed = $false
    InstallerSha256 = (Get-FileHash -LiteralPath $package).Hash
    Windows = "$($os.DisplayVersion) $($os.CurrentBuild).$($os.UBR)"
    Scope = 'CurrentUser'
    ConfiguredTemp = $blocked
    ActualTemp = $null
    BaselineCreateDirectoryError = $null
    InstallExitCode = $null
    UninstallExitCode = $null
}
$setupStopped = $true
$checksPassed = $false
try {
    Set-Acl -LiteralPath $blocked -AclObject $lockedAcl
    try {
        [void][IO.Directory]::CreateDirectory((Join-Path $blocked 'create-must-fail'))
        throw 'The test directory still allows writes.'
    } catch {
        $failure = $_.Exception.GetBaseException()
        if ($failure.HResult -ne -2147024891) { throw }
        $proof.BaselineCreateDirectoryError = 5
    }
    $argsList = @('/CURRENTUSER','/SP-','/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/NOICONS',
        '/LANG=chinese','/MERGETASKS=!assoc,!desktopicon', ('/DIR="{0}"' -f $installed), ('/LOG="{0}"' -f $setupLog))
    $process = Start-Process -FilePath $package -ArgumentList $argsList -Environment @{ TEMP=$blocked; TMP=$blocked } -WindowStyle Hidden -PassThru
    $setupStopped = $false
    try {
        $setupStopped = $process.WaitForExit(120000)
        if (!$setupStopped) { throw "Test setup is still running as process $($process.Id)." }
        $proof.InstallExitCode = $process.ExitCode
    } finally {
        $process.Dispose()
    }
    if ($proof.InstallExitCode -ne 0) { throw 'The installer did not recover from the unwritable temporary directory.' }
    $created = Select-String -LiteralPath $setupLog -Pattern 'Created (?:protected )?temporary directory:\s+(.+LYPDF-Setup-[0-9a-f]{24}\\is-.+\.tmp)' |
        Select-Object -First 1
    if (!$created) { throw 'Setup did not log a temporary directory created under the bootstrap stage.' }
    $proof.ActualTemp = $created.Matches[0].Groups[1].Value
    $stage = Split-Path -Parent $proof.ActualTemp
    if ($proof.ActualTemp.StartsWith($blocked + '\', [StringComparison]::OrdinalIgnoreCase) -or
        (Test-Path -LiteralPath $stage) -or
        !(Test-Path -LiteralPath (Join-Path $installed 'LYPDF.WinUI.exe') -PathType Leaf)) {
        throw 'Wrong fallback path, leftover stage, or no installed viewer.'
    }
    $checksPassed = $true
} catch {
    $proof.Error = $_.Exception.Message
} finally {
    try {
        Set-Acl -LiteralPath $blocked -AclObject $originalAcl
        if ($setupStopped -and (Test-Path -LiteralPath $registration)) {
            $registered = (Get-ItemProperty -LiteralPath $registration -Name InstallLocation).InstallLocation.TrimEnd('\')
            $uninstaller = Join-Path $installed 'unins000.exe'
            if ($registered -ine $installed -or !(Test-Path -LiteralPath $uninstaller -PathType Leaf)) {
                throw 'The test registration does not match the isolated install directory.'
            }
            $uninstallArgs = @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART', ('/LOG="{0}"' -f (Join-Path $evidence 'uninstall.log')))
            $uninstall = Start-Process -FilePath $uninstaller -ArgumentList $uninstallArgs -WindowStyle Hidden -PassThru
            try {
                if ($uninstall.WaitForExit(90000)) { $proof.UninstallExitCode = $uninstall.ExitCode }
            } finally {
                $uninstall.Dispose()
            }
        }
    } catch {
        $proof.CleanupError = $_.Exception.Message
    }
    $proof.Passed = $checksPassed -and $proof.UninstallExitCode -eq 0 -and !(Test-Path -LiteralPath $registration)
    $proof | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $proofPath -Encoding utf8
}
if (!$proof.Passed) { throw "Temporary directory verification failed. See $proofPath." }
Write-Output $proofPath
