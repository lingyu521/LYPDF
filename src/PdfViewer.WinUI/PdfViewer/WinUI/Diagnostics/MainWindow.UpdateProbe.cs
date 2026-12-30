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
			if (File.Exists(Path.Combine(directory, "live-public-repository")))
			{
				var currentResult = await _releaseUpdates.CheckAsync(current, CancellationToken.None);
				var olderResult = await _releaseUpdates.CheckAsync(current with { Number = current.Number - 1 }, CancellationToken.None);
				RegionCheck(currentResult.Status == UpdateCheckStatus.Current &&
					olderResult.Release?.Build == current, $"The public release must exactly match the installed build ({currentResult.Status}, {olderResult.Status}).");
				File.WriteAllText(evidence, JsonSerializer.Serialize(new { Passed = true, AboutIssueLink = true, LivePublicRepository = true, Current = current, Download = olderResult.Release!.Page.AbsoluteUri }));
				Environment.Exit(0);
				return;
			}

			long next = current.Number + 1;
			string tag = FormattableString.Invariant($"v{current.Version}-build.{next}");
			string target = "https://github.com/lingyu521/LYPDF/releases/tag/" + tag;
			var handler = new UpdateProbeHandler(
				JsonSerializer.Serialize(new[]
				{
					Item(current.Version, next + 10, draft: true, preview: current.IsBeta),
					Item("1.0.0-beta.13", next + 20, preview: false),
					Item(current.Version, next, preview: current.IsBeta && current.Version == "1.0.0-beta.13"),
					Item(current.Version, current.Number - 1, preview: current.IsBeta)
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
			RegionCheck(!Visuals(body).OfType<PasswordBox>().Any(), "public checks never prompt for credentials");
			RegionCheck(Find<RadioButton>("updateStable").IsChecked == !current.IsBeta &&
				Find<RadioButton>("updateIncludeBeta").IsChecked == current.IsBeta, "initial channel follows the installed version");
			var download = Find<Button>("updateDownload");
			await RegionWaitAsync(() => download.Visibility == Visibility.Visible && download.ActualWidth > 20 &&
				download.ActualHeight > 20 && handler.Requests == 1, "a new build with the same version displays a download button");
			RegionCheck(!_updatePreferences.Snapshot().HasLegacyToken &&
				Find<Button>("updateRemoveToken").Visibility == Visibility.Collapsed,
				"the public flow has no legacy token");
			await CaptureDialogAsync(_updateDialog!, Path.Combine(directory, "update-available.png"));
			Invoke(download);
			await RegionWaitAsync(() => opened?.AbsoluteUri == target, "Download opens the verified GitHub release page");
			Find<CheckBox>("updateAutomatic").IsChecked = true;
			RegionCheck(new UpdatePreferences(directory).Snapshot().Automatic, "opting in is persisted");
			_updateDialog!.Hide();
			await RegionWaitAsync(() => _updateDialog == null, "the update dialog closes");

			await CheckForUpdatesAtStartupAsync();
			RegionCheck(StartupUpdateNotice.IsOpen && handler.Requests == 2, "opted-in startup shows a non-modal reminder");
			RegionCheck(!new UpdatePreferences(directory).TryClaimAutomaticCheck(DateTimeOffset.UtcNow.AddHours(23)),
				"another process reading the same state cannot check again in one day");
			RegionCheck(!new UpdateBuild(current.Version, current.Number - 1).IsNewerThan(current) &&
				new UpdateBuild("1.0.0-beta.10", 100).IsNewerThan(new UpdateBuild("1.0.0-beta.2", 200)),
				"version and build order are numeric");

			// Simulate an older installation, without creating any usable credential.
			string path = Path.Combine(directory, "settings.json");
			var legacy = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
			legacy["protectedToken"] = "unreadable-test-value";
			File.WriteAllText(path, legacy.ToJsonString());
			handler.Status = HttpStatusCode.Unauthorized;
			((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
			await RegionWaitAsync(() => _updateDialog is { IsLoaded: true }, "open the update dialog again");
			body = (StackPanel)_updateDialog!.Content;
			await RegionWaitAsync(() => Find<TextBlock>("updateStatus").Text == UiText.L("无法访问公开版本列表，请稍后重试或打开 GitHub 发布页。"),
				"a denied request offers a public fallback");
			Invoke(Find<Button>("updateRemoveToken"));
			await RegionWaitAsync(() => !_updatePreferences.Snapshot().HasLegacyToken, "legacy token removed locally");
			RegionCheck(handler.Requests == 3 && _updatePreferences.Snapshot().Automatic &&
				!_updatePreferences.TryClaimAutomaticCheck(DateTimeOffset.UtcNow), "removal preserves throttling and makes no request");
			_updateDialog!.Hide();
			await RegionWaitAsync(() => _updateDialog == null, "the update dialog can close after changing credentials");
			handler.Status = HttpStatusCode.OK;
			string core = current.Version.Split('-')[0];
			var parsed = Version.Parse(core);
			string futureBeta = FormattableString.Invariant($"{parsed.Major}.{parsed.Minor + 1}.0-beta.1");
			var stableBuild = new UpdateBuild(core, next);
			var betaBuild = new UpdateBuild(futureBeta, next + 1);
			string mixed = JsonSerializer.Serialize(new[]
			{
				Item(core, next, preview: false),
				Item(futureBeta, next + 1, preview: false),
				Item(core, next + 20, preview: true),
				Item(core, next + 10, draft: true, preview: false)
			});
			string onlyBeta = JsonSerializer.Serialize(new[] { Item(futureBeta, next + 1, preview: false) });
			string originalLanguage = UiText.CurrentLanguage;
			int originalTheme = CmbTheme.SelectedIndex;
			string ReleaseUrl(UpdateBuild build) => FormattableString.Invariant(
				$"https://github.com/lingyu521/LYPDF/releases/tag/v{build.Version}-build.{build.Number}");
			async Task OpenChannelDialog(int theme, string language)
			{
				ApplyThemeSelection(theme);
				UiText.Initialize(language);
				((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
				await RegionWaitAsync(() => _updateDialog is { IsLoaded: true }, "channel dialog opens");
				body = (StackPanel)_updateDialog!.Content;
				await RegionWaitAsync(() => Find<RadioButton>("updateStable").ActualWidth > 0 &&
					Find<RadioButton>("updateIncludeBeta").ActualWidth > 0, "channel choices visible");
				RegionCheck(Find<RadioButton>("updateStable").Content.ToString() ==
					(language == "en-US" ? "Stable only" : "仅正式版"), "channel choice is localized");
			}
			async Task WaitForOffer(UpdateBuild build)
			{
				await RegionWaitAsync(() => Find<TextBlock>("updateStatus").Text == DescribeAvailableUpdate(build) &&
					Find<Button>("updateCheck").IsEnabled && Find<Button>("updateDownload").Visibility == Visibility.Visible,
					"offer matches channel " + build.Version);
			}
			async Task CloseChannelDialog()
			{
				_updateDialog!.Hide();
				await RegionWaitAsync(() => _updateDialog == null, "channel dialog closes");
			}

			// No official release exists in this list. Dropping beta must remove its stale link.
			if (!current.IsBeta)
				_updatePreferences.SetChannel(UpdateChannel.IncludeBeta);
			handler.Payload = onlyBeta;
			await OpenChannelDialog(1, "en-US");
			await WaitForOffer(betaBuild);
			var stable = Find<RadioButton>("updateStable");
			var include = Find<RadioButton>("updateIncludeBeta");
			RegionCheck(include.IsChecked == true && stable.IsChecked == false, "the selected channel includes betas");
			stable.IsChecked = true;
			await RegionWaitAsync(() => Find<TextBlock>("updateStatus").Text == UiText.L("暂无可下载的正式版。") &&
				Find<Button>("updateDownload").Visibility == Visibility.Collapsed, "stable-only list is empty");
			RegionCheck(include.IsChecked == false && new UpdatePreferences(directory).Snapshot().Channel == UpdateChannel.StableOnly &&
				!_updatePreferences.TryClaimAutomaticCheck(DateTimeOffset.UtcNow), "channel is saved without bypassing startup throttling");
			await CaptureDialogAsync(_updateDialog!, Path.Combine(directory, "stable-empty-light-en.png"));
			await CloseChannelDialog();

			handler.Payload = mixed;
			await OpenChannelDialog(2, "zh-CN");
			await WaitForOffer(stableBuild);
			stable = Find<RadioButton>("updateStable");
			include = Find<RadioButton>("updateIncludeBeta");
			RegionCheck(stable.IsChecked == true && include.IsChecked == false, "stable persists after reopening");
			await CaptureDialogAsync(_updateDialog!, Path.Combine(directory, "stable-dark-zh.png"));
			Invoke(Find<Button>("updateDownload"));
			await RegionWaitAsync(() => opened?.AbsoluteUri == ReleaseUrl(stableBuild), "stable download URL");
			handler.HoldNext = true;
			include.IsChecked = true;
			await RegionWaitAsync(() => handler.Held && Find<Button>("updateDownload").Visibility == Visibility.Collapsed,
				"no old download during pending beta check");
			stable.IsChecked = true;
			await WaitForOffer(stableBuild);
			await RegionWaitAsync(() => handler.HeldCancelled, "rapid switch cancels superseded request");
			include.IsChecked = true;
			await WaitForOffer(betaBuild);
			Invoke(Find<Button>("updateDownload"));
			await RegionWaitAsync(() => opened?.AbsoluteUri == ReleaseUrl(betaBuild), "future beta download URL");
			// The old button must not launch a beta after a different window switched to stable.
			new UpdatePreferences(directory).SetChannel(UpdateChannel.StableOnly);
			opened = null;
			Invoke(Find<Button>("updateDownload"));
			await WaitForOffer(stableBuild);
			RegionCheck(opened == null && stable.IsChecked == true, "a stale link is rechecked before opening");
			include.IsChecked = true;
			await WaitForOffer(betaBuild);
			await CloseChannelDialog();

			await OpenChannelDialog(3, "zh-CN");
			await WaitForOffer(betaBuild);
			RegionCheck(Find<RadioButton>("updateIncludeBeta").IsChecked == true, "both channels persist after reopening");
			await CaptureDialogAsync(_updateDialog!, Path.Combine(directory, "beta-gray-zh.png"));
			handler.Payload = JsonSerializer.Serialize(new[] { Item("0.0.1", next + 1, preview: false) });
			Find<RadioButton>("updateStable").IsChecked = true;
			await RegionWaitAsync(() => Find<TextBlock>("updateStatus").Text == UiText.L("当前渠道没有更高版本。") &&
				Find<Button>("updateDownload").Visibility == Visibility.Collapsed, "no downgrade to earlier stable");
			await CloseChannelDialog();

			// Independent startup settings, no writes to the actual user profile.
			_updatePreferences = new UpdatePreferences(Path.Combine(directory, "startup-stable"));
			_updatePreferences.SetChannel(UpdateChannel.StableOnly);
			_updatePreferences.SetAutomatic(true);
			handler.Payload = mixed;
			await CheckForUpdatesAtStartupAsync();
			RegionCheck(StartupUpdateNotice.IsOpen && _startupUpdate?.Build == stableBuild, "startup chooses stable only");
			opened = null;
			StartupUpdateDownload_Click(this, new RoutedEventArgs());
			await RegionWaitAsync(() => opened?.AbsoluteUri == ReleaseUrl(stableBuild) && !StartupUpdateNotice.IsOpen,
				"startup link matches the stable offer");
			_updatePreferences = new UpdatePreferences(Path.Combine(directory, "startup-no-stable"));
			_updatePreferences.SetChannel(UpdateChannel.StableOnly);
			_updatePreferences.SetAutomatic(true);
			handler.Payload = onlyBeta;
			await CheckForUpdatesAtStartupAsync();
			RegionCheck(!StartupUpdateNotice.IsOpen && _startupUpdate == null, "no beta alert on the stable channel");
			UiText.Initialize(originalLanguage);
			ApplyThemeSelection(originalTheme);
			File.WriteAllText(evidence, JsonSerializer.Serialize(new
			{
				Passed = true, AboutIssueLink = true, HelpCommand = true, SameVersionNewerBuild = true, OptInAndThrottle = true,
				AnonymousRequests = true, AccessDeniedHandled = true, LegacyTokenRemoved = true, CanonicalBrowserUrl = target,
				SingleReleaseBeta = true, StableOnly = true, IncludeBeta = true, ChannelPersisted = true, ChannelSwitchCancellation = true,
				StaleDownloadBlocked = true, StableStartup = true, NoDowngrade = true, BilingualThreeThemes = true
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
			assets = new[] { new { name = $"LYPDF-{version}-setup.exe", state = "uploaded", size = 1024 } }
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

	private sealed class UpdateProbeHandler(string payload) : HttpMessageHandler
	{
		public string Payload { get; set; } = payload;
		public bool HoldNext { get; set; }
		public bool Held { get; private set; }
		public bool HeldCancelled { get; private set; }
		public int Requests { get; private set; }
		public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			RegionCheck(request.Method == HttpMethod.Get &&
				request.RequestUri?.Host == "api.github.com" &&
				request.RequestUri.AbsolutePath == "/repos/lingyu521/LYPDF/releases" &&
				request.Headers.Authorization == null && !request.Headers.Contains("Cookie"),
				"the update client only reads the expected public GitHub endpoint anonymously");
			Requests++;
			if (HoldNext)
			{
				HoldNext = false;
				Held = true;
				try { await Task.Delay(15000, cancellationToken); }
				finally { HeldCancelled = cancellationToken.IsCancellationRequested; }
			}
			return new HttpResponseMessage(Status) { Content = new StringContent(Payload, Encoding.UTF8, "application/json") };
		}
	}
}
