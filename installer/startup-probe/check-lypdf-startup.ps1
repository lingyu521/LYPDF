$ErrorActionPreference = 'Stop'
$stdout = Join-Path $PSScriptRoot 'startup-probe.stdout.log'
$stderr = Join-Path $PSScriptRoot 'startup-probe.stderr.log'
$startParameters = @{
    FilePath = Join-Path $PSScriptRoot 'LYPDF.StartupProbe.exe'
    WorkingDirectory = $PSScriptRoot
    WindowStyle = 'Hidden'
    PassThru = $true
    RedirectStandardOutput = $stdout
    RedirectStandardError = $stderr
}
$process = $null
try {
    $process = Start-Process @startParameters
    [void]$process.Handle
    if (!$process.WaitForExit(15000)) {
        $process.Kill()
        [void]$process.WaitForExit(2000)
        Write-Output '[StartupProbe] timed out after 15 seconds'
        exit 21
    }

    $diagnostic = [string](Get-Content -LiteralPath $stderr -Raw)
    Write-Output ('[StartupProbe] runtime exit={0}' -f $process.ExitCode)
    if ($diagnostic) { Write-Output $diagnostic.Trim() }
    if ($process.ExitCode -eq 0) { exit 0 }
    if ($process.ExitCode -eq -2146233082 -and $diagnostic.Contains("Your Windows doesn't fully support CET")) {
        exit 20
    }
    exit 22
} catch {
    Write-Output ('[StartupProbe] {0}' -f $_.Exception.Message)
    exit 22
} finally {
    if ($process) { $process.Dispose() }
}
