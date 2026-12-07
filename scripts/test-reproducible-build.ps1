#Requires -Version 7.0
[CmdletBinding()]
param([string]$EvidenceDirectory)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$root = Split-Path -Parent $PSScriptRoot
if (!$EvidenceDirectory) {
    $EvidenceDirectory = Join-Path $root ('artifacts\verification\repro-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
}
if (Test-Path -LiteralPath $EvidenceDirectory) { throw "Build evidence directory already exists: $EvidenceDirectory" }
[void][IO.Directory]::CreateDirectory($EvidenceDirectory)
$archive = Join-Path $EvidenceDirectory 'source.zip'
$commit = & git -C $root rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw 'Commit the local source baseline first.' }
& git -C $root archive --format=zip "--output=$archive" $commit
if ($LASTEXITCODE -ne 0) { throw 'Could not archive the source baseline.' }

$lock = Get-Content -LiteralPath (Join-Path $root 'build-inputs.lock.json') -Raw | ConvertFrom-Json -AsHashtable
$results = @(
    foreach ($checkout in @('checkout-a', 'checkout-b')) {
        $directory = Join-Path $EvidenceDirectory $checkout
        Expand-Archive -LiteralPath $archive -DestinationPath $directory
        foreach ($relative in @($lock.native.directory)) {
            $source = Join-Path $root $relative
            $target = Join-Path $directory $relative
            & robocopy.exe $source $target /E /XJ /NFL /NDL /NJH /NJS /NP /R:1 /W:1 | Out-Host
            if ($LASTEXITCODE -ge 8) { throw "Could not restore $relative into $checkout." }
        }
        $proof = & (Join-Path $directory 'scripts\verify-build-inputs.ps1')
        $log = Join-Path $EvidenceDirectory "$checkout.log"
        Push-Location -LiteralPath $directory
        try {
            & dotnet build .\LYPDF.slnx -c Release -m:1 -nr:false -v:minimal -p:UseSharedCompilation=false -p:NuGetAudit=false -p:RestoreLockedMode=true *> $log
            if ($LASTEXITCODE -ne 0) {
                Get-Content -LiteralPath $log -Tail 20 | Out-Host
                throw "Independent build failed. See $log."
            }
        } finally {
            Pop-Location
        }
        $hashes = [ordered]@{}
        $bins = Join-Path $directory 'artifacts\build\bin'
        foreach ($project in Get-ChildItem -LiteralPath (Join-Path $directory 'src') -Filter '*.csproj' -File -Recurse | Sort-Object Name) {
            foreach ($extension in @('dll', 'pdb')) {
                $file = @(Get-ChildItem -LiteralPath (Join-Path $bins $project.BaseName) -File -Depth 1 -Filter "$($project.BaseName).$extension")
                if ($file.Count -ne 1) { throw "Expected one managed output for $($project.BaseName).$extension" }
                $hashes["$($project.BaseName).$extension"] = (Get-FileHash -LiteralPath $file[0].FullName).Hash
            }
        }
        Write-Host "Built $checkout from $commit ($($hashes.Count) managed outputs)."
        [pscustomobject]@{ checkout = $checkout; hashes = $hashes; inputLockSha256 = $proof.lockSha256 }
    }
)

$different = @($results[0].hashes.Keys | Where-Object { $results[0].hashes[$_] -ne $results[1].hashes[$_] })
$result = Join-Path $EvidenceDirectory 'reproducible-build.json'
[ordered]@{
    passed = $different.Count -eq 0
    sourceCommit = $commit
    sdk = $lock.sdk
    mismatches = $different
    checkouts = $results
} | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $result -Encoding utf8
if ($different.Count) { throw "Reproducibility mismatch: $($different -join ', '). See $result." }
"REPRODUCIBLE_MANAGED_OUTPUTS=$($results[0].hashes.Count)"
"REPRODUCIBILITY_PROOF=$result"
