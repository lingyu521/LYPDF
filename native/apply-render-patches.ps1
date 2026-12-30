#Requires -Version 7.4
[CmdletBinding()]
param([Parameter(Mandatory)][string]$SourceDirectory, [switch]$IncludeTests)

$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $SourceDirectory).Path
$lock = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../build-inputs.lock.json') -Raw | ConvertFrom-Json -AsHashtable
# Without an explicit root, git apply silently skips patches inside an enclosing checkout.
$gitArgs = @('-c', 'core.autocrlf=input', '-C', $source, "--git-dir=$source/.git", "--work-tree=$source", 'apply')
$patches = @('lypdf-cold-page-path-bulk.patch', 'lypdf-overlay-gray-source-masks.patch',
             'lypdf-inline-encrypt-trailer.patch', 'lypdf-disable-splice-dump.patch',
             'pdfium-2026-12-backports.1.patch', 'lypdf-large-raw-images.patch',
             'lypdf-page-signatures.patch', 'lypdf-signature-inventory.patch',
             'lypdf-cad-style-prefix.patch', 'lypdf-cad-strokes.patch', 'lypdf-cad-program.patch', 'lypdf-page-memory.patch', 'lypdf-mapped-streams.patch', 'lypdf-next.patch', 'lypdf-cad-segments.patch', 'lypdf-cad-raster.patch', 'lypdf-page-inflate-draw.patch', 'lypdf-stream-window.patch', 'lypdf-compact-paths.patch', 'lypdf-inline-strokes.patch', 'lypdf-readonly-jpeg.patch', 'lypdf-book-residency.patch')
$runtimePatches = $patches
if ($IncludeTests) { $patches += 'lypdf-beta4-regression-tests.patch' }
foreach ($patchName in $patches) {
    $patchPath = Join-Path $PSScriptRoot "patches/$patchName"
    $expected = $lock.native.renderPatchSha256[$patchName] ?? $lock.native.annotationPatchSha256[$patchName] ??
        $lock.native.maintenancePatchSha256[$patchName]
    if (!$expected -or (Get-FileHash -LiteralPath $patchPath).Hash -ne $expected) {
        throw "Unverified native patch: $patchName"
    }
}

# The page patch specializes code introduced by the locked Skia hairline patch.
& (Join-Path $PSScriptRoot 'prepare-fixed-inputs.ps1') -SourceDirectory $source

# Later patches change context used by earlier ones. Only accept the earlier
# patches after checking their complete reverse diff in a private reconstruction.
function Test-LyPdfPatchOverlap([string]$LastPatch, [string[]]$PriorPatches, [switch]$Peel) {
    $last = Join-Path $PSScriptRoot "patches/$LastPatch"
    & git @gitArgs --reverse --check $last 2>$null
    if ($LASTEXITCODE -ne 0) { return $false }
    $scratch = [IO.Directory]::CreateTempSubdirectory('lypdf-verify-')
    try {
        $copy = $scratch.FullName
        foreach ($name in @($LastPatch) + $PriorPatches) {
            foreach ($line in [IO.File]::ReadLines((Join-Path $PSScriptRoot "patches/$name"))) {
                if (!$line.StartsWith('+++ b/')) { continue }
                $member = $line.Substring(6)
                if ($member -notmatch '^[a-zA-Z0-9_./-]+$' -or $member.Contains('..') -or $member.StartsWith('/')) {
                    throw "Unexpected patch member: $member"
                }
                $target = Join-Path $copy $member
                if ([IO.File]::Exists($target)) { continue }
                [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
                [IO.File]::Copy((Join-Path $source $member), $target)
            }
        }
        $verifyArgs = @('-c', 'core.autocrlf=input', '-C', $copy, "--git-dir=$copy/.git", "--work-tree=$copy", 'apply', '--reverse')
        & git @verifyArgs $last
        if ($LASTEXITCODE -ne 0) { throw "Cannot reconstruct source before $LastPatch." }
        foreach ($prior in $PriorPatches) {
            $priorPath = Join-Path $PSScriptRoot "patches/$prior"
            if ($Peel) { & git @verifyArgs $priorPath }
            else { & git @verifyArgs --check $priorPath }
            if ($LASTEXITCODE -ne 0) { throw "Cannot verify $prior underneath $LastPatch." }
        }
        return $true
    } finally {
        $scratch.Delete($true)
    }
}

$cad = @('lypdf-cold-page-path-bulk.patch', 'lypdf-cad-style-prefix.patch', 'lypdf-cad-strokes.patch')
$streams = @('pdfium-2026-12-backports.1.patch')
$verified = @()
# The final patch overlaps both older sets. Unwind the complete runtime
# sequence in reverse order on the private copy, after checking every lock.
# Verify a complete supported prefix, including upgrades from runs.1 and segments.1.
for ($last = $runtimePatches.Count - 1; $last -ge 1; $last--) {
    if (Test-LyPdfPatchOverlap $runtimePatches[$last] ($runtimePatches[($last - 1)..0]) -Peel) {
        $verified = $runtimePatches[0..$last]
        break
    }
    if ($runtimePatches[$last] -eq 'lypdf-next.patch') { break }
}
if (!$verified.Count) {
    if (Test-LyPdfPatchOverlap 'lypdf-cad-program.patch' $cad) { $verified += $cad }
    if (Test-LyPdfPatchOverlap 'lypdf-mapped-streams.patch' $streams) { $verified += $streams }
}

foreach ($patchName in $patches) {
    if ($patchName -in $verified) { continue }
    $patchPath = Join-Path $PSScriptRoot "patches/$patchName"
    & git @gitArgs --reverse --check $patchPath 2>$null
    if ($LASTEXITCODE -eq 0) { continue }
    if ($patchName -eq 'lypdf-overlay-gray-source-masks.patch') {
        $overlay = Join-Path $source 'fpdfsdk/lypdf_overlay.inc'
        $original = [IO.File]::ReadAllBytes($overlay)
        $before = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($original))
        if ($before -eq 'F7DFF83904E7A22D6D0203856E1A4836C29799BCFF0FB693EBBF174D7647C13B') {
            # Only the known CRLF member of df80e0ff77a6. Preserve every non-EOL byte.
            $lf = [Text.Encoding]::Latin1.GetBytes([Text.Encoding]::Latin1.GetString($original).Replace("`r`n", "`n"))
            if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($lf)) -ne 'BBF0E31A6C37D0FBB7D21596ECEAD7061D46213BF67CB1E6DE5A67BFFA5C019D') {
                throw 'Unexpected LYpdfium overlay content after EOL normalization.'
            }
            [IO.File]::WriteAllBytes($overlay, $lf)
        }
    }
    # SkDraw.cpp is also an input to the LF-locked hairline patch.
    # Respect CRLF checkout inputs but never introduce CRLF into Skia.
    $applyArgs = $gitArgs
    & git @applyArgs --check $patchPath
    if ($LASTEXITCODE -ne 0) { throw "$patchName does not match the checked-out LYpdfium source." }
    & git @applyArgs $patchPath
    if ($LASTEXITCODE -ne 0) { throw "Could not apply $patchName." }
    & git @gitArgs --reverse --check $patchPath
    if ($LASTEXITCODE -ne 0) { throw "Could not verify $patchName after application." }
}
