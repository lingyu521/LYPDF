param(
    [string]$ValidationReport = (Join-Path $PSScriptRoot 'validation\LYpdfium-1.0.0\report.json'),
    [string]$BuildDirectory = (Join-Path $PSScriptRoot 'LYpdfium\out\Release'),
    [ValidatePattern('^[a-zA-Z0-9]+(?:[.-][a-zA-Z0-9]+)*$')][string]$BuildSuffix
)
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $BuildDirectory).Path
$identity = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'LYpdfium\lypdfium-manifest.json') -Raw -Encoding utf8 | ConvertFrom-Json
$validation = Get-Content -LiteralPath $ValidationReport -Raw -Encoding utf8 | ConvertFrom-Json
$engineHash = (Get-FileHash -LiteralPath (Join-Path $source 'LYpdfium.dll')).Hash
if (!$validation.passed -or $validation.dll_sha256 -ne $engineHash) {
    throw 'A passing validation report bound to the exact LYpdfium DLL is required.'
}
$runtimeName = 'LYpdfium-' + $identity.version
if ($BuildSuffix) {
    $runtimeName += '-' + $BuildSuffix
    if ($validation.skia_sha256 -ne (Get-FileHash -LiteralPath (Join-Path $source 'skia.dll')).Hash) {
        throw 'This runtime build requires validation of its exact Skia DLL.'
    }
}
$relativeRuntime = "dist/$runtimeName/windows-x64"
$destination = Join-Path $PSScriptRoot $relativeRuntime
if (Test-Path -LiteralPath $destination) { throw 'This LYpdfium release directory already exists.' }
[void][IO.Directory]::CreateDirectory($destination)
$names = @('LYpdfium.dll','skia.dll','icuuc.dll','libc++.dll',
    'third_party_abseil-cpp_absl.dll','third_party_harfbuzz.dll',
    'third_party_libpng.dll','third_party_zlib.dll')
$hashes = [ordered]@{}
foreach ($name in $names) {
    $inputPath = Join-Path $source $name
    $hash = (Get-FileHash -LiteralPath $inputPath).Hash
    Copy-Item -LiteralPath $inputPath -Destination (Join-Path $destination $name)
    if ((Get-FileHash -LiteralPath (Join-Path $destination $name)).Hash -ne $hash) {
        throw "Packaged native file differs from its input: $name"
    }
    $hashes[$name] = $hash
}
Copy-Item -LiteralPath (Join-Path $source 'LYpdfium.dll.pdb') -Destination $destination
foreach ($name in @('LICENSE','AUTHORS','LYPDFIUM.md','lypdfium-manifest.json')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "LYpdfium\$name") -Destination $destination
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LYpdfium\public\lypdfium_version.h') -Destination $destination
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '..\licenses\texts') -Destination (Join-Path $destination 'licenses') -Recurse
$commit = (& git -C (Join-Path $PSScriptRoot 'LYpdfium') rev-parse HEAD).Trim()
$record = [ordered]@{product='LYpdfium';version=$identity.version;fileVersion=$identity.fileVersion;
    upstreamBase=$identity.upstreamBase;sourceCommit=$commit;sha256=$hashes;validationReport=$ValidationReport;
    createdUtc=[DateTime]::UtcNow.ToString('o')}
$record | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $destination 'runtime-manifest.json') -Encoding utf8
$active = [ordered]@{product='LYpdfium';version=$identity.version;
    directory=$relativeRuntime;sha256=$engineHash}
$active | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $PSScriptRoot 'active-runtime.json') -Encoding utf8
Write-Output "LYPDFIUM_PACKAGE=$destination"
