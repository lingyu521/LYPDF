#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
# Use the already-built xUnit DLL and adapter in a process that needs no testhost socket.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [string]$TestDirectory = (Join-Path $PSScriptRoot '../artifacts/build/bin/PdfViewer.Tests/release')
)
$ErrorActionPreference = 'Stop'
$bin = (Resolve-Path -LiteralPath $TestDirectory).Path
$dll = Join-Path $bin 'PdfViewer.Tests.dll'
$sha = (Get-FileHash -LiteralPath $dll).Hash
if (Test-Path -LiteralPath $EvidenceDirectory) { throw 'Use a new evidence directory.' }
$work = (New-Item -ItemType Directory -Path $EvidenceDirectory).FullName
$project = Join-Path $work 'RunTests.csproj'
$proof = Join-Path $work 'result.json'
@'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="xunit.runner.utility.netcoreapp10" HintPath="$(TestBin)\xunit.runner.utility.netcoreapp10.dll" />
    <Reference Include="xunit.abstractions" HintPath="$(TestBin)\xunit.abstractions.dll" />
    <Reference Include="xunit.execution.dotnet" HintPath="$(TestBin)\xunit.execution.dotnet.dll" />
    <Reference Include="PdfViewer.Tests" HintPath="$(TestBin)\PdfViewer.Tests.dll" />
  </ItemGroup>
</Project>
'@ | Set-Content -LiteralPath $project -Encoding utf8
@'
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Xunit.Runners;

string path = Path.Combine(AppContext.BaseDirectory, "PdfViewer.Tests.dll");
string digest = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
if (args.Length != 2 || !digest.Equals(args[1], StringComparison.OrdinalIgnoreCase)) return 3;
var passed = new ConcurrentBag<string>();
var errors = new ConcurrentBag<string>();
var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
using var runner = AssemblyRunner.WithoutAppDomain(path);
runner.OnTestPassed = test => passed.Add(test.TestDisplayName);
runner.OnTestFailed = test => errors.Add(test.TestDisplayName + " " + test.ExceptionMessage);
runner.OnTestSkipped = test => errors.Add(test.TestDisplayName + " skipped: " + test.SkipReason);
runner.OnErrorMessage = error => errors.Add(error.ExceptionMessage);
runner.OnExecutionComplete = result =>
{
    var summary = new { result.TotalTests, result.TestsFailed, result.TestsSkipped, result.ExecutionTime };
    bool ok = result.TotalTests > 0 && result.TestsFailed == 0 && result.TestsSkipped == 0 &&
              errors.IsEmpty && passed.Count == result.TotalTests;
    try
    {
        File.WriteAllText(args[0], JsonSerializer.Serialize(new {
            runner = "xUnit AssemblyRunner", testAssemblySha256 = digest,
            summary, passed = passed.Order().ToArray(), errors, success = ok
        }));
        Console.WriteLine(JsonSerializer.Serialize(summary));
        done.TrySetResult(ok);
    }
    catch (Exception exception) { done.TrySetException(exception); }
};
runner.Start();
return await done.Task.WaitAsync(TimeSpan.FromMinutes(3)) ? 0 : 1;
'@ | Set-Content -LiteralPath (Join-Path $work 'Program.cs') -Encoding utf8
$out = Join-Path $work 'bin-tests'
& dotnet build $project -c Release -o $out "-p:TestBin=$bin" -p:ImportDirectoryBuildProps=false -p:ImportDirectoryBuildTargets=false -p:UseSharedCompilation=false --source $bin -nr:false -v:q
if ($LASTEXITCODE) { throw 'Could not build the offline test runner.' }
# Some sandbox profiles permit creating temp files but not renaming them.
# Keep file tests on the evidence volume and scope the override to the runner.
$testTemp = (New-Item -ItemType Directory -Path (Join-Path $work 'temp')).FullName
$previousTemp, $previousTmp = $env:TEMP, $env:TMP
try {
    $env:TEMP = $env:TMP = $testTemp
    & dotnet (Join-Path $out 'RunTests.dll') $proof $sha
    $runnerStatus = $LASTEXITCODE
} finally {
    $env:TEMP, $env:TMP = $previousTemp, $previousTmp
}
if ($runnerStatus -or !(Test-Path -LiteralPath $proof) -or
    !(Get-Content -LiteralPath $proof -Raw | ConvertFrom-Json).success -or
    (Get-FileHash -LiteralPath $dll).Hash -ne $sha) { throw "Offline tests failed. See $work." }
"OFFLINE_TEST_PROOF=$proof"
