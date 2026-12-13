#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
# Offline companion to test-online-diagnostics.ps1 for hosts that cannot open loopback sockets.
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [Parameter(Mandatory)][string]$PlatformDiagnosticsSource,
    # Optional companion platform build, containing Microsoft.Data.Sqlite, Npgsql and SQLitePCLRaw.
    [string]$PlatformOutputDirectory
)
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $EvidenceDirectory) { throw 'Choose an unused evidence directory.' }
$folder = (New-Item -ItemType Directory -Path $EvidenceDirectory).FullName
$candidate = (Resolve-Path -LiteralPath $CandidateDirectory).Path
$services = [Security.SecurityElement]::Escape((Join-Path $candidate 'PdfViewer.Services.dll'))
$core = [Security.SecurityElement]::Escape((Join-Path $candidate 'PdfViewer.Core.dll'))
$validator = [Security.SecurityElement]::Escape((Resolve-Path -LiteralPath $PlatformDiagnosticsSource).Path)
$storeReferences = ''
$storeSymbol = ''
if ($PlatformOutputDirectory) {
    $storeSymbol = 'STORE_FIXTURE'
    $storeSource = Join-Path (Split-Path -Parent $PlatformDiagnosticsSource) 'ReportStore.cs'
    $escapedSource = [Security.SecurityElement]::Escape((Resolve-Path -LiteralPath $storeSource).Path)
    $storeReferences = '<Compile Include="' + $escapedSource + '" Link="PlatformReportStore.cs"/>'
    foreach ($name in 'Microsoft.Data.Sqlite','Npgsql','SQLitePCLRaw.core','SQLitePCLRaw.provider.winsqlite3') {
        $path = [Security.SecurityElement]::Escape((Resolve-Path -LiteralPath (Join-Path $PlatformOutputDirectory "$name.dll")).Path)
        $storeReferences += "<Reference Include=""$name""><HintPath>$path</HintPath></Reference>"
    }
}
@"
<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup>
    <TargetFramework>net10.0-windows7.0</TargetFramework>
    <DefineConstants>$storeSymbol</DefineConstants>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="PdfViewer.Services"><HintPath>$services</HintPath></Reference>
    <Reference Include="PdfViewer.Core"><HintPath>$core</HintPath></Reference>
    <Compile Include="$validator" Link="PlatformDiagnostics.cs"/>
    $storeReferences
  </ItemGroup>
</Project>
"@ | Set-Content -LiteralPath (Join-Path $folder 'LocalRecords.csproj') -Encoding utf8
@'
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using PdfViewer;
using PdfViewer.Services.Diagnostics;
using LogPlatform;

string candidate = args[0], folder = args[1];
var checks = new List<string>();
void Check(bool ok, string description)
{
    if (!ok) throw new InvalidDataException(description);
    checks.Add(description);
}
var journal = Directory.CreateDirectory(Path.Combine(folder, "recovery")).FullName;
var store = new DocumentRecoveryStore(journal);
DateTime expired = DateTime.UtcNow.AddDays(-15);
var dead = new DocumentCheckpoint(Guid.NewGuid(), int.MaxValue, 1, expired, Path.Combine(folder, "synthetic.pdf"),
    new string('0', 64), 1, "[]", null);
var editor = Process.GetCurrentProcess();
var live = dead with { Id = Guid.NewGuid(), Pid = editor.Id, ProcessStart = editor.StartTime.ToUniversalTime().Ticks };
var fresh = dead with { Id = Guid.NewGuid(), Updated = DateTimeOffset.UtcNow };
string Add(DocumentCheckpoint item, DateTime when)
{
    string path = Path.Combine(journal, item.Id.ToString("N") + ".lyrecover");
    File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(item));
    File.SetLastWriteTimeUtc(path, when);
    return path;
}
string oldRecord = Add(dead, expired), active = Add(live, expired), recent = Add(fresh, DateTime.UtcNow);
Check(store.FindAvailable().Single() == fresh && !File.Exists(oldRecord), "Startup prunes expired inactive recovery without another edit");
Check(File.Exists(active) && !store.DiscardInactive(live), "An active editor keeps its checkpoint");
Check(!store.DiscardInactive(fresh with { Bookmarks = "changed" }) && File.Exists(recent), "A stale preview cannot delete new edits");
Check(store.DiscardInactive(fresh) && !File.Exists(recent), "Explicit removal affects only the previewed record");

using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(candidate, "artifact.json")));
var release = new Release(manifest.RootElement.GetProperty("version").GetString()!, manifest.RootElement.GetProperty("buildId").GetString()!);
string protectedFolder = Path.Combine(folder, "reports");
using var reports = OnlineDiagnosticReports.OpenPublishedReader(candidate, protectedFolder, new Uri("https://127.0.0.1/fixture"))
    ?? throw new InvalidOperationException("Not a matching published reader.");
// Keep the transport substitution in this isolated test process. Production has no bypass.
var field = typeof(OnlineDiagnosticReports).GetField("_http", BindingFlags.Instance | BindingFlags.NonPublic)!;
((HttpClient)field.GetValue(reports)!).Dispose();
var transport = new ValidatorTransport(release);
field.SetValue(reports, new HttpClient(transport));
using var other = OnlineDiagnosticReports.OpenPublishedReader(candidate, protectedFolder, new Uri("https://127.0.0.1/fixture"))!;
((HttpClient)field.GetValue(other)!).Dispose();
field.SetValue(other, new HttpClient(transport, disposeHandler: false));
#if STORE_FIXTURE
SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());
var database = Path.Combine(folder, "synthetic-store.sqlite3");
transport.Store = new ReportStore(database);
#endif
void Stage() => reports.RecordCadWorkerExit(unchecked((int)0xC0000005), DateTimeOffset.UtcNow);
Stage();
var pending = reports.Read().Reports.Single();
string stored = Directory.GetFiles(protectedFolder, "*.report").Single();
Check(!Encoding.UTF8.GetString(File.ReadAllBytes(stored)).Contains(pending.GetDeletionKey()), "Deletion key absent from plaintext");
File.SetLastWriteTimeUtc(stored, DateTime.UtcNow.AddDays(-31));
reports.PruneExpired();
Check(!File.Exists(stored), "Never-submitted records expire after 30 days");
Stage();
pending = reports.Read().Reports.Single();
stored = Directory.GetFiles(protectedFolder, "*.report").Single();
Check(transport.Requests == 0, "No transmission on create, preview or cleanup");
Check(await reports.SendConfirmedAsync(pending) == ReportSendResult.InvalidReceipt, "Wrong receipt rejected");
File.SetLastWriteTimeUtc(stored, DateTime.UtcNow.AddDays(-31));
reports.PruneExpired();
var retry = reports.Read().Reports.Single();
Check(!retry.Delivered && retry.GetDeletionKey() == pending.GetDeletionKey() && retry.Body == pending.Body,
    "Lost-reply record and key retained");
Check(retry.DeliveryUnknown && !pending.DeliveryUnknown, "Unknown delivery distinguished from never sent");
var sending = reports.SendConfirmedAsync(retry);
await transport.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
try
{
    Check(!other.RemoveLocal(retry) && File.Exists(stored), "Another reader cannot erase the key while the request is in flight");
    Check(await other.SendConfirmedAsync(retry) == ReportSendResult.LocalStorageFailed && transport.Requests == 2,
        "Another reader cannot submit the same report concurrently");
    other.RecordCadWorkerExit(42, DateTimeOffset.UtcNow);
    var separate = other.Read().Reports.Single(item => item.EventId != retry.EventId);
    Check(other.RemoveLocal(separate), "A different report can still be removed during transmission");
}
finally { transport.Resume.TrySetResult(); }
Check(await sending == ReportSendResult.Delivered && transport.Requests == 2, "Matching retry validated");
File.SetLastWriteTimeUtc(stored, DateTime.UtcNow.AddDays(-31));
var delivered = reports.Read().Reports.Single();
Check(delivered.Delivered && !reports.RemoveLocal(pending), "Delivered key protected from expiry and stale deletion");
Check(await reports.SendConfirmedAsync(delivered) == ReportSendResult.Delivered && transport.Requests == 2,
    "No resubmission after delivery");
#if STORE_FIXTURE
var server = new ReportStore(database);
var now = DateTimeOffset.UtcNow;
var id = delivered.EventId;
var accepted = server.ReadReport(id, now, "fixture")!;
Check(accepted.EventId == id && server.AuditTrail("report.submitted").Length == 1, "After reopening SQLite, retries have only one submission");
Check(Diagnostics.TryHashKey(delivered.GetDeletionKey(), out var keyHash), "Original deletion key accepted by platform");
Check(server.Delete(id, Diagnostics.Hash("invalid"), "fixture", now) == DeleteStatus.NotFound &&
    server.ReadReport(id, now, "fixture") != null, "Incorrect withdrawal key changes nothing");
Check(server.Delete(id, keyHash, "fixture", now) == DeleteStatus.Deleted &&
    server.ReadReport(id, now, "fixture") == null, "Key holder can withdraw the synthetic report");
Check(server.Delete(id, keyHash, "fixture", now) == DeleteStatus.AlreadyDeleted &&
    server.AuditTrail("report.deleted").Length == 1, "Repeated withdrawal returns already_deleted without a second audit event");
Check(server.Ingest(accepted, keyHash).Status == IngestStatus.Deleted, "Withdrawal prevents replay");
var retained = accepted with { EventId = Guid.NewGuid(), OccurredAt = Diagnostics.Utc(now.AddDays(-6)), ReceivedAt = Diagnostics.Utc(now) };
Check(server.Ingest(retained, keyHash).Status == IngestStatus.Created, "Synthetic retention sample inserted");
server.Expire(now.AddDays(29));
Check(server.ReadReport(retained.EventId, now.AddDays(29), "fixture") != null &&
    server.Delete(id, keyHash, "fixture", now.AddDays(29)) == DeleteStatus.AlreadyDeleted,
    "Retention uses receipt time, not the earlier failure time");
server.Expire(now.AddDays(31));
Check(server.ReadReport(retained.EventId, now, "fixture") == null &&
    server.Delete(id, keyHash, "fixture", now.AddDays(31)) == DeleteStatus.NotFound &&
    server.AuditTrail("reports.expired").Length == 1 && server.AuditTrail("report.deleted").Length == 1,
    "After 30 days the report and deletion marker are purged but audit remains");
server.Expire(now.AddDays(181));
Check(server.AuditTrail("report.deleted").Length == 0 && server.AuditTrail("report.submitted").Length == 0,
    "After 180 days the earlier audit entries are purged");
#endif
Check(reports.RemoveLocal(delivered) && reports.Read().Reports.Count == 0 && transport.Requests == 2, "Local deletion sends nothing");
var products = Diagnostics.GetProducts(local: true, lypdfReleases: [release]);
foreach (var occurred in new[] { DateTimeOffset.UtcNow.AddDays(-8), DateTimeOffset.UtcNow.AddMinutes(10) })
{
    reports.RecordCadWorkerExit(42, occurred);
    var stale = reports.Read().Reports.Single();
    var input = JsonSerializer.Deserialize<ReportInput>(stale.Body, JsonSerializerOptions.Web)!;
    Check(!Diagnostics.TryValidate(input, DateTimeOffset.UtcNow, products, Diagnostics.Environments, out _) &&
        !stale.WithinSubmissionWindow && await reports.SendConfirmedAsync(stale) == ReportSendResult.OutsideSubmissionWindow &&
        transport.Requests == 2 && reports.RemoveLocal(stale), occurred < DateTimeOffset.UtcNow
        ? "Old event blocked before network or state change" : "Future event blocked before network or state change");
}
reports.RecordCadWorkerExit(42, DateTimeOffset.UtcNow.AddDays(-6));
var timely = reports.Read().Reports.Single();
Check(timely.WithinSubmissionWindow && Diagnostics.TryValidate(JsonSerializer.Deserialize<ReportInput>(timely.Body,
    JsonSerializerOptions.Web)!, DateTimeOffset.UtcNow, products, Diagnostics.Environments, out _), "Six-day-old event remains eligible");
for (int i = 0; i < 272; i++) Stage();
var full = reports.Read();
Check(Directory.GetFiles(protectedFolder, "*.report").Length == 256 && full.CapacityReached && full.StorageIssue &&
    full.Reports.Count == 272 && full.Reports.Single(x => x.EventId == timely.EventId).GetDeletionKey() == timely.GetDeletionKey(),
    "Capacity limits preserve prior reports and keys");
var memoryOnly = full.Reports.First(x => !File.Exists(Path.Combine(protectedFolder, x.EventId.ToString("N") + ".report")));
Check(await reports.SendConfirmedAsync(memoryOnly) == ReportSendResult.LocalStorageFailed && transport.Requests == 2,
    "No send when the withdrawal key cannot be persisted");
Check(reports.RemoveLocal(memoryOnly) && reports.RemoveLocal(timely) && !reports.Read().CapacityReached,
    "Capacity warning clears once both storage pools have space");
var denied = Path.Combine(folder, "blocked-folder");
File.WriteAllText(denied, "fixture");
using var offline = OnlineDiagnosticReports.OpenPublishedReader(candidate, denied, new Uri("https://127.0.0.1/fixture"))!;
((HttpClient)field.GetValue(offline)!).Dispose();
field.SetValue(offline, new HttpClient(transport, disposeHandler: false));
offline.RecordCadWorkerExit(42, DateTimeOffset.UtcNow);
var transient = offline.Read().Reports.Single();
Check(await offline.SendConfirmedAsync(transient) == ReportSendResult.LocalStorageFailed && transport.Requests == 2 &&
    offline.RemoveLocal(transient), "Blocked folder cannot cause an untracked submission");
var recoveryFolder = Path.Combine(folder, "cancel-reports");
using var interrupted = OnlineDiagnosticReports.OpenPublishedReader(candidate, recoveryFolder, new Uri("https://127.0.0.1/fixture"))!;
((HttpClient)field.GetValue(interrupted)!).Dispose();
field.SetValue(interrupted, new HttpClient(new InterruptedTransport()));
interrupted.RecordCadWorkerExit(42, DateTimeOffset.UtcNow);
var interruptedPreview = interrupted.Read().Reports.Single();
Check(await interrupted.SendConfirmedAsync(interruptedPreview) == ReportSendResult.NetworkFailed &&
    !interrupted.RemoveLocal(interruptedPreview), "A stale preview cannot discard a possibly delivered report after timeout");
using var reopened = OnlineDiagnosticReports.OpenPublishedReader(candidate, recoveryFolder, new Uri("https://127.0.0.1/fixture"))!;
var uncertain = reopened.Read().Reports.Single();
Check(uncertain.DeliveryUnknown && uncertain.GetDeletionKey() == interruptedPreview.GetDeletionKey() &&
    reopened.RemoveLocal(uncertain), "Timeout releases the file and preserves the original key for explicit removal");
File.WriteAllText(Path.Combine(folder,"local-proof.json"), JsonSerializer.Serialize(new { Passed = true, release, checks, transport.Requests }));
Console.WriteLine($"PASS {checks.Count} local checks, real validator, in-process HTTP handler only");

sealed class InterruptedTransport : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        => Task.FromException<HttpResponseMessage>(new OperationCanceledException("Synthetic timeout"));
}

sealed class ValidatorTransport(Release release) : HttpMessageHandler
{
    public int Requests { get; private set; }
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
#if STORE_FIXTURE
    public ReportStore Store { get; set; } = null!;
#endif
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
    {
        Requests++;
        var products = Diagnostics.GetProducts(local: true, lypdfReleases: [release]);
        var input = JsonSerializer.Deserialize<ReportInput>(await request.Content!.ReadAsStringAsync(cancellation), JsonSerializerOptions.Web);
        if (input == null || !request.RequestUri!.IsLoopback ||
            !Diagnostics.TryHashKey(request.Headers.GetValues("X-Report-Deletion-Key").Single(), out var keyHash) ||
            !Diagnostics.TryValidate(input, DateTimeOffset.UtcNow, products, Diagnostics.Environments, out var accepted))
            throw new InvalidDataException("Report rejected by platform validator");
        if (Requests == 2)
        {
            Entered.TrySetResult();
            await Resume.Task.WaitAsync(cancellation);
        }
#if STORE_FIXTURE
        var result = Store.Ingest(accepted, keyHash);
        if (result.Status != (Requests == 1 ? IngestStatus.Created : IngestStatus.Duplicate) || result.Receipt == null)
            throw new InvalidDataException("Unexpected platform submission result");
        var receipt = Requests == 1 ? result.Receipt with { EventId = Guid.NewGuid() } : result.Receipt;
#else
        var receipt = new ReportReceipt(Requests == 1 ? Guid.NewGuid() : accepted.EventId, accepted.GroupId, accepted.ReceivedAt);
#endif
        return new HttpResponseMessage(Requests == 1 ? HttpStatusCode.Created : HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(receipt, JsonSerializerOptions.Web), Encoding.UTF8, "application/json")
        };
    }
}
'@ | Set-Content -LiteralPath (Join-Path $folder 'Program.cs') -Encoding utf8
$bin = Join-Path $folder 'bin-test'
& dotnet build (Join-Path $folder 'LocalRecords.csproj') -c Release -o $bin -m:1 -nr:false -p:UseSharedCompilation=false -p:ImportDirectoryBuildProps=false -p:NuGetAudit=false --nologo -v:q
if ($LASTEXITCODE) { throw 'Local test build failed.' }
& dotnet (Join-Path $bin 'LocalRecords.dll') $candidate $folder
if ($LASTEXITCODE) { throw 'Local record regression.' }
