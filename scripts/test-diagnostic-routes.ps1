#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
# Offline integration test. No outward socket, public URL, existing database, or user diagnostics.
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$PlatformSourceDirectory,
    [Parameter(Mandatory)][string]$PlatformOutputDirectory,
    [Parameter(Mandatory)][string]$EvidenceDirectory
)
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $EvidenceDirectory) { throw 'Use a new isolated evidence directory.' }
$folder = (New-Item -Path $EvidenceDirectory -ItemType Directory).FullName
$candidate = (Resolve-Path -LiteralPath $CandidateDirectory).Path
$platform = (Resolve-Path -LiteralPath $PlatformSourceDirectory).Path
$deps = (Resolve-Path -LiteralPath $PlatformOutputDirectory).Path
$refs = foreach ($name in 'PdfViewer.Services','PdfViewer.Core','SQLitePCLRaw.provider.winsqlite3','SQLitePCLRaw.core','Microsoft.Data.Sqlite','Npgsql') {
    $root = if ($name.StartsWith('PdfViewer.')) { $candidate } else { $deps }
    $dll = [Security.SecurityElement]::Escape((Resolve-Path -LiteralPath (Join-Path $root "$name.dll")).Path)
    "<Reference Include=""$name""><HintPath>$dll</HintPath></Reference>"
}
@"
<Project Sdk="Microsoft.NET.Sdk.Web">
 <PropertyGroup>
  <TargetFramework>net10.0-windows7.0</TargetFramework>
  <ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>
 </PropertyGroup>
 <ItemGroup>
  $refs
 </ItemGroup>
</Project>
"@ | Set-Content "$folder/Routes.csproj" -Encoding utf8
$hashes = [ordered]@{}
foreach ($file in 'Diagnostics.cs','ReportStore.cs','RetentionWorker.cs','Program.cs') {
    $src = Join-Path $platform $file
    $hashes[$file] = (Get-FileHash -LiteralPath $src -Algorithm SHA256).Hash
    if ($file -ne 'Program.cs') { Copy-Item -LiteralPath $src -Destination $folder }
}
$hashes | ConvertTo-Json | Set-Content "$folder/source-fingerprints.json" -Encoding utf8
# Adapt only the isolated startup copy. Leave every route, middleware and database call intact.
$program = Get-Content -LiteralPath "$platform/Program.cs" -Raw -Encoding utf8
function Replace-StartupAnchor([string] $anchor, [string] $replacement) {
    if ([regex]::Matches($script:program,[regex]::Escape($anchor)).Count -ne 1) {
        throw "Cannot identify startup anchor '$anchor'."
    }
    $script:program = $script:program.Replace($anchor, $replacement)
}
Replace-StartupAnchor 'var builder = WebApplication.CreateBuilder(args);' @'
var fixture = new RouteFixture(args[0], args[1]);
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = args[1], EnvironmentName = "Testing" });
builder.Configuration.Sources.Clear();
builder.Configuration.AddInMemoryCollection(fixture.Settings);
builder.Logging.ClearProviders();
'@
Replace-StartupAnchor 'var app = builder.Build();' @'
builder.Services.AddSingleton<Microsoft.AspNetCore.Hosting.Server.IServer>(fixture.Server);
var app = builder.Build();
if (!ReferenceEquals(app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>(), fixture.Server)
    || cloud || !string.IsNullOrEmpty(connection) || dataPath != fixture.Database)
    throw new InvalidOperationException("Isolation check failed");
'@
Replace-StartupAnchor 'app.Run();' @'
await app.StartAsync();
try { await fixture.ExerciseAsync(); }
finally { await app.StopAsync(); await app.DisposeAsync(); }
'@
$program | Set-Content "$folder/Program.cs" -Encoding utf8
@'
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http.Features;
using PdfViewer.Services.Diagnostics;

sealed class RouteFixture
{
    readonly string candidate, folder, password = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    readonly string version, buildId;
    readonly long buildNumber;
    public string Database { get; }
    public FixtureServer Server { get; } = new();
    public Dictionary<string, string?> Settings { get; }

    public RouteFixture(string directory, string evidence)
    {
        candidate = directory;
        folder = evidence;
        Database = Path.Combine(folder, "synthetic.sqlite3");
        if (File.Exists(Database)) throw new IOException("A fresh database is required.");
        using var meta = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(candidate, "artifact.json")));
        version = meta.RootElement.GetProperty("version").GetString()!;
        buildId = meta.RootElement.GetProperty("buildId").GetString()!;
        buildNumber = meta.RootElement.GetProperty("updateBuildNumber").GetInt64();
        Settings = new()
        {
            ["LogPrototype:DataPath"] = Database,
            ["LogPrototype:AdminPassword"] = password,
            ["Diagnostics:LYPDFReleases:0:Version"] = version,
            ["Diagnostics:LYPDFReleases:0:Build"] = buildId
        };
    }

    public async Task ExerciseAsync()
    {
        var checks = new List<string>();
        void Check(bool result, string label)
        {
            if (!result) throw new InvalidDataException(label);
            checks.Add(label);
        }
        const string events = "/api/v1/diagnostics/events";
        const string delete = "/api/v1/diagnostics/delete";
        using var client = new HttpClient(Server, false) { BaseAddress = new Uri("https://127.0.0.1/") };
        using var reader = OnlineDiagnosticReports.OpenPublishedReader(candidate, Path.Combine(folder, "client"),
            new Uri(client.BaseAddress, events)) ?? throw new InvalidOperationException("Candidate hash mismatch");
        // Substitute the test transport and a synthetic OS label in this test process only.
        FieldInfo Field(string name) => typeof(OnlineDiagnosticReports).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;
        ((HttpClient)Field("_http").GetValue(reader)!).Dispose();
        Field("_http").SetValue(reader, new HttpClient(Server, false));
        Field("_os").SetValue(reader, "Windows 11 24H2");
        reader.RecordCadWorkerExit(unchecked((int)0xC0000005), DateTimeOffset.UtcNow);
        var preview = reader.Read().Reports.Single();
        var key = preview.GetDeletionKey();
        var id = preview.EventId;
        var detail = "/api/admin/reports/" + id.ToString("D");
        Check(Server.Count == 0 && !preview.Delivered && preview.Body.Contains("Windows 11 24H2"), "Synthetic preview sends nothing");
        Check(await reader.SendConfirmedAsync(preview) == ReportSendResult.Delivered && Server.LastStatus == 201
            && Server.BodyMatches(preview.Body), "Candidate sends the preview and validates the 201 receipt");
        Check(reader.Read().Reports.Single().Delivered, "Delivery persisted locally");
        var denied = await client.GetAsync(detail);
        Check(denied.StatusCode == HttpStatusCode.Unauthorized, "Read requires a session");
        var session = await client.PostAsJsonAsync("/api/admin/session", new { password });
        Check(session.StatusCode == HttpStatusCode.OK, "Synthetic local operator login");
        var cookie = session.Headers.GetValues("Set-Cookie").First().Split(';')[0];
        using var admin = new HttpClient(Server, false) { BaseAddress = client.BaseAddress };
        admin.DefaultRequestHeaders.Add("Cookie", cookie);
        var data = await admin.GetFromJsonAsync<JsonElement>(detail);
        Check(data.GetProperty("eventId").GetGuid() == id && data.GetProperty("version").GetString() == version
            && data.GetProperty("build").GetString() == buildId && data.GetProperty("productId").GetString() == "lypdf"
            && !data.ToString().Contains(key), "Authenticated lookup matches candidate and omits key");
        async Task<HttpResponseMessage> Replay(string body)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, events);
            request.Headers.Add("X-Report-Deletion-Key", key);
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            return await client.SendAsync(request);
        }
        Check((await Replay(preview.Body)).StatusCode == HttpStatusCode.OK, "Duplicate receives HTTP 200");
        Check((await Replay(preview.Body.Replace(buildId, "20260101-unknown"))).StatusCode == HttpStatusCode.BadRequest,
            "A build absent from the local allowlist is rejected");
        var groups = await admin.GetFromJsonAsync<JsonElement>("/api/admin/groups?product=lypdf");
        Check(groups.GetArrayLength() == 1 && groups[0].GetProperty("count").GetInt32() == 1, "One grouped report after retry");
        var wrong = await client.PostAsJsonAsync(delete, new { eventId = id, deletionKey = new string(key[0] == '0' ? '1' : '0', 64) });
        Check(wrong.StatusCode == HttpStatusCode.NotFound && (await admin.GetAsync(detail)).StatusCode == HttpStatusCode.OK,
            "Incorrect deletion key leaves the report intact");
        async Task<string?> Withdraw()
        {
            var response = await client.PostAsJsonAsync(delete, new { eventId = id, deletionKey = key });
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString();
        }
        Check(await Withdraw() == "deleted" && (await admin.GetAsync(detail)).StatusCode == HttpStatusCode.NotFound,
            "Withdrawal removes the report");
        Check(await Withdraw() == "already_deleted", "Repeated withdrawal is idempotent");
        Check((await Replay(preview.Body)).StatusCode == HttpStatusCode.Gone, "A withdrawn event cannot be replayed");
        Check((await admin.GetFromJsonAsync<JsonElement>("/api/admin/groups?product=lypdf")).GetArrayLength() == 0,
            "Withdrawn event leaves the group list");
        var audit = await admin.GetFromJsonAsync<JsonElement>("/api/admin/audit?action=report.deleted");
        Check(audit.GetArrayLength() == 1 && Guid.Parse(audit[0].GetProperty("target").GetString()!) == id
            && !audit.ToString().Contains(key), "One withdrawal audit entry without a key");
        int sent = Server.Count;
        Check(reader.RemoveLocal(reader.Read().Reports.Single()) && reader.Read().Reports.Count == 0 && sent == Server.Count,
            "Local cleanup remains independent");
        File.WriteAllText(Path.Combine(folder, "routes-proof.json"), JsonSerializer.Serialize(new {
            Passed = true, version, buildId, buildNumber, checks, requests = Server.Count, routeStatuses = Server.Statuses,
            transport = "ASP.NET Core in-process IServer, synthetic data, SQLite, no TCP/TLS"
        }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"PASS {checks.Count} route checks, {sent} in-process requests");
    }
}

sealed class FixtureServer : HttpMessageHandler, IServer
{
    public IFeatureCollection Features { get; } = new FeatureCollection();
    public List<int> Statuses { get; } = new();
    public int Count => Statuses.Count;
    public int LastStatus => Statuses[^1];
    byte[] last = [];
    public bool BodyMatches(string value) => last.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(value));
    Func<IFeatureCollection, Task> execute = null!;
    public Task StartAsync<T>(IHttpApplication<T> app, CancellationToken token) where T : notnull
    {
        execute = async features =>
        {
            var context = app.CreateContext(features);
            try { await app.ProcessRequestAsync(context); }
            finally { app.DisposeContext(context, null); }
        };
        return Task.CompletedTask;
    }
    public Task StopAsync(CancellationToken token) => Task.CompletedTask;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var uri = request.RequestUri!;
        if (uri.Scheme != "https" || uri.Host != "127.0.0.1") throw new InvalidOperationException("Unexpected origin");
        last = request.Content == null ? [] : await request.Content.ReadAsByteArrayAsync(token);
        var headers = new HeaderDictionary { ["Host"] = uri.Authority, ContentLength = last.Length };
        foreach (var h in request.Headers) headers[h.Key] = h.Value.ToArray();
        if (request.Content != null) foreach (var h in request.Content.Headers) headers[h.Key] = h.Value.ToArray();
        var features = new FeatureCollection();
        features.Set<IHttpRequestFeature>(new HttpRequestFeature
        {
            Protocol = "HTTP/1.1", Scheme = uri.Scheme, Method = request.Method.Method,
            Path = uri.AbsolutePath, QueryString = uri.Query, RawTarget = uri.PathAndQuery,
            Headers = headers, Body = new MemoryStream(last)
        });
        features.Set<IHttpRequestBodyDetectionFeature>(new BodyDetection(last.Length > 0));
        using var output = new MemoryStream();
        var response = new HttpResponseFeature { Body = output };
        features.Set<IHttpResponseFeature>(response);
        var body = new StreamResponseBodyFeature(output);
        features.Set<IHttpResponseBodyFeature>(body);
        await execute(features);
        await body.CompleteAsync();
        Statuses.Add(response.StatusCode);
        var result = new HttpResponseMessage((HttpStatusCode)response.StatusCode) { Content = new ByteArrayContent(output.ToArray()) };
        foreach (var h in response.Headers)
            if (!result.Headers.TryAddWithoutValidation(h.Key, h.Value.ToArray()))
                result.Content.Headers.TryAddWithoutValidation(h.Key, h.Value.ToArray());
        return result;
    }
    sealed record BodyDetection(bool CanHaveBody) : IHttpRequestBodyDetectionFeature;
}
'@ | Set-Content "$folder/Fixture.cs" -Encoding utf8
$bin = Join-Path $folder 'bin-test'
& dotnet build "$folder/Routes.csproj" --source $folder -c Release -o $bin -m:1 -nr:false -p:ImportDirectoryBuildProps=false -p:UseSharedCompilation=false -p:NuGetAudit=false --nologo -v:q
if ($LASTEXITCODE) { throw 'In-process route fixture build failed.' }
& dotnet "$bin/Routes.dll" $candidate $folder
if ($LASTEXITCODE) { throw 'Diagnostic route test failed.' }
