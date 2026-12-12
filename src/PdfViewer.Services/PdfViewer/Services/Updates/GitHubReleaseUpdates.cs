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

public sealed record UpdateBuild(string Version, long Number)
{
	public bool IsNewerThan(UpdateBuild current)
	{
		if (!TryParse(Version, out var candidate) || !TryParse(current.Version, out var installed))
			return false;
		int comparison = candidate.CompareTo(installed);
		return comparison > 0 || (comparison == 0 && Number > current.Number);
	}

	internal static bool TryParse(string version, out (System.Version Core, int Beta) result)
	{
		result = default;
		int separator = version.IndexOf("-beta.", StringComparison.Ordinal);
		if (separator < 0 || !System.Version.TryParse(version[..separator], out var core) ||
			core.Build < 0 || core.Revision >= 0 || core.ToString(3) != version[..separator])
			return false;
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
				GitHubReleaseUpdates.StringProperty(rootValue, "releaseChannel") != "internal-beta" ||
				!TryParse(productVersion, out _) || !rootValue.TryGetProperty("updateBuildNumber", out var build) ||
				build.ValueKind != JsonValueKind.Number || !build.TryGetInt64(out long number) || number <= 0)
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
	private const int PageSize = 20;
	private const int MaximumPages = 10;
	private const string Repository = "lingyu521/LYPDF";
	private const string Api = "https://api.github.com/repos/" + Repository + "/releases";
	public static Uri ReleasesPage { get; } = new("https://github.com/" + Repository + "/releases");
	public static Uri CredentialHelp { get; } = new("https://docs.github.com/en/authentication/keeping-your-account-and-data-secure/managing-your-personal-access-tokens#creating-a-fine-grained-personal-access-token");
	private static readonly Regex TagPattern = new(@"\Av(?<version>[0-9]+\.[0-9]+\.[0-9]+-beta\.[0-9]+)-build\.(?<number>[0-9]{13})\z",
		RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

	private static readonly HttpClient SharedClient = new(new HttpClientHandler { AllowAutoRedirect = false })
	{
		Timeout = TimeSpan.FromSeconds(12),
		MaxResponseContentBufferSize = 2 * 1024 * 1024
	};
	private readonly HttpClient _client;

	public GitHubReleaseUpdates(HttpClient? client = null) => _client = client ?? SharedClient;

	public async Task<UpdateCheckResult> CheckAsync(UpdateBuild current, string token, CancellationToken cancellationToken)
	{
		if (!UpdatePreferences.IsValidToken(token))
			return new(UpdateCheckStatus.AccessDenied);

		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(15));
		AvailableRelease? best = null;
		try
		{
			for (int page = 1; page <= MaximumPages; page++)
			{
				var uri = new Uri(FormattableString.Invariant($"{Api}?per_page={PageSize}&page={page}"));
				using var request = new HttpRequestMessage(HttpMethod.Get, uri);
				request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
				request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
				request.Headers.UserAgent.ParseAdd("LYPDF-UpdateCheck/1.0");
				request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
				using var response = await _client.SendAsync(request, timeout.Token).ConfigureAwait(false);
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
				foreach (var item in document.RootElement.EnumerateArray())
				{
					var release = ReadRelease(item);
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

	private static AvailableRelease? ReadRelease(JsonElement item)
	{
		if (item.ValueKind != JsonValueKind.Object ||
			!item.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False ||
			!item.TryGetProperty("prerelease", out var preview) || preview.ValueKind != JsonValueKind.True ||
			!item.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
			return null;
		string? tag = StringProperty(item, "tag_name");
		if (tag == null || tag.Length > 70)
			return null;
		var match = TagPattern.Match(tag);
		if (!match.Success || !long.TryParse(match.Groups["number"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out long number) || number <= 0)
			return null;
		string version = match.Groups["version"].Value;
		if (!UpdateBuild.TryParse(version, out _) || !assets.EnumerateArray().Any(asset => IsSetup(asset, version)))
			return null;
		return new AvailableRelease(new UpdateBuild(version, number), new Uri(ReleasesPage.AbsoluteUri + "/tag/" + tag));
	}

	private static bool IsSetup(JsonElement asset, string version) =>
		StringProperty(asset, "name") is { } name &&
		name.StartsWith("LYPDF-" + version + "-", StringComparison.Ordinal) &&
		name.EndsWith("-win-x64-gplv3-internal-setup.exe", StringComparison.Ordinal) &&
		StringProperty(asset, "state") == "uploaded" &&
		asset.TryGetProperty("size", out var size) && size.ValueKind == JsonValueKind.Number && size.TryGetInt64(out long bytes) && bytes > 0;

	internal static string? StringProperty(JsonElement item, string name) =>
		item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
			? value.GetString() : null;
}
