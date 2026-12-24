#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [string]$RestrictedFixture
)
$ErrorActionPreference = 'Stop'
$bin = (Resolve-Path -LiteralPath $CandidateDirectory).Path
if (Test-Path -LiteralPath $EvidenceDirectory) { throw 'Use a new evidence directory.' }
$work = (New-Item -ItemType Directory -Path $EvidenceDirectory).FullName
$project = Join-Path $work 'Check.csproj'
'<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0-windows7.0</TargetFramework>
    <PlatformTarget>x64</PlatformTarget>
    <OutputType>Exe</OutputType>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <NuGetAudit>false</NuGetAudit>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="PdfViewer.Core" HintPath="$(Bin)\PdfViewer.Core.dll" />
    <Reference Include="PdfViewer.Services" HintPath="$(Bin)\PdfViewer.Services.dll" />
  </ItemGroup>
</Project>' | Set-Content -LiteralPath $project -Encoding utf8
Copy-Item -LiteralPath "$PSScriptRoot/../src/PdfViewer.Tests/WatermarkFixture.cs" -Destination $work
Copy-Item -LiteralPath "$PSScriptRoot/tests/WatermarkScenarios.cs" -Destination $work
$out = Join-Path $work 'program'
dotnet build $project -c Release -o $out "-p:Bin=$bin" -p:RestoreIgnoreFailedSources=true -v:q
if ($LASTEXITCODE) { throw 'Watermark scenario build failed.' }
$native = (Get-Content -LiteralPath "$PSScriptRoot/../native/active-runtime.json" -Raw | ConvertFrom-Json).directory
foreach ($lib in Get-ChildItem -LiteralPath "$PSScriptRoot/../native/$native" -Filter '*.dll' -File) {
    $file = Join-Path $bin $lib.Name
    if ((Get-FileHash -LiteralPath $file).Hash -ne (Get-FileHash -LiteralPath $lib.FullName).Hash) { throw 'Unexpected engine.' }
    Copy-Item -LiteralPath $file -Destination $out
}
if ($RestrictedFixture) { Copy-Item -LiteralPath $RestrictedFixture -Destination (Join-Path $work 'restricted.pdf') }
& (Join-Path $out 'Check.exe') $work
if ($LASTEXITCODE) { throw "Watermark scenarios failed. See $work." }
