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
			string? token = await Task.Run(() => _updatePreferences.ClaimAutomaticCheck(DateTimeOffset.UtcNow), cancellation.Token);
			if (token == null)
				return;
			var outcome = await _releaseUpdates.CheckAsync(current, token, cancellation.Token);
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
		var password = new PasswordBox
		{
			Header = UiText.L("GitHub 读取令牌"), MaxLength = 512,
			Tag = "updateToken"
		};
		var saveToken = new Button { Content = UiText.L("保存令牌"), Tag = "updateSaveToken" };
		var removeToken = new Button { Content = UiText.L("移除令牌"), Tag = "updateRemoveToken", IsEnabled = settings.HasToken };
		var tokenHelp = new HyperlinkButton { Content = UiText.L("创建读取令牌"), NavigateUri = GitHubReleaseUpdates.CredentialHelp };
		var credentialBox = new Expander
		{
			Header = UiText.L("GitHub 访问"), Tag = "updateCredentials", IsExpanded = !settings.HasToken,
			HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
			Content = new StackPanel
			{
				Spacing = 8,
				Children =
				{
					new TextBlock
					{
						Text = UiText.L("私有内测需要该仓库的读取权限。创建令牌时选择 LYPDF 仓库，并将 Contents 权限设为只读。"),
						TextWrapping = TextWrapping.Wrap
					},
					password,
					new ToolbarFlowPanel { Spacing = 6, Children = { saveToken, removeToken, tokenHelp } }
				}
			}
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
			Children = { version, statusRow, actions, automatic, credentialBox }
		};
		var dialog = new ContentDialog { Title = UiText.L("检查更新"), CloseButtonText = UiText.L("关闭"), Content = body };
		using var lifetime = new CancellationTokenSource();
		AvailableRelease? available = null;
		bool checking = false;
		_updateDialog = dialog;

		void UpdateControls()
		{
			check.IsEnabled = saveToken.IsEnabled = !checking;
			removeToken.IsEnabled = !checking && _updatePreferences.Snapshot().HasToken;
			download.Visibility = available != null ? Visibility.Visible : Visibility.Collapsed;
		}

		async Task CheckAsync(bool collapseCredentialsOnSuccess = false)
		{
			if (checking || lifetime.IsCancellationRequested)
				return;
			available = null;
			if (current == null || _updatePreferences.SavedToken() is not { } token)
			{
				status.Text = current == null
					? UiText.L("当前构建缺少更新版本信息。")
					: UiText.L("请先保存可读取私有仓库的 GitHub 令牌。");
				credentialBox.IsExpanded = current != null;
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
				var result = await _releaseUpdates.CheckAsync(current, token, lifetime.Token);
				if (lifetime.IsCancellationRequested)
					return;
				available = result.Release;
				status.Text = available is { } release
					? UiText.LF($"可更新至 {release.Build.Version} · 构建 {release.Build.Number}")
					: result.Status switch
					{
						UpdateCheckStatus.Current => UiText.L("当前已是最新内测版本。"),
						UpdateCheckStatus.NoRelease => UiText.L("暂无可下载的内测版本。"),
						UpdateCheckStatus.AccessDenied => UiText.L("GitHub 令牌无效、已过期或缺少仓库读取权限。"),
						_ => UiText.L("暂时无法检查更新，请稍后再试。")
					};
				if (result.Status == UpdateCheckStatus.AccessDenied)
					credentialBox.IsExpanded = true;
				else if (collapseCredentialsOnSuccess && result.Status != UpdateCheckStatus.Unavailable)
					credentialBox.IsExpanded = false;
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
		saveToken.Click += async (_, _) =>
		{
			try
			{
				_updatePreferences.SetToken(password.Password.Trim());
				password.Password = "";
				await CheckAsync(collapseCredentialsOnSuccess: true);
			}
			catch (ArgumentException)
			{
				status.Text = UiText.L("请输入有效的 GitHub 读取令牌。");
				password.Focus(FocusState.Keyboard);
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Win32Exception)
			{
				status.Text = UiText.L("无法保存更新设置。");
			}
		};
		removeToken.Click += async (_, _) =>
		{
			try
			{
				_updatePreferences.SetToken(null);
				password.Password = "";
				CancelStartupUpdateCheck();
				_startupUpdate = null;
				StartupUpdateNotice.IsOpen = false;
				await CheckAsync();
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				status.Text = UiText.L("无法保存更新设置。");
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
			password.Password = "";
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
