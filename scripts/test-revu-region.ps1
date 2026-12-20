#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
# Optional PDF display comparison with a separately licensed Revu scripting installation.
# Coordinates are in the exported bitmap, measured from the top left.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$RevuDirectory,
    [Parameter(Mandatory)][string]$Before,
    [Parameter(Mandatory)][string]$After,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [Parameter(Mandatory)][ValidateRange(1,100000)][int]$Page,
    [Parameter(Mandatory)][ValidateRange(1,8192)][int]$Width,
    [Parameter(Mandatory)][ValidateRange(1,8192)][int]$Height,
    [Parameter(Mandatory)][ValidateCount(4,4)][int[]]$Region,
    [ValidateRange(0,1000000)][int]$MaxDifferentPixels = 0
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$engine = (Resolve-Path -LiteralPath (Join-Path $RevuDirectory 'ScriptEngine.exe')).Path
$files = @((Get-Item -LiteralPath $Before).FullName, (Get-Item -LiteralPath $After).FullName)
$out = [IO.Path]::GetFullPath($EvidenceDirectory)
if (Test-Path -LiteralPath $out) { throw 'Use a new evidence directory.' }
$x,$y,$w,$h = $Region
if ($x -lt 0 -or $y -lt 0 -or $w -lt 1 -or $h -lt 1 -or $w*$h -gt 1000000 -or
    $x+$w -gt $Width -or $y+$h -gt $Height) { throw 'Invalid inspection rectangle.' }
[void][IO.Directory]::CreateDirectory($out)
$steps = @()
$png = @("$out/before.png", "$out/after.png")
$hashes = @($files | ForEach-Object { (Get-FileHash -LiteralPath $_).Hash })
foreach ($i in 0..1) {
    if ([IO.Path]::GetExtension($files[$i]) -ne '.pdf' -or $files[$i] -match '["\r\n]') { throw 'A PDF is required.' }
    $steps += @(('Open("' + $files[$i] + '")'), 'PageCount()',
        ('Thumbnail(' + $Width + ', ' + $Height + ', "' + $png[$i] + '", " Page 001", "' + $Page + '", false)'), 'Close()')
}
& $engine @steps *> "$out/revu.log"
if ($LASTEXITCODE -ne 0) { throw 'Revu export failed.' }
$images = @()
try {
    foreach ($i in 0..1) {
        if ((Get-FileHash -LiteralPath $files[$i]).Hash -ne $hashes[$i]) { throw 'Input file changed.' }
        $images += [Drawing.Bitmap]::new($png[$i])
        if ($images[$i].Width -ne $Width -or $images[$i].Height -ne $Height) { throw 'Unexpected bitmap dimensions.' }
    }
    $changed = 0
    $first = $images[0].GetPixel($x,$y).ToArgb()
    $uniform = $true
    for ($j = $y; $j -lt $y+$h; ++$j) {
        for ($k = $x; $k -lt $x+$w; ++$k) {
            $p = $images[0].GetPixel($k,$j).ToArgb()
            if ($p -ne $first) { $uniform = $false }
            if ($p -ne $images[1].GetPixel($k,$j).ToArgb()) { ++$changed }
        }
    }
    $ok = !$uniform -and $changed -le $MaxDifferentPixels
    @{ Passed=$ok; Page=$Page; Width=$Width; Height=$Height; Region=$Region; Changed=$changed
       MaxDifferentPixels=$MaxDifferentPixels; UniformReference=$uniform; Sha256=$hashes } |
        ConvertTo-Json | Set-Content -LiteralPath "$out/region.json"
    if (!$ok) { throw "Check reference or changed pixels ($changed). See $out" }
    "REVU_REGION_PASSED=$changed"
} finally {
    foreach ($bitmap in $images) { $bitmap.Dispose() }
}
