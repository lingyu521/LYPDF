#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
# Exercises Core in a separate, offline process. Use unsigned test fixtures only.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [Parameter(Mandatory)][string]$FixturePdf,
    [switch]$LegacyBaseline
)

$ErrorActionPreference = 'Stop'
$bundle = (Resolve-Path -LiteralPath $CandidateDirectory).Path
$source = (Resolve-Path -LiteralPath $FixturePdf).Path
$hash = (Get-FileHash -LiteralPath $source).Hash
if (Test-Path -LiteralPath $EvidenceDirectory) { throw 'Choose a fresh evidence directory.' }
$root = (New-Item -ItemType Directory -Path $EvidenceDirectory).FullName
$run = Join-Path $root 'probe'
$proj = Join-Path $root 'MemoryProbe.csproj'
@'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <ImplicitUsings>enable</ImplicitUsings>
    <UseAppHost>false</UseAppHost>
    <UseSharedCompilation>false</UseSharedCompilation>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="PdfViewer.Core" HintPath="PdfViewer.Core.dll"/>
  </ItemGroup>
</Project>
'@ | Set-Content -LiteralPath $proj -Encoding utf8
@'
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using PdfViewer;

var source = args[0];
var target = args[1];
using var gate = PdfiumGate.Enter();
PdfiumNative.FPDF_InitLibrary();
try
{
    using var doc = new PdfDocument(source);
    if (doc.HasSignatures || !doc.AllowsEditRecovery)
        throw new InvalidOperationException("Use an unsigned, unencrypted test fixture.");
    var original = doc.GetOriginalSha256();
    string[] before = Pages(doc);
    int page = doc.PageCount / 2;
    int rotation = (doc.GetPageRotation(page) + 1) % 4;
    doc.SetPageRotation(page, rotation);
    using var process = Process.GetCurrentProcess();
    long start = GC.GetAllocatedBytesForCurrentThread();
    var timer = Stopwatch.StartNew();
#if BASELINE
    using var temp = new MemoryStream();
    if (!PdfiumSave.SaveTo(doc.DocPtr, temp).ok) throw new IOException("Save failed.");
    byte[] bytes = temp.ToArray();
    using var saved = new PdfDocument(bytes, target);
    const string mode = "legacy";
#else
    using var saved = doc.CreateSavedSnapshot(target, "Save failed.");
    const string mode = "snapshot";
#endif
    string expectedHash = saved.GetOriginalSha256();
    using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
    {
#if BASELINE
        output.Write(bytes);
#else
        saved.WriteOriginalTo(output);
#endif
        output.Flush(true);
    }
    timer.Stop();
    long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
    process.Refresh();
    long peak = process.PeakWorkingSet64;
#if !BASELINE
    using var unchanged = doc.CreateOriginalSnapshot(source);
    doc.Dispose();
    if (unchanged.GetOriginalSha256() != original || !before.SequenceEqual(Pages(unchanged)))
        throw new IOException("Original snapshot lost data when the source was disposed.");
#endif
    if (saved.GetPageRotation(page) != rotation || saved.PageCount != before.Length)
        throw new IOException("The saved page count or edit is incorrect.");
    string[] after = Pages(saved);
    if (before.Where((hash, i) => i != page && hash != after[i]).Any())
        throw new IOException("An unaffected page changed.");
    using var reread = new PdfDocument(target);
    if (reread.GetOriginalSha256() != expectedHash || reread.GetPageRotation(page) != rotation ||
        !after.SequenceEqual(Pages(reread)))
        throw new IOException("Disk file differs from the verified snapshot.");
    Console.WriteLine(JsonSerializer.Serialize(new {
        mode, inputBytes = new FileInfo(source).Length, outputBytes = new FileInfo(target).Length,
        pages = before.Length, rotatedIndex = page, rotation, allocated, peak,
        elapsedMs = timer.Elapsed.TotalMilliseconds, outputSha256 = expectedHash,
        thumbnailHashes = after
    }));
}
finally { PdfiumNative.FPDF_DestroyLibrary(); }

static string[] Pages(PdfDocument document) =>
    Enumerable.Range(0, document.PageCount).Select(i =>
        Convert.ToHexString(SHA256.HashData(document.RenderThumbnail(i, 160).Pixels))).ToArray();
'@ | Set-Content -LiteralPath (Join-Path $root 'Program.cs') -Encoding utf8

$core = Join-Path $bundle 'PdfViewer.Core.dll'
Copy-Item -LiteralPath $core -Destination $root
$mode = if ($LegacyBaseline) { 'BASELINE' } else { 'SNAPSHOT' }
$build = @('build', $proj, '-c', 'Release', '--output', $run, '--source', $root,
    '-p:ImportDirectoryBuildProps=false', '-p:ImportDirectoryBuildTargets=false', "-p:DefineConstants=$mode")
& dotnet @build *> (Join-Path $root 'build.log')
if ($LASTEXITCODE) { throw "Build failed. See $root/build.log" }
foreach ($native in @('LYpdfium.dll', 'skia.dll', 'icuuc.dll', 'libc++.dll', 'Clipper2Lib.dll')) {
    Copy-Item -LiteralPath (Join-Path $bundle $native) -Destination $run
}
Get-ChildItem -LiteralPath $bundle -Filter 'third_party*.dll' | Copy-Item -Destination $run
$target = Join-Path $root 'roundtrip.pdf'
$output = & dotnet (Join-Path $run 'MemoryProbe.dll') $source $target
if ($LASTEXITCODE -ne 0) { throw "Native save probe failed ($LASTEXITCODE)." }
$result = $output | ConvertFrom-Json
if ((Get-FileHash -LiteralPath $source).Hash -ne $hash -or $result.outputSha256 -ne (Get-FileHash -LiteralPath $target).Hash) {
    throw 'Source or staged hash changed.'
}
$result | Add-Member -NotePropertyName inputSha256 -NotePropertyValue $hash
$result | Add-Member -NotePropertyName coreSha256 -NotePropertyValue (Get-FileHash -LiteralPath $core).Hash
$result | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $root 'snapshot-memory.json') -Encoding utf8
$result | Select-Object mode, pages, inputBytes, outputBytes, allocated, peak, elapsedMs
