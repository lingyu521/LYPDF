
#Requires -Version 7.4
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Output)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$projects = @(Get-ChildItem -LiteralPath (Join-Path $root 'src'),(Join-Path $root 'installer\startup-probe') -File -Recurse -Filter *.csproj |
    Where-Object FullName -NotMatch '\\(obj|bin)\\' | Sort-Object FullName)
$patterns = [ordered]@{
    IlLabel = '\b(?:end_)?IL_[0-9A-Fa-f]+\b'
    EscapedSynthetic = '_003[CcEe]|_003[cCeE]|_0024|__PrivateImplementationDetails'
    InlineArrayLowering = '\bInlineArray\d+\b'
    ManualInterpolationLowering = '\b(?:DefaultInterpolatedStringHandler|FormattableStringFactory\.Create)\b'
    EmptyRecordClone = '\bwith\s*\{\s*\}'
    ExplicitListSpan = '\bCollectionsMarshal\.AsSpan\b'
    FixedListLowering = '\bCollectionsMarshal\.SetCount\b'
    NoOp = '(?m)^\s*_ = \d+;\s*$'
    LiteralBranch = '\bif\s*\(\s*(?:true|false|1\s*==\s*0|0\s*!=\s*0)\s*\)|(?:\|\||&&)\s*1\s*==\s*0'
}
$byProject = [ordered]@{}
$files = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
Push-Location -LiteralPath $root
try {
    foreach ($project in $projects) {
        $json = & dotnet msbuild $project.FullName -nologo -v:q -getItem:Compile -p:Configuration=Release
        if ($LASTEXITCODE -ne 0) { throw "Could not evaluate Compile items for $($project.Name)." }
        $compiled = @(($json -join [Environment]::NewLine | ConvertFrom-Json).Items.Compile |
            ForEach-Object FullPath | Where-Object {$_ -like '*.cs' -and (Test-Path -LiteralPath $_)} | Sort-Object -Unique)
        $byProject[[IO.Path]::GetRelativePath($root,$project.FullName)] = $compiled.Count
        foreach ($path in $compiled) { [void]$files.Add($path) }
    }
} finally { Pop-Location }
$hits = foreach ($path in $files | Sort-Object) {
    $code = Get-Content -LiteralPath $path -Raw
    foreach ($entry in $patterns.GetEnumerator()) {
        $matches = [regex]::Matches($code,$entry.Value)
        if ($matches.Count) {
            [ordered]@{ category=$entry.Key; file=[IO.Path]::GetRelativePath($root,$path); count=$matches.Count }
        }
    }
}
$totals = [ordered]@{}
foreach ($category in $patterns.Keys) {
    $rows = @($hits | Where-Object category -eq $category)
    $total = ($rows | Measure-Object -Property count -Sum).Sum
    $totals[$category]=[ordered]@{files=$rows.Count; occurrences=[int]$total}
}
[ordered]@{ projects=$byProject; uniqueCompileFiles=$files.Count; patterns=$patterns; totals=$totals; hits=@($hits) } |
    ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $Output -Encoding utf8
$totals | ConvertTo-Json -Depth 4
