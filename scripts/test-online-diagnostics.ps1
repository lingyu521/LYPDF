#Requires -Version 7.4
param(
    [Parameter(Mandatory)][string]$CandidateDirectory,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [Parameter(Mandatory)][string]$PlatformDiagnosticsSource
)
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $EvidenceDirectory) { throw 'Choose a fresh evidence directory' }
$fixture = Join-Path $EvidenceDirectory 'https-fixture'
[void][IO.Directory]::CreateDirectory($fixture)
$service = [Security.SecurityElement]::Escape((Join-Path $CandidateDirectory 'PdfViewer.Services.dll'))
$platform = [Security.SecurityElement]::Escape((Resolve-Path -LiteralPath $PlatformDiagnosticsSource).Path)
@"
<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup>
    <TargetFramework>net10.0-windows7.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="PdfViewer.Services"><HintPath>$service</HintPath></Reference>
    <Compile Include="$platform" Link="PlatformDiagnostics.cs" />
  </ItemGroup>
</Project>
"@ | Set-Content -LiteralPath (Join-Path $fixture 'OnlineDiagnosticsFixture.csproj') -Encoding utf8
@'
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LogPlatform;
using PdfViewer.Services.Diagnostics;

string mode = args[0], folder = args[1], candidate = args[2];
using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(candidate, "artifact.json")));
string version = manifest.RootElement.GetProperty("version").GetString()!;
string build = manifest.RootElement.GetProperty("buildId").GetString()!;
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web)
{
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    AllowDuplicateProperties = false
};
string rootCertificate = Path.Combine(folder, "authority.cer");
string endpointFile = Path.Combine(folder, "endpoint.txt");
if (mode == "server")
{
    DateTimeOffset now = DateTimeOffset.UtcNow;
    using var rootKey = RSA.Create(2048);
    var rootRequest = new CertificateRequest("CN=LYPDF local test CA", rootKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
    rootRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
    using var root = rootRequest.CreateSelfSigned(now.AddDays(-1), now.AddDays(2));
    using var leafKey = RSA.Create(2048);
    var leafRequest = new CertificateRequest("CN=LYPDF local test server", leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    var san = new SubjectAlternativeNameBuilder();
    san.AddIpAddress(IPAddress.Loopback);
    leafRequest.CertificateExtensions.Add(san.Build());
    leafRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
    leafRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
    leafRequest.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, true));
    using var publicLeaf = leafRequest.Create(root, now.AddHours(-1), now.AddDays(1), RandomNumberGenerator.GetBytes(16));
    using var leaf = publicLeaf.CopyWithPrivateKey(leafKey);
    string testPassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    byte[] pfx = leaf.Export(X509ContentType.Pfx, testPassword);
    using var tlsLeaf = X509CertificateLoader.LoadPkcs12(pfx, testPassword, X509KeyStorageFlags.UserKeySet);
    CryptographicOperations.ZeroMemory(pfx);

    File.WriteAllBytes(rootCertificate, root.Export(X509ContentType.Cert));

    var builder = WebApplication.CreateBuilder(Array.Empty<string>());
    builder.Logging.ClearProviders();
    builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0, listener => listener.UseHttps(tlsLeaf)));
    var app = builder.Build();
    var products = Diagnostics.GetProducts(local: true, lypdfReleases: [new Release(version, build)]);
    var uiAttemptCount = 0;
    string? firstUiBody = null, firstUiKey = null;
    app.MapGet("/health", () => Results.Ok());
    app.MapPost("/{route}", async (HttpContext context, string route) =>
    {
        File.AppendAllText(Path.Combine(folder, "http-attempts.txt"), route + Environment.NewLine);
        using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
        string body = await reader.ReadToEndAsync();
        string key = context.Request.Headers["X-Report-Deletion-Key"].ToString();
        if (!Diagnostics.TryHashKey(key, out _)
            || JsonSerializer.Deserialize<ReportInput>(body, json) is not { } input
            || !Diagnostics.TryValidate(input, DateTimeOffset.UtcNow, products, Diagnostics.Environments, out var accepted))
            return Results.BadRequest();

        var receipt = new ReportReceipt(accepted.EventId, accepted.GroupId, accepted.ReceivedAt);
        switch (route)
        {
            case "events":
                var previewHash = File.ReadAllText(Path.Combine(folder, "ui-preview-sha256.txt"));
                if (Digest(body) != previewHash || accepted.SystemErrorCode != "ntstatus:0xC0000005"
                    || accepted.FailureStep != "wait_cad_worker_result") return Results.BadRequest();

                if (Interlocked.Increment(ref uiAttemptCount) == 1)
                {
                    firstUiBody = body;
                    firstUiKey = key;
                    File.WriteAllText(Path.Combine(folder, "first-key-sha256.txt"), Digest(key));
                    File.WriteAllText(Path.Combine(folder, "requests.txt"), "1");
                    return Results.Json(receipt with { EventId = Guid.NewGuid() }, statusCode: 201);
                }

                if (body != firstUiBody || key != firstUiKey) return Results.Conflict();
                File.WriteAllText(Path.Combine(folder, "requests.txt"), "2");
                return Results.Ok(receipt);
            case "smoke":
                return Results.Json(receipt, statusCode: 201);
            case "ok":
                File.AppendAllText(Path.Combine(folder, "other-requests.txt"), "ok\n");
                return Results.Json(receipt, statusCode: 201);
            case "redirect":
                return Results.Redirect("/redirect-target", preserveMethod: true);
            case "redirect-target":
                File.WriteAllText(Path.Combine(folder, "unexpected-redirect.txt"), "FAIL");
                return Results.Ok(receipt);
            default:
                return Results.NotFound();
        }
    });
    await app.StartAsync();
    File.WriteAllText(endpointFile, app.Urls.Single() + "/events");
    string stopSignal = Path.Combine(folder, "shutdown.txt");
    while (!File.Exists(stopSignal))
        await Task.Delay(100);
    await app.StopAsync();
    await app.DisposeAsync();
    return;
}

var origin = new Uri(File.ReadAllText(endpointFile));
using var authority = X509CertificateLoader.LoadCertificateFromFile(rootCertificate);

if (mode == "smoke")
{
    using var handler = new SocketsHttpHandler { UseProxy = false };
    var trust = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck };
    trust.CustomTrustStore.Add(authority);
    handler.SslOptions.CertificateChainPolicy = trust;
    using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
    using var health = await client.GetAsync(new Uri(origin, "/health"));
    Check(health.StatusCode == HttpStatusCode.OK, "isolated TLS test server and hostname are ready");

    using var online = Open("smoke-reports", new Uri(origin, "/smoke"), authority);
    online.RecordCadWorkerExit(unchecked((int)0xC0000005), DateTimeOffset.UtcNow);
    var result = await online.SendConfirmedAsync(online.Read().Reports.Single());
    Check(result == ReportSendResult.Delivered, "isolated HTTPS accepted the report: " + result);
    return;
}
if (mode == "seed-pending")
{
    using var seeded = Open("pending-after-restart", new Uri(origin, "/ok"), authority);
    seeded.RecordCadWorkerExit(unchecked((int)0xC0000094), DateTimeOffset.UtcNow);
    var saved = seeded.Read().Reports.Single();
    Check(!saved.Delivered, "the first process stores an unsent report without an acknowledgement");
    File.WriteAllText(Path.Combine(folder, "pending-fingerprints.txt"), Digest(saved.Body) + Environment.NewLine + Digest(saved.GetDeletionKey()));
    return;
}
using var recoveredPending = Open("pending-after-restart", new Uri(origin, "/ok"), authority);
var originallyPending = recoveredPending.Read().Reports.Single();
Check(!originallyPending.Delivered &&
    File.ReadAllLines(Path.Combine(folder, "pending-fingerprints.txt")).SequenceEqual(new[] {
        Digest(originallyPending.Body), Digest(originallyPending.GetDeletionKey())
    }), "unsubmitted report keeps its original body and key across processes");

using var reopened = Open("ui-reports", origin, authority);
var actual = reopened.Read().Reports.Single();
Check(actual.Delivered && Digest(actual.GetDeletionKey()) == File.ReadAllText(Path.Combine(folder, "first-key-sha256.txt")),
    "new process recovered the exact deletion key and delivered state");
Check(Digest(actual.Body) == File.ReadAllText(Path.Combine(folder, "ui-preview-sha256.txt")), "original body survives process restart");
var encryptedFile = Directory.GetFiles(Path.Combine(folder, "ui-reports"), "*.report").Single();
byte[] encrypted = File.ReadAllBytes(encryptedFile);
Check(encrypted.AsSpan().IndexOf(Encoding.UTF8.GetBytes(actual.GetDeletionKey())) < 0
    && encrypted.AsSpan().IndexOf(Encoding.UTF8.GetBytes(actual.Body)) < 0, "DPAPI persisted no plaintext body or key");
Check(await reopened.SendConfirmedAsync(actual) == ReportSendResult.Delivered
    && File.ReadAllText(Path.Combine(folder, "requests.txt")) == "2", "reopening delivered report does not resubmit");

var ok = new Uri(origin, "/ok");
using var untrusted = Open("untrusted-reports", ok);
untrusted.RecordCadWorkerExit(42, DateTimeOffset.UtcNow);
var pending = untrusted.Read().Reports.Single();
Check(!pending.Body.Contains("systemErrorCode") && pending.Body.Contains("wait_cad_worker_result"), "unknown exit omits optional code");
Check(await untrusted.SendConfirmedAsync(pending) == ReportSendResult.NetworkFailed
    && !File.Exists(Path.Combine(folder, "other-requests.txt")), "the default TLS policy rejects an untrusted local certificate");

var wrongHost = new UriBuilder(ok) { Host = "localhost" }.Uri;
using var wrongName = Open("untrusted-reports", wrongHost, authority);
Check(await wrongName.SendConfirmedAsync(pending) == ReportSendResult.NetworkFailed
    && !File.Exists(Path.Combine(folder, "other-requests.txt")), "a trusted issuer does not bypass host name validation");

using var redirect = Open("untrusted-reports", new Uri(origin, "/redirect"), authority);
Check(await redirect.SendConfirmedAsync(pending) == ReportSendResult.ServerRejected
    && !File.Exists(Path.Combine(folder, "unexpected-redirect.txt")), "redirect does not forward payload or deletion key");
using var trusted = Open("untrusted-reports", ok, authority);
Check(await trusted.SendConfirmedAsync(pending) == ReportSendResult.Delivered, "first matching HTTP 201 marks report delivered");

string blocked = Path.Combine(folder, "blocked-reports");
File.WriteAllText(blocked, "local storage fault fixture");
using var localFailure = Open("blocked-reports", ok, authority);
localFailure.RecordCadWorkerExit(unchecked((int)0xC0000409), DateTimeOffset.UtcNow);
var retained = localFailure.Read().Reports.Single();
Check(localFailure.Read().StorageIssue && await localFailure.SendConfirmedAsync(retained) == ReportSendResult.LocalStorageFailed
    && File.ReadAllLines(Path.Combine(folder, "other-requests.txt")).Length == 1, "protect pending report before any network attempt");
File.Delete(blocked);
Check(await localFailure.SendConfirmedAsync(retained) == ReportSendResult.Delivered && localFailure.Read().Reports.Single().Delivered,
    "retry writes pending report safely once storage is restored");
File.WriteAllText(Path.Combine(folder, "corrupt.report"), "test");
using var malformed = Open(".", ok, authority);
Check(malformed.Read().StorageIssue && malformed.Read().Reports.Count == 0, "corrupt protected record is preserved");

File.WriteAllText(Path.Combine(folder, "online-diagnostics-proof.json"), JsonSerializer.Serialize(new
{
    Passed = true, Version = version, Build = build, Scope = "loopback HTTPS and actual platform validator",
    WinUiConfirmedRequests = 2, CloseRequests = 0, ExactPreview = true, SameBodyAndKeyAfterRetry = true,
    MismatchedReceiptRejected = true, Matching201And200Accepted = true, RestartKeyRecovered = true, PendingRestartRecovered = true,
    NoPlaintextRecord = true, UntrustedIssuerRejected = true, HostMismatchRejected = true, RedirectRejected = true,
    NoNetworkOnStorageFailure = true, StorageRetry = true, InvalidProtectedRecordRetained = true, UnknownStatusOmitted = true
}, new JsonSerializerOptions { WriteIndented = true }));

OnlineDiagnosticReports Open(string store, Uri url, X509Certificate2? localAuthority = null) =>
    OnlineDiagnosticReports.OpenPublishedReader(candidate, Path.Combine(folder, store), url, localAuthority)
        ?? throw new InvalidOperationException("Release identity could not be verified.");
static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
static void Check(bool condition, string testcase)
{
    if (!condition) throw new InvalidOperationException(testcase);
    Console.WriteLine("PASS " + testcase);
}
'@ | Set-Content -LiteralPath (Join-Path $fixture 'Program.cs') -Encoding utf8
$bin = Join-Path $EvidenceDirectory 'bin'
& dotnet build (Join-Path $fixture 'OnlineDiagnosticsFixture.csproj') -c Release -o $bin --nologo -v:q
if ($LASTEXITCODE -ne 0) { throw 'HTTPS fixture build failed' }
$exe = Join-Path $bin 'OnlineDiagnosticsFixture.exe'
$arguments = 'server "{0}" "{1}"' -f $fixture,$CandidateDirectory
$serverArguments = @{
    FilePath = $exe
    ArgumentList = $arguments
    WindowStyle = 'Hidden'
    PassThru = $true
    RedirectStandardOutput = Join-Path $EvidenceDirectory 'https.stdout.log'
    RedirectStandardError = Join-Path $EvidenceDirectory 'https.stderr.log'
}
$server = Start-Process @serverArguments
try {
    $endpointFile = Join-Path $fixture 'endpoint.txt'
    for ($i = 0; $i -lt 200 -and !(Test-Path -LiteralPath $endpointFile); $i++) {
        if ($server.HasExited) { throw 'Loopback HTTPS fixture exited early' }
        Start-Sleep -Milliseconds 100
    }
    if (!(Test-Path -LiteralPath $endpointFile)) { throw 'Loopback HTTPS fixture is not ready' }
    & $exe smoke $fixture $CandidateDirectory
    if ($LASTEXITCODE -ne 0) { throw 'Isolated HTTPS preflight failed' }
    $workerArguments = @{
        CandidateDirectory = $CandidateDirectory
        EvidenceDirectory = Join-Path $EvidenceDirectory 'worker-isolation'
        OnlineFixtureDirectory = $fixture
    }
    & (Join-Path $PSScriptRoot 'test-cad-worker-isolation.ps1') @workerArguments
    & $exe seed-pending $fixture $CandidateDirectory
    if ($LASTEXITCODE -ne 0) { throw 'Pending report seed process failed' }
    & $exe verify $fixture $CandidateDirectory
    if ($LASTEXITCODE -ne 0) { throw 'Online diagnostics contract acceptance failed' }
} finally {
    if (!$server.HasExited) {
        [IO.File]::WriteAllText((Join-Path $fixture 'shutdown.txt'), 'stop')
        if (!$server.WaitForExit(10000)) { $server.Kill(); [void]$server.WaitForExit(10000) }
    }
}
