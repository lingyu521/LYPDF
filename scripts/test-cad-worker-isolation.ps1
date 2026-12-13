#Requires -Version 7.4
param([Parameter(Mandatory)][string]$CandidateDirectory, [Parameter(Mandatory)][string]$EvidenceDirectory,
      [string]$OnlineFixtureDirectory)
$ErrorActionPreference = 'Stop'
if(Test-Path -LiteralPath $EvidenceDirectory){throw 'Choose a fresh evidence directory'}
[void][IO.Directory]::CreateDirectory($EvidenceDirectory)
$source = Join-Path $EvidenceDirectory 'fixture'
[void][IO.Directory]::CreateDirectory($source)
$services=[Security.SecurityElement]::Escape((Join-Path $CandidateDirectory 'PdfViewer.Services.dll'))
$core=[Security.SecurityElement]::Escape((Join-Path $CandidateDirectory 'PdfViewer.Core.dll'))
$acad=[Security.SecurityElement]::Escape((Join-Path $CandidateDirectory 'ACadSharp.dll'))
@"
<Project Sdk="Microsoft.NET.Sdk">
<PropertyGroup><AssemblyName>CadIsolationFixture</AssemblyName><TargetFramework>net10.0-windows7.0</TargetFramework><OutputType>Exe</OutputType><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup>
<ItemGroup><Reference Include="PdfViewer.Services"><HintPath>$services</HintPath></Reference><Reference Include="PdfViewer.Core"><HintPath>$core</HintPath></Reference><Reference Include="ACadSharp"><HintPath>$acad</HintPath></Reference></ItemGroup>
</Project>
"@ | Set-Content -LiteralPath (Join-Path $source 'fixture.csproj')
@'
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ACadSharp.Entities;
using ACadSharp.IO;
using Microsoft.Win32.SafeHandles;
using PdfViewer;
using PdfViewer.Cad;
using PdfViewer.Services.Cad;

internal static class Fixture
{
    static string Base => AppContext.BaseDirectory;
    static string Mode => Path.Combine(Base, "mode.txt");
    static string Ready => Path.Combine(Base, "ready.txt");
    static string Release => Path.Combine(Base, "release.txt");
    static async Task<int> Main(string[] args)
    {
        if (args[0] == "--job-stdin") return await FakeWorkerAsync();
        if (args[0] == "--hold-for-dump") { await Task.Delay(30000); return 0; }

        string directory = args[0];
        string source = Path.Combine(directory, "source.pdf");
        WriteFixturePdf(source);
        File.Copy(source, Path.Combine(directory, "other.pdf"));
        string hash = Hash(source);
        using var diagnostics = ReliabilityDiagnostics.Start(Path.Combine(directory, "diagnostics"))!;
        var policy = new CadWorkerLimits(TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(700), TimeSpan.FromSeconds(8), TimeSpan.FromMilliseconds(650));
        var options = new CadExportOptions { Pages = [0], Format = CadExportFormat.Dxf, Scale = 1, PageBlocks = false };
        string fake = Environment.ProcessPath!;
        string output = Path.Combine(directory, "attempt.dxf");
        var checks = new List<string>();
        var unexpectedExits = new List<int>();
        void UnexpectedExit(int code, DateTimeOffset occurredAt) => unexpectedExits.Add(code);

        foreach (var (mode, code) in new[] {
            ("startup", "worker_start_timeout"), ("idle", "worker_idle_timeout"), ("exit", "worker_exit_timeout"),
            ("total", "worker_total_timeout"), ("oversize", "worker_protocol"), ("crash", "native_failure"),
            ("bad-terminal", "worker_protocol"), ("malformed-exit", "worker_protocol"),
            ("reported-error", "invalid_options"), ("unknown-exit", "native_failure"), ("os-failfast", "native_failure")})
        {
            File.Delete(Ready);
            File.WriteAllText(Mode, mode);
            unexpectedExits.Clear();
            var chosen = mode switch
            {
                "total" => policy with { Overall = TimeSpan.FromSeconds(2.4) },
                "os-failfast" => policy with { Startup = TimeSpan.FromSeconds(5), Inactivity = TimeSpan.FromSeconds(4) },
                _ => policy
            };
            Stopwatch timer = Stopwatch.StartNew();
            try
            {
                await new CadConversionWorkerClient(fake, chosen).ExportAsync(source, output, options, onUnexpectedExit: UnexpectedExit);
                throw new InvalidOperationException(mode + " was unexpectedly committed.");
            }
            catch (CadConversionException error) when (error.Code == code) { }
            Check(timer.Elapsed < TimeSpan.FromSeconds(12), mode + " exceeded cleanup time");
            VerifyNoOutput(output, source, hash);
            CheckWorkerStopped();
            bool expectedExit = mode is "crash" or "unknown-exit" or "os-failfast";
            Check(unexpectedExits.Count == (expectedExit ? 1 : 0), "Wrong online capture classification: " + mode);
            if (mode == "os-failfast") Check(unexpectedExits[0] < 0, "FailFast yielded no abnormal Windows exit status");
            checks.Add(mode);
            Console.WriteLine("PASS " + mode + " (" + Math.Round(timer.Elapsed.TotalMilliseconds) + " ms)");
        }

        unexpectedExits.Clear();
        File.Delete(Ready);
        File.WriteAllText(Mode, "idle");
        using (var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
        {
            Task<CadExportResult> pending = new CadConversionWorkerClient(fake, policy with { Inactivity = TimeSpan.FromSeconds(5) })
                .ExportAsync(source, output, options, cancellationToken: cancel.Token, onUnexpectedExit: UnexpectedExit);
            await WaitForFileAsync(Ready);
            cancel.Cancel();
            try { await pending; throw new InvalidOperationException("Expected cancellation."); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        }
        CheckWorkerStopped();
        VerifyNoOutput(output, source, hash);
        Check(unexpectedExits.Count == 0, "User cancellation generated a report candidate");
        checks.Add("cancellation");

        var actual = new CadConversionWorkerClient(args[1]);
        foreach (CadExportFormat format in new[] { CadExportFormat.Dxf, CadExportFormat.Dwg })
        {
            string name = Path.Combine(directory, format == CadExportFormat.Dxf ? "verified-dxf.dxf" : "verified-dwg.dwg");
            var converted = await actual.ExportAsync(source, name, options with { Format = format }, onUnexpectedExit: UnexpectedExit);
            Check(unexpectedExits.Count == 0, "The successful CAD worker produced an online report");
            byte[] bytes = File.ReadAllBytes(name);
            Check(bytes.Length > 128 && converted.EntityCount > 0 && File.Exists(converted.ReportPath) && Hash(source) == hash,
                "Real CAD export did not commit the drawing/report or source changed: " + format);
            try { await actual.ExportAsync(source, name, options with { Format = format }); throw new InvalidOperationException("Overwrote output."); }
            catch (CadConversionException error) when (error.Code == "output_exists") { }
            Check(File.ReadAllBytes(name).SequenceEqual(bytes), "Overwrote existing CAD output");
            checks.Add("real-" + format);
            Console.WriteLine("PASS real " + format + ", " + converted.EntityCount + " entities");
            await VerifyPageBordersAsync(actual, source, directory, format, checks);
        }

        await Task.Delay(300);
        string zip = Path.Combine(directory, "cad-diagnostic-proof.zip");
        diagnostics.Export(zip);
        using (var packed = ZipFile.OpenRead(zip))
        using (var report = new StreamReader(packed.GetEntry("diagnostics.json")!.Open()))
        {
            string rendered = await report.ReadToEndAsync();
            foreach (string kind in new[] { "StartupTimeout","IdleTimeout","ExitTimeout","TotalTimeout","Protocol","CallerCancellation","WorkerExit" })
                Check(rendered.Contains(kind, StringComparison.Ordinal), "Missing diagnostic reason " + kind);
            Check(rendered.Contains("-1073741819", StringComparison.Ordinal) && !rendered.Contains("source.pdf", StringComparison.Ordinal),
                "Native exit code missing or source leaked");
        }
        TestCrashDump(directory);
        File.WriteAllText(Path.Combine(directory, "cad-service-proof.json"),
            JsonSerializer.Serialize(new { Passed = true, Cases = checks, DiagnosticReasons = true, MiniDumpExport = true, OnlineExitClassification = true, OriginalSha256 = hash }, new JsonSerializerOptions {WriteIndented = true}));
        return 0;
    }

    static async Task VerifyPageBordersAsync(CadConversionWorkerClient client, string source, string directory,
        CadExportFormat format, List<string> checks)
    {
        foreach (bool blocks in new[] { false, true })
        {
            const double scale = 2;
            const double paperGap = 12;
            const double pointToModel = 25.4 / 72 * scale;
            double firstWidth = 300 * pointToModel, firstHeight = 400 * pointToModel;
            double secondWidth = 340 * pointToModel, secondHeight = 250 * pointToModel;
            string id = $"page-borders-{format}-{(blocks ? "blocks" : "model")}";
            string name = Path.Combine(directory, id + (format == CadExportFormat.Dwg ? ".dwg" : ".dxf"));
            string original = Hash(source);
            var result = await client.ExportAsync(source, name, new CadExportOptions
            {
                Format = format, Pages = [0, 1], Scale = scale, PageGapMm = paperGap,
                PageBlocks = blocks, Arrangement = blocks ? CadArrangement.Horizontal : CadArrangement.Vertical
            });
            using var report = JsonDocument.Parse(File.ReadAllText(result.ReportPath));
            string layerName = report.RootElement.GetProperty("PageBorderLayer").GetString()!;
            var cad = format == CadExportFormat.Dwg ? DwgReader.Read(name) : DxfReader.Read(name);
            Check(cad.Layers[layerName].Color.Index == 7 && cad.Layers[layerName].IsOn, "Border layer is visible, ACI 7");
            var borders = blocks
                ? cad.ModelSpace.Entities.OfType<Insert>().SelectMany(insert =>
                    insert.Block.Entities.OfType<LwPolyline>().Where(poly => poly.Layer.Name == layerName)
                        .Select(poly => (Poly: poly, X: insert.InsertPoint.X, Y: insert.InsertPoint.Y))).ToArray()
                : cad.ModelSpace.Entities.OfType<LwPolyline>().Where(poly => poly.Layer.Name == layerName)
                    .Select(poly => (Poly: poly, X: 0.0, Y: 0.0)).ToArray();
            double gap = paperGap * scale;
            var expected = blocks
                ? new[] { (X: 0.0, Y: 0.0, W: firstWidth, H: firstHeight), (X: firstWidth + gap, Y: firstHeight - secondHeight, W: secondWidth, H: secondHeight) }
                : new[] { (X: 0.0, Y: secondHeight + gap, W: firstWidth, H: firstHeight), (X: 0.0, Y: 0.0, W: secondWidth, H: secondHeight) };
            Check(borders.Length == 2 && result.Pages.Count == 2 && Hash(source) == original, "Expected exactly one border per page and an unchanged source");
            for (int page = 0; page < expected.Length; page++)
            {
                var bound = expected[page];
                var reportPage = result.Pages[page];
                Check(Near(reportPage.X, bound.X) && Near(reportPage.Y, bound.Y) &&
                    Near(reportPage.Width, bound.W) && Near(reportPage.Height, bound.H), "Placement follows rotated CropBox and the chosen gap");
                var border = borders.Single(item => item.Poly.Vertices.Count == 4 &&
                    item.Poly.Vertices.Any(vertex => Near(vertex.Location.X + item.X, bound.X) && Near(vertex.Location.Y + item.Y, bound.Y)));
                Check(border.Poly.IsClosed && border.Poly.Color.IsByLayer, "Border is a closed ByLayer polyline");
                foreach (var corner in new[] { (bound.X, bound.Y), (bound.X + bound.W, bound.Y),
                    (bound.X + bound.W, bound.Y + bound.H), (bound.X, bound.Y + bound.H) })
                    Check(border.Poly.Vertices.Any(vertex => Near(vertex.Location.X + border.X, corner.Item1) &&
                        Near(vertex.Location.Y + border.Y, corner.Item2)), "Serialized border corners match model-space placement");
            }
            checks.Add(id);
            Console.WriteLine("PASS " + id);
        }

        static bool Near(double left, double right) => Math.Abs(left - right) < 0.00001;
    }

    static async Task<int> FakeWorkerAsync()
    {
        string mode = File.ReadAllText(Mode);
        var request = JsonSerializer.Deserialize<CadWorkerRequest>((await Console.In.ReadLineAsync())!, CadConversionWorkerClient.JsonOptions)!;
        File.WriteAllText(request.OutputPath, "uncommitted fixture");
        File.WriteAllText(Ready, Environment.ProcessId.ToString());
        if (mode is "idle" or "total" or "ui-idle" or "ui-crash") Progress();
        if (mode is "exit" or "reported-error" or "bad-terminal")
            Emit(new CadWorkerMessage(1, "error", ErrorCode: "invalid_options"));
        if (mode == "bad-terminal") Progress();
        if (mode == "reported-error") return 2;
        if (mode == "crash") return unchecked((int)0xC0000005);
        if (mode == "unknown-exit") return 42;
        if (mode == "malformed-exit")
        {
            Console.WriteLine("invalid-json");
            return unchecked((int)0xC0000005);
        }
        if (mode == "os-failfast")
        {
            SetErrorMode(2);
            Progress();
            Environment.FailFast("Isolated CAD worker fixture fault");
        }
        if (mode == "ui-crash")
        {
            await WaitForFileAsync(Release);
            return unchecked((int)0xC0000005);
        }
        if (mode == "total")
        {
            while (true) { await Task.Delay(180); Progress(); }
        }
        if (mode == "oversize")
        {
            string chunk = new('x', 65536);
            for (int i = 0; i < 140; i++) Console.Write(chunk);
            Console.Out.Flush();
        }
        await Task.Delay(30000);
        return 2;
    }

    static void Progress() => Emit(new CadWorkerMessage(1, "progress", new CadProgress("extract", 0, 1)));
    static void Emit(CadWorkerMessage value) { Console.WriteLine(JsonSerializer.Serialize(value, CadConversionWorkerClient.JsonOptions)); Console.Out.Flush(); }
    static async Task WaitForFileAsync(string path)
    {
        for (int i = 0; i < 100 && !File.Exists(path); i++) await Task.Delay(60);
        Check(File.Exists(path), "Timed out waiting for fixture signal");
    }
    static void CheckWorkerStopped()
    {
        if (!File.Exists(Ready)) return;
        int pid = int.Parse(File.ReadAllText(Ready));
        try { using var process = Process.GetProcessById(pid); Check(process.HasExited, "Worker remained alive"); }
        catch (ArgumentException) { }
    }
    static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    static void VerifyNoOutput(string output, string source, string hash)
    {
        string folder = Path.GetDirectoryName(output)!;
        Check(Hash(source) == hash && !File.Exists(output) && !File.Exists(Path.ChangeExtension(output, ".cad-report.json"))
            && !Directory.EnumerateDirectories(folder, ".lypdf-cad-client-*").Any(), "Source or final output changed or private directory not removed");
    }
    static void Check(bool condition, string failure) { if (!condition) throw new InvalidOperationException(failure); }

    static void WriteFixturePdf(string file)
    {
        const string content = "0 0 0 RG 1 w 20 20 m 80 100 l S\n";
        string[] objects = [
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] /Resources <<>> /Contents 5 0 R >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] /CropBox [10 20 260 360] /Rotate 90 /Resources <<>> /Contents 5 0 R >>",
            $"<< /Length {content.Length} >>\nstream\n{content}endstream"
        ];
        var data = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (int i = 0; i < objects.Length; i++) { offsets.Add(data.Length); data.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n"); }
        int xref = data.Length;
        data.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (int offset in offsets) data.Append($"{offset:D10} 00000 n \n");
        data.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        File.WriteAllText(file, data.ToString(), Encoding.ASCII);
    }

    static void TestCrashDump(string directory)
    {
        using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--hold-for-dump")
            {UseShellExecute = false, CreateNoWindow = true})!;
        try
        {
            string source = Path.Combine(directory, $"LYPDF.Cad.Worker.exe.{child.Id}.dmp");
            using (var output = File.Create(source))
                if (!MiniDumpWriteDump(child.SafeHandle, child.Id, output.SafeFileHandle, 0, 0, 0, 0))
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
            string copy = Path.Combine(directory, "saved.dmp");
            LocalCrashDumps.CopyNew(source, copy);
            Check(Hash(source) == Hash(copy), "Dump export changed data");
            try { LocalCrashDumps.CopyNew(source, copy); throw new InvalidOperationException("Replaced dump."); }
            catch (IOException) { }
            byte[] full = File.ReadAllBytes(source);
            full[24] |= 0x02;
            string fullPath = Path.Combine(directory, "LYPDF.Cad.Worker.exe.1.dmp");
            File.WriteAllBytes(fullPath, full);
            try { LocalCrashDumps.CopyNew(fullPath, Path.Combine(directory, "full-not-allowed.dmp")); throw new InvalidOperationException("Accepted full dump."); }
            catch (InvalidDataException) { }
            Check(!File.Exists(Path.Combine(directory, "full-not-allowed.dmp")), "Published a full dump");
            Console.WriteLine("PASS minidump export and full-dump rejection");
        }
        finally { if (!child.HasExited) { child.Kill(); child.WaitForExit(); } }
    }

    [DllImport("kernel32.dll")] static extern uint SetErrorMode(uint mode);

    [DllImport("DbgHelp.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool MiniDumpWriteDump(SafeProcessHandle process, int pid, SafeFileHandle file, int type, nint exception, nint stream, nint callback);
}
'@ | Set-Content -LiteralPath (Join-Path $source 'Program.cs')
$worker=Join-Path $EvidenceDirectory 'worker'
& dotnet build (Join-Path $source 'fixture.csproj') --nologo -v:q -o $worker
if($LASTEXITCODE -ne 0){throw 'Fixture build failed'}
& (Join-Path $worker 'CadIsolationFixture.exe') $EvidenceDirectory (Join-Path $CandidateDirectory 'Automation\cad-worker\LYPDF.Cad.Worker.exe')
if($LASTEXITCODE -ne 0){throw 'CAD worker acceptance failed'}
$expected=(Get-FileHash -LiteralPath (Join-Path $EvidenceDirectory 'source.pdf')).Hash
if($OnlineFixtureDirectory){
    [IO.File]::WriteAllText((Join-Path $EvidenceDirectory 'online-probe-directory.txt'), $OnlineFixtureDirectory)
}
$env:LYPDF_CAD_ISOLATION_FIXTURES=$EvidenceDirectory
$p=Start-Process -FilePath (Join-Path $CandidateDirectory 'LYPDF.WinUI.exe') -ArgumentList '--selftest-ui-cad-isolation' -WindowStyle Hidden -PassThru
try {
    if(!$p.WaitForExit(90000)) { throw 'WinUI CAD isolation did not finish' }
    $text=Get-Content -LiteralPath (Join-Path $EvidenceDirectory 'cad-isolation-ui.result') -Raw
    if($p.ExitCode -ne 0 -or $text -ne 'PASS'){ throw "WinUI isolation: $text" }
} finally {
    if(!$p.HasExited){$p.Kill();[void]$p.WaitForExit(10000)}
    Remove-Item Env:LYPDF_CAD_ISOLATION_FIXTURES -ErrorAction SilentlyContinue
}
if((Get-FileHash -LiteralPath (Join-Path $EvidenceDirectory 'source.pdf')).Hash -ne $expected){throw 'Source modified during WinUI isolation'}
@{Passed=$true;ReaderPageAndTabChanges=$true;ClosedSourceWhileWorkerActive=$true;NativeFailureContained=$true;WorkerDeadlineContained=$true;OriginalSha256=$expected} |
    ConvertTo-Json | Set-Content -LiteralPath (Join-Path $EvidenceDirectory 'cad-ui-proof.json')
'P2 worker isolation PASS'
