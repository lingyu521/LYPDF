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

    [Theory]
    [InlineData("1.0.0-beta.12", false)]
    [InlineData("1.0.0-beta.13", false)]
    [InlineData("1.0.0-beta.14", true)]
    [InlineData("1.0.0-beta.100", true)]
    [InlineData("1.0.1-beta.1", true)]
    [InlineData("1.0.1-beta.10", true)]
    [InlineData("2.0.0-beta.1", true)]
    public async Task PublicBetaNeverBecomesStable(string version, bool allowed)
    {
        foreach (var channel in new[] { UpdateChannel.IncludeBeta, UpdateChannel.StableOnly })
        {
            using var client = new HttpClient(new Stub(_ => Page(Entry(Current.Number, version, prerelease: false))));
            var result = await new GitHubReleaseUpdates(client).CheckAsync(Current, channel, default);
            Assert.Equal(allowed && channel == UpdateChannel.IncludeBeta ? UpdateCheckStatus.UpdateAvailable :
                UpdateCheckStatus.NoRelease, result.Status);
        }
    }

    [Fact]
    public async Task BridgeAndSingleReleaseKeepCanonicalBuildAndInstaller()
    {
        long n = Current.Number;
        const string bridge = "1.0.0-beta.13", next = "1.0.0-beta.14";
        var display = new { tag_name = "v1.0.0-beta.13", draft = false, prerelease = false,
            assets = new[] { new { name = $"LYPDF-{bridge}-setup.exe", state = "uploaded", size = 10 } } };
        using var first = new HttpClient(new Stub(_ => Page(display, Entry(n, bridge))));
        Assert.Equal(new UpdateBuild(bridge, n), (await new GitHubReleaseUpdates(first)
            .CheckAsync(new("1.0.0-beta.12", n - 1), default)).Release!.Build);
        HttpClient Feed() => new(new Stub(_ => Page(display, Entry(n, bridge), Stable(n + 2, next),
            Stable(n + 1, next), Entry(n + 3, next, draft: true, prerelease: false),
            Entry(n + 4, next, prerelease: false, size: 0), Entry(n + 5, next, prerelease: false, state: "new"),
            Entry(n + 6, next, $"LYPDF-{bridge}-setup.exe", prerelease: false),
            Entry(n + 7, next, $"LYPDF-{next}-test-win-x64-gplv3-internal-setup.exe", prerelease: false),
            Stable(n + 8, "1.0.0-beta.015"))));
        using var second = Feed();
        var result = await new GitHubReleaseUpdates(second).CheckAsync(new(bridge, n), default);
        Assert.Equal(new UpdateBuild(next, n + 2), result.Release!.Build);
        Assert.EndsWith($"/tag/v{next}-build.{n + 2}", result.Release.Page.AbsoluteUri);
        using var again = Feed();
        Assert.Equal(UpdateCheckStatus.Current, (await new GitHubReleaseUpdates(again)
            .CheckAsync(result.Release.Build, default)).Status);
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

    private static object Stable(long n, string version = "1.0.0") =>
        Entry(n, version, prerelease: false);

    [Theory]
    [InlineData(UpdateChannel.StableOnly, "1.0.0")]
    [InlineData(UpdateChannel.IncludeBeta, "1.1.0-beta.1")]
    public async Task SelectedChannelFiltersAcrossPagesBeforeChoosingNewest(UpdateChannel channel, string expected)
    {
        long n = Current.Number;
        using var client = new HttpClient(new Stub(i =>
        {
            var page = i == 1
                ? Page(Entry(n + 6, "1.1.0-beta.1"), Stable(n + 9, "0.9.9"))
                : Page(Stable(n), Entry(n + 11, "1.0.0-beta.10"), Stable(n + 2));
            if (i == 1) page.Headers.Add("Link", "<https://example.invalid/>; rel=\"next\"");
            return page;
        }));
        var result = await new GitHubReleaseUpdates(client).CheckAsync(Current, channel, default);
        var build = expected == "1.0.0" ? n + 2 : n + 6;
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
        Assert.Equal(new UpdateBuild(expected, build), result.Release!.Build);
        Assert.Equal($"https://github.com/lingyu521/LYPDF/releases/tag/v{expected}-build.{build}", result.Release.Page.AbsoluteUri);
    }

    [Theory]
    [InlineData("1.0.0-beta.9", "1.0.0-beta.10", true)]
    [InlineData("1.0.0-beta.10", "1.0.0", true)]
    [InlineData("1.0.0-beta.2147483647", "1.0.0", true)]
    [InlineData("1.0.0", "1.0.0-beta.99", false)]
    [InlineData("1.1.0-beta.2", "1.0.9", false)]
    [InlineData("1.0.0", "1.0.1-beta.1", true)]
    [InlineData("1.9.5", "1.10.0", true)]
    [InlineData("1.0.0", "1.0.0", false)]
    public void BuildTimeCannotReverseVersionOrdering(string installed, string candidate, bool newer)
    {
        var next = new UpdateBuild(candidate, Current.Number - 1);
        var prior = new UpdateBuild(installed, Current.Number);
        Assert.Equal(newer, next.IsNewerThan(prior));
        Assert.Equal(!newer, prior.IsNewerThan(next));
        Assert.False(next.IsNewerThan(next));
    }

    [Fact]
    public async Task UpgradingFromBetaGetsStableEvenWhenItsBuildIsEarlier()
    {
        long n = Current.Number;
        using var client = new HttpClient(new Stub(_ => Page(Entry(n + 2, "1.0.0-beta.11"), Stable(n - 1))));
        var update = await new GitHubReleaseUpdates(client).CheckAsync(new("1.0.0-beta.10", n), default);
        Assert.Equal(new UpdateBuild("1.0.0", n - 1), update.Release!.Build);
    }

    [Theory]
    [InlineData(true, UpdateCheckStatus.UpdateAvailable)]
    [InlineData(false, UpdateCheckStatus.Current)]
    public async Task StableDefaultSkipsNewerBetaAndChecksSameVersionReissues(bool reissue, UpdateCheckStatus status)
    {
        long n = Current.Number;
        using var client = new HttpClient(new Stub(_ => Page(Stable(reissue ? n + 1 : n), Entry(n + 9, "2.0.0-beta.1"))));
        var result = await new GitHubReleaseUpdates(client).CheckAsync(new("1.0.0", n), default);
        Assert.Equal(status, result.Status);
        Assert.Equal(reissue ? new UpdateBuild("1.0.0", n + 1) : null, result.Release?.Build);
    }

    [Fact]
    public async Task StableChannelWithoutStableReleasesIsEmptyAndNeverDowngrades()
    {
        long n = Current.Number;
        using var onlyBeta = new HttpClient(new Stub(_ => Page(Entry(n + 1, "2.0.0-beta.1"))));
        var empty = await new GitHubReleaseUpdates(onlyBeta).CheckAsync(Current, UpdateChannel.StableOnly, default);
        Assert.Equal(UpdateCheckStatus.NoRelease, empty.Status);
        Assert.Null(empty.Release);
        using var older = new HttpClient(new Stub(_ => Page(Stable(n + 200, "0.9.9"))));
        var result = await new GitHubReleaseUpdates(older).CheckAsync(Current, UpdateChannel.StableOnly, default);
        Assert.Equal(UpdateCheckStatus.Current, result.Status);
        Assert.Null(result.Release);
    }

    [Theory]
    [InlineData(UpdateChannel.StableOnly)]
    [InlineData(UpdateChannel.IncludeBeta)]
    public async Task RejectContradictoryMetadataAndInvalidStableDownloads(UpdateChannel channel)
    {
        long n = Current.Number;
        using var client = new HttpClient(new Stub(_ => Page(Entry(n, "1.0.1"), Stable(n, "1.0.0-beta.13"),
            Stable(n, "1.0.1-rc.1"), Stable(n, "1.00.1"), Stable(n, "1.0.0.1"), Stable(n, "1.0"),
            Stable(1), Entry(n, "1.0.1", draft: true, prerelease: false),
            Entry(n, "1.0.1", prerelease: false, state: "new"), Entry(n, "1.0.1", prerelease: false, size: 0),
            Entry(n, "1.0.1", "LYPDF-1.0.0-setup.exe", prerelease: false),
            Entry(n, "1.0.1", "LYPDF-1.0.1-old-win-x64-gplv3-internal-setup.exe", prerelease: false),
            new { tag_name = "v1.0.1-build.1797100977069", draft = false, prerelease = "false",
                assets = new[] { new { name = "LYPDF-1.0.1-setup.exe", state = "uploaded", size = 1 } } })));
        var result = await new GitHubReleaseUpdates(client).CheckAsync(Current, channel, default);
        Assert.Equal(UpdateCheckStatus.NoRelease, result.Status);
        Assert.Null(result.Release);
    }

    [Theory]
    [InlineData("1.0.0", "stable", true)]
    [InlineData("1.0.0-beta.10", "internal-beta", true)]
    [InlineData("1.0.0-beta.10", "stable", false)]
    [InlineData("1.0.0", "internal-beta", false)]
    [InlineData("1.0.0", "other", false)]
    [InlineData("1.0.0-rc.1", "stable", false)]
    public void InstalledReleaseRequiresConsistentChannelAndVersion(string version, string releaseChannel, bool valid)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(folder.FullName, "artifact.json");
            void Write(long updateBuildNumber) => File.WriteAllText(path,
                JsonSerializer.Serialize(new { version, releaseChannel, updateBuildNumber }));
            Write(Current.Number);
            Assert.Equal(valid ? new UpdateBuild(version, Current.Number) : null, UpdateBuild.ReadInstalled(folder.FullName, version));
            Assert.Null(UpdateBuild.ReadInstalled(folder.FullName, "9.9.9"));
            Write(123);
            Assert.Null(UpdateBuild.ReadInstalled(folder.FullName, version));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void ExplicitChannelSurvivesRestartsWithoutChangingConsentTokenOrDailyLimit()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(folder.FullName, "settings.json");
            File.WriteAllText(path, """{"publicAutomatic":true,"protectedToken":"test-only-opaque"}""");
            var first = new UpdatePreferences(folder.FullName);
            var other = new UpdatePreferences(folder.FullName);
            var stable = new UpdateBuild("1.0.0", Current.Number);
            Assert.Equal(UpdateChannel.IncludeBeta, first.Snapshot().ChannelFor(Current));
            Assert.Equal(UpdateChannel.StableOnly, first.Snapshot().ChannelFor(stable));
            var now = DateTimeOffset.UtcNow;
            Assert.True(first.TryClaimAutomaticCheck(now));
            first.SetChannel(UpdateChannel.StableOnly);
            Assert.Equal(UpdateChannel.StableOnly, other.Snapshot().ChannelFor(Current));
            Assert.True(other.Snapshot().HasLegacyToken);
            Assert.True(other.Snapshot().Automatic);
            Assert.False(other.TryClaimAutomaticCheck(now.AddHours(23)));
            other.SetChannel(UpdateChannel.IncludeBeta);
            first.RemoveLegacyToken();
            first.SetAutomatic(false);
            var restored = new UpdatePreferences(folder.FullName).Snapshot();
            Assert.False(restored.Automatic);
            Assert.False(restored.HasLegacyToken);
            Assert.Equal(UpdateChannel.IncludeBeta, restored.ChannelFor(stable));
            File.WriteAllText(path, """{"channel":"other"}""");
            Assert.Equal(UpdateChannel.StableOnly, other.Snapshot().ChannelFor(Current));
            Assert.Throws<ArgumentOutOfRangeException>(() => first.SetChannel((UpdateChannel)99));
        }
        finally { folder.Delete(recursive: true); }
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
