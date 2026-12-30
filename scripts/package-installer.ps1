#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$SourceArchive,
    [string]$NuGetSource,
    [string]$PackagesDirectory,
    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9.-]*$')][string]$ReleaseLabel = 'P2',
    [string]$SigningThumbprint,
    [string]$TimestampServer,
    [string]$Compiler = 'D:\Program Files\Inno Setup 7\ISCC.exe'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'installer-signing.ps1')
$signing = Get-LYPDFSigningContext -Thumbprint $SigningThumbprint -TimestampServer $TimestampServer
$artifacts = Join-Path $root 'artifacts'
$candidate = (Resolve-Path -LiteralPath $CandidateDirectory).Path
$manifestPath = Join-Path $candidate 'artifact.json'
$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json -AsHashtable
& (Join-Path $PSScriptRoot 'verify-native-hashes.ps1') -NativeHashes $manifest.desktopNativeSha256 -LockSha256 $manifest.buildInputLockSha256
# The desktop search library belongs only to the reader. Keep the three-host
# native inventory separate and verify the two locked payloads and managed DLL.
$searchFiles = @()
$searchLicense = 'licenses/Unicode-LICENSE.txt'
if ($manifest.version -ceq '1.0.0-beta.12') {
    $searchLock = (Get-Content -LiteralPath (Join-Path $root 'build-inputs.lock.json') -Raw |
        ConvertFrom-Json -AsHashtable).search
    $searchFiles = @('LYPDF.Search.Native.dll', $searchLicense)
    if ($searchLock.abi -ne 7 -or $searchLock.payload -isnot [System.Collections.IDictionary] -or
        $manifest.searchSha256 -isnot [System.Collections.IDictionary] -or
        $searchLock.payload.Count -ne 2 -or $manifest.searchSha256.Count -ne 2 -or
        $searchLock.inputs['data/Unicode-LICENSE.txt'] -cne $searchLock.payload[$searchLicense]) {
        throw 'Missing or inconsistent desktop search inventory.'
    }
    foreach ($key in $searchFiles) {
        $expected = $searchLock.payload[$key]
        if ($expected -isnot [string] -or $expected -notmatch '\A[0-9A-F]{64}\z' -or
            $manifest.searchSha256[$key] -isnot [string] -or $manifest.searchSha256[$key] -cne $expected) {
            throw "Desktop search lock mismatch: $key"
        }
    }
    $managedSearch = $manifest.managedSha256['PdfViewer.Search.dll']
    if ($managedSearch -isnot [string] -or $managedSearch -notmatch '\A[0-9A-F]{64}\z') {
        throw 'Missing or invalid managed search identity.'
    }
    $searchFiles += 'PdfViewer.Search.dll'
}
$sharedOcrPack = 'OcrPacks/ppocrv6-shx-small.lyocr'
$expectedAssets = @(
    'Resources/Fonts/SarasaFixedSC.ttc', $sharedOcrPack, 'pdf.ico', 'Resources/StartPage/Pavilion.svg'
)
if (Test-Path -LiteralPath (Join-Path $candidate 'Resources/ProductIcons') -PathType Container) {
    $iconSources = Get-Content -LiteralPath (Join-Path $root 'Resources/IconLibrary/schemes/assets.json') -Raw | ConvertFrom-Json -AsHashtable
    $expectedAssets += @($iconSources.Keys | ForEach-Object { "Resources/ProductIcons/$_" })
}
if ($manifest.sourceBuilt -ne $true -or $manifest.hostSha256.Count -ne 12 -or
    $manifest.uiResourceSha256.Count -ne 13 -or $manifest.assetSha256.Count -ne $expectedAssets.Count -or
    @($expectedAssets | Where-Object { !$manifest.assetSha256.Contains($_) }).Count -ne 0) {
    throw 'The installer requires a source-built payload with complete host and independent asset records.'
}
$releaseRoot = Join-Path $artifacts 'release'
$expectedCandidate = [IO.Path]::GetFullPath((Join-Path $releaseRoot $manifest.directory))
if ($manifest.configuration -ne 'Release' -or $candidate -ne $expectedCandidate -or
    !$candidate.StartsWith($releaseRoot + '\', [StringComparison]::OrdinalIgnoreCase) -or
    (Get-Item -LiteralPath $candidate).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
    $manifest.executable -ne 'LYPDF.WinUI.exe') {
    throw 'Choose a frozen LYPDF Release payload.'
}
$proof = [IO.Path]::GetFullPath((Join-Path $artifacts $manifest.verification))
if (!$proof.StartsWith((Join-Path $artifacts "verification\$($manifest.buildId)") + '\',
    [StringComparison]::OrdinalIgnoreCase) -or !(Get-Content -LiteralPath $proof -Raw | ConvertFrom-Json).Passed) {
    throw 'The Release payload requires a passing rendering lifecycle verification.'
}
if (!(Test-Path -LiteralPath $Compiler -PathType Leaf)) { throw 'Inno Setup compiler not found.' }
$releaseLicense = Get-Content -LiteralPath (Join-Path $candidate 'licenses\release-license.json') -Raw | ConvertFrom-Json
$fileVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $candidate 'LYPDF.WinUI.dll')).FileVersion
$gplLicenseSha256 = '3972DC9744F6499F0F9B2DBF76696F2AE7AD8AF9B23DDE66D6AF86C9DFB36986'
if ($releaseLicense.version -ne $manifest.version -or $releaseLicense.fileVersion -ne $fileVersion -or
    $manifest.fileVersion -cne $fileVersion -or $manifest.releaseChannel -cne $releaseLicense.releaseChannel -or
    $manifest.gitTag -cne "v$($manifest.version)" -or
    $releaseLicense.sourceDistribution -ne $true -or
    $releaseLicense.edition -cne 'gpl-desktop' -or
    $releaseLicense.licenseId -cne 'GPL-3.0-only' -or $releaseLicense.spdx -cne 'GPL-3.0-only' -or
    $releaseLicense.agreementId -cne 'LYPDF-GPL-3.0-only-2026-12-06' -or
    $releaseLicense.licenseSha256 -ne $gplLicenseSha256 -or
    $releaseLicense.personalUseFree -ne $true -or $releaseLicense.organizationUseFree -ne $true -or
    $releaseLicense.commercialUseFree -ne $true -or $releaseLicense.organizationUseRequiresPaidLicense -ne $false -or
    $releaseLicense.commercialUseRequiresPaidLicense -ne $false) {
    throw 'The installer requires the GPLv3 desktop release policy and matching release version.'
}
if ($manifest.version -notmatch '^\d+\.\d+\.\d+(?:-[A-Za-z0-9]+(?:[.-][A-Za-z0-9]+)*)?$' -or
    $fileVersion -notmatch '^\d+\.\d+\.\d+\.\d+$') {
    throw 'Unrecognized installer version.'
}
$updateTag = & (Join-Path $PSScriptRoot 'get-update-tag.ps1') -Version $manifest.version -Channel $manifest.releaseChannel `
    -Stage $releaseLicense.stage -BuildNumber $manifest.updateBuildNumber
. (Join-Path $PSScriptRoot 'read-source-archive.ps1')
$correspondingSource = Read-LYPDFSourceArchive $SourceArchive $manifest.version
$installedSource = Get-Content -LiteralPath (Join-Path $candidate 'licenses/SOURCE-BUILD.json') -Raw | ConvertFrom-Json -AsHashtable
foreach ($key in $correspondingSource.Keys) {
    if ($manifest.correspondingSource[$key] -cne $correspondingSource[$key] -or $installedSource[$key] -cne $correspondingSource[$key]) {
        throw "The corresponding source differs from the frozen release record: $key"
    }
}

$installName = "LYPDF-$($manifest.version)-setup.exe"
$publishedDirectory = Join-Path $candidate 'installer'
if (Test-Path -LiteralPath (Join-Path $publishedDirectory $installName)) {
    throw "An installer named $installName is already published for $candidate."
}
$work = Join-Path $artifacts ("staging\installer-$($manifest.buildId)-" + [guid]::NewGuid().ToString('N').Substring(0,8))
$stage = Join-Path $work 'payload'
$licenseNotices = Join-Path $work 'license-notices'
$output = Join-Path $work 'delivery'
foreach ($folder in @($stage, $licenseNotices, $output)) { [void][IO.Directory]::CreateDirectory($folder) }

# The complete developer documentation stays with the corresponding source.
$readerDocs = @(
    'docs/mcp/LYPDF-MCP使用说明书.md', 'docs/mcp/使用说明.md', 'docs/mcp/常用智能体接入示例.md', 'docs/mcp/version.json', 'docs/mcp/CHANGELOG.md',
    'docs/legal/EULA.md', 'docs/legal/EULA.en.md', 'docs/legal/PROJECT-LICENSING.md',
    'docs/legal/SOURCE-AVAILABILITY.md', 'docs/legal/THIRD-PARTY-NOTICES.md',
    "docs/releases/$($manifest.version).md"
)
$skipped = [Collections.Generic.List[string]]::new()
$catalog = [ordered]@{}
$checkedBinaries = @{}
foreach ($item in Get-ChildItem -LiteralPath $candidate -File -Recurse -Force | Sort-Object FullName) {
    $rel = [IO.Path]::GetRelativePath($candidate, $item.FullName).Replace('\', '/')
    if ($rel -match '^(_qa|installer)/' -or
        ($rel -match '^docs/' -and $rel -notin $readerDocs) -or
        $item.Extension -in '.pdb','.lib' -or $item.Name -match '^unins\d+\.(exe|dat)$') {
        $skipped.Add($rel)
        continue
    }
    if ($rel -match '(^|/)(training|train|dataset|datasets|annotations-data|checkpoints|samples|test-data|ocr-source|labels|crops|training-data)/' -or
        ($item.Extension -eq '' -and $rel -notin @('LICENSE','COPYRIGHT','NOTICE')) -or
        $item.Extension -notin @('', '.dll','.svg','.txt','.json','.md','.xbf','.ico','.exe','.png','.ps1','.pri','.lyocr','.ttc','.xml') -or
        ($item.Extension -in '.png','.ico','.ttc' -and $rel -notin $expectedAssets -and $rel -ne 'app.ico') -or
        ($item.Extension -eq '.txt' -and $rel -notlike 'licenses/texts/*' -and $rel -ne 'licenses/NOTICE.txt' -and
            !($rel -ceq $searchLicense -and $rel -cin $searchFiles))) {
        throw 'Unreviewed distribution file. Keep OCR training data and test inputs outside the payload.'
    }
    if ($item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
        $item.Name -eq 'pdfium.dll' -or
        ($item.Extension -ieq '.lyocr' -and $rel -cne $sharedOcrPack) -or
        $rel -ieq 'Automation/worker/Resources/Ocr/trusted-models.json') {
        throw "Unexpected distribution file: $rel"
    }
    $hash = (Get-FileHash -LiteralPath $item.FullName).Hash
    if ($searchFiles.Count -and $item.Name -in 'PdfViewer.Search.dll','LYPDF.Search.Native.dll','Unicode-LICENSE.txt' -and
        $rel -cnotin $searchFiles) { throw "Unexpected search component path: $rel" }
    if ($manifest.managedSha256.Contains($item.Name)) {
        if ($hash -ne $manifest.managedSha256[$item.Name]) { throw "Managed identity mismatch: $rel" }
        $checkedBinaries[$item.Name] = 1
    }
    if ($manifest.desktopNativeSha256.Contains($item.Name)) {
        if ($hash -ne $manifest.desktopNativeSha256[$item.Name]) { throw "Native identity mismatch: $rel" }
        $checkedBinaries[$item.Name] = 1 + [int]$checkedBinaries[$item.Name]
    }
    $destination = Join-Path $stage $rel
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $destination))
    [IO.File]::Copy($item.FullName, $destination)
    if ((Get-FileHash -LiteralPath $destination).Hash -ne $hash) { throw "Copy identity mismatch: $rel" }
    $catalog[$rel] = $hash
}
foreach ($key in $searchFiles) {
    $expected = if ($key -ceq 'PdfViewer.Search.dll') { $managedSearch } else { $manifest.searchSha256[$key] }
    if ($key -cnotin $catalog.Keys -or $catalog[$key] -ne $expected) {
        throw "Missing or changed search component: $key"
    }
}
foreach ($library in $manifest.managedSha256.Keys) {
    if (!$checkedBinaries.ContainsKey($library)) { throw "Missing managed program component: $library" }
}
foreach ($library in $manifest.desktopNativeSha256.Keys) {
    if ($checkedBinaries[$library] -ne 3) { throw "Missing native library in one of the three hosts: $library" }
}
foreach ($group in @($manifest.hostSha256, $manifest.uiResourceSha256, $manifest.assetSha256)) {
    foreach ($entry in $group.GetEnumerator()) {
        if (!$catalog.Contains($entry.Key) -or $catalog[$entry.Key] -ne $entry.Value) {
            throw "Source-built payload identity mismatch: $($entry.Key)"
        }
    }
}
$required = @('LYPDF.WinUI.exe', 'Automation/LYPDF.Mcp.exe', 'Automation/worker/LYPDF.Automation.Worker.exe',
    'Automation/cad-worker/LYPDF.Cad.Worker.exe', 'LICENSE', 'COPYRIGHT', 'NOTICE', 'app.ico',
    'Microsoft.WinUI.dll', 'Microsoft.WindowsAppRuntime.Bootstrap.dll', 'Microsoft.WindowsAppRuntime.Bootstrap.Net.dll',
    'licenses/THIRD-PARTY-NOTICES.md', $sharedOcrPack, 'Resources/Ocr/trusted-models.json',
    'licenses/INSTALL-GPL.md', 'licenses/INSTALL-GPL.en.md', 'licenses/EULA.md', 'licenses/EULA.en.md',
    'licenses/SOURCE-AVAILABILITY.md', 'licenses/SOURCE-BUILD.json',
    'licenses/PRIVACY-NOTICE.md', 'licenses/license-manifest.json', 'licenses/texts/WindowsAppSDK-NOTICE.txt',
    'Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.Core.Projection.dll', 'WebView2Loader.dll')
foreach ($file in ($required + $readerDocs + @('licenses/OCR-MODEL-NOTICE.md'))) {
    if (!$catalog.Contains($file)) { throw "Missing required distribution file: $file" }
}
$runtimeCheck = @{ CandidateDirectory = $stage }
if ($PackagesDirectory) { $runtimeCheck.PackagesDirectory = $PackagesDirectory }
$baseline = & (Join-Path $PSScriptRoot 'test-runtime-baseline.ps1') @runtimeCheck
if (($baseline | ConvertTo-Json -Compress) -cne ($manifest.runtimeBaseline | ConvertTo-Json -Compress)) {
    throw 'The runtime check no longer matches the frozen build.'
}
$runtimePins = [ordered]@{}
foreach ($entry in @(@{ id = 'vc'; file = 'vcredist-manifest.json'; exe = 'VC_redist.x64.exe' },
                   @{ id = 'appRuntime'; file = 'windows-app-runtime-manifest.json'; exe = 'WindowsAppRuntimeInstall-x64.exe' })) {
    $pin = Get-Content -LiteralPath (Join-Path $stage "redist/$($entry.file)") -Raw | ConvertFrom-Json
    $uri = [uri]$pin.downloadUrl
    if ($pin.architecture -cne 'x64' -or $pin.filename -cne $entry.exe -or $pin.sha256 -notmatch '^[a-fA-F0-9]{64}$' -or
        $uri.Scheme -ne 'https' -or $uri.Host -notin @('download.microsoft.com','download.visualstudio.microsoft.com') -or
        $uri.UserInfo -or $uri.Query -or $uri.Fragment -or $uri.AbsoluteUri -match '["''\s]') {
        throw "Invalid pinned Microsoft download: $($entry.file)"
    }
    if (@($catalog.Keys | Where-Object { (Split-Path -Leaf $_) -ieq $entry.exe }).Count -ne 0) {
        throw "Online prerequisite installer must not be in the payload: $($entry.exe)"
    }
    $runtimePins[$entry.id] = $pin
}

# Retire only known app-local SDK output on an in-place upgrade. Unknown files are left to the old uninstaller.
$legacy = Get-Content -LiteralPath (Join-Path $stage 'redist/retired-framework-files.json') -Raw | ConvertFrom-Json -AsHashtable
$deleteInclude = Join-Path $work 'retired-framework-delete.iss'
$checkInclude = Join-Path $work 'retired-framework-check.iss'
$cleanup = [Collections.Generic.List[string]]::new()
$preflight = [Collections.Generic.List[string]]::new()
$preflight.Add('function HasUnrecognizedOldFramework(): Boolean;')
$preflight.Add('begin')
$preflight.Add('  Result := True;')
foreach ($entry in $legacy.sha256.GetEnumerator()) {
    $name = $entry.Key
    $hash = $entry.Value
    if ($name -cnotmatch '^[A-Za-z0-9_.-]+$' -or $hash -notmatch '^[a-fA-F0-9]{64}$' -or $catalog.Contains($name)) {
        throw "Invalid retired app-local runtime entry or unexpected bundled file: $name"
    }
    $cleanup.Add(('Type: files; Name: "{{app}}\{0}"; Check: IsRetiredBundledFile(''{0}'', ''{1}'', '''')' -f $name,$hash))
    $preflight.Add(('  if FileExists(ExpandConstant(''{{app}}\{0}'')) and not IsRetiredBundledFile(''{0}'', ''{1}'', '''') then' -f $name,$hash))
    $preflight.Add(('  begin Log(''Unrecognized retired app-local runtime file: {0}''); Exit; end;' -f $name))
}
$preflight.Add('  Result := False;')
$preflight.Add('end;')
$cleanup | Set-Content -LiteralPath $deleteInclude -Encoding utf8
$preflight | Set-Content -LiteralPath $checkInclude -Encoding utf8
$legal = Join-Path $stage 'licenses'
$licenseManifest = Get-Content -LiteralPath (Join-Path $legal 'license-manifest.json') -Raw | ConvertFrom-Json
$packageInventory = Get-Content -LiteralPath (Join-Path $legal 'package-inventory.json') -Raw | ConvertFrom-Json
$originals = @('WebView2-SDK-LICENSE.txt', 'WebView2-SDK-NOTICE.txt',
    'Microsoft-Visual-Cpp-V14-2026-REDIST-LICENSE.txt', 'WindowsAppSDK.txt')
foreach ($name in $originals) {
    $key = "licenses/texts/$name"
    $expected = ($licenseManifest.files | Where-Object file -eq $name).sha256
    if (!$expected) { $expected = ($packageInventory.LicenseTexts | Where-Object File -eq "licenses/$name").Sha256 }
    if (!$catalog.Contains($key) -or !$expected -or $catalog[$key] -ne $expected) {
        throw "Missing or mismatched platform license text: $key"
    }
}
if ($catalog['LICENSE'] -ne $gplLicenseSha256) {
    throw 'The payload LICENSE must be the unchanged GNU GPLv3 text.'
}
foreach ($name in @('licenses/INSTALL-PROPRIETARY.md', 'licenses/INSTALL-PROPRIETARY.en.md',
                    'licenses/INSTALL-APACHE.md', 'licenses/INSTALL-APACHE.en.md')) {
    if ($catalog.Contains($name)) { throw "Superseded installation terms in the GPLv3 payload: $name" }
}
if (!$catalog.Contains('licenses/NOTICE.txt') -or $catalog['NOTICE'] -ne $catalog['licenses/NOTICE.txt']) {
    throw 'The payload NOTICE must match the current attribution notice.'
}
foreach ($name in @('licenses/INSTALL-GPL.md', 'licenses/INSTALL-GPL.en.md', 'licenses/EULA.md', 'licenses/EULA.en.md')) {
    $file = Join-Path $stage $name
    if (![IO.File]::ReadAllText($file).Contains($releaseLicense.agreementId, [StringComparison]::Ordinal)) {
        throw "License notice identifier differs in $name"
    }
}

function ConvertTo-LicenseRtfText([string]$Text) {
    [regex]::Replace($Text, '[\\{}\t\u0080-\uFFFF]', {
        param($match)
        $value = [int][char]$match.Value
        switch ($value) {
            9 { '\tab ' }
            { $_ -in 92, 123, 125 } { '\' + $match.Value }
            default {
                if ($value -ge 32768) { $value -= 65536 }
                '\u' + $value + '?'
            }
        }
    })
}

function Write-LicenseParagraphs($Buffer, [string]$Text, [switch]$Markdown) {
    foreach ($line in ($Text -split '\r?\n')) {
        if ($Markdown -and $line -match '^(#{1,2}) (.+)$') {
            $size = if ($Matches[1].Length -eq 1) { 29 } else { 24 }
            [void]$Buffer.AppendLine(('\b\fs' + $size + ' ' + (ConvertTo-LicenseRtfText $Matches[2]) + '\b0\fs21\par'))
        } else {
            $segments = @(if ($Markdown) { $line.Replace([string][char]96, '') -split '\*\*' } else { $line })
            for ($i = 0; $i -lt $segments.Count; $i++) {
                if ($i % 2 -eq 1) { [void]$Buffer.Append('\b ') }
                [void]$Buffer.Append((ConvertTo-LicenseRtfText $segments[$i]))
                if ($i % 2 -eq 1) { [void]$Buffer.Append('\b0 ') }
            }
            [void]$Buffer.AppendLine('\par')
        }
    }
}

$licenseNoticeFiles = [ordered]@{}
$licensePath = Join-Path $stage 'LICENSE'
$gplLicense = [IO.File]::ReadAllText($licensePath)
Copy-Item -LiteralPath $licensePath -Destination (Join-Path $licenseNotices 'LYPDF-GPL-3.0.txt')
foreach ($locale in @(
    @{ Tag='zh'; Font='Microsoft YaHei UI'; Notice='INSTALL-GPL.md' },
    @{ Tag='en'; Font='Segoe UI'; Notice='INSTALL-GPL.en.md' })) {
    $rtf = [Text.StringBuilder]::new()
    [void]$rtf.AppendLine(("{\rtf1\ansi\deff0\uc1{\fonttbl{\f0 " + $locale.Font + ";}}\f0\fs21"))
    Write-LicenseParagraphs $rtf ([IO.File]::ReadAllText((Join-Path $legal $locale.Notice))) -Markdown
    [void]$rtf.AppendLine('\par')
    Write-LicenseParagraphs $rtf $gplLicense
    [void]$rtf.Append('}')
    $name = "notice.$($locale.Tag).rtf"
    $path = Join-Path $licenseNotices $name
    [IO.File]::WriteAllText($path, $rtf.ToString(), [Text.Encoding]::ASCII)
    $licenseNoticeFiles[$name] = (Get-FileHash -LiteralPath $path).Hash
}

# Use the same .NET runtime patch as the frozen reader.
$runtimeConfig = Get-Content -LiteralPath (Join-Path $stage 'LYPDF.WinUI.runtimeconfig.json') -Raw | ConvertFrom-Json
$runtimeVersion = ($runtimeConfig.runtimeOptions.includedFrameworks | Where-Object Name -eq 'Microsoft.NETCore.App').version
if ($runtimeVersion -notmatch '^10\.0\.\d+$') {
    throw 'The frozen reader must declare its bundled .NET 10 runtime patch.'
}
$probeSource = Join-Path $root 'installer\startup-probe'
$probeBuild = Join-Path $work 'startup-probe-build'
$startupProbe = Join-Path $work 'startup-probe'
$probeArgs = @('publish', (Join-Path $probeSource 'LYPDF.StartupProbe.csproj'), '-c', 'Release', '-o', $probeBuild,
    "-p:RuntimeFrameworkVersion=$runtimeVersion", '-p:RestoreLockedMode=true', '--ignore-failed-sources')
if ($NuGetSource) { $probeArgs += @('--source', (Resolve-Path -LiteralPath $NuGetSource).Path) }
if ($PackagesDirectory) { $probeArgs += @('--packages', (Resolve-Path -LiteralPath $PackagesDirectory).Path) }
& dotnet @probeArgs
if ($LASTEXITCODE -ne 0) { throw 'Startup probe build failed.' }
[void][IO.Directory]::CreateDirectory($startupProbe)
foreach ($name in @('LYPDF.StartupProbe.exe', 'LYPDF.StartupProbe.dll', 'LYPDF.StartupProbe.runtimeconfig.json')) {
    Copy-Item -LiteralPath (Join-Path $probeBuild $name) -Destination $startupProbe
}
Copy-Item -LiteralPath (Join-Path $probeSource 'check-lypdf-startup.ps1') -Destination $startupProbe
$runtimeFiles = @('coreclr.dll', 'clrjit.dll', 'hostfxr.dll', 'hostpolicy.dll', 'System.Private.CoreLib.dll', 'System.Runtime.dll')

# Keep the apphost in app mode, but only declare files included in the temporary probe.
$deps = Get-Content -LiteralPath (Join-Path $probeBuild 'LYPDF.StartupProbe.deps.json') -Raw | ConvertFrom-Json -AsHashtable
$runtimePack = $deps.targets[$deps.runtimeTarget.name]["runtimepack.Microsoft.NETCore.App.Runtime.win-x64/$runtimeVersion"]
if (!$runtimePack.runtime -or !$runtimePack.native) { throw 'Startup probe runtime pack was not found in its manifest.' }
foreach ($assets in @($runtimePack.runtime, $runtimePack.native)) {
    foreach ($name in @($assets.Keys)) {
        if ($name -notin $runtimeFiles) { $assets.Remove($name) }
    }
}
$deps | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $startupProbe 'LYPDF.StartupProbe.deps.json') -Encoding utf8

foreach ($name in $runtimeFiles) {
    $runtime = Join-Path $stage $name
    if ((Get-FileHash -LiteralPath $runtime).Hash -ne (Get-FileHash -LiteralPath (Join-Path $probeBuild $name)).Hash) {
        throw "Startup probe runtime identity differs: $name"
    }
}

$log = Join-Path $work 'inno-build.log'
$sourceScript = Join-Path $root 'installer\LYPDF.iss'
$bootstrapBuild = Join-Path $root 'installer\bootstrap\build.ps1'
$bootstrapDirectory = Join-Path $work 'bootstrap'
$readerLauncher = & $bootstrapBuild -BuildDirectory $bootstrapDirectory `
    -OutputFile (Join-Path $bootstrapDirectory 'LYPDF.LaunchReader.exe') -ReaderLauncher
$launcher = Join-Path $bootstrapDirectory 'LYPDF.LaunchReader.exe'
Set-LYPDFInstallerSignature -Path $launcher -Signing $signing
$innoOutput = Join-Path $work 'inno'
[void][IO.Directory]::CreateDirectory($innoOutput)
$payloadStorage = & (Join-Path $PSScriptRoot 'new-inno-payload-entries.ps1') -PayloadDirectory $stage -Catalog $catalog -OutputDirectory $work
$compile = @('/Qp', "/O$innoOutput", "/DPayloadDir=$stage", "/DLicenseNoticeDir=$licenseNotices", "/DStartupProbeDir=$startupProbe",
    "/DReaderLauncherDir=$bootstrapDirectory",
    "/DVcDownloadUrl=$($runtimePins.vc.downloadUrl)", "/DVcSha256=$($runtimePins.vc.sha256)",
    "/DAppRuntimeDownloadUrl=$($runtimePins.appRuntime.downloadUrl)", "/DAppRuntimeSha256=$($runtimePins.appRuntime.sha256)",
    "/DRetiredFrameworkDelete=$deleteInclude", "/DRetiredFrameworkCheck=$checkInclude",
    "/DAppVersion=$($manifest.version)", "/DFileVersion=$fileVersion", "/DReleaseLabel=$ReleaseLabel",
    "/DReleaseChannel=$($manifest.releaseChannel)",
    "/DLicenseNoticeId=$($releaseLicense.agreementId)")
if ($payloadStorage.mode -eq 'inno-same-source') {
    $compile += "/DPayloadFileList=$(Join-Path $work 'payload-files.iss')"
}
$compile += $sourceScript
Set-Content -LiteralPath $log -Value "Build $($manifest.buildId) with $Compiler" -Encoding utf8
Add-Content -LiteralPath $log -Value ($payloadStorage | ConvertTo-Json -Compress) -Encoding utf8
& $Compiler @compile 2>&1 | Tee-Object -FilePath $log -Append | Write-Host
if ($LASTEXITCODE -ne 0) { throw "Installer compilation failed. See $log." }
$innerInstaller = Get-Item -LiteralPath (Join-Path $innoOutput $installName)
Set-LYPDFInstallerSignature -Path $innerInstaller.FullName -Signing $signing
$innerInstaller.Refresh()
$bootstrap = & $bootstrapBuild -BuildDirectory $bootstrapDirectory -OutputFile (Join-Path $output $installName) `
    -InnerInstaller $innerInstaller.FullName -Icon (Join-Path $stage 'app.ico') -FileVersion $fileVersion -ProductVersion $manifest.version
$installer = Get-Item -LiteralPath (Join-Path $output $installName)
Set-LYPDFInstallerSignature -Path $installer.FullName -Signing $signing
$installer.Refresh()
$record = [ordered]@{
    version = $manifest.version
    fileVersion = $fileVersion
    releaseChannel = $manifest.releaseChannel
    gitTag = $manifest.gitTag
    releaseLabel = $ReleaseLabel
    buildId = $manifest.buildId
    updateBuildNumber = $manifest.updateBuildNumber
    payloadFiles = $catalog.Count
    payloadStorage = $payloadStorage
    edition = $releaseLicense.edition
    licenseId = $releaseLicense.licenseId
    licenseNoticeId = $releaseLicense.agreementId
    licenseSha256 = $gplLicenseSha256
    licenseNoticeSha256 = $licenseNoticeFiles
    correspondingSource = $correspondingSource
    releaseManifestSha256 = (Get-FileHash -LiteralPath $manifestPath).Hash
    releaseProofSha256 = (Get-FileHash -LiteralPath $proof).Hash
    prerequisites = $runtimePins
    runtimeBaseline = $baseline
    bootstrap = [ordered]@{
        msvc = $bootstrap.msvc
        windowsSdk = $bootstrap.windowsSdk
        runtime = $bootstrap.runtime
        innerInstallerSha256 = (Get-FileHash -LiteralPath $innerInstaller.FullName).Hash
        innerInstallerBytes = $innerInstaller.Length
        readerLauncherSha256 = (Get-FileHash -LiteralPath $launcher).Hash
        readerLauncherRuntime = $readerLauncher.runtime
    }
    installer = $installer.Name
    installerBytes = $installer.Length
    installerSha256 = (Get-FileHash -LiteralPath $installer.FullName).Hash
    installerSigning = [ordered]@{
        requested = [bool]$signing
        thumbprint = if ($signing) { $signing.Thumbprint } else { $null }
        timestampServer = if ($signing) { $signing.Url } else { $null }
        readerLauncher = (Get-AuthenticodeSignature -LiteralPath $launcher).Status.ToString()
        innerInstaller = (Get-AuthenticodeSignature -LiteralPath $innerInstaller.FullName).Status.ToString()
    }
    authenticode = (Get-AuthenticodeSignature -LiteralPath $installer.FullName).Status.ToString()
}
$record['updateTag'] = $updateTag
$record | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $output 'installer-build.json') -Encoding utf8
Copy-Item -LiteralPath $SourceArchive -Destination (Join-Path $output $correspondingSource.file)
[ordered]@{ sha256 = $catalog; excluded = @($skipped) } | ConvertTo-Json -Depth 5 |
    Set-Content -LiteralPath (Join-Path $work 'payload-sha256.json') -Encoding utf8
"INSTALLER_STAGE=$work"
"INSTALLER_PATH=$($installer.FullName)"
