#Requires -Version 7.0
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',
    [string]$PdfiumBuildDirectory,
    [string]$DependencyDirectory,
    [string]$NuGetSource,
    [string]$PackagesDirectory,
    [switch]$VerifyRenderLifecycle,
    [switch]$StageOnly,
    [switch]$SharedDesktopRuntime,
    [string]$StartupTrialDirectory,
    [string]$ZoomVerification,
    [string]$ReproducibilityProof,
    [string]$SourceArchive,
    [string]$TestDrawingsDirectory = $env:LYPDF_TEST_DRAWINGS
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if ($StartupTrialDirectory -and (!$SharedDesktopRuntime -or !$StageOnly -or $PdfiumBuildDirectory)) {
    throw 'The startup trial requires -SharedDesktopRuntime -StageOnly and its own isolated engine.'
}

if ($SharedDesktopRuntime -and (!$StageOnly -or $SourceArchive -or $ReproducibilityProof -or $ZoomVerification)) {
    throw 'The shared desktop runtime is for local -StageOnly measurements. Release inputs require the self-contained hosts.'
}

if ($VerifyRenderLifecycle -and ([string]::IsNullOrWhiteSpace($TestDrawingsDirectory) -or
    !(Test-Path -LiteralPath $TestDrawingsDirectory -PathType Container))) {
    throw 'Pass -TestDrawingsDirectory or set LYPDF_TEST_DRAWINGS to a valid fixture directory when verifying rendering.'
}

# Robocopy returns nonzero success codes which are checked below.
$PSNativeCommandUseErrorActionPreference = $false

$root = Split-Path -Parent $PSScriptRoot
if (!$DependencyDirectory) { $DependencyDirectory = Join-Path $root 'artifacts/source-inputs' }
$artifacts = Join-Path $root 'artifacts'
$buildRoot = Join-Path $artifacts 'build'
$runtimeArgs = @()
if ($SharedDesktopRuntime) {
    # Keep the locked restore, intermediate files and compiled XAML separate from release builds.
    $buildRoot = Join-Path $artifacts 'build-shared-desktop'
    $runtimeArgs = @('-p:LYPdfSharedDesktop=true', "-p:ArtifactsPath=$buildRoot")
}
$channel = $Configuration.ToLowerInvariant()
$channelRoot = Join-Path $artifacts $channel
$buildId = '{0}-{1}' -f (Get-Date -Format 'yyyyMMdd-HHmmss-fff'), ([Guid]::NewGuid().ToString('N').Substring(0, 8))
$staging = Join-Path (Join-Path $artifacts 'staging') "$channel-$buildId"
$logFolder = Join-Path (Join-Path $artifacts 'logs') $channel
$log = Join-Path $logFolder "$buildId.log"
$inputProof = & (Join-Path $PSScriptRoot 'verify-build-inputs.ps1') -SkipActiveNative:([bool]$PdfiumBuildDirectory)
$gplLicenseSha256 = '3972DC9744F6499F0F9B2DBF76696F2AE7AD8AF9B23DDE66D6AF86C9DFB36986'
$releasePolicy = Get-Content -LiteralPath (Join-Path $root 'licenses/release-policy.json') -Raw | ConvertFrom-Json -AsHashtable
$releaseLicense = Get-Content -LiteralPath (Join-Path $root 'licenses/release-license.json') -Raw | ConvertFrom-Json -AsHashtable
foreach ($key in @('effectiveFromVersion', 'edition', 'licenseId', 'spdx', 'licenseSha256', 'agreementId', 'sourceDistribution',
    'personalUseFree', 'organizationUseFree', 'commercialUseFree', 'organizationUseRequiresPaidLicense', 'commercialUseRequiresPaidLicense')) {
    if (!$releasePolicy.Contains($key) -or !$releaseLicense.Contains($key) -or $releasePolicy[$key] -cne $releaseLicense[$key]) {
        throw "Release policy and versioned license disagree: $key"
    }
}
if ($releaseLicense['edition'] -cne 'gpl-desktop' -or $releaseLicense['spdx'] -cne 'GPL-3.0-only' -or
    $releaseLicense['licenseId'] -cne 'GPL-3.0-only' -or $releaseLicense['licenseSha256'] -ne $gplLicenseSha256 -or
    $releaseLicense['sourceDistribution'] -ne $true -or $releaseLicense['personalUseFree'] -ne $true -or
    $releaseLicense['organizationUseFree'] -ne $true -or $releaseLicense['commercialUseFree'] -ne $true -or
    $releaseLicense['organizationUseRequiresPaidLicense'] -ne $false -or $releaseLicense['commercialUseRequiresPaidLicense'] -ne $false -or
    (Get-FileHash -LiteralPath (Join-Path $root 'LICENSE')).Hash -ne $gplLicenseSha256) {
    throw 'The desktop release requires the original GNU GPLv3 and free personal, organizational and commercial use.'
}

$correspondingSource = $null
if ($SourceArchive) {
    . (Join-Path $PSScriptRoot 'read-source-archive.ps1')
    $correspondingSource = Read-LYPDFSourceArchive $SourceArchive $releaseLicense.version $root
}

function Copy-PayloadTree($Source, $Destination, [string[]]$ExcludedFiles = @(), [string[]]$ExcludedDirectories = @()) {
    $arguments = @($Source, $Destination, '/E', '/XJ', '/COPY:DAT', '/R:1', '/W:1', '/IS', '/IT',
        '/NFL', '/NDL', '/NJH', '/NJS', '/NP', '/XF', 'unins*.exe', 'unins*.dat') + $ExcludedFiles
    if ($ExcludedDirectories.Count) { $arguments += @('/XD') + $ExcludedDirectories }
    & robocopy.exe @arguments
    if ($LASTEXITCODE -ge 8) { throw "Robocopy failed ($LASTEXITCODE) while staging $Source." }
}

function Copy-CheckedFile($Source, $Destination, $ExpectedHash) {
    Copy-Item -LiteralPath $Source -Destination $Destination -Force
    if ((Get-FileHash -LiteralPath $Destination).Hash -ne $ExpectedHash) {
        throw "Staged file differs from its input: $Destination"
    }
}

$nativeFolders = @('.', 'Automation\worker', 'Automation\cad-worker')
$nativeRoot = $null
$nativeSource = $null
if ($PdfiumBuildDirectory) {
    $nativeRoot = (Resolve-Path -LiteralPath $PdfiumBuildDirectory).Path
    $nativeSource = 'custom'
} elseif (Test-Path -LiteralPath (Join-Path $root 'native\active-runtime.json')) {
    $selection = Get-Content -LiteralPath (Join-Path $root 'native\active-runtime.json') -Raw -Encoding utf8 | ConvertFrom-Json
    $nativeBase = (Resolve-Path -LiteralPath (Join-Path $root 'native')).Path
    $candidate = [IO.Path]::GetFullPath((Join-Path $nativeBase $selection.directory))
    if (!$candidate.StartsWith($nativeBase + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'The active native runtime must remain inside the native directory.'
    }
    $nativeRoot = (Resolve-Path -LiteralPath $candidate).Path
    if ((Get-FileHash -LiteralPath (Join-Path $nativeRoot 'LYpdfium.dll')).Hash -ne $selection.sha256) {
        throw 'The selected LYpdfium runtime does not match its recorded SHA-256.'
    }
    $nativeSource = 'LYpdfium/' + $selection.version
}
$nativeEngine = if (Test-Path -LiteralPath (Join-Path $nativeRoot 'LYpdfium.dll')) { 'LYpdfium.dll' } else { 'pdfium.dll' }
$nativeNames = @($nativeEngine, 'skia.dll', 'icuuc.dll', 'libc++.dll',
    'third_party_abseil-cpp_absl.dll', 'third_party_harfbuzz.dll',
    'third_party_libpng.dll', 'third_party_zlib.dll')
$nativeHashes = [ordered]@{}
foreach ($name in $nativeNames) {
    $inputPath = Join-Path $nativeRoot $name
    if (!(Test-Path -LiteralPath $inputPath -PathType Leaf)) {
        throw "Native runtime file missing: $inputPath"
    }
    $nativeHashes[$name] = (Get-FileHash -LiteralPath $inputPath).Hash
}

# Debug and unpaired staging can exercise experimental engines. Never label
# an unmatched engine as the locked source or promote it to the Release channel.
if ($SourceArchive -or !$PdfiumBuildDirectory -or ($Configuration -eq 'Release' -and !$StageOnly)) {
    & (Join-Path $PSScriptRoot 'verify-native-hashes.ps1') -NativeHashes $nativeHashes -LockSha256 $inputProof.lockSha256
}

# Local, paired experiment. Verify the normal native inputs first, then select
# the separately measured single library. No custom inputs enter a release.
if ($StartupTrialDirectory) {
    $trial = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'startup-trial/inputs.json') -Raw | ConvertFrom-Json -AsHashtable
    $nativeRoot = (Resolve-Path -LiteralPath $StartupTrialDirectory).Path
    $nativeSource = 'local-static-skia'
    $componentFiles = @($nativeNames | Where-Object { $_ -ne 'LYpdfium.dll' })
    $nativeNames = @('LYpdfium.dll')
    $nativeHashes = [ordered]@{ 'LYpdfium.dll' = (Get-FileHash -LiteralPath (Join-Path $nativeRoot 'LYpdfium.dll')).Hash }
    if ($nativeEngine -ne 'LYpdfium.dll' -or $nativeHashes['LYpdfium.dll'] -ne $trial.engine) {
        throw 'Unverified startup trial engine.'
    }
}

foreach ($folder in @($buildRoot, $channelRoot, $logFolder)) {
    [void][IO.Directory]::CreateDirectory($folder)
}
$lockPath = Join-Path $buildRoot '.publish.lock'
try {
    $buildLock = [IO.File]::Open($lockPath, 'OpenOrCreate', 'ReadWrite', 'None')
} catch [IO.IOException] {
    throw "Could not lock the managed build directory. Check for another publish. ($lockPath)"
}

try {
    "Configuration: $Configuration" | Set-Content -LiteralPath $log -Encoding utf8
    "Native input: $nativeRoot" | Add-Content -LiteralPath $log -Encoding utf8
    if (!$nativeRoot) { throw 'A separately locked native runtime directory is required.' }
    if (Test-Path -LiteralPath $staging) { throw "Staging directory already exists: $staging" }
    $payloadAssets = & (Join-Path $PSScriptRoot 'verify-source-assets.ps1') -DependencyDirectory $DependencyDirectory

    # Publish the four actual entry projects. Each generates its own apphost, runtimeconfig and deps.
    $hosts = [ordered]@{
        'PdfViewer.WinUI/LYPDF.WinUI' = '.'
        'PdfViewer.Mcp/LYPDF.Mcp' = 'Automation'
        'PdfViewer.Automation.Worker/LYPDF.Automation.Worker' = 'Automation/worker'
        'PdfViewer.Cad.Worker/LYPDF.Cad.Worker' = 'Automation/cad-worker'
    }
    $hostHashes = [ordered]@{}
    Push-Location -LiteralPath $root
    try {
        $restore = @('restore', 'LYPDF.slnx', '--locked-mode', '-m:1', '-nr:false', '-p:NuGetAudit=false')
        if ($NuGetSource) { $restore += @('--source', $NuGetSource) }
        if ($PackagesDirectory) { $restore += @('--packages', $PackagesDirectory) }
        & dotnet @restore @runtimeArgs 2>&1 | Tee-Object -FilePath $log -Append | Write-Host
        if ($LASTEXITCODE -ne 0) { throw "Locked NuGet restore failed. See $log." }
        foreach ($entryProject in $hosts.GetEnumerator()) {
            $target = Join-Path $staging $entryProject.Value
            $project = Join-Path $root "src/$($entryProject.Key).csproj"
            & dotnet publish $project -c $Configuration --no-restore -o $target -m:1 -nr:false -v:minimal -p:UseSharedCompilation=false @runtimeArgs 2>&1 |
                Tee-Object -FilePath $log -Append | Write-Host
            if ($LASTEXITCODE -ne 0) { throw "Host publish failed: $($entryProject.Key). See $log." }
            $name = Split-Path -Leaf $entryProject.Key
            foreach ($extension in @('exe', 'deps.json', 'runtimeconfig.json')) {
                $relative = if ($entryProject.Value -eq '.') { "$name.$extension" } else { "$($entryProject.Value)/$name.$extension" }
                $hostHashes[$relative] = (Get-FileHash -LiteralPath (Join-Path $staging $relative)).Hash
            }
        }
    } finally {
        Pop-Location
    }

    # The Windows App SDK can embed XBF in the PRI and omit the loose copies from dotnet publish.
    # Retain the official compiler's individual outputs for verification and URI lookup.
    $compiledResources = @('App.xbf', 'MainWindow.xbf', 'LYPDF.WinUI.pri',
        'Resources/AppTheme.xbf', 'Resources/CoolGrayTheme.xbf', 'Resources/UiTypography.xbf',
        'Dialogs/ColorProcessDialog.xbf', 'Dialogs/DrawingTableView.xbf', 'Dialogs/ExportSettingsDialog.xbf',
        'Dialogs/GeneralSettingsDialog.xbf', 'Dialogs/OverlaySettingsDialog.xbf', 'Dialogs/PdfPrintDialog.xbf',
        'Dialogs/RgbColorDialog.xbf')
    $uiResourceHashes = [ordered]@{}
    $desktopBuild = Join-Path $buildRoot "bin/LYPDF.WinUI/$($channel)_win-x64"
    foreach ($resource in $compiledResources) {
        $from = Join-Path $desktopBuild $resource
        $to = Join-Path $staging $resource
        $hash = (Get-FileHash -LiteralPath $from).Hash
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $to))
        Copy-CheckedFile $from $to $hash
        $uiResourceHashes[$resource] = $hash
    }

    $mainDll = Join-Path $staging 'LYPDF.WinUI.dll'
    $version = ([Diagnostics.FileVersionInfo]::GetVersionInfo($mainDll).ProductVersion -split '\+', 2)[0]
    if ($version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z]+(?:[.-][0-9A-Za-z]+)*)?$') {
        throw "Unrecognized version in the built desktop assembly: $version"
    }

    $fileVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($mainDll).FileVersion
    if ($version -cne $releaseLicense['version'] -or $fileVersion -cne $releaseLicense['fileVersion']) {
        throw 'The built application version differs from the release license record.'
    }

    # The historical SVG gallery is a development reference. The application loads Resources/Icons.
    $resourceRoot = Join-Path $root 'Resources'
    Copy-PayloadTree $resourceRoot (Join-Path $staging 'Resources') -ExcludedFiles @('*.xbf', '*.pri') -ExcludedDirectories @((Join-Path $resourceRoot 'IconLibrary'))
    foreach ($name in @('docs', 'licenses')) {
        Copy-PayloadTree (Join-Path $root $name) (Join-Path $staging $name)
    }
    Copy-CheckedFile (Join-Path $root 'LICENSE') (Join-Path $staging 'LICENSE') $gplLicenseSha256
    Copy-Item -LiteralPath (Join-Path $root 'COPYRIGHT') -Destination (Join-Path $staging 'COPYRIGHT')
    Copy-Item -LiteralPath (Join-Path $root 'licenses/NOTICE.txt') -Destination (Join-Path $staging 'NOTICE')
    if ($correspondingSource) {
        $correspondingSource | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $staging 'licenses/SOURCE-BUILD.json') -Encoding utf8
    }
    Copy-PayloadTree (Join-Path $root 'installer/redist') (Join-Path $staging 'redist')
    foreach ($asset in $payloadAssets.GetEnumerator()) {
        $target = Join-Path $staging $asset.Key
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $target))
        Copy-CheckedFile $asset.Value.path $target $asset.Value.sha256
    }

    $managedHashes = [ordered]@{}
    $applications = @('LYPDF.WinUI', 'LYPDF.Mcp', 'LYPDF.Automation.Worker', 'LYPDF.Cad.Worker')
    $libraries = @('LYPDF.Cursors', 'PdfViewer.Automation', 'PdfViewer.Localization', 'PdfViewer.Core', 'PdfViewer.Services', 'PdfViewer.Search')
    foreach ($assembly in ($applications + $libraries)) {
        $dll = "$assembly.dll"
        $namedHost = $hosts.GetEnumerator() | Where-Object { $_.Key.EndsWith("/$assembly") } | Select-Object -First 1
        $folder = if ($namedHost) { $namedHost.Value } else { '.' }
        $managedHashes[$dll] = (Get-FileHash -LiteralPath (Join-Path $staging "$folder/$dll")).Hash
    }
    if ($StartupTrialDirectory) {
        foreach ($entry in $trial.inputs.GetEnumerator()) {
            if ((Get-FileHash -LiteralPath (Join-Path $staging $entry.Key)).Hash -ne $entry.Value) {
                throw "Desktop closure changed. Rebuild and validate the startup projection before reuse: $($entry.Key)"
            }
        }
        $projection = 'Microsoft.Windows.SDK.NET.dll'
        Copy-CheckedFile (Join-Path $nativeRoot $projection) (Join-Path $staging $projection) $trial.projection
        $managedHashes[$projection] = $trial.projection
    }
    foreach ($relativeFolder in $nativeFolders) {
        if ($StartupTrialDirectory) {
            foreach ($component in $componentFiles) {
                if (Test-Path -LiteralPath (Join-Path $staging "$relativeFolder/$component")) {
                    throw "Unexpected component in the single-library candidate: $component"
                }
            }
        }
        foreach ($name in $nativeNames) {
            $target = Join-Path $staging "$relativeFolder/$name"
            Copy-CheckedFile (Join-Path $nativeRoot $name) $target $nativeHashes[$name]
        }
    }

    if ($nativeEngine -eq 'LYpdfium.dll') {
        $legacyEngine = Get-ChildItem -LiteralPath $staging -Filter 'pdfium.dll' -File -Recurse |
            Select-Object -First 1
        if ($legacyEngine) {
            throw "Legacy pdfium.dll unexpectedly staged with LYpdfium: $($legacyEngine.FullName)"
        }
    }

    $entry = 'LYPDF.WinUI.exe'
    $required = @($entry, 'App.xbf', 'MainWindow.xbf', 'LYPDF.WinUI.pri', 'NOTICE', 'LICENSE',
        'Resources/AppTheme.xbf', 'Resources/CoolGrayTheme.xbf', 'Resources/UiTypography.xbf', 'app.ico',
        'Dialogs/ColorProcessDialog.xbf', 'Dialogs/DrawingTableView.xbf', 'Dialogs/ExportSettingsDialog.xbf',
        'Dialogs/GeneralSettingsDialog.xbf', 'Dialogs/OverlaySettingsDialog.xbf', 'Dialogs/PdfPrintDialog.xbf', 'Dialogs/RgbColorDialog.xbf',
        'Automation\LYPDF.Mcp.exe', 'Automation\worker\LYPDF.Automation.Worker.exe',
        'Automation\cad-worker\LYPDF.Cad.Worker.exe')
    foreach ($relativeFile in $required) {
        if (!(Test-Path -LiteralPath (Join-Path $staging $relativeFile) -PathType Leaf)) {
            throw "Required runtime file missing from payload: $relativeFile"
        }
    }

    $record = [ordered]@{
        version = $version
        fileVersion = $fileVersion
        releaseChannel = $releaseLicense['releaseChannel']
        gitTag = "v$version"
        configuration = $Configuration
        buildId = $buildId
        updateBuildNumber = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
        createdUtc = [DateTime]::UtcNow.ToString('o')
        executable = $entry
        directory = "$version/$buildId"
        buildLog = "logs/$channel/$buildId.log"
    }
    $manifest = [ordered]@{}
    foreach ($key in $record.Keys) { $manifest[$key] = $record[$key] }
    $manifest['sdk'] = $inputProof.sdk
    $manifest['sourceBuilt'] = $true
    $manifest['edition'] = $releaseLicense['edition']
    $manifest['licenseId'] = $releaseLicense['licenseId']
    $manifest['licenseSha256'] = $gplLicenseSha256
    $manifest['licenseNoticeId'] = $releaseLicense['agreementId']
    if ($correspondingSource) { $manifest['correspondingSource'] = $correspondingSource }
    $manifest['hostSha256'] = $hostHashes
    $runtimeCheck = @{ CandidateDirectory = $staging }
    if ($SharedDesktopRuntime) {
        $runtimeCheck.SharedDesktopRuntime = $true
        $manifest['localOnly'] = $true
    }
    if ($PackagesDirectory) { $runtimeCheck.PackagesDirectory = $PackagesDirectory }
    $manifest['runtimeBaseline'] = & (Join-Path $PSScriptRoot 'test-runtime-baseline.ps1') @runtimeCheck
    foreach ($finding in $manifest.runtimeBaseline.findings) { Write-Warning $finding }
    $manifest['uiResourceSha256'] = $uiResourceHashes
    $manifest['assetSha256'] = [ordered]@{}
    foreach ($asset in $payloadAssets.GetEnumerator()) { $manifest['assetSha256'][$asset.Key] = $asset.Value.sha256 }
    $manifest['buildInputLockSha256'] = $inputProof.lockSha256
    $manifest['nativeSource'] = $nativeSource
    $manifest['nativeEngine'] = $nativeEngine
    if ($StartupTrialDirectory) {
        $manifest['startupTrial'] = [ordered]@{
            engine = 'single-library-skia'
            projectionBefore = $trial.inputs['Microsoft.Windows.SDK.NET.dll']
            projectionAfter = $trial.projection
            evidence = 'local-only'
        }
    }
    if ($ReproducibilityProof) {
        $proof = Get-Content -LiteralPath $ReproducibilityProof -Raw -Encoding utf8 | ConvertFrom-Json -AsHashtable
        if (!$proof.passed -or $proof.sdk -ne $inputProof.sdk -or $proof.checkouts.Count -ne 2) {
            throw 'A matching two-build reproducibility proof is required.'
        }
        foreach ($checkout in $proof.checkouts) {
            if ($checkout.inputLockSha256 -ne $inputProof.lockSha256) { throw 'Build input lock differs from the reproducibility proof.' }
            foreach ($assembly in $managedHashes.GetEnumerator()) {
                if ($checkout.hashes[$assembly.Key] -ne $assembly.Value) { throw "Published assembly differs from independent build: $($assembly.Key)" }
            }
        }
        $manifest['verifiedManagedSourceCommit'] = $proof.sourceCommit
        $manifest['reproducibilityProofSha256'] = (Get-FileHash -LiteralPath $ReproducibilityProof).Hash
    }
    if ($ZoomVerification) {
        $zoomProof = Get-Content -LiteralPath $ZoomVerification -Raw -Encoding utf8 | ConvertFrom-Json -AsHashtable
        if (!$zoomProof.passed -or $zoomProof.groups.Count -ne 8 -or $zoomProof.builds.Count -ne 2) {
            throw 'The wheel zoom comparison has not passed.'
        }
        $tested = $zoomProof.builds[1]
        if ($tested.winUiSha256 -ne $managedHashes['LYPDF.WinUI.dll']) {
            throw 'Wheel zoom evidence does not match this release assembly.'
        }
        if ($tested.Contains('nativeSha256')) {
            if ($tested['nativeSha256'] -ne $nativeHashes[$nativeEngine] -or
                $tested['skiaSha256'] -ne $nativeHashes['skia.dll'] -or
                $tested['coreSha256'] -ne $managedHashes['PdfViewer.Core.dll']) {
                throw 'Wheel zoom evidence does not match the tested PDFium, Skia and Core binaries.'
            }
        } elseif ($tested.nativeEngine -ne $nativeSource) {
            throw 'Wheel zoom evidence does not match the native engine.'
        }
        $manifest['zoomVerificationSha256'] = (Get-FileHash -LiteralPath $ZoomVerification).Hash
    }
    foreach ($resource in $uiResourceHashes.GetEnumerator()) {
        $path = Join-Path $staging $resource.Key
        if ((Get-FileHash -LiteralPath $path).Hash -ne $resource.Value) {
            throw "Staged WinUI resource does not match its build output: $($resource.Key)"
        }
    }
    # Search is a desktop-only dependency. Do not expand the PDF engine set in workers.
    $searchHashes = [ordered]@{}
    $searchLock = (Get-Content -LiteralPath (Join-Path $root 'build-inputs.lock.json') -Raw | ConvertFrom-Json -AsHashtable).search
    foreach ($entry in $searchLock.payload.GetEnumerator()) {
        $actual = (Get-FileHash -LiteralPath (Join-Path $staging $entry.Key)).Hash
        if ($actual -ne $entry.Value) { throw "Unexpected desktop search dependency: $($entry.Key)" }
        $searchHashes[$entry.Key] = $actual
    }
    $manifest['searchSha256'] = $searchHashes
    $manifest['managedSha256'] = $managedHashes
    $manifest['desktopNativeSha256'] = $nativeHashes
    $manifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $staging 'artifact.json') -Encoding utf8

    if ($VerifyRenderLifecycle) {
        $relativeProof = "verification/$buildId"
        $evidence = Join-Path $artifacts $relativeProof
        & (Join-Path $PSScriptRoot 'test-render-lifecycle.ps1') -CandidateDirectory $staging -EvidenceDirectory $evidence -DrawingsDirectory $TestDrawingsDirectory
        $record['verification'] = "$relativeProof/render-lifecycle.json"
        $manifest['verification'] = $record.verification
        $manifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $staging 'artifact.json') -Encoding utf8
    }

    if ($StageOnly) {
        "CANDIDATE_DIR=$staging"
        "CANDIDATE_LOG=$log"
        $global:LASTEXITCODE = 0
        return
    }
    $versionFolder = Join-Path $channelRoot $version
    [void][IO.Directory]::CreateDirectory($versionFolder)
    $destination = Join-Path $versionFolder $buildId
    foreach ($folder in @($artifacts, (Split-Path -Parent $staging), $staging, $channelRoot, $versionFolder)) {
        $folderInfo = Get-Item -LiteralPath $folder -Force
        if ($folderInfo.FullName -ne $folder -or ($folderInfo.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Unexpected publish directory: $folder"
        }
    }
    if (Test-Path -LiteralPath $destination) { throw "Publish directory already exists: $destination" }
    Move-Item -LiteralPath $staging -Destination $destination
    $pointer = Join-Path $channelRoot "latest-$buildId.tmp"
    $record | ConvertTo-Json | Set-Content -LiteralPath $pointer -Encoding utf8
    [IO.File]::Move($pointer, (Join-Path $channelRoot 'latest.json'), $true)

    "PUBLISH_DIR=$destination"
    "PUBLISH_LOG=$log"
} catch {
    "Publish failed: $($_.Exception.Message)" | Add-Content -LiteralPath $log -Encoding utf8
    throw
} finally {
    $buildLock.Dispose()
}
# Robocopy uses nonzero success codes; expose successful publication as success.
$global:LASTEXITCODE = 0
