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
        $expected = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($item in $manifest.managedFiles.GetEnumerator()) { $expected.Add("LYPDF/$($item.Key)", $item.Value) }
        foreach ($item in $manifest.sourceInputs.GetEnumerator()) { $expected.Add($item.Key, $item.Value) }
        $ocr = 'third-party/OcrPacks/ppocrv6-shx-small.lyocr'
        $model = @(Get-Content -LiteralPath (Join-Path $PSScriptRoot '../licenses/ocr-model-lock.json') -Raw | ConvertFrom-Json)
        if (!$manifest.managedFiles.Count -or $model.Count -ne 1 -or $expected[$ocr] -ne $model[0].PackageSha256 -or
            !$expected.ContainsKey("native/LYpdfium-$($manifest.nativeBaseRevision.Substring(0,12)).zip") -or
            !$expected.ContainsKey('native/args.gn') -or !$expected.ContainsKey('third-party/nuget-source-origins.json')) {
            throw 'The source archive is missing required source inputs or includes a different OCR model.'
        }
        $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($file in $archive.Entries) {
            $key = $file.FullName
            if (!$seen.Add($key) -or $key -match '(^/|\\|:|(^|/)\.{1,2}(/|$))') { throw "Ambiguous archive path: $key" }
            if ($key -ceq 'SOURCE-REVISION.json') { continue }
            if (!$expected.ContainsKey($key)) { throw "Undeclared file in source companion: $key" }
            $stream = $file.Open()
            try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
            finally { $stream.Dispose() }
            if ($hash -ne $expected[$key]) { throw "Archive content hash differs: $key" }
        }
        if ($seen.Count -ne ($expected.Count + 1)) { throw 'Some declared archive entries were not found.' }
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
