#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$Drawing,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [switch]$AllPages,
    [switch]$FreshDirectory,
    [switch]$TraceStartup
)
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $CandidateDirectory).Path
$CandidateDirectory = $source
$work = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($EvidenceDirectory)
if (Test-Path -LiteralPath $work) { throw 'Use a new evidence directory.' }
if ($FreshDirectory) {
    $relative = [IO.Path]::GetRelativePath($source, $work)
    if (![IO.Path]::IsPathRooted($relative) -and !$relative.StartsWith('..\')) {
        throw 'Fresh launch evidence must be outside the candidate.'
    }
    # Copy the whole staged program, including hosts and resources. Do not launch it
    # or pre-load any candidate assembly before starting the timed process.
    $CandidateDirectory = Join-Path $work 'reader'
    $PSNativeCommandUseErrorActionPreference = $false
    & robocopy $source $CandidateDirectory /E /XJ /R:1 /W:1 /XD _qa /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -notin 0,1) { throw "Cannot make a fresh reader copy (robocopy $LASTEXITCODE)." }
    $global:LASTEXITCODE = 0
}
[void][IO.Directory]::CreateDirectory($work)
$exe = (Resolve-Path -LiteralPath (Join-Path $CandidateDirectory 'LYPDF.WinUI.exe')).Path
$inputFile = Join-Path $work 'sample.pdf'
Copy-Item -LiteralPath $Drawing -Destination $inputFile
$hash = (Get-FileHash -LiteralPath $inputFile).Hash
$start = [Diagnostics.ProcessStartInfo]::new($exe)
$start.WorkingDirectory = $CandidateDirectory
$start.UseShellExecute = $false
$start.WindowStyle = 'Hidden'
foreach ($arg in @('--new-window','--selftest-ui-zoom-latency',$inputFile)) { $start.ArgumentList.Add($arg) }
$start.Environment['LYPDF_ZOOM_LATENCY_FIXTURES'] = $work
$start.Environment['LYPDF_READING_SPEED'] = '1'
$start.Environment['LYPDF_READING_ALL_PAGES'] = [int]$AllPages.IsPresent
$launch = [Diagnostics.Stopwatch]::GetTimestamp()
$start.Environment['LYPDF_READING_START'] = $launch.ToString()
$proc = [Diagnostics.Process]::Start($start)
try {
    $spawnMs = [Diagnostics.Stopwatch]::GetElapsedTime($launch).TotalMilliseconds
    if ($TraceStartup) {
        # Diagnostic run only. Never inspect a different process or record absolute
        # paths. A sample bounds when an image became visible, not its CPU cost.
        $sampled = [Collections.Generic.List[object]]::new()
        $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        $root = [IO.Path]::TrimEndingDirectorySeparator($CandidateDirectory) + '\'
        while (!$proc.HasExited -and [Diagnostics.Stopwatch]::GetElapsedTime($launch).TotalSeconds -lt 40 -and
            !(Test-Path -LiteralPath "$work/reading-speed.json")) {
            try {
                $proc.Refresh()
                $loaded = foreach ($image in $proc.Modules) {
                    if ($image.FileName.StartsWith($root, [StringComparison]::OrdinalIgnoreCase) -and $seen.Add($image.ModuleName)) {
                        $image.ModuleName
                    }
                }
                $sampled.Add([pscustomobject]@{
                    elapsedMs = [int][Diagnostics.Stopwatch]::GetElapsedTime($launch).TotalMilliseconds
                    cpuMs = [int]$proc.TotalProcessorTime.TotalMilliseconds
                    newLocalModules = $loaded -join ','
                })
            } catch [System.ComponentModel.Win32Exception], [System.InvalidOperationException] {
                # Module enumeration may race process initialization or shutdown.
                if ($proc.HasExited) { break }
            }
            Start-Sleep -Milliseconds 40
        }
        $sampled | Export-Csv -LiteralPath "$work/modules.csv" -NoTypeInformation
    }
    if (!$proc.WaitForExit(240000)) { throw "Timeout in $work" }
    $r = Get-Content -LiteralPath "$work/reading-speed.json" -Raw | ConvertFrom-Json
    if ($proc.ExitCode -ne 0 -or !$r.Passed) { throw "Reading speed probe failed. $($r.Error)" }
    $pages = if ($AllPages) { $r.opening.pages } else { 1 }
    if ($r.entries.Count -ne 7 * $pages -or $hash -ne (Get-FileHash -LiteralPath $inputFile).Hash) {
        throw 'Incomplete wheel sequence or changed input.'
    }
    $assemblyHash = (Get-FileHash -LiteralPath "$CandidateDirectory/LYPDF.WinUI.dll").Hash
    if ($assemblyHash -ne (Get-FileHash -LiteralPath "$source/LYPDF.WinUI.dll").Hash -or
        $hash -ne (Get-FileHash -LiteralPath $Drawing).Hash -or $r.opening.openMs -lt $spawnMs) {
        throw 'Input or candidate changed, or launch clock is invalid.'
    }
    # Hash after the run so the measurement never preloads the candidate modules.
    $modules = [ordered]@{}
    foreach ($name in 'LYpdfium.dll','pdfium.dll','skia.dll','Microsoft.Windows.SDK.NET.dll','Microsoft.WinUI.dll') {
        $original = Join-Path $source $name
        $used = Join-Path $CandidateDirectory $name
        if (!(Test-Path -LiteralPath $original) -and !(Test-Path -LiteralPath $used)) { continue }
        $modules[$name] = (Get-FileHash -LiteralPath $used).Hash
        if ((Get-FileHash -LiteralPath $original).Hash -ne $modules[$name]) { throw "Module differs from baseline: $name" }
    }
    [ordered]@{modules=$modules;inputSha256=$hash; desktopSha256=$assemblyHash; freshDirectory=$FreshDirectory.IsPresent; tracing=$TraceStartup.IsPresent
        spawnMs=$spawnMs; executableSha256=(Get-FileHash -LiteralPath $exe).Hash
        runtimeConfigSha256=(Get-FileHash -LiteralPath "$CandidateDirectory/LYPDF.WinUI.runtimeconfig.json").Hash} |
        ConvertTo-Json | Set-Content -LiteralPath "$work/identity.json"
    "READING_SPEED_PASSED=$work openMs=$($r.opening.openMs) frames=$($r.entries.Count)"
} finally {
    if (!$proc.HasExited) { $proc.Kill($true) }
    $proc.Dispose()
}
