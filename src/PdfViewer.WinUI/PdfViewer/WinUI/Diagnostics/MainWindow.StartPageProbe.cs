#if DEBUG
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Localization;
using Windows.Graphics;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunStartPageProbeAsync(string directory)
	{
		directory = Path.GetFullPath(directory);
		string report = Path.Combine(directory, "start-page.json");
		var checks = new List<string>();
		var screenshots = new List<object>();
		object? largeWindow = null;
		try
		{
			_toolbarTestMode = true;
			_recentStore = new RecentFilesStore(Path.Combine(directory, "start-recent.json"));
			foreach (var session in _book.Sessions.ToArray())
				await CloseSessionAsync(session, activateAfter: true);
			await SizeWindow(1440, 960, 1);
			ShowStartPage();
			await RegionWaitAsync(() => StartPage.IsLoaded && RecentList.Items.Count == 0 &&
				RecentEmptyState.Visibility == Visibility.Visible && RecentCount.Text == UiText.LF($"{0} 项"),
				"empty history after closing the last document");
			Check(StartPage.AllowDrop, "the start page accepts drops without history");
			await Capture(StartPage, "start-empty");
			CheckBrand();

			// Use the real file lookup first. All screenshots with rows use invented paths only.
			string sample = Path.Combine(directory, "建筑 01 立面图.pdf");
			PdfBlankDocument.WriteNew(sample, 595, 842, 1);
			_recentStore.Push(sample);
			ShowStartPage();
			await RegionWaitAsync(() => RecentList.Items.Count == 1 &&
				RecentList.Items[0] is RecentItemVm item && item.Path == sample, "read the temporary PDF");
			Check(RecentList.Items[0] is RecentItemVm row &&
				row.SizeText == RecentDisplay.DescribeSize(new FileInfo(sample).Length), "read file size from disk");
			_recentStore.Clear();
			TxtStatus.Text = "";
			RecentList.IsHitTestVisible = false;
			RecentItemVm[] examples =
			[
				Example(@"D:\项目\滨江文化中心\建筑\A-102  二层平面图.pdf", 18.6, 3),
				Example(@"D:\项目\滨江文化中心\建筑\A-301  南立面图及剖面图.pdf", 9.24, 24),
				Example(@"D:\项目\云栖人才公寓\施工图\标准层平面图（修订版）.pdf", 12.8, 68),
				Example(@"D:\项目\科创园二期\结构\S-205  屋面梁配筋图.pdf", 6.35, 180),
				Example(@"D:\项目\滨江文化中心\设计复核\幕墙节点深化意见.pdf", 3.72, 1520),
				Example(@"D:\项目\智算中心\机电\M-101  冷冻水系统图.pdf", 24.5, 3010),
				Example(@"D:\项目\云栖人才公寓\报审\建筑设计说明.pdf", 1.85, 5760),
				Example(@"D:\项目\青河学校\总图\校园总平面布置图.pdf", 7.58, 5 * 1440),
				Example(@"D:\项目\科创园二期\给排水\W-202  地下室给水平面图.pdf", 4.26, 7 * 1440),
				Example(@"D:\项目\南湖体育馆\电气\E-103  看台照明平面图.pdf", 8.94, 9 * 1440),
				Example(@"D:\项目\青河学校\景观\庭院铺装分区图.pdf", 15.7, 12 * 1440)
			];
			await DisplayExamples(examples);
			await Capture(StartPage, "start-light");
			await Capture(RootGrid, "start-window");
			MeasureLargeWindow(examples);
			await Filter("a-102", examples[0]);
			await Filter("滨江文化中心", examples[0], examples[1], examples[4]);
			await Filter("does-not-exist");
			await Filter("", examples);
			await SizeWindow(1240, 876, 3);
			Check(IsCoolGrayTheme, "cool gray selected in the test window");
			await DisplayExamples(examples);
			await Capture(StartPage, "start-cool-gray");
			await SizeWindow(1240, 876, 2);
			Check(!IsCoolGrayTheme && RootGrid.ActualTheme == ElementTheme.Dark, "switch from cool gray to dark");
			await DisplayExamples(examples);
			await Capture(StartPage, "start-dark");
			await SizeWindow(1060, 760, 1);
			await DisplayExamples(examples);
			await Capture(StartPage, "start-medium");
			await SizeWindow(740, 700, 1);
			await DisplayExamples(examples);
			await Capture(StartPage, "start-narrow");
			await SizeWindow(520, 640, 1);
			await DisplayExamples(examples);
			await Capture(StartPage, "start-compact-" + UiText.CurrentLanguage);
			RecentList.ScrollIntoView(examples[^1]);
			await RegionWaitAsync(() => RecentList.ContainerFromItem(examples[^1]) is FrameworkElement tail &&
				tail.TransformToVisual(RecentList).TransformPoint(default).Y < RecentList.ActualHeight,
				"reach the last row in a narrow window");

			RecentList.IsHitTestVisible = true;
			await VerifyRecentLocations(sample);
			_recentStore.Push(sample);
			ShowStartPage();
			await RegionWaitAsync(() => RecentList.Items.Count == 1 && RecentList.Items[0] is RecentItemVm last &&
				last.Path == sample && RecentList.ContainerFromIndex(0) is FrameworkElement, "restore a real recent item");
			var peer = FrameworkElementAutomationPeer.CreatePeerForElement((FrameworkElement)RecentList.ContainerFromIndex(0));
			((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
			await RegionWaitAsync(() => _doc?.FilePath == sample && StartPage.Visibility == Visibility.Collapsed &&
				!_pendingRender, "open a recent PDF using the row");
			Check(_doc?.PageCount == 1, "opened the test document and hid the start page");
			File.WriteAllText(report, JsonSerializer.Serialize(new { Passed = true, Language = UiText.CurrentLanguage,
				LargeWindow = largeWindow, Checks = checks, Screenshots = screenshots }, new JsonSerializerOptions { WriteIndented = true }));
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			File.WriteAllText(report, JsonSerializer.Serialize(new { Passed = false, Error = error.ToString(),
				LargeWindow = largeWindow, Checks = checks, Screenshots = screenshots }));
			Environment.Exit(1);
		}

		static RecentItemVm Example(string path, double sizeMiB, int minutes) => UiRecentItem(
			new RecentFileEntry { Path = path, LastOpenedUtc = DateTime.UtcNow.AddMinutes(-minutes) },
			(long)(sizeMiB * 1024 * 1024));

		async Task VerifyRecentLocations(string first)
		{
			string second = Path.Combine(directory, "建筑 02 节点详图.pdf");
			PdfBlankDocument.WriteNew(second, 595, 842, 1);
			RecentStore.Push(second);
			RecentStore.Push(first);
			ShowStartPage();
			await RegionWaitAsync(() => RecentList.Items.Count == 2 && RecentList.Items[1] is RecentItemVm other &&
				other.Path == second, "display two local example files");
			ProcessStartInfo? captured = null;
			RecentLocationLaunchProbe = info => captured = info;
			try
			{
				await InvokeLocation(first, true);
				await InvokeLocation(second, true, 1);
				await Filter("节点详图", (RecentItemVm)RecentList.Items[1]);
				await InvokeLocation(second, true);
				string moved = second + ".away";
				File.Move(second, moved);
				try
				{
					await InvokeLocation(second, false);
					Check(TxtStatus.Text == UiText.LF($"文件不存在或当前无法访问：{second}。最近记录已保留。") &&
						RecentStore.Items.Any(entry => entry.Path == second) && RecentList.Items.Count == 1,
						"unavailable file shows a localized warning and keeps its recent entry");
				}
				finally
				{
					File.Move(moved, second);
				}
			}
			finally
			{
				RecentLocationLaunchProbe = null;
				HomeSearch.Text = "";
				RecentStore.Remove(second);
			}

			async Task InvokeLocation(string expectedPath, bool exists, int index = 0)
			{
				captured = null;
				RecentList.ScrollIntoView(RecentList.Items[index]);
				await RegionWaitAsync(() => RecentList.ContainerFromIndex(index) is ListViewItem
					{ Content: RecentItemVm vm, IsLoaded: true } && vm.Path == expectedPath, "realize the current recent row");
				var container = (ListViewItem)RecentList.ContainerFromIndex(index);
				var menu = container.ContextFlyout as MenuFlyout ??
					throw new InvalidOperationException("Missing recent file context menu.");
				var item = menu.Items.OfType<MenuFlyoutItem>().Single();
				var before = RecentLocationTask;
				bool closed = false;
				void OnClosed(object? _, object __) => closed = true;
				menu.Closed += OnClosed;
				try
				{
					menu.ShowAt(container);
					await RegionWaitAsync(() => item.IsLoaded, "show the recent file menu");
					Check(item.IsEnabled && item.DataContext is RecentItemVm selected && selected.Path == expectedPath,
						"context menu resolves " + Path.GetFileName(expectedPath));
					var peer = new MenuFlyoutItemAutomationPeer(item);
					((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
					await RegionWaitAsync(() => !ReferenceEquals(RecentLocationTask, before), "dispatch file location action");
					await RecentLocationTask;
					if (!closed)
						menu.Hide();
					await RegionWaitAsync(() => closed, "dismiss recent file menu before reusing it");
				}
				finally
				{
					menu.Closed -= OnClosed;
					if (!closed)
						menu.Hide();
				}
				string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
				Check(exists ? captured is { UseShellExecute: false } && captured.FileName == explorer &&
					captured.Arguments == $"/select,\"{expectedPath}\"" : captured == null,
					exists ? "select the exact quoted path without starting Explorer" : "do not launch Explorer for a missing file");
				Check(_doc == null && _book.Count == 0 && StartPage.Visibility == Visibility.Visible,
					"the context action does not open the PDF");
			}
		}

		void Check(bool success, string reason)
		{
			RegionCheck(success, reason);
			checks.Add(reason);
		}

		async Task SizeWindow(int width, int height, int theme)
		{
			if (AppWindow.Presenter is OverlappedPresenter presenter)
				presenter.Restore();
			ApplyThemeSelection(theme);
			double scale = RootGrid.XamlRoot.RasterizationScale;
			AppWindow.Resize(new SizeInt32((int)(width * scale), (int)(height * scale)));
			await RegionWaitAsync(() => Math.Abs(RootGrid.XamlRoot.Size.Width - width) < 60, "resize start page");
			await Task.Delay(250);
			RootGrid.UpdateLayout();
		}

		async Task DisplayExamples(RecentItemVm[] examples)
		{
			++_recentHomeRefresh;
			_homeRecents = examples;
			ApplyRecentFilter();
			await RegionWaitAsync(() => RecentList.Items.Count == examples.Length &&
				RecentList.ContainerFromIndex(0) is FrameworkElement, "load sample rows");
			RecentList.ScrollIntoView(examples[0]);
			RootGrid.UpdateLayout();
			CheckBrand();
			Check(StartPage.AllowDrop && HomeSearch.IsEnabled && HomeSearch.ActualWidth > 0 && RecentList.ActualHeight > 0 &&
				RecentList.Visibility == Visibility.Visible && RecentEmptyState.Visibility == Visibility.Collapsed,
				"drop, search and recent files remain available");
		}

		void CheckBrand()
		{
			Check(!TypographyVisuals(HomeRail).OfType<Button>().Any(), "the brand panel contains no buttons");
			if (HomeRail.Visibility == Visibility.Collapsed)
			{
				Check(StartPage.ActualHeight < 300, "only very short windows can hide the brand panel");
				return;
			}
			Check(HomeBrand.Visibility == Visibility.Visible && HomeBrand.ActualWidth > 0 &&
				HomeLogo.Visibility == Visibility.Visible && HomeLogo.Source != null && HomeLogo.ActualHeight > 0 &&
				HomeWordmark.Text == "LYPDF" && HomeWordmark.Visibility == Visibility.Visible && HomeWordmark.ActualWidth > 0,
				"the logo and LYPDF name are visible");
			if (StartPage.ActualWidth < 820)
				Check(HomeRail.ActualWidth > HomeRail.ActualHeight &&
					HomeRail.TransformToVisual(StartPage).TransformPoint(default).Y + HomeRail.ActualHeight <=
					HomeSearch.TransformToVisual(StartPage).TransformPoint(default).Y + 1,
					"compact branding sits above the search field");
		}

		void MeasureLargeWindow(RecentItemVm[] examples)
		{
			Check(HomeRail.TransformToVisual(StartPage).TransformPoint(default).X + HomeRail.ActualWidth <=
				RecentList.TransformToVisual(StartPage).TransformPoint(default).X + 1 &&
				HomePavilion.Visibility == Visibility.Visible && HomeOrbit.Visibility == Visibility.Visible,
				"full branding and illustration sit to the left of the list");
			var viewport = TypographyVisuals(RecentList).OfType<ScrollViewer>().First();
			double Top(FrameworkElement row) => row.TransformToVisual(viewport).TransformPoint(default).Y;
			var rows = examples.Select(item => (FrameworkElement)RecentList.ContainerFromItem(item)).ToArray();
			double pitch = Top(rows[1]) - Top(rows[0]);
			int visible = rows.Count(row => row.ActualHeight > 0 && Top(row) >= -0.5 &&
				Top(row) + row.ActualHeight <= viewport.ViewportHeight + 0.5);
			var labels = rows.Select(row => TypographyVisuals(row).OfType<TextBlock>().ToArray()).ToArray();
			var names = labels.Select(items => items.Single(t => t.Name == "RecentFileName")).ToArray();
			var paths = labels.Select(items => items.Single(t => t.Name == "RecentFullPath")).ToArray();
			largeWindow = new
			{
				RowPitchDip = pitch, FullyVisibleRows = visible, ViewportHeightDip = viewport.ViewportHeight,
				FileNameFontDip = names[0].FontSize, PathFontDip = paths[0].FontSize,
				MaxPathHeightDip = paths.Max(t => t.ActualHeight)
			};
			Check(pitch is > 0 and <= 56, "recent row spacing is at most 56 DIP");
			Check(visible >= 10, "at least 10 complete rows fit in the light window");
			Check(names.All(t => t.FontSize == 13) && paths.All(t => t.FontSize == 12),
				"recent file names and paths use 13 and 12 DIP text");
			Check(paths.Select(t => t.Text).SequenceEqual(examples.Select(x => x.Path)) &&
				paths.All(t => t.ActualHeight is > 0 and <= 24), "all sample paths fit on one line");
		}

		async Task Filter(string query, params RecentItemVm[] expected)
		{
			HomeSearch.Text = query;
			await RegionWaitAsync(() => RecentList.Items.Cast<RecentItemVm>().Select(x => x.Path)
				.SequenceEqual(expected.Select(x => x.Path)), "apply recent search " + query);
			Check(RecentList.Visibility == (expected.Length == 0 ? Visibility.Collapsed : Visibility.Visible),
				$"filter '{query}' shows {expected.Length} results");
		}

		async Task Capture(FrameworkElement element, string name)
		{
			await Task.Delay(240);
			RootGrid.UpdateLayout();
			string file = name + ".png";
			await CaptureDialogAsync(element, Path.Combine(directory, file));
			screenshots.Add(new { File = file, Width = element.ActualWidth, Height = element.ActualHeight });
		}
	}
}
#endif
