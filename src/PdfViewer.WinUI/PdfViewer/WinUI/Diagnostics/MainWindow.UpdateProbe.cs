using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Localization;
using PdfViewer.Services.Updates;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	internal async Task RunUpdateProbeAsync(string directory)
	{
		string evidence = Path.Combine(directory, "update-check.json");
		try
		{
			var current = UpdateBuild.ReadInstalled(AppContext.BaseDirectory, ProductInfo.Version)
				?? throw new InvalidOperationException("The published build metadata is missing.");
			_updatePreferences = new UpdatePreferences(directory);
			await VerifyAboutIssueLinkAsync();
			if (File.Exists(Path.Combine(directory, "live-private-repository")))
			{
				string token = _updatePreferences.SavedToken()
					?? throw new InvalidOperationException("The isolated Windows credential is unavailable.");
				var currentResult = await _releaseUpdates.CheckAsync(current, token, CancellationToken.None);
				var olderResult = await _releaseUpdates.CheckAsync(current with { Number = current.Number - 1 }, token, CancellationToken.None);
				RegionCheck(currentResult.Status == UpdateCheckStatus.Current &&
					olderResult.Release?.Build == current, $"The private release must exactly match the installed build ({currentResult.Status}, {olderResult.Status}).");
				File.WriteAllText(evidence, JsonSerializer.Serialize(new { Passed = true, AboutIssueLink = true, LivePrivateRepository = true, Current = current, Download = olderResult.Release!.Page.AbsoluteUri }));
				Environment.Exit(0);
				return;
			}

			const string syntheticToken = "github_pat_sample_only";
			long next = current.Number + 1;
			string tag = FormattableString.Invariant($"v{current.Version}-build.{next}");
			string target = "https://github.com/lingyu521/LYPDF/releases/tag/" + tag;
			var handler = new UpdateProbeHandler(syntheticToken,
				JsonSerializer.Serialize(new[]
				{
					Item(current.Version, next + 10, draft: true),
					Item(current.Version, next + 20, preview: false),
					Item(current.Version, next),
					Item(current.Version, current.Number - 1)
				}));
			using var http = new HttpClient(handler);
			_releaseUpdates = new GitHubReleaseUpdates(http);
			Uri? opened = null;
			_openUpdatePage = uri => { opened = uri; return Task.FromResult(true); };
			RegionCheck(!new UpdatePreferences(directory).Snapshot().Automatic, "automatic checks are disabled initially");
			await CheckForUpdatesAtStartupAsync();
			RegionCheck(handler.Requests == 0, "no network request without opt-in");

			await RegionWaitAsync(() => RootGrid.IsLoaded, "the main window is loaded");
			RegionCheck(MenuCheckUpdates.Text == UiText.L("检查更新"), "the Help menu includes Check for updates");
			var peer = new MenuFlyoutItemAutomationPeer(MenuCheckUpdates);
			((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
			await RegionWaitAsync(() => _updateDialog is { IsLoaded: true }, "the Help command opens the update dialog");
			var body = (StackPanel)_updateDialog!.Content;
			T Find<T>(string tagName) where T : FrameworkElement =>
				Visuals(body).OfType<T>().Single(item => Equals(item.Tag, tagName));
			var status = Find<TextBlock>("updateStatus");
			await RegionWaitAsync(() => status.Text == UiText.L("请先保存可读取私有仓库的 GitHub 令牌。"), "missing credentials are explained without a request");
			RegionCheck(handler.Requests == 0, "opening the dialog without a credential does not call GitHub");
			Find<PasswordBox>("updateToken").Password = syntheticToken;
			Invoke(Find<Button>("updateSaveToken"));
			var download = Find<Button>("updateDownload");
			await RegionWaitAsync(() => download.Visibility == Visibility.Visible && download.ActualWidth > 20 &&
				download.ActualHeight > 20 && handler.Requests == 1, "a new build with the same version displays a download button");
			RegionCheck(_updatePreferences.SavedToken() == syntheticToken &&
				!File.ReadAllText(Path.Combine(directory, "settings.json")).Contains(syntheticToken, StringComparison.Ordinal),
				"Windows protects the saved token");
			await CaptureDialogAsync(_updateDialog!, Path.Combine(directory, "update-available.png"));
			Invoke(download);
			await RegionWaitAsync(() => opened?.AbsoluteUri == target, "Download opens the verified GitHub release page");
			Find<CheckBox>("updateAutomatic").IsChecked = true;
			RegionCheck(new UpdatePreferences(directory).Snapshot().Automatic, "opting in is persisted");
			_updateDialog!.Hide();
			await RegionWaitAsync(() => _updateDialog == null, "the update dialog closes");

			await CheckForUpdatesAtStartupAsync();
			RegionCheck(StartupUpdateNotice.IsOpen && handler.Requests == 2, "opted-in startup shows a non-modal reminder");
			RegionCheck(new UpdatePreferences(directory).ClaimAutomaticCheck(DateTimeOffset.UtcNow.AddHours(23)) == null,
				"another process reading the same state cannot check again in one day");
			RegionCheck(!new UpdateBuild(current.Version, current.Number - 1).IsNewerThan(current) &&
				new UpdateBuild("1.0.0-beta.10", 100).IsNewerThan(new UpdateBuild("1.0.0-beta.2", 200)),
				"version and build order are numeric");

			handler.Status = HttpStatusCode.Unauthorized;
			((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
			await RegionWaitAsync(() => _updateDialog is { IsLoaded: true }, "open the update dialog again");
			body = (StackPanel)_updateDialog!.Content;
			await RegionWaitAsync(() => Find<TextBlock>("updateStatus").Text == UiText.L("GitHub 令牌无效、已过期或缺少仓库读取权限。"),
				"invalid credentials show a recoverable error");
			Invoke(Find<Button>("updateRemoveToken"));
			await RegionWaitAsync(() => !_updatePreferences.Snapshot().HasToken && !StartupUpdateNotice.IsOpen,
				"removing the credential clears the reminder and disables access");
			_updateDialog!.Hide();
			await RegionWaitAsync(() => _updateDialog == null, "the update dialog can close after changing credentials");
			File.WriteAllText(evidence, JsonSerializer.Serialize(new
			{
				Passed = true, AboutIssueLink = true, HelpCommand = true, SameVersionNewerBuild = true, OptInAndThrottle = true,
				CredentialsProtected = true, InvalidCredentials = true, CanonicalBrowserUrl = target
			}));
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			File.WriteAllText(evidence, JsonSerializer.Serialize(new { Passed = false, Error = error.ToString() }));
			Environment.Exit(1);
		}

		static object Item(string version, long build, bool draft = false, bool preview = true) => new
		{
			tag_name = FormattableString.Invariant($"v{version}-build.{build}"), draft, prerelease = preview,
			html_url = "https://example.invalid/other-release",
			assets = new[] { new { name = $"LYPDF-{version}-Test-win-x64-gplv3-internal-setup.exe", state = "uploaded", size = 1024 } }
		};
	}

	private async Task VerifyAboutIssueLinkAsync()
	{
		await RegionWaitAsync(() => RootGrid.IsLoaded && RootGrid.XamlRoot != null, "the main window can open About");
		string language = UiText.CurrentLanguage;
		try
		{
			foreach (var (locale, label) in new[] { ("zh-CN", "问题反馈"), ("en-US", "Report an issue") })
			{
				UiText.Initialize(locale);
				MenuAbout_Click(RootGrid, new RoutedEventArgs());
				ContentDialog? dialog = null;
				HyperlinkButton? link = null;
				await RegionWaitAsync(() =>
				{
					dialog = VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot)
						.Where(popup => popup.IsOpen).SelectMany(popup => Visuals(popup.Child))
						.OfType<ContentDialog>().FirstOrDefault(item => Equals(item.Tag, "aboutProductDialog"));
					link = dialog == null ? null : Visuals(dialog).OfType<HyperlinkButton>()
						.FirstOrDefault(item => item.Name == "AboutIssueLink" && item.ActualHeight > 0 && item.ActualWidth > 0);
					return link != null;
				}, "About displays the report link in " + locale);
				RegionCheck((string?)link!.Content == label && link.IsTabStop &&
					link.NavigateUri?.AbsoluteUri == "https://github.com/lingyu521/LYPDF/issues",
					"About provides a keyboard-accessible link to the project's GitHub Issues in " + locale);
				dialog!.Hide();
				await RegionWaitAsync(() => !dialog.IsLoaded, "About closes in " + locale);
			}
		}
		finally
		{
			UiText.Initialize(language);
		}
	}

	private static TextBlock AboutProjectTextBlock(Pivot about)
	{
		var project = (PivotItem)about.Items[0];
		var scrollViewer = (ScrollViewer)project.Content;
		return ((StackPanel)scrollViewer.Content).Children.OfType<TextBlock>().Single();
	}

	private sealed class UpdateProbeHandler(string token, string payload) : HttpMessageHandler
	{
		public int Requests { get; private set; }
		public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			RegionCheck(request.Method == HttpMethod.Get &&
				request.RequestUri?.Host == "api.github.com" &&
				request.RequestUri.AbsolutePath == "/repos/lingyu521/LYPDF/releases" &&
				request.Headers.Authorization?.Scheme == "Bearer" && request.Headers.Authorization.Parameter == token,
				"the update client only sends its credential to the expected GitHub read endpoint");
			Requests++;
			return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(payload, Encoding.UTF8, "application/json") });
		}
	}
}
