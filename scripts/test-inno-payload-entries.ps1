#Requires -Version 7.4
param([Parameter(Mandatory)][string]$EvidenceDirectory)

$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $EvidenceDirectory) { throw 'Use a new evidence directory.' }
$payload = Join-Path $EvidenceDirectory 'payload'
[void][IO.Directory]::CreateDirectory((Join-Path $payload 'Worker'))
$catalog = [ordered]@{}
$stamp = [datetime]::new(2026, 12, 2, 10, 0, 0, [DateTimeKind]::Utc)
foreach ($name in 'Worker/重命名.dll', 'Worker/older.dll', 'Worker/read-only.dll', 'Worker/hidden.dll', 'Worker/different.dll', 'a.dll') {
    $path = Join-Path $payload $name
    $bytes = if ($name -eq 'Worker/different.dll') { [byte[]](4, 5, 6) } else { [byte[]](1, 2, 3) }
    [IO.File]::WriteAllBytes($path, $bytes)
    [IO.File]::SetLastWriteTimeUtc($path, $(if ($name -eq 'Worker/older.dll') { $stamp.AddMinutes(-1) } else { $stamp }))
    if ($name -eq 'Worker/read-only.dll') { (Get-Item -LiteralPath $path).IsReadOnly = $true }
    $catalog[$name] = (Get-FileHash -LiteralPath $path).Hash
    if ($name -eq 'Worker/hidden.dll') {
        [IO.File]::SetAttributes($path, ([IO.File]::GetAttributes($path) -bor [IO.FileAttributes]::Hidden))
    }
}

$generate = Join-Path $PSScriptRoot 'new-inno-payload-entries.ps1'
$storage = & $generate -PayloadDirectory $payload -Catalog $catalog -OutputDirectory $EvidenceDirectory
if ($storage.mode -ne 'inno-same-source' -or $storage.installFiles -ne 6 -or
    $storage.sourceFiles -ne 5 -or $storage.aliasCount -ne 1 -or $storage.reusedSourceBytes -ne 3) {
    throw 'Unexpected deduplication counts.'
}
$include = @(Get-Content -LiteralPath (Join-Path $EvidenceDirectory 'payload-files.iss'))
$map = Get-Content -LiteralPath (Join-Path $EvidenceDirectory 'payload-source-map.json') -Raw | ConvertFrom-Json -AsHashtable
if ($include.Count -ne 6 -or @($include -match '\bsolidbreak\b').Count -ne 1 -or
    $include[0] -notmatch '\bsolidbreak\b' -or
    $map['Worker/重命名.dll'] -cne 'a.dll' -or
    $map['Worker/older.dll'] -cne 'Worker/older.dll' -or
    $map['Worker/read-only.dll'] -cne 'Worker/read-only.dll' -or
    $map['Worker/hidden.dll'] -cne 'Worker/hidden.dll' -or
    !($include -contains 'Source: "{#PayloadDir}\a.dll"; DestDir: "{app}\Worker"; DestName: "重命名.dll"; Flags: ignoreversion')) {
    throw 'The per-file Inno mapping did not preserve the expected destination or metadata boundary.'
}

$catalog['Worker/{special}.dll'] = $catalog['a.dll']
$fallback = Join-Path $EvidenceDirectory 'fallback'
[void][IO.Directory]::CreateDirectory($fallback)
$storage = & $generate -PayloadDirectory $payload -Catalog $catalog -OutputDirectory $fallback
if ($storage.mode -ne 'inno-wildcard' -or $storage.installFiles -ne 7 -or $storage.aliasCount -ne 0 -or
    (Test-Path -LiteralPath (Join-Path $fallback 'payload-files.iss'))) {
    throw 'A special filename did not select wildcard packaging.'
}

'Inno source mapping passed byte, timestamp, attribute, Unicode destination and wildcard tests.'
