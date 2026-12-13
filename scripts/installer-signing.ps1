#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
# No automatic certificate selection or private key export. Sign only when explicitly requested.
function Get-LYPDFSigningContext {
    param([string]$Thumbprint, [string]$TimestampServer)
    if (!$Thumbprint -and !$TimestampServer) { return }
    if ($Thumbprint -notmatch '^[a-fA-F0-9]{40}$' -or !$TimestampServer) {
        throw 'Supply both a current-user code-signing certificate thumbprint and an HTTPS timestamp server.'
    }
    $uri = [uri]$TimestampServer
    if (!$uri.IsAbsoluteUri -or $uri.Scheme -ne 'https' -or !$uri.Host -or $uri.UserInfo -or $uri.Fragment -or $uri.Query) {
        throw 'Use an HTTPS RFC 3161 timestamp URL without credentials, query or fragment.'
    }
    $cert = Get-Item -LiteralPath "Cert:\CurrentUser\My\$Thumbprint" -ErrorAction Stop
    if (!$cert.HasPrivateKey -or $cert.NotAfter -le (Get-Date) -or $cert.NotBefore -gt (Get-Date) -or
        '1.3.6.1.5.5.7.3.3' -notin @($cert.EnhancedKeyUsageList | ForEach-Object { $_.ObjectId })) {
        throw 'A currently valid code-signing certificate with an accessible private key is required.'
    }
    $kits = (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots' -Name KitsRoot10).KitsRoot10
    $sdk = Get-ChildItem -LiteralPath (Join-Path $kits 'bin') -Directory |
        Where-Object { $_.Name -match '^10\.\d+\.\d+\.\d+$' -and
            (Test-Path -LiteralPath (Join-Path $_.FullName 'x64/signtool.exe') -PathType Leaf) } |
        Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
    if (!$sdk) { throw 'The x64 SignTool from the Windows SDK is required.' }
    [pscustomobject]@{ Tool = Join-Path $sdk.FullName 'x64/signtool.exe'; Thumbprint = $cert.Thumbprint; Url = $uri.AbsoluteUri }
}

function Set-LYPDFInstallerSignature {
    param([Parameter(Mandatory)][string]$Path, $Signing)
    if (!$Signing) { return }
    & $Signing.Tool sign /sha1 $Signing.Thumbprint /fd SHA256 /tr $Signing.Url /td SHA256 $Path | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Signing or timestamping failed for $Path." }
    & $Signing.Tool verify /pa /all /tw $Path | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Verification failed for $Path." }
    $signature = Get-AuthenticodeSignature -LiteralPath $Path
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Thumbprint -ne $Signing.Thumbprint -or
        !$signature.TimeStamperCertificate) { throw "Signing identity or timestamp mismatch for $Path." }
}
