#Requires -Version 7.4
param(
    [Parameter(Mandatory)][string]$PayloadDirectory,
    [Parameter(Mandatory)][System.Collections.IDictionary]$Catalog,
    [Parameter(Mandatory)][string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
$paths = [string[]]@($Catalog.Keys)
$storage = [ordered]@{
    mode = 'inno-wildcard'
    installFiles = $paths.Count
    sourceFiles = $paths.Count
    aliasCount = 0
    reusedSourceBytes = [long]0
}

# The wildcard path lets Inno handle filenames with preprocessor or constant syntax.
if ($paths -match '[{}"\x00-\x1f]') {
    $storage['fallbackReason'] = 'inno-special-characters-in-payload-path'
    return $storage
}

[Array]::Sort($paths, [StringComparer]::OrdinalIgnoreCase)
$sources = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
$sourceMap = [ordered]@{}
$entries = [Collections.Generic.List[string]]::new($paths.Count)

foreach ($relative in $paths) {
    $file = Get-Item -LiteralPath (Join-Path $PayloadDirectory $relative) -Force
    $key = '{0}/{1}/{2}' -f $Catalog[$relative], $file.LastWriteTimeUtc.Ticks, [int]$file.Attributes
    if ($sources.ContainsKey($key)) {
        $storage['aliasCount']++
        $storage['reusedSourceBytes'] += $file.Length
    } else {
        $sources.Add($key, $relative)
    }

    $source = $sources[$key]
    $sourceMap[$relative] = $source
    $destination = $relative.Replace('/', '\')
    $parent = [IO.Path]::GetDirectoryName($destination)
    $directory = if ($parent) { "{app}\$parent" } else { '{app}' }
    $flags = if ($entries.Count -eq 0) { 'ignoreversion solidbreak' } else { 'ignoreversion' }
    $entries.Add(('Source: "{{#PayloadDir}}\{0}"; DestDir: "{1}"; DestName: "{2}"; Flags: {3}' -f
        $source.Replace('/', '\'), $directory, [IO.Path]::GetFileName($destination), $flags))
}

$include = Join-Path $OutputDirectory 'payload-files.iss'
$map = Join-Path $OutputDirectory 'payload-source-map.json'
$entries | Set-Content -LiteralPath $include -Encoding utf8BOM
$sourceMap | ConvertTo-Json | Set-Content -LiteralPath $map -Encoding utf8
$storage['mode'] = 'inno-same-source'
$storage['sourceFiles'] = $sources.Count
$storage['includeSha256'] = (Get-FileHash -LiteralPath $include).Hash
$storage['sourceMapSha256'] = (Get-FileHash -LiteralPath $map).Hash
$storage
