using System;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Localization;
using PdfViewer.Services.Updates;
using PdfViewer.WinUI.Dialogs;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private UpdatePreferences _updatePreferences = new();
	private GitHubReleaseUpdates _releaseUpdates = new();
	private Func<Uri, Task<bool>> _openUpdatePage = async page => await Windows.System.Launcher.LaunchUriAsync(page);
	private CancellationTokenSource? _startupUpdateCancellation;
	private AvailableRelease? _startupUpdate;
	private UpdateChannel _startupUpdateChannel;
	private ContentDialog? _updateDialog;

	private async void MenuCheckUpdates_Click(object sender, RoutedEventArgs e)
	{
		await ShowUpdateDialogAsync();
	}

	internal async Task CheckForUpdatesAtStartupAsync()
	{
		if (_startupUpdateCancellation != null || _updateDialog != null || !_updatePreferences.Snapshot().Automatic)
			return;
		using var cancellation = new CancellationTokenSource();
		_startupUpdateCancellation = cancellation;
		try
		{
			await Task.Delay(TimeSpan.FromSeconds(4), cancellation.Token);
			var current = UpdateBuild.ReadInstalled(AppContext.BaseDirectory, ProductInfo.Version);
			if (current == null || _updateDialog != null)
				return;
			if (!await Task.Run(() => _updatePreferences.TryClaimAutomaticCheck(DateTimeOffset.UtcNow), cancellation.Token))
				return;
			var settings = _updatePreferences.Snapshot();
			if (!settings.Automatic || _updateDialog != null)
				return;
			var channel = settings.ChannelFor(current);
			var outcome = await _releaseUpdates.CheckAsync(current, channel, cancellation.Token);
			var latest = _updatePreferences.Snapshot();
			if (outcome.Release is { } release && !cancellation.IsCancellationRequested &&
				latest.Automatic && latest.ChannelFor(current) == channel && _updateDialog == null)
			{
				_startupUpdate = release;
				_startupUpdateChannel = channel;
				StartupUpdateNotice.Title = UiText.L("发现 LYPDF 新版本");
				StartupUpdateNotice.Message = DescribeAvailableUpdate(release.Build);
				StartupUpdateNotice.IsOpen = true;
			}
		}
		catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Win32Exception) { }
		finally
		{
			_startupUpdateCancellation = null;
		}
	}

	internal void CancelStartupUpdateCheck() => _startupUpdateCancellation?.Cancel();

	private static string DescribeAvailableUpdate(UpdateBuild build) => build.IsBeta
		? UiText.LF($"可更新至测试版 {build.Version} · 构建 {build.Number}")
		: UiText.LF($"可更新至正式版 {build.Version} · 构建 {build.Number}");

	private void ClearStartupUpdate()
	{
		CancelStartupUpdateCheck();
		_startupUpdate = null;
		StartupUpdateNotice.IsOpen = false;
	}

	private async void StartupUpdateDownload_Click(object sender, RoutedEventArgs e)
	{
		var settings = _updatePreferences.Snapshot();
		var current = UpdateBuild.ReadInstalled(AppContext.BaseDirectory, ProductInfo.Version);
		if (!settings.Automatic || current == null || settings.ChannelFor(current) != _startupUpdateChannel)
		{
			ClearStartupUpdate();
			await ShowUpdateDialogAsync();
			return;
		}
		if (_startupUpdate is { } release && await OpenReleasePageAsync(release.Page))
			ClearStartupUpdate();
	}

	private async Task ShowUpdateDialogAsync()
	{
		if (_updateDialog != null || _shutdownRequested)
			return;

		var current = UpdateBuild.ReadInstalled(AppContext.BaseDirectory, ProductInfo.Version);
		ClearStartupUpdate();
		var settings = _updatePreferences.Snapshot();
		var channel = settings.ChannelFor(current);
		var version = new TextBlock
		{
			Text = current != null
				? UiText.LF($"本机版本 {current.Version} · 构建 {current.Number}")
				: UiText.LF($"本机版本 {ProductInfo.Version}"),
			TextWrapping = TextWrapping.Wrap
		};
		var stable = new RadioButton
		{
			Content = UiText.L("仅正式版"), Tag = "updateStable", IsChecked = channel == UpdateChannel.StableOnly
		};
		var includeBeta = new RadioButton
		{
			Content = UiText.L("正式版和测试版"), Tag = "updateIncludeBeta", IsChecked = channel == UpdateChannel.IncludeBeta
		};
		var channelLabel = new TextBlock { Text = UiText.L("更新渠道"), VerticalAlignment = VerticalAlignment.Center };
		var channels = new StackPanel
		{
			Orientation = Orientation.Horizontal, Spacing = 16,
			Children = { channelLabel, stable, includeBeta }
		};
		AutomationProperties.SetName(channels, channelLabel.Text);
		var status = new TextBlock { Tag = "updateStatus", TextWrapping = TextWrapping.Wrap };
		AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
		var progress = new ProgressRing { Width = 18, Height = 18, Visibility = Visibility.Collapsed };
		var statusRow = new StackPanel
		{
			Orientation = Orientation.Horizontal, Spacing = 8,
			Children = { progress, status }
		};
		status.MaxWidth = 465;
		var automatic = new CheckBox
		{
			Content = UiText.L("启动后自动检查更新"), IsChecked = settings.Automatic,
			Tag = "updateAutomatic"
		};
		var removeToken = new Button
		{
			Content = UiText.L("移除旧版保存的本机令牌"), Tag = "updateRemoveToken",
			Visibility = settings.HasLegacyToken ? Visibility.Visible : Visibility.Collapsed
		};
		var privacy = new TextBlock
		{
			Text = UiText.L("通过 GitHub 公开发布页检查更新，无需登录或提供令牌。"),
			TextWrapping = TextWrapping.Wrap
		};
		var check = new Button { Content = UiText.L("检查更新"), Tag = "updateCheck" };
		var download = new Button
		{
			Content = UiText.L("下载更新"), Tag = "updateDownload", Visibility = Visibility.Collapsed,
			Style = (Style)Application.Current.Resources["AccentButtonStyle"]
		};
		var releases = new HyperlinkButton { Content = UiText.L("GitHub 发布页"), NavigateUri = GitHubReleaseUpdates.ReleasesPage };
		var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { check, download, releases } };
		var body = new StackPanel
		{
			MinWidth = 410, MaxWidth = 500, Spacing = 11,
			Children = { version, channels, statusRow, actions, automatic, privacy, removeToken }
		};
		var dialog = new ContentDialog { Title = UiText.L("检查更新"), CloseButtonText = UiText.L("关闭"), Content = body };
		using var lifetime = new CancellationTokenSource();
		AvailableRelease? available = null;
		CancellationTokenSource? pending = null;
		_updateDialog = dialog;

		void UpdateControls()
		{
			check.IsEnabled = removeToken.IsEnabled = pending == null;
			download.Visibility = available != null ? Visibility.Visible : Visibility.Collapsed;
		}

		async Task CheckAsync()
		{
			if (lifetime.IsCancellationRequested)
				return;
			pending?.Cancel();
			available = null;
			if (current == null)
			{
				status.Text = UiText.L("当前构建缺少更新版本信息。");
				UpdateControls();
				return;
			}

			using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
			pending = request;
			var requested = channel;
			progress.Visibility = Visibility.Visible;
			progress.IsActive = true;
			status.Text = UiText.L("正在检查更新…");
			UpdateControls();
			try
			{
				var result = await _releaseUpdates.CheckAsync(current, requested, request.Token);
				if (request.IsCancellationRequested || pending != request)
					return;
				if (SyncChannel())
				{
					await CheckAsync();
					return;
				}
				available = result.Release;
				status.Text = available is { } release
					? DescribeAvailableUpdate(release.Build)
					: result.Status switch
					{
						UpdateCheckStatus.Current => UiText.L("当前渠道没有更高版本。"),
						UpdateCheckStatus.NoRelease when channel == UpdateChannel.StableOnly => UiText.L("暂无可下载的正式版。"),
						UpdateCheckStatus.NoRelease => UiText.L("暂无可下载的正式版或测试版。"),
						UpdateCheckStatus.AccessDenied => UiText.L("无法访问公开版本列表，请稍后重试或打开 GitHub 发布页。"),
						_ => UiText.L("暂时无法检查更新，请稍后再试。")
					};
			}
			catch (OperationCanceledException) when (request.IsCancellationRequested) { }
			finally
			{
				if (pending == request)
				{
					pending = null;
					progress.IsActive = false;
					progress.Visibility = Visibility.Collapsed;
					UpdateControls();
				}
			}
		}

		// Another window may have changed the shared preference during a request.
		bool SyncChannel()
		{
			var saved = _updatePreferences.Snapshot().ChannelFor(current);
			if (channel == saved)
				return false;
			channel = saved;
			(channel == UpdateChannel.StableOnly ? stable : includeBeta).IsChecked = true;
			return true;
		}

		async void ChannelChecked(object sender, RoutedEventArgs args)
		{
			var selected = ReferenceEquals(sender, stable) ? UpdateChannel.StableOnly : UpdateChannel.IncludeBeta;
			if (channel == selected || lifetime.IsCancellationRequested)
				return;
			try
			{
				_updatePreferences.SetChannel(selected);
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				(channel == UpdateChannel.StableOnly ? stable : includeBeta).IsChecked = true;
				pending?.Cancel();
				available = null;
				status.Text = UiText.L("无法保存更新设置。");
				UpdateControls();
				return;
			}
			channel = selected;
			ClearStartupUpdate();
			await CheckAsync();
		}

		stable.Checked += ChannelChecked;
		includeBeta.Checked += ChannelChecked;
		check.Click += async (_, _) => { SyncChannel(); await CheckAsync(); };
		download.Click += async (_, _) =>
		{
			if (SyncChannel())
			{
				await CheckAsync();
				return;
			}
			if (available is { } release && await OpenReleasePageAsync(release.Page))
				ClearStartupUpdate();
		};
		removeToken.Click += (_, _) =>
		{
			try
			{
				_updatePreferences.RemoveLegacyToken();
				removeToken.Visibility = Visibility.Collapsed;
				privacy.Text = UiText.L("旧令牌已从本机移除。如需撤销授权，请前往 GitHub 设置。");
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				privacy.Text = UiText.L("无法保存更新设置。");
			}
		};
		bool updatingOption = false;
		automatic.Checked += SaveAutomaticOption;
		automatic.Unchecked += SaveAutomaticOption;
		void SaveAutomaticOption(object sender, RoutedEventArgs args)
		{
			if (updatingOption)
				return;
			try
			{
				_updatePreferences.SetAutomatic(automatic.IsChecked == true);
				if (automatic.IsChecked != true)
					ClearStartupUpdate();
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				updatingOption = true;
				automatic.IsChecked = _updatePreferences.Snapshot().Automatic;
				updatingOption = false;
				status.Text = UiText.L("无法保存更新设置。");
			}
		}
		dialog.Opened += async (_, _) => await CheckAsync();
		dialog.Closed += (_, _) => lifetime.Cancel();
		try
		{
			await DialogHost.ShowAsync(dialog, RootGrid);
		}
		catch (InvalidOperationException)
		{
			TxtStatus.Text = UiText.L("请先关闭当前对话框，再检查更新。");
		}
		finally
		{
			lifetime.Cancel();
			_updateDialog = null;
		}
	}

	private async Task<bool> OpenReleasePageAsync(Uri page)
	{
		try
		{
			if (await _openUpdatePage(page))
				return true;
		}
		catch (Exception exception) when (exception is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
		TxtStatus.Text = UiText.L("无法打开 GitHub 发布页。");
		return false;
	}
}
