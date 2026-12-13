using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;
using Windows.Graphics;
using Windows.UI;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunHomeOutputLayoutProbeAsync(string directory)
	{
		string proof = Path.Combine(directory, "home-output-layout.json");
		try
		{
			foreach (var session in _book.Sessions.ToArray())
				await CloseSessionAsync(session, activateAfter: true);
			string testFile = Path.Combine(directory, "页眉页脚测试.pdf");
			PdfBlankDocument.WriteNew(testFile, 620, 810, 3);

			await ResizeAsync(1440, 940);
			string recents = Path.Combine(directory, "recent-fit.json");
			_recentStore = new RecentFilesStore(recents);
			for (int index = 1; index <= 32; index++)
			{
				string path = Path.Combine(directory, $"首页最近-{index:00}.pdf");
				File.Copy(testFile, path, overwrite: true);
				_recentStore.Push(path, DateTime.UtcNow.AddMinutes(index - 32));
			}
			_recentStore.Save();
			_recentStore = RecentFilesStore.Load(recents);
			ShowStartPage();
			await RegionWaitAsync(() => RecentList.IsLoaded &&
				TypographyVisuals(RecentList).OfType<ScrollViewer>().Any(scroll => scroll.ScrollableHeight > 0),
				"homepage recent list has a scrollable viewport");
			var items = ((IEnumerable<RecentItemVm>)RecentList.ItemsSource).ToArray();
			RegionCheck(items.Length == 30 && items[0].FileName == "首页最近-32.pdf" &&
				items[^1].FileName == "首页最近-03.pdf" && RecentCount.Text == UiText.LF($"{30} 项"),
				"homepage saves, loads and shows the latest 30 in descending order");
			var recentScroll = TypographyVisuals(RecentList).OfType<ScrollViewer>().First();
			RegionCheck(recentScroll.ComputedVerticalScrollBarVisibility == Visibility.Visible,
				"homepage scrollbar is visible");
			recentScroll.ChangeView(null, recentScroll.ScrollableHeight, null, disableAnimation: true);
			await RegionWaitAsync(() => recentScroll.VerticalOffset >= recentScroll.ScrollableHeight - 2 &&
				RecentList.ContainerFromItem(items[^1]) is FrameworkElement tail &&
				tail.TransformToVisual(recentScroll).TransformPoint(default).Y < recentScroll.ViewportHeight,
				"the 30th entry is reachable using the recent list scrollbar");
			double recentScrollHeight = recentScroll.ScrollableHeight;
			string newestPath = items[0].Path;
			RegionCheck(items[0].SizeText == RecentDisplay.DescribeSize(new FileInfo(newestPath).Length),
				"existing recent entries show their on-disk file size");
			using (var file = new FileStream(newestPath, FileMode.Append, FileAccess.Write))
				file.Write(new byte[3072]);
			string updatedSize = RecentDisplay.DescribeSize(new FileInfo(newestPath).Length);
			ShowStartPage();
			await RegionWaitAsync(() => RecentList.ItemsSource is IReadOnlyList<RecentItemVm> rows &&
				rows.Count == 30 && rows[0].SizeText == updatedSize, "recent size refreshes when the length changes");

			VerifyMenuGrouping();
			var captions = await VerifyDialogCaptionsAsync();
			var (aboutWide, aboutTallHeight) = await VerifyAboutSizeAsync();
			await ResizeAsync(800, 640);
			var first = ((IReadOnlyList<RecentItemVm>)RecentList.ItemsSource)[0];
			RecentList.ScrollIntoView(first);
			await RegionWaitAsync(() => RecentList.ContainerFromItem(first) is FrameworkElement entry &&
				TypographyVisuals(entry).OfType<TextBlock>().Any(block => block.Name == "RecentFileSize" && block.ActualWidth > 0),
				"the file size is rendered on a narrow window");
			var row = (FrameworkElement)RecentList.ContainerFromItem(first);
			var metadata = TypographyVisuals(row).OfType<TextBlock>();
			var fileSize = metadata.Single(block => block.Name == "RecentFileSize");
			var openedTime = metadata.Single(block => block.Name == "RecentTime");
			double sizeRight = fileSize.TransformToVisual(row).TransformPoint(default).X + fileSize.ActualWidth;
			RegionCheck(fileSize.Text == updatedSize && fileSize.Text.EndsWith(" KiB", StringComparison.Ordinal) &&
				sizeRight <= openedTime.TransformToVisual(row).TransformPoint(default).X,
				"size is formatted in readable units and fits next to the time");
			var (aboutNarrow, aboutCompactHeight) = await VerifyAboutSizeAsync();
			RegionCheck(aboutWide > aboutNarrow + 150, "about expands on wide windows and fits a narrow window");

			await ResizeAsync(1440, 940);
			RegionCheck(await OpenPdfAsync(testFile), "open the header/footer fixture");
			GoToFitPage(0);
			var (wideBody, wideExtent) = await VerifyHeaderFooterAsync(shortWindow: false);
			await ResizeAsync(880, 590);
			var (shortBody, shortExtent) = await VerifyHeaderFooterAsync(shortWindow: true);
			RegionCheck(wideBody > 550 && wideBody > shortBody + 75 && shortExtent > shortBody,
				"larger default height on tall windows and scrollable controls on short windows");
			await VerifyHeaderFooterPreviewCancellationAsync();
			File.WriteAllText(proof, JsonSerializer.Serialize(new
			{
				Passed = true, RecentCount = items.Length, LastRecentFile = items[^1].FileName, RecentScrollHeight = recentScrollHeight,
				RecentFileSize = updatedSize, SizeRefreshedAfterFileChanged = true, SizeFitsNarrowHome = true,
				AboutWide = aboutWide, AboutNarrow = aboutNarrow, AboutTallHeight = aboutTallHeight,
				AboutCompactHeight = aboutCompactHeight, AboutTabsKeepHeight = true, AboutLegalTextSelectable = true,
				MenuCommandsGrouped = true, DialogCaptions = captions,
				HeaderFooterWideBody = wideBody, HeaderFooterWideExtent = wideExtent,
				HeaderFooterShortBody = shortBody, HeaderFooterShortExtent = shortExtent,
				SelectableTemplateHint = true, NewNumberPresets = 5, CustomTemplateRetained = true,
				HeaderFooterPreviewCancelled = true
			}));
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			File.WriteAllText(proof, JsonSerializer.Serialize(new { Passed = false, Error = error.ToString() }));
			Environment.Exit(1);
		}

		async Task ResizeAsync(double width, double height)
		{
			if (AppWindow.Presenter is OverlappedPresenter presenter)
				presenter.Restore();
			double scale = RootGrid.XamlRoot.RasterizationScale;
			AppWindow.Resize(new SizeInt32((int)(width * scale), (int)(height * scale)));
			await RegionWaitAsync(() => Math.Abs(RootGrid.XamlRoot.Size.Width - width) < 60,
				"test window reached the requested width");
		}

		async Task<IReadOnlyList<object>> VerifyDialogCaptionsAsync()
		{
			int previousTheme = CmbTheme.SelectedIndex;
			string? previousTemplateDirectory = _drawingTemplateProbeDirectory;
			var recorded = new List<object>();
			int[] themeSequence = [3, 1, 2, 3];
			ApplyThemeSelection(themeSequence[0]);
			var modal = new ContentDialog { Title = "Caption palette test", Content = new TextBlock { Text = "Test" } };
			var modalTask = DialogHost.ShowAsync(modal, RootGrid);
			try
			{
				await RegionWaitAsync(() => modal.IsLoaded, "modal caption loaded");
				var state = MovableDialog.Ensure(modal);
				var title = TypographyVisuals(state.Header).OfType<TextBlock>().Single(text => text.Name == "MovableDialogTitle");
				var glyph = (Microsoft.UI.Xaml.Shapes.Path)TypographyVisuals(state.Header).OfType<Button>()
					.Single(button => button.Name == "DialogHeaderClose").Content;
				foreach (int theme in themeSequence)
				{
					ApplyThemeSelection(theme);
					try
					{
						await RegionWaitAsync(() => ReadPalette(state.CaptionPalette, theme) is { } pair &&
							title.Foreground is SolidColorBrush titleBrush && titleBrush.Color.Equals(pair.Foreground) &&
							glyph.Stroke is SolidColorBrush stroke && stroke.Color.Equals(pair.Foreground) &&
							ReferenceEquals(state.CaptionPalette.Background, ThemePalette.Brush("HeaderBg")),
							"modal title, close button and background use the current theme " + theme);
					}
					catch (InvalidOperationException error)
					{
						throw new InvalidOperationException($"Modal {theme} owner={RootGrid.ActualTheme} dialog={modal.ActualTheme} " +
							$"bg={AsColor(state.CaptionPalette.Background)} fg={AsColor(state.CaptionPalette.BorderBrush)} " +
							$"title={AsColor(title.Foreground)} close={AsColor(glyph.Stroke)}", error);
					}
					var colors = ReadPalette(state.CaptionPalette, theme)!.Value;
					recorded.Add(new { Host = "Modal", Theme = theme, Background = colors.Background.ToString(), Text = colors.Foreground.ToString() });
				}
			}
			finally
			{
				modal.Hide();
				await modalTask;
			}

			_drawingTemplateProbeDirectory = Path.Combine(directory, "caption-template-fixture");
			var modelessTask = ShowDrawingRenameCoreAsync(Path.Combine(directory, "caption-rename-operations"),
				Path.Combine(directory, "caption-rename-preferences.json"));
			try
			{
				await RegionWaitAsync(() => _drawingRenameDialog?.IsLoaded == true && _drawingRenameWindow?.Window != null,
					"modeless drawing rename caption loaded");
				var window = _drawingRenameWindow!;
				var state = MovableDialog.Ensure(_drawingRenameDialog!);
				var frame = window.Window!.AppWindow.TitleBar;
				foreach (int theme in themeSequence)
				{
					ApplyThemeSelection(theme);
					try
					{
						await RegionWaitAsync(() => ReadPalette(state.CaptionPalette, theme) is { } pair &&
							frame.BackgroundColor is { } bg && bg.Equals(pair.Background) &&
							frame.ForegroundColor is { } fg && fg.Equals(CompositeText(pair.Foreground, bg)) &&
							frame.InactiveForegroundColor == fg && frame.ButtonForegroundColor == fg &&
							frame.InactiveBackgroundColor == bg && window.NativeCaptionStatus == (0, 0),
							"native caption and buttons match the live dialog theme " + theme);
					}
					catch (InvalidOperationException error)
					{
						throw new InvalidOperationException($"Modeless {theme} owner={RootGrid.ActualTheme} " +
							$"palette={AsColor(state.CaptionPalette.Background)}/{AsColor(state.CaptionPalette.BorderBrush)} " +
							$"frame={frame.BackgroundColor}/{frame.ForegroundColor} inactive={frame.InactiveBackgroundColor}/{frame.InactiveForegroundColor} " +
							$"button={frame.ButtonForegroundColor} DWM={window.NativeCaptionStatus}", error);
					}
					recorded.Add(new { Host = "Modeless", Theme = theme, Background = frame.BackgroundColor.ToString(),
						Text = frame.ForegroundColor.ToString(), DwmCaptionAndTextSet = true });
				}
			}
			finally
			{
				_drawingRenameDialog?.Hide();
				await modelessTask;
				_drawingTemplateProbeDirectory = previousTemplateDirectory;
				ApplyThemeSelection(previousTheme);
			}
			return recorded;

			static (Color Background, Color Foreground)? ReadPalette(Border palette, int theme)
			{
				if (palette.Background is not SolidColorBrush background || palette.BorderBrush is not SolidColorBrush foreground ||
					background.Color.A != 255)
					return null;

				Color bg = background.Color, fg = foreground.Color;
				bool matches = theme switch
				{
					1 => Brightness(bg) > 200 && Brightness(fg) < 90,
					2 => Brightness(bg) < 45 && Brightness(fg) > 180,
					_ => bg.Equals(Color.FromArgb(255, 50, 59, 65)) && fg.Equals(Color.FromArgb(255, 232, 234, 237))
				};
				return matches ? (bg, fg) : null;
			}

			static string AsColor(Brush? brush) => (brush as SolidColorBrush)?.Color.ToString() ?? "missing";

			static double Brightness(Color value) => value.R * .299 + value.G * .587 + value.B * .114;

			static Color CompositeText(Color text, Color background)
			{
				double alpha = text.A / 255.0;
				byte Mix(int fg, int bg) => (byte)Math.Round(fg * alpha + bg * (1 - alpha));
				return Color.FromArgb(255, Mix(text.R, background.R), Mix(text.G, background.G), Mix(text.B, background.B));
			}
		}

		void VerifyMenuGrouping()
		{
			CheckGroup("文件", "保存", "另存为 PDF…", "保存全部 PDF", "另存批注副本");
			CheckGroup("文件", "关闭文件", "关闭全部 PDF");
			CheckGroup("文件", "合并 PDF…", "拆分 PDF…", "替换 PDF 页面…");
			CheckGroup("文件", "打印 PDF…（Ctrl+P）", "输出图片…", "转纯图 PDF…", "导出 CAD（DWG/DXF）…");
			CheckGroup("编辑", "复制", "粘贴", "原位粘贴批注（Ctrl+Shift+V）");
			CheckGroup("高级编辑", "染色…", "框内对象染色…", "触及对象染色…");
			CheckGroup("文档", "添加页码…", "页眉和页脚", "水印");
			CheckGroup("文档", "单张 PDF 对比…", "切换对比显示模式", "导出对比（位图）…", "导出对比（矢量）…", "退出对比视图");
			CheckGroup("图纸", "单张图纸重命名…", "导出图纸集目录…");
			CheckGroup("批注", "文本框", "引线文本框", "云线引注", "套索选择", "插入图片批注…", "图章");
			CheckGroup("批注", "格式刷", "对齐");
			CheckGroup("OCR", "当前页识别…", "框选识别文字…", "取消识别");
			CheckGroup("OCR", "查看识别结果…", "清除识别定位框");
			CheckGroup("窗口", "打开的文档…", "上一个标签页", "下一个标签页");
			CheckGroup("帮助", "日志和诊断", "恢复未保存的编辑");
			RegionCheck(MenuDocumentLinks.Items.OfType<MenuFlyoutItem>().Select(item => item.Text)
				.SequenceEqual(new[] { UiText.L("新建链接…"), UiText.L("管理链接…") }),
				"link commands are registered inside the Document menu");
			var signatures = DocumentMenu.Items.OfType<MenuFlyoutSubItem>().Single(item => item.Text == UiText.L("证书签名"));
			RegionCheck(signatures.Items.OfType<MenuFlyoutItem>().Single().Text == UiText.L("查看与验证签名…"),
				"certificate signatures retain their own category");
			foreach (var menu in MainMenu.Items)
			{
				var entries = menu.Items;
				RegionCheck(entries[0] is not MenuFlyoutSeparator && entries[^1] is not MenuFlyoutSeparator &&
					!entries.Zip(entries.Skip(1)).Any(pair => pair.First is MenuFlyoutSeparator && pair.Second is MenuFlyoutSeparator),
					menu.Title + " has meaningful separators");
			}

			void CheckGroup(string menuTitle, params string[] labels)
			{
				var menu = MainMenu.Items.Single(entry => entry.Title == UiText.L(menuTitle));
				var captions = menu.Items.Select(item => item switch
				{
					MenuFlyoutItem action => action.Text,
					MenuFlyoutSubItem submenu => submenu.Text,
					_ => ""
				}).ToArray();
				int start = Array.IndexOf(captions, UiText.L(labels[0]));
				RegionCheck(start >= 0 && captions.Skip(start).Take(labels.Length).SequenceEqual(labels.Select(UiText.L)),
					menuTitle + " groups " + string.Join(" / ", labels));
			}
		}

		ContentDialog? CurrentAbout() => VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot)
			.Select(popup => popup.Child).OfType<UIElement>().SelectMany(TypographyVisuals).OfType<ContentDialog>()
			.FirstOrDefault(dialog => Equals(dialog.Tag, "aboutProductDialog"));

		async Task<(double Width, double Height)> VerifyAboutSizeAsync()
		{
			MenuAbout_Click(this, new RoutedEventArgs());
			await RegionWaitAsync(() => CurrentAbout() is { IsLoaded: true } current &&
				MovableDialog.Ensure(current).Surface?.ActualWidth > 0, "about dialog is arranged");
			var dialog = CurrentAbout()!;
			var surface = MovableDialog.Ensure(dialog).Surface!;
			double width = surface.ActualWidth, height = surface.ActualHeight;
			double expected = Math.Min(1140, RootGrid.XamlRoot.Size.Width - 48);
			RegionCheck(Math.Abs(width - expected) <= 24 && dialog.Content is Pivot { Items.Count: 4 },
				$"about width follows the 1140 DIP default and window size ({width:F0}/{expected:F0})");
			var pivot = (Pivot)dialog.Content;
			for (int index = 0; index < pivot.Items.Count; index++)
			{
				pivot.SelectedIndex = index;
				var pane = (FrameworkElement)((PivotItem)pivot.Items[index]).Content;
				await RegionWaitAsync(() => pane.IsLoaded && pane.ActualHeight > 0, "about tab is laid out");
				await Task.Delay(140);
				RegionCheck(Math.Abs(surface.ActualHeight - height) < 1.5 && surface.ActualHeight <= RootGrid.XamlRoot.Size.Height + 1,
					$"switching to About tab {index} keeps the frame height ({surface.ActualHeight:F1}/{height:F1})");
				if (index == 0)
					continue;
				var document = pane is TextBox text ? text : ((Grid)pane).Children.OfType<TextBox>().Single();
				RegionCheck(document.IsReadOnly && document.Text.Length > 0 && document.ActualHeight <= pivot.ActualHeight &&
					ScrollViewer.GetVerticalScrollBarVisibility(document) == ScrollBarVisibility.Auto, "legal text stays in the tab's scrolling viewport");
				document.SelectAll();
				RegionCheck(document.SelectedText == document.Text, "legal text remains selectable for copying");
				if (index == 3)
					RegionCheck(TypographyVisuals(pane).OfType<TextBlock>().Any(block =>
						block.Text == UiText.L("第三方组件、版权与完整许可原文")) &&
						!TypographyVisuals(pane).OfType<TextBlock>().Any(block => block.Text.Contains("支持选择及复制")),
						"the third-party heading omits the copy hint");
			}
			await ClickDocumentProbeDialogAsync(CurrentAbout, "CloseButton");
			await RegionWaitAsync(() => !DialogHost.IsOpen, "about dialog closed");
			return (width, height);
		}

		async Task VerifyHeaderFooterPreviewCancellationAsync()
		{
			PdfDocument document = _doc;
			int contentVersion = document.ContentVersion;
			await _gate.WaitAsync();
			try
			{
				Task editing = ShowHeaderFooterAsync(pageNumbers: false);
				await RegionWaitAsync(() => _documentOutputBusy && _documentOutputDialog is { IsLoaded: true },
					"header/footer preview is waiting for the PDFium gate");
				await ClickDocumentProbeDialogAsync(() => _documentOutputDialog, "CloseButton");
				await editing.WaitAsync(TimeSpan.FromSeconds(8));
				RegionCheck(_documentOutputDialog == null && _documentOutputTask == null &&
					!_documentOutputBusy && document.ContentVersion == contentVersion,
					"closing cancels an active preview before it acquires PDFium, leaving the document unchanged");
			}
			finally
			{
				_gate.Release();
			}
		}

		async Task<(double Viewport, double Extent)> VerifyHeaderFooterAsync(bool shortWindow)
		{
			Task editing = ShowHeaderFooterAsync(pageNumbers: false);
			await RegionWaitAsync(() => _documentOutputDialog is { IsLoaded: true, Content: ScrollViewer scroller } &&
				scroller.ViewportHeight > 0, "header/footer dialog is visible");
			var dialog = _documentOutputDialog!;
			var scroll = (ScrollViewer)dialog.Content;
			var hint = TypographyVisuals(scroll).OfType<TextBlock>().Single(block => block.Name == "HeaderFooterTemplateHint");
			RegionCheck(hint.IsTextSelectionEnabled && hint.Text.Contains("{page}") && hint.Text.Contains("{date}"),
				"the template help supports selecting the real placeholders for copying");
			hint.Focus(FocusState.Programmatic);
			hint.SelectAll();
			RegionCheck(hint.SelectedText == hint.Text && ClipboardTextFocus(),
				"template help is selected and retains the standard text copy shortcut");
			double viewport = scroll.ViewportHeight;
			double extent = scroll.ExtentHeight;
			if (shortWindow)
			{
				var scope = TypographyVisuals(scroll).OfType<ComboBox>().Single(control => Equals(control.Header, UiText.L("应用页面")));
				scroll.ChangeView(null, scroll.ScrollableHeight, null, disableAnimation: true);
				await RegionWaitAsync(() => scope.TransformToVisual(scroll).TransformPoint(default).Y + scope.ActualHeight <=
					scroll.ViewportHeight + 2 && scroll.VerticalOffset > 0, "bottom page-scope options remain reachable");
			}
			else
			{
				TypographyVisuals(scroll).OfType<ComboBox>().Single(control => control.Name == "HeaderFooterLayout").SelectedIndex = 0;
				var presets = TypographyVisuals(scroll).OfType<ComboBox>().Single(control => control.Name == "HeaderFooterNumberFormat");
				var template = TypographyVisuals(scroll).OfType<TextBox>().Single(control => control.Name == "HeaderFooterNumberTemplate");
				foreach ((string label, string example) in new[]
				{
					("1/N", "1/3"), ("[1]", "[1]"), ("(1 / N)", "(1 / 3)"), ("1 of N", "1 of 3"),
					(UiText.L("文件名 · 1 / N"), "图纸 · 1 / 3")
				})
				{
					presets.SelectedItem = label;
					var options = new HeaderFooterOptions { FooterCenter = template.Text };
					RegionCheck(options.Expand(options.FooterCenter, 0, 3, "图纸") == example,
						"page-number preset expands correctly: " + label);
				}
				template.Text = "sheet {page}";
				presets.SelectedItem = UiText.L("自定义模板");
				RegionCheck(template.Text == "sheet {page}", "custom selection keeps the user's template");
			}
			await ClickDocumentProbeDialogAsync(() => _documentOutputDialog, "CloseButton");
			await editing;
			return (viewport, extent);
		}
	}
}
