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
	private ContentDialog? _updateDialog;

	private async void MenuCheckUpdates_Click(object sender, RoutedEventArgs e)
	{
		await ShowUpdateDialogAsync();
	}

	internal async Task CheckForUpdatesAtStartupAsync()
	{
		if (_startupUpdateCancellation != null || !_updatePreferences.Snapshot().Automatic)
			return;
		using var cancellation = new CancellationTokenSource();
		_startupUpdateCancellation = cancellation;
		try
		{
			await Task.Delay(TimeSpan.FromSeconds(4), cancellation.Token);
			var current = UpdateBuild.ReadInstalled(AppContext.BaseDirectory, ProductInfo.Version);
			if (current == null)
				return;
			if (!await Task.Run(() => _updatePreferences.TryClaimAutomaticCheck(DateTimeOffset.UtcNow), cancellation.Token))
				return;
			var outcome = await _releaseUpdates.CheckAsync(current, cancellation.Token);
			if (outcome.Release is { } release && !cancellation.IsCancellationRequested)
			{
				_startupUpdate = release;
				StartupUpdateNotice.Title = UiText.L("发现 LYPDF 新版本");
				StartupUpdateNotice.Message = UiText.LF($"版本 {release.Build.Version} · 构建 {release.Build.Number}");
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

	private async void StartupUpdateDownload_Click(object sender, RoutedEventArgs e)
	{
		if (_startupUpdate is { } release && await OpenReleasePageAsync(release.Page))
			StartupUpdateNotice.IsOpen = false;
	}

	private async Task ShowUpdateDialogAsync()
	{
		if (_updateDialog != null || _shutdownRequested)
			return;

		var current = UpdateBuild.ReadInstalled(AppContext.BaseDirectory, ProductInfo.Version);
		var settings = _updatePreferences.Snapshot();
		var version = new TextBlock
		{
			Text = current != null
				? UiText.LF($"本机版本 {current.Version} · 构建 {current.Number}")
				: UiText.LF($"本机版本 {ProductInfo.Version}"),
			TextWrapping = TextWrapping.Wrap
		};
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
			Children = { version, statusRow, actions, automatic, privacy, removeToken }
		};
		var dialog = new ContentDialog { Title = UiText.L("检查更新"), CloseButtonText = UiText.L("关闭"), Content = body };
		using var lifetime = new CancellationTokenSource();
		AvailableRelease? available = null;
		bool checking = false;
		_updateDialog = dialog;

		void UpdateControls()
		{
			check.IsEnabled = removeToken.IsEnabled = !checking;
			download.Visibility = available != null ? Visibility.Visible : Visibility.Collapsed;
		}

		async Task CheckAsync()
		{
			if (checking || lifetime.IsCancellationRequested)
				return;
			available = null;
			if (current == null)
			{
				status.Text = UiText.L("当前构建缺少更新版本信息。");
				UpdateControls();
				return;
			}

			checking = true;
			progress.Visibility = Visibility.Visible;
			progress.IsActive = true;
			status.Text = UiText.L("正在检查更新…");
			UpdateControls();
			try
			{
				var result = await _releaseUpdates.CheckAsync(current, lifetime.Token);
				if (lifetime.IsCancellationRequested)
					return;
				available = result.Release;
				status.Text = available is { } release
					? UiText.LF($"可更新至 {release.Build.Version} · 构建 {release.Build.Number}")
					: result.Status switch
					{
						UpdateCheckStatus.Current => UiText.L("当前已是最新测试版本。"),
						UpdateCheckStatus.NoRelease => UiText.L("暂无可下载的测试版本。"),
						UpdateCheckStatus.AccessDenied => UiText.L("无法访问公开版本列表，请稍后重试或打开 GitHub 发布页。"),
						_ => UiText.L("暂时无法检查更新，请稍后再试。")
					};
				if (result.Status == UpdateCheckStatus.Current)
					StartupUpdateNotice.IsOpen = false;
			}
			catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
			finally
			{
				checking = false;
				progress.IsActive = false;
				progress.Visibility = Visibility.Collapsed;
				UpdateControls();
			}
		}

		check.Click += async (_, _) => await CheckAsync();
		download.Click += async (_, _) =>
		{
			if (available is { } release && await OpenReleasePageAsync(release.Page))
				StartupUpdateNotice.IsOpen = false;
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
				{
					CancelStartupUpdateCheck();
					StartupUpdateNotice.IsOpen = false;
				}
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
