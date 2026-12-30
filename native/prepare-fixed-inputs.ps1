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
# The page optimization edits the body of the fixed hairline patch.
# Only recognize the resulting tree after reconstructing and checking the
# complete patches in a private copy. Never peel in the caller's checkout.
function Test-HairlineUnderPagePatch([string]$Fixed) {
    $verify = @('-C', $source, "--git-dir=$source/.git", "--work-tree=$source",
                '-c', 'core.autocrlf=input', 'apply')
    # The parser patches change context needed to reverse earlier patches.
    # Identify the newest applied suffix, then peel in reverse dependency order.
    $layers = @()
    foreach ($name in 'lypdf-book-residency.patch', 'lypdf-inline-strokes.patch', 'lypdf-compact-paths.patch', 'lypdf-stream-window.patch', 'lypdf-page-inflate-draw.patch') {
        $file = Join-Path $PSScriptRoot "patches/$name"
        if ((Get-FileHash -LiteralPath $file).Hash -ne $lock.native.renderPatchSha256[$name]) {
            throw "Unverified native patch: $name"
        }
        if (!$layers.Count) {
            & git @verify --reverse --check $file 2>$null
            if ($LASTEXITCODE) { continue }
        }
        $layers += $file
    }
    if (!$layers.Count) { return $false }
    $scratch = [IO.Directory]::CreateTempSubdirectory('lypdf-hairline-')
    try {
        $copy = $scratch.FullName
        foreach ($file in ($layers + @($Fixed))) {
            foreach ($line in [IO.File]::ReadLines($file)) {
                if (!$line.StartsWith('+++ b/')) { continue }
                $member = $line.Substring(6)
                if ($member -notmatch '^[a-zA-Z0-9_][a-zA-Z0-9_./-]*$' -or $member.Contains('..')) {
                    throw "Unexpected patch member: $member"
                }
                $target = Join-Path $copy $member
                if ([IO.File]::Exists($target)) { continue }
                [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
                [IO.File]::Copy((Join-Path $source $member), $target)
            }
        }
        $reverse = @('-C', $copy, "--git-dir=$copy/.git", "--work-tree=$copy",
                     '-c', 'core.autocrlf=input', 'apply', '--reverse')
        foreach ($layer in $layers) {
            & git @reverse $layer
            if ($LASTEXITCODE) { throw 'Cannot reconstruct Skia hairline input.' }
        }
        & git @reverse --check $Fixed
        if ($LASTEXITCODE) { throw 'Skia hairline under page patch does not match.' }
        return $true
    } finally {
        $scratch.Delete($true)
    }
}
$patch = [IO.Path]::GetTempFileName()
try {
    [IO.File]::WriteAllBytes($patch, $skia)
    $options = @('-C', $source, "--git-dir=$source/.git", "--work-tree=$source",
                 '-c', 'core.autocrlf=false', 'apply')
    & git @options --reverse --check $patch 2>$null
    if ($LASTEXITCODE -ne 0 -and !(Test-HairlineUnderPagePatch $patch)) {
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
