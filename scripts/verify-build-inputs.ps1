#Requires -Version 7.0
[CmdletBinding()]
param([switch]$SkipActiveNative)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$lockPath = Join-Path $root 'build-inputs.lock.json'
$lock = Get-Content -LiteralPath $lockPath -Raw -Encoding utf8 | ConvertFrom-Json -AsHashtable
if ($lock.schema -ne 2) { throw "Unsupported build input lock: $lockPath" }

function Test-LockedFiles($directory, $entries, [switch]$Exact) {
    if (!(Test-Path -LiteralPath $directory -PathType Container)) { throw "Missing build input directory: $directory" }
    if ($Exact) {
        $actualCount = @(Get-ChildItem -LiteralPath $directory -File -Force -Recurse).Count
        if ($actualCount -ne $entries.Count) { throw "Unexpected file count for $directory. Expected $($entries.Count), found $actualCount." }
    }
    foreach ($entry in $entries.GetEnumerator()) {
        $path = Join-Path $directory $entry.Key
        if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing locked build input: $path" }
        if ((Get-FileHash -LiteralPath $path).Hash -ne $entry.Value) { throw "Build input hash mismatch: $path" }
    }
}

Push-Location -LiteralPath $root
try {
    $sdk = & dotnet --version
    if ($LASTEXITCODE -ne 0 -or $sdk -ne $lock.sdk) { throw "Install the pinned .NET SDK $($lock.sdk). Detected: $sdk" }
} finally {
    Pop-Location
}

$lockedProjects = @(Get-ChildItem -LiteralPath (Join-Path $root 'src') -Recurse -File -Filter '*.csproj' | Sort-Object FullName)
foreach ($project in $lockedProjects) {
    if (!(Test-Path -LiteralPath (Join-Path $project.DirectoryName 'packages.lock.json') -PathType Leaf)) {
        throw "Missing package lock: $($project.Name)"
    }
}
foreach ($patchSet in 'annotationPatchSha256','renderPatchSha256','maintenancePatchSha256') {
    if ($lock.native.Contains($patchSet)) {
        Test-LockedFiles (Join-Path $root 'native/patches') $lock.native[$patchSet]
    }
}
if ($lock.search.abi -ne 7 -or $lock.search.inputs.Count -lt 7 -or
    $lock.search.payload.Count -ne 2 -or !$lock.search.payload['LYPDF.Search.Native.dll'] -or
    !$lock.search.payload['licenses/Unicode-LICENSE.txt']) { throw 'Invalid local search lock.' }
Test-LockedFiles (Join-Path $root 'src/PdfViewer.Search') $lock.search.inputs
if (!$SkipActiveNative) {
    $activeFile = Join-Path $root 'native\active-runtime.json'
    $selection = Get-Content -LiteralPath $activeFile -Raw -Encoding utf8 | ConvertFrom-Json -AsHashtable
    if ($selection.product -ne 'LYpdfium' -or $selection.version -ne $lock.native.version -or
        ('native/' + $selection.directory) -ne $lock.native.directory -or
        $selection.sha256 -ne $lock.native.sha256['LYpdfium.dll']) {
        throw 'Active LYpdfium differs from the locked build input.'
    }
    Test-LockedFiles (Join-Path $root $lock.native.directory) $lock.native.sha256
}
[pscustomobject]@{
    sdk = $sdk
    lockSha256 = (Get-FileHash -LiteralPath $lockPath).Hash
    lockedProjects = $lockedProjects.Count
    nativeFiles = if ($SkipActiveNative) { 0 } else { $lock.native.sha256.Count }
}
