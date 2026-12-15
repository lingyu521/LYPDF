// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Text.Json;
using PdfViewer.Services.Updates;
using Xunit;

namespace PdfViewer.Tests;

public class ReleaseUpdateTests
{
    private static readonly UpdateBuild Current = new("1.0.0-beta.3", 1797100977067);
    private static object Entry(long number, string version = "1.0.0-beta.3", string? file = null,
        bool draft = false, bool prerelease = true, string state = "uploaded", long size = 10) => new
    {
        tag_name = $"v{version}-build.{number}", draft, prerelease,
        html_url = "https://example.invalid/test",
        assets = new[] { new { name = file ?? $"LYPDF-{version}-setup.exe", state, size } }
    };

    private sealed class Stub(Func<int, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public int Count { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("Cookie"));
            Assert.Null(request.Content);
            Assert.Equal($"https://api.github.com/repos/lingyu521/LYPDF/releases?per_page=20&page={++Count}", request.RequestUri!.AbsoluteUri);
            return Task.FromResult(reply(Count));
        }
    }

    private static HttpResponseMessage Page(params object[] items) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(items)) };

    [Theory]
    [InlineData("LYPDF-1.0.0-beta.3-setup.exe")]
    [InlineData("LYPDF-1.0.0-beta.3-Home2-win-x64-gplv3-internal-setup.exe")]
    public async Task PublicReleaseUsesFixedOriginAndBothInstallerNames(string file)
    {
        using var client = new HttpClient(new Stub(_ => Page(Entry(Current.Number + 1, file: file))));
        var result = await new GitHubReleaseUpdates(client).CheckAsync(Current, default);
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
        Assert.Equal("https://github.com/lingyu521/LYPDF/releases/tag/v1.0.0-beta.3-build.1797100977068",
            result.Release!.Page.AbsoluteUri);
    }

    [Theory]
    [InlineData("1.0.0-beta.3", 1797263918121L, "1.0.0-beta.4")]
    [InlineData("1.0.0-beta.4", 1797266786108L, "1.0.0-beta.5")]
    public async Task NewBetaSupersedesPreviousWithoutOfferingDowngrade(string from, long build, string to)
    {
        var previous = new UpdateBuild(from, build);
        var latest = new UpdateBuild(to, previous.Number + 1);
        // Each independent check starts on the first page.
        HttpClient NewClient() => new(new Stub(_ => Page(
            Entry(previous.Number + 2, previous.Version), Entry(latest.Number, latest.Version))));
        using var upgrade = NewClient();
        var update = await new GitHubReleaseUpdates(upgrade).CheckAsync(previous, default);
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, update.Status);
        Assert.Equal(latest.Version, update.Release!.Build.Version);

        using var current = NewClient();
        var again = await new GitHubReleaseUpdates(current).CheckAsync(latest, default);
        Assert.Equal(UpdateCheckStatus.Current, again.Status);
    }

    [Fact]
    public async Task IgnoreUnpublishedOrMismatchedAssets()
    {
        long n = Current.Number + 2;
        using var client = new HttpClient(new Stub(_ => Page(Entry(n, draft: true), Entry(n, prerelease: false),
            Entry(n, state: "new"), Entry(n, size: 0), Entry(n, file: "LYPDF-1.0.0-beta.2-setup.exe"),
            Entry(n, file: "other-setup.exe"), Entry(n, file: "LYPDF-1.0.0-beta.3-setup.exe.zip"),
            Entry(n, "1.0.0-beta.03"), Entry(1), new { tag_name = 42 })));
        var result = await new GitHubReleaseUpdates(client).CheckAsync(Current, default);
        Assert.Equal(UpdateCheckStatus.NoRelease, result.Status);
        Assert.Null(result.Release);
    }

    [Fact]
    public async Task CompareBetaNumbersAcrossPagesWithoutFollowingExternalLinks()
    {
        using var client = new HttpClient(new Stub(i =>
        {
            var page = i == 1 ? Page(Entry(Current.Number + 1)) : Page(Entry(Current.Number - 1, "1.0.0-beta.10"));
            if (i == 1) page.Headers.Add("Link", "<https://example.invalid/>; rel=\"next\"");
            return page;
        }));
        var result = await new GitHubReleaseUpdates(client).CheckAsync(Current, default);
        Assert.Equal("1.0.0-beta.10", result.Release!.Build.Version);
    }

    [Theory]
    [InlineData(401, UpdateCheckStatus.AccessDenied)]
    [InlineData(404, UpdateCheckStatus.AccessDenied)]
    [InlineData(429, UpdateCheckStatus.Unavailable)]
    [InlineData(503, UpdateCheckStatus.Unavailable)]
    public async Task FailedRequestDoesNotClaimInstallationIsCurrent(int status, UpdateCheckStatus expected)
    {
        using var client = new HttpClient(new Stub(_ => new HttpResponseMessage((HttpStatusCode)status)));
        Assert.Equal(expected, (await new GitHubReleaseUpdates(client).CheckAsync(Current, default)).Status);
    }

    [Fact]
    public async Task CurrentVersionAndCancellation()
    {
        using var client = new HttpClient(new Stub(_ => Page(Entry(Current.Number))));
        var service = new GitHubReleaseUpdates(client);
        Assert.Equal(UpdateCheckStatus.Current, (await service.CheckAsync(Current, default)).Status);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.CheckAsync(Current, new CancellationToken(true)));
    }

    [Fact]
    public void UpgradePreservesOpaqueTokenUntilRemovedAndRequiresPublicOptIn()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "settings.json");
            File.WriteAllText(path, """{"automatic":true,"protectedToken":"test-only-opaque"}""");
            var a = new UpdatePreferences(root.FullName);
            var b = new UpdatePreferences(root.FullName);
            var now = DateTimeOffset.UtcNow;
            Assert.False(a.Snapshot().Automatic);
            Assert.False(a.TryClaimAutomaticCheck(now));
            a.SetAutomatic(true);
            Assert.True(b.TryClaimAutomaticCheck(now));
            Assert.True(a.Snapshot().HasLegacyToken);
            Assert.Contains("test-only-opaque", File.ReadAllText(path));
            a.RemoveLegacyToken();
            Assert.DoesNotContain("test-only-opaque", File.ReadAllText(path));
            Assert.False(b.Snapshot().HasLegacyToken);
            Assert.False(a.TryClaimAutomaticCheck(now.AddHours(24).AddTicks(-1)));
            Assert.True(b.TryClaimAutomaticCheck(now.AddHours(24)));
            a.SetAutomatic(false);
            Assert.False(b.TryClaimAutomaticCheck(now.AddDays(2)));
        }
        finally { root.Delete(recursive: true); }
    }
}
