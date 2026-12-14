#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
[CmdletBinding()]
param([Parameter(Mandatory)][string]$SourceDirectory, [switch]$RunTests)

$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $SourceDirectory).Path

# Git archive of df80e0ff77a6 used CRLF for these four entries. Accept only
# the two known representations. Never normalize arbitrary PDFs or patches.
$lock = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../build-inputs.lock.json') -Raw | ConvertFrom-Json -AsHashtable
$entries = $lock.native.archiveLineEndings
function Read-LockedLf([string]$RelativePath) {
    $crlfHash = $entries[$RelativePath].crlf
    $lfHash = $entries[$RelativePath].lf
    $path = Join-Path $source $RelativePath
    if ((Get-Item -LiteralPath $path).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
        throw "Unexpected link: $RelativePath"
    }
    $data = [IO.File]::ReadAllBytes($path)
    $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($data))
    if ($hash -eq $LfHash) { return ,$data }
    if ($hash -ne $CrLfHash) { throw "Unexpected native input: $RelativePath" }
    $lf = [Text.Encoding]::Latin1.GetBytes([Text.Encoding]::Latin1.GetString($data).Replace("`r`n", "`n"))
    if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($lf)) -ne $LfHash) {
        throw "LF conversion failed: $RelativePath"
    }
    return ,$lf
}

$skia = Read-LockedLf 'patches/skia-hairline-raster.patch'
$pending = @{}
if ($RunTests) {
    foreach ($name in 'parser_rebuildxref_correct.pdf', 'hello_world.pdf', 'rectangles.pdf') {
        $path = "testing/resources/$name"
        $data = Read-LockedLf $path
        if ((Get-FileHash -LiteralPath (Join-Path $source $path)).Hash -ne $entries[$path].lf) {
            $pending[$path] = $data
        }
    }
}
$patch = [IO.Path]::GetTempFileName()
try {
    [IO.File]::WriteAllBytes($patch, $skia)
    $options = @('-C', $source, "--git-dir=$source/.git", "--work-tree=$source",
                 '-c', 'core.autocrlf=false', 'apply')
    & git @options --reverse --check $patch 2>$null
    if ($LASTEXITCODE -ne 0) {
        & git @options --check $patch
        if ($LASTEXITCODE) { throw 'Skia hairline patch does not match the dependency.' }
        & git @options $patch
        if ($LASTEXITCODE) { throw 'Could not apply Skia hairline patch.' }
        & git @options --reverse --check $patch
        if ($LASTEXITCODE) { throw 'Skia hairline patch verification failed.' }
    }
} finally {
    Remove-Item -LiteralPath $patch -Force
}
foreach ($path in $pending.Keys) {
    [IO.File]::WriteAllBytes((Join-Path $source $path), $pending[$path])
}
