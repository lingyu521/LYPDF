using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace PdfViewer.Services.Updates;

public enum UpdateChannel
{
	StableOnly,
	IncludeBeta
}

public sealed record UpdateBuild(string Version, long Number)
{
	public bool IsBeta => TryParse(Version, out var parsed) && parsed.Beta.HasValue;
	public UpdateChannel DefaultChannel => IsBeta ? UpdateChannel.IncludeBeta : UpdateChannel.StableOnly;

	public bool IsNewerThan(UpdateBuild current)
	{
		if (!TryParse(Version, out var candidate) || !TryParse(current.Version, out var installed))
			return false;
		int core = candidate.Core.CompareTo(installed.Core);
		if (core != 0)
			return core > 0;
		// A final release supersedes all betas of its core version, regardless of build time.
		if (candidate.Beta != installed.Beta)
			return candidate.Beta == null || candidate.Beta > installed.Beta;
		return Number > current.Number;
	}

	internal static bool TryParse(string version, out (System.Version Core, int? Beta) result)
	{
		result = default;
		int separator = version.IndexOf("-beta.", StringComparison.Ordinal);
		string coreText = separator < 0 ? version : version[..separator];
		if (!System.Version.TryParse(coreText, out var core) || core.Build < 0 ||
			core.Revision >= 0 || core.ToString(3) != coreText)
			return false;
		if (separator < 0)
		{
			result = (core, null);
			return true;
		}
		var betaText = version[(separator + 6)..];
		if (!int.TryParse(betaText, NumberStyles.None, CultureInfo.InvariantCulture, out int beta) ||
			beta < 1 || beta.ToString(CultureInfo.InvariantCulture) != betaText)
			return false;
		result = (core, beta);
		return true;
	}

	public static UpdateBuild? ReadInstalled(string root, string productVersion)
	{
		string path = Path.Combine(root, "artifact.json");
		try
		{
			if (!File.Exists(path) || new FileInfo(path).Length > 1024 * 1024)
				return null;
			using var input = File.OpenRead(path);
			using var json = JsonDocument.Parse(input);
			var rootValue = json.RootElement;
			if (rootValue.ValueKind != JsonValueKind.Object ||
				GitHubReleaseUpdates.StringProperty(rootValue, "version") != productVersion ||
				!TryParse(productVersion, out var installed) ||
				GitHubReleaseUpdates.StringProperty(rootValue, "releaseChannel") != (installed.Beta.HasValue ? "internal-beta" : "stable") ||
				!rootValue.TryGetProperty("updateBuildNumber", out var build) ||
				build.ValueKind != JsonValueKind.Number || !build.TryGetInt64(out long number) ||
				number is < 1_000_000_000_000 or > 9_999_999_999_999)
				return null;
			return new UpdateBuild(productVersion, number);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
		{
			return null;
		}
	}
}

public sealed record AvailableRelease(UpdateBuild Build, Uri Page);

public enum UpdateCheckStatus
{
	UpdateAvailable,
	Current,
	NoRelease,
	AccessDenied,
	Unavailable
}

public sealed record UpdateCheckResult(UpdateCheckStatus Status, AvailableRelease? Release = null);

public sealed class GitHubReleaseUpdates
{
	private static readonly Version BridgeCore = new(1, 0, 0);

	// The beta suffix controls the channel even when GitHub lists a beta as Latest.
	internal static bool AllowsPublicBeta(Version core, int beta) =>
		core > BridgeCore || (core == BridgeCore && beta >= 14);

	private const int PageSize = 20;
	private const int MaximumPages = 10;
	private const string Repository = "lingyu521/LYPDF";
	private const string Api = "https://api.github.com/repos/" + Repository + "/releases";
	public static Uri ReleasesPage { get; } = new("https://github.com/" + Repository + "/releases");
	private static readonly Regex TagPattern = new(@"\Av(?<version>[0-9]+\.[0-9]+\.[0-9]+(?:-beta\.[0-9]+)?)-build\.(?<number>[1-9][0-9]{12})\z",
		RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

	private static readonly HttpClient SharedClient = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
	{
		Timeout = TimeSpan.FromSeconds(12),
		MaxResponseContentBufferSize = 2 * 1024 * 1024
	};
	private readonly HttpClient _client;

	public GitHubReleaseUpdates(HttpClient? client = null) => _client = client ?? SharedClient;

	public Task<UpdateCheckResult> CheckAsync(UpdateBuild current, CancellationToken cancellationToken) =>
		CheckAsync(current, current.DefaultChannel, cancellationToken);

	public async Task<UpdateCheckResult> CheckAsync(UpdateBuild current, UpdateChannel channel, CancellationToken cancellationToken)
	{
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(15));
		AvailableRelease? best = null;
		try
		{
			for (int page = 1; page <= MaximumPages; page++)
			{
				var uri = new Uri(FormattableString.Invariant($"{Api}?per_page={PageSize}&page={page}"));
				using var request = new HttpRequestMessage(HttpMethod.Get, uri);
				request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
				request.Headers.UserAgent.ParseAdd("LYPDF-UpdateCheck/1.0");
				request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
				using var response = await _client.SendAsync(request, timeout.Token).ConfigureAwait(false);
				timeout.Token.ThrowIfCancellationRequested();
				if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.NotFound ||
					(response.StatusCode == HttpStatusCode.Forbidden &&
					 !response.Headers.TryGetValues("Retry-After", out _) &&
					 (!response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) || !remaining.Contains("0"))))
					return new(UpdateCheckStatus.AccessDenied);
				if (!response.IsSuccessStatusCode)
					return new(UpdateCheckStatus.Unavailable);

				using var content = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
				using var document = await JsonDocument.ParseAsync(content, cancellationToken: timeout.Token).ConfigureAwait(false);
				if (document.RootElement.ValueKind != JsonValueKind.Array)
					return new(UpdateCheckStatus.Unavailable);
				timeout.Token.ThrowIfCancellationRequested();
				foreach (var item in document.RootElement.EnumerateArray())
				{
					var release = ReadRelease(item, channel);
					if (release != null && (best == null || release.Build.IsNewerThan(best.Build)))
						best = release;
				}

				if (!response.Headers.TryGetValues("Link", out var links) ||
					!links.Any(link => link.Contains("rel=\"next\"", StringComparison.Ordinal)))
				{
					if (best == null)
						return new(UpdateCheckStatus.NoRelease);
					return best.Build.IsNewerThan(current)
						? new(UpdateCheckStatus.UpdateAvailable, best)
						: new(UpdateCheckStatus.Current);
				}
			}
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
		{
			return new(UpdateCheckStatus.Unavailable);
		}
		catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException)
		{
			return new(UpdateCheckStatus.Unavailable);
		}
		return new(UpdateCheckStatus.Unavailable);
	}

	private static AvailableRelease? ReadRelease(JsonElement item, UpdateChannel channel)
	{
		if (item.ValueKind != JsonValueKind.Object ||
			!item.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False ||
			!item.TryGetProperty("prerelease", out var preview) || preview.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
			!item.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
			return null;
		string? tag = StringProperty(item, "tag_name");
		if (tag == null || tag.Length > 70)
			return null;
		var match = TagPattern.Match(tag);
		if (!match.Success || !long.TryParse(match.Groups["number"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out long number) || number <= 0)
			return null;
		string version = match.Groups["version"].Value;
		if (!UpdateBuild.TryParse(version, out var parsed))
			return null;
		if (parsed.Beta is int beta)
		{
			if (channel != UpdateChannel.IncludeBeta || (!preview.GetBoolean() && !AllowsPublicBeta(parsed.Core, beta)))
				return null;
		}
		else if (preview.GetBoolean())
			return null;
		if (!assets.EnumerateArray().Any(asset => IsSetup(asset, version, parsed.Beta.HasValue && preview.GetBoolean())))
			return null;
		return new AvailableRelease(new UpdateBuild(version, number), new Uri(ReleasesPage.AbsoluteUri + "/tag/" + tag));
	}

	private static bool IsSetup(JsonElement asset, string version, bool beta) =>
		StringProperty(asset, "name") is { } name &&
		(name == $"LYPDF-{version}-setup.exe" ||
		 (beta && name.StartsWith($"LYPDF-{version}-", StringComparison.Ordinal) &&
		  name.EndsWith("-win-x64-gplv3-internal-setup.exe", StringComparison.Ordinal))) &&
		StringProperty(asset, "state") == "uploaded" &&
		asset.TryGetProperty("size", out var size) && size.ValueKind == JsonValueKind.Number && size.TryGetInt64(out long bytes) && bytes > 0;

	internal static string? StringProperty(JsonElement item, string name) =>
		item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
			? value.GetString() : null;
}
