using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Localization;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
#if DEBUG
	private Action<ProcessStartInfo>? RecentLocationLaunchProbe { get; set; }
	private Task RecentLocationTask { get; set; } = Task.CompletedTask;
#endif

	private void RecentLocation_Click(object sender, RoutedEventArgs e)
	{
		if (sender is not MenuFlyoutItem { DataContext: RecentItemVm row } || _closePromptActive)
			return;

		RunWindowCommand(() =>
		{
			var task = RevealRecentLocationAsync(row.Path);
#if DEBUG
			RecentLocationTask = task;
#endif
			return task;
		});
	}

	private async Task RevealRecentLocationAsync(string path)
	{
		int refresh = _recentHomeRefresh;
#if DEBUG
		var probe = RecentLocationLaunchProbe;
#endif
		// A mapped drive may be offline. Keep the item and discard stale requests after navigation.
		bool exists = await Task.Run(() => Path.IsPathFullyQualified(path) &&
			!path.Contains('"') && File.Exists(path));
		if (_shutdownRequested || _closePromptActive || refresh != _recentHomeRefresh ||
			StartPage.Visibility != Visibility.Visible)
			return;
		if (!exists)
		{
			TxtStatus.Text = UiText.LF($"文件不存在或当前无法访问：{path}。最近记录已保留。");
			return;
		}

		try
		{
			// Use the same Explorer selection syntax as RevealTabFile, with a fixed executable path.
			var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
			var info = new ProcessStartInfo(explorer, $"/select,\"{path}\"") { UseShellExecute = false };
#if DEBUG
			if (probe != null)
			{
				probe(info);
				return;
			}
#endif
			using var process = Process.Start(info);
		}
		catch (Exception error)
		{
			TxtStatus.Text = UiText.L("打开资源管理器失败：") + error.Message;
		}
	}
}
