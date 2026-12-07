# Shared read-only Visual C++ v14 prerequisite checks. Keep ASCII for Windows PS 5.1.
Set-StrictMode -Version Latest
# A build launched from PowerShell 7/Git Bash may inherit its PSModulePath. Load
# the modules belonging to this process, never a different PowerShell edition.
Import-Module (Join-Path $PSHOME 'Modules\Microsoft.PowerShell.Utility\Microsoft.PowerShell.Utility.psd1') -ErrorAction Stop
Import-Module (Join-Path $PSHOME 'Modules\Microsoft.PowerShell.Security\Microsoft.PowerShell.Security.psd1') -ErrorAction Stop

function Read-VcManifest([string]$Path) {
    $pin = Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($pin.schemaVersion -ne 1 -or $pin.architecture -cne 'x64' -or
        $pin.filename -cne 'VC_redist.x64.exe' -or $pin.sha256 -notmatch '^[a-fA-F0-9]{64}$' -or $pin.bytes -le 0) {
        throw 'Invalid pinned Visual C++ redistributable identity.'
    }
    $null = [version]$pin.version
    $null = [version]$pin.requiredRuntimeVersion
    if ([version]$pin.version -lt [version]$pin.requiredRuntimeVersion) { throw 'Pinned package is older than the product runtime policy.' }
    if (@($pin.requiredFiles).Count -eq 0) { throw 'Required native runtime files were not specified.' }
    foreach ($name in $pin.requiredFiles) {
        if ($name -notmatch '^[a-zA-Z0-9_]+\.dll$') { throw 'Invalid native runtime filename.' }
    }
    if ($pin.publisherSubject -notmatch '(^|,\s*)O=Microsoft Corporation(,|$)') {
        throw 'Pinned signer must be Microsoft Corporation.'
    }
    $uri = [uri]$pin.downloadUrl
    if ($uri.Scheme -ne 'https' -or $uri.Host -notin @('download.microsoft.com', 'download.visualstudio.microsoft.com')) {
        throw 'Pinned download URL must use an official Microsoft HTTPS download host.'
    }
    return $pin
}

function Assert-MicrosoftRuntimeInstaller([string]$Path, $Pin) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw 'Pinned Microsoft runtime installer is missing.' }
    if ((Get-Item -LiteralPath $Path).Length -ne $Pin.bytes) { throw 'Pinned Microsoft runtime installer size mismatch.' }
    $actual = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
    if ($actual -ine $Pin.sha256) { throw 'Pinned Microsoft runtime installer SHA256 mismatch.' }
    $signature = Get-AuthenticodeSignature -LiteralPath $Path
    if ($signature.Status -ne 'Valid' -or $null -eq $signature.SignerCertificate -or
        $signature.SignerCertificate.Subject -cne $Pin.publisherSubject) {
        throw 'The runtime installer does not have the pinned valid Microsoft signature.'
    }
}

function Assert-VcPackage([string]$Path, $Pin) {
    Assert-MicrosoftRuntimeInstaller $Path $Pin
    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($Path)
    $actualVersion = [version]::new($info.FileMajorPart, $info.FileMinorPart, $info.FileBuildPart, $info.FilePrivatePart)
    if ($actualVersion -ne [version]$Pin.version) { throw 'Pinned VC redistributable file version mismatch.' }
}

function Get-VcRuntimeDecision([version]$Required, [version]$Installed, [hashtable]$Files) {
    if ($null -eq $Installed -or $Installed -lt $Required) { return 'install' }
    if ($Files.Count -eq 0) { return 'install' }
    foreach ($entry in $Files.GetEnumerator()) {
        if ($null -eq $entry.Value -or [version]$entry.Value -lt $Required) { return 'install' }
    }
    return 'ready'
}

function Get-VcRuntimeState($Pin) {
    if (-not [Environment]::Is64BitOperatingSystem -or -not [Environment]::Is64BitProcess) {
        throw 'The x64 prerequisite probe requires a 64-bit Windows process.'
    }
    $versions = @()
    foreach ($view in @([Microsoft.Win32.RegistryView]::Registry64, [Microsoft.Win32.RegistryView]::Registry32)) {
        $hive = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, $view)
        try {
            $key = $hive.OpenSubKey('SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64')
            if ($null -ne $key) {
                try {
                    if ($key.GetValue('Installed', 0) -eq 1) {
                        $text = [string]$key.GetValue('Version', '')
                        $parsed = $null
                        if ([version]::TryParse($text.TrimStart('v', 'V'), [ref]$parsed)) { $versions += $parsed }
                    }
                } finally { $key.Dispose() }
            }
        } finally { $hive.Dispose() }
    }
    $installed = $versions | Sort-Object -Descending | Select-Object -First 1
    $files = @{}
    foreach ($name in $Pin.requiredFiles) {
        $path = Join-Path ([Environment]::SystemDirectory) $name
        if (Test-Path -LiteralPath $path -PathType Leaf) {
            $v = [Diagnostics.FileVersionInfo]::GetVersionInfo($path)
            $files[$name] = [version]::new($v.FileMajorPart, $v.FileMinorPart, $v.FileBuildPart, $v.FilePrivatePart)
        } else { $files[$name] = $null }
    }
    $decision = Get-VcRuntimeDecision ([version]$Pin.requiredRuntimeVersion) $installed $files
    return [pscustomobject]@{ decision = $decision; installed = $installed; files = $files }
}

function Get-VcExitDecision([int]$ExitCode, [bool]$RuntimeReady) {
    if ($ExitCode -eq 3010) { return 'restart' }
    if ($ExitCode -eq 0 -and $RuntimeReady) { return 'ready' }
    # Some bootstrapper versions expose HRESULT_FROM_WIN32(ERROR_PRODUCT_VERSION).
    if (($ExitCode -eq 1638 -or $ExitCode -eq -2147023258) -and $RuntimeReady) { return 'ready' }
    return 'failed'
}
