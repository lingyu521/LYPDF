function Read-LYPDFSourceArchive([string]$Path, [string]$Version, [string]$SourceDirectory) {
    $resolved = (Resolve-Path -LiteralPath $Path -ErrorAction Stop).Path
    $archive = [IO.Compression.ZipFile]::OpenRead($resolved)
    try {
        $entry = $archive.GetEntry('SOURCE-REVISION.json')
        if ($null -eq $entry) { throw 'The source companion must contain SOURCE-REVISION.json.' }
        $reader = [IO.StreamReader]::new($entry.Open())
        try { $manifest = $reader.ReadToEnd() | ConvertFrom-Json -AsHashtable }
        finally { $reader.Dispose() }

        if ($manifest.schemaVersion -ne 1 -or $manifest.version -cne $Version -or
            $manifest.license -cne 'GPL-3.0-only' -or $manifest.revision -cnotmatch '^[0-9a-f]{40}$') {
            throw 'The source companion does not identify the expected GPL desktop release.'
        }
        if ($SourceDirectory) {
            $root = (Resolve-Path -LiteralPath $SourceDirectory).Path.TrimEnd([IO.Path]::DirectorySeparatorChar)
            foreach ($file in $manifest.managedFiles.GetEnumerator()) {
                $path = [IO.Path]::GetFullPath((Join-Path $root $file.Key))
                if (!$path.StartsWith($root + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
                    (Get-FileHash -LiteralPath $path).Hash -ne $file.Value) {
                    throw "Build source does not match the source companion: $($file.Key)"
                }
            }
        }
    } finally { $archive.Dispose() }

    [ordered]@{
        file = [IO.Path]::GetFileName($resolved)
        sha256 = (Get-FileHash -LiteralPath $resolved).Hash
        revision = $manifest.revision
        nativeBaseRevision = $manifest.nativeBaseRevision
        license = $manifest.license
    }
}
