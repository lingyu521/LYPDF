#Requires -Version 7.4
[CmdletBinding()]
param([Parameter(Mandatory)][string]$DependencyDirectory)

$ErrorActionPreference = 'Stop'
$DependencyDirectory = (Resolve-Path -LiteralPath $DependencyDirectory).Path
$root = Split-Path -Parent $PSScriptRoot
$assets = [ordered]@{}

function Confirm-File([string]$source, [string]$relative, [string]$expected) {
    $hash = (Get-FileHash -LiteralPath $source).Hash
    if ($hash -ne $expected) { throw "Locked source asset hash mismatch: $source" }
    $assets[$relative] = @{ path = $source; sha256 = $hash }
}

Confirm-File (Join-Path $root 'Resources/IconLibrary/pdf-document/LYPDF-PDF.ico') 'pdf.ico' '9D796B3CF60681469A2AFC75BC7684964032882C96B7F4A170603FA507C76E7C'
Confirm-File (Join-Path $root 'src/PdfViewer.WinUI/Resources/StartPage/Pavilion.svg') 'Resources/StartPage/Pavilion.svg' '533E93E35C0042704161AA77F9A78DF49FF7F98112A9C470D890D47FBC0437EA'
$iconDirectory = Join-Path $root 'Resources/IconLibrary/schemes'
$iconSources = Get-Content -LiteralPath (Join-Path $iconDirectory 'assets.json') -Raw | ConvertFrom-Json -AsHashtable
foreach ($entry in $iconSources.GetEnumerator()) {
    if ($entry.Key -cnotmatch '^(violet|coral|ice-blue|green)/(app|pdf)(\.ico|-preview\.png)$' -or
        $entry.Value -cnotmatch '^[0-9A-F]{64}$') {
        throw "Invalid product icon asset entry: $($entry.Key)"
    }
    Confirm-File (Join-Path $iconDirectory $entry.Key) "Resources/ProductIcons/$($entry.Key)" $entry.Value
}
$font = Get-Content -LiteralPath (Join-Path $root 'Resources/Fonts/font-package.json') -Raw | ConvertFrom-Json
Confirm-File (Join-Path $DependencyDirectory "fonts/$($font.File)") "Resources/Fonts/$($font.File)" $font.Sha256

$trusted = Get-Content -LiteralPath (Join-Path $root 'Resources/Ocr/trusted-models.json') -Raw | ConvertFrom-Json
$models = @(Get-Content -LiteralPath (Join-Path $root 'licenses/ocr-model-lock.json') -Raw | ConvertFrom-Json)
if ($models.Count -ne 1 -or $models[0].Id -cne 'ppocrv6-shx-small') {
    throw 'The release requires exactly one trained SHX OCR model.'
}
$lock = $models[0]
$matching = @($trusted | Where-Object {
    $_.Id -ceq $lock.Id -and $_.Version -ceq $lock.Version -and $_.ManifestSha256 -eq $lock.ManifestSha256
})
if ($matching.Count -ne 1) { throw "Missing unique trusted manifest: $($lock.Id)" }

$relative = "OcrPacks/$($lock.Id).lyocr"
$path = Join-Path $DependencyDirectory $relative
$packageHash = (Get-FileHash -LiteralPath $path).Hash
if ($packageHash -ne $lock.PackageSha256) { throw "Locked OCR package hash mismatch: $path" }

$pack = [IO.Compression.ZipFile]::OpenRead($path)
try {
    $entry = $pack.GetEntry('manifest.json')
    if ($null -eq $entry -or $entry.Length -gt 131072) { throw "Missing or oversized model manifest: $path" }
    $reader = [IO.StreamReader]::new($entry.Open())
    try { $manifest = $reader.ReadToEnd() | ConvertFrom-Json }
    finally { $reader.Dispose() }
    if ($manifest.Id -cne $lock.Id -or $manifest.Version -cne $lock.Version) {
        throw "Model manifest identity mismatch: $path"
    }
    if ($pack.Entries.Count -ne $manifest.Files.Count + 1 -or
        @($pack.Entries.FullName | Sort-Object -Unique).Count -ne $pack.Entries.Count) {
        throw "Unexpected contents in model pack $path"
    }
    $entries = @($manifest.Files) + @{ Name = 'manifest.json'; Sha256 = $lock.ManifestSha256; Size = -1 }
    foreach ($row in $entries) {
        $entry = $pack.GetEntry($row.Name)
        if ($null -eq $entry -or ($row.Size -ge 0 -and $entry.Length -ne $row.Size)) {
            throw "Missing or incorrectly sized model file: $($row.Name)"
        }
        $stream = $entry.Open()
        try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
        finally { $stream.Dispose() }
        if ($hash -ne $row.Sha256) { throw "Model file hash mismatch: $($row.Name)" }
    }
} finally { $pack.Dispose() }
$assets[$relative] = @{ path = $path; sha256 = $packageHash }
return $assets
