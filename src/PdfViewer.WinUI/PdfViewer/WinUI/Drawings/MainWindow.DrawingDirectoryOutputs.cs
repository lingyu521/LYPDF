using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private Flyout CreateDrawingDirectoryNameFlyout(bool pageLabels, IReadOnlyList<(string Key, string Name)> fields,
		IReadOnlyList<DrawingSetDirectoryRow> rows, int? previewPage,
		Func<IReadOnlyList<(int Page, string Name)>, Task> apply)
	{
		string command = UiText.L(pageLabels ? "生成页面标签" : "生成书签");
		var palette = UiThemePalette.For(RootGrid);
		var panelBackground = palette.Brush("PanelBg");
		var panelForeground = palette.Brush("PanelFg");
		var composer = new DrawingBookmarkComposer(RootGrid, new TextBox(), compact: true, simpleOnly: true,
			title: pageLabels ? "页面标签名称组合" : "书签名称组合") { Tag = "drawingDirectoryNameComposer" };
		composer.SetFields(fields.Where(field => field.Key != "page").DistinctBy(field => field.Key));
		composer.UseHighlightedPreview(RootGrid);
		composer.UseDefault();

		var surface = DialogTheme.Load<Border>("""
			<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
				Background='{ThemeResource SubtleBg}' BorderBrush='{ThemeResource CardBorder}'
				BorderThickness='1' CornerRadius='4' Padding='10' Tag='drawingDirectoryNameSurface' />
			""", RootGrid);
		surface.Child = composer;

		var context = new TextBlock
		{
			Tag = "drawingDirectoryNameStatus", FontSize = UiTypography.Compact,
			Foreground = panelForeground, TextWrapping = TextWrapping.Wrap
		};
		var confirm = new Button
		{
			Tag = "drawingDirectoryNameApply", Content = command,
			Style = (Style)Application.Current.Resources["AccentButtonStyle"]
		};
		var cancel = new Button
		{
			Tag = "drawingDirectoryNameCancel", Content = UiText.L("取消"),
			Background = panelBackground, Foreground = panelForeground
		};
		var title = new TextBlock
		{
			Text = command, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 16, Foreground = panelForeground
		};
		var commands = new StackPanel
		{
			Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right,
			Children = { confirm, cancel }
		};
		var content = new StackPanel
		{
			Spacing = 8, Tag = "drawingDirectoryNameOutput", Background = panelBackground,
			Children = { title, surface, context, commands }
		};
		AutomationProperties.SetName(content, command);
		var scroller = new ScrollViewer
		{
			Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
			RequestedTheme = DialogTheme.ResolveTheme(RootGrid),
			Width = Math.Min(540, Math.Max(260, RootGrid.XamlRoot.Size.Width - 72)),
			MaxHeight = Math.Max(180, RootGrid.XamlRoot.Size.Height - 64)
		};
		var style = new Style(typeof(FlyoutPresenter));
		style.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, scroller.Width + 24));
		style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(12)));
		style.Setters.Add(new Setter(Control.BackgroundProperty, panelBackground));
		style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
		var flyout = new Flyout { Content = scroller, Placement = FlyoutPlacementMode.Top, FlyoutPresenterStyle = style };

		var pages = rows.Select(row => (row.Page, Values: row.Current.Fields.ToDictionary(field => field.Key,
			field => field.Value.ReplaceLineEndings(" ").Trim(), StringComparer.Ordinal))).ToArray();
		(int Page, string Name)[] names = [];
		composer.FormatChanged += Update;
		cancel.Click += (_, _) => flyout.Hide();
		confirm.Click += async (_, _) =>
		{
			if (!confirm.IsEnabled)
				return;
			confirm.IsEnabled = false;
			flyout.Hide();
			await apply(names);
		};
		Update();
		return flyout;

		void Update()
		{
			var keys = composer.SelectedFields;
			string separator = composer.SelectedSeparator;
			names = pages.Select(row => (row.Page, Name: string.Join(separator, keys.Select(key => key == "page"
				? row.Page.ToString(CultureInfo.InvariantCulture) : row.Values.GetValueOrDefault(key, ""))
				.Where(value => value.Length > 0))))
				.Where(row => row.Name.Length is > 0 and <= 1024 && !row.Name.Any(char.IsControl)).ToArray();
			composer.SetNameExample(names.FirstOrDefault(item => item.Page == previewPage).Name ??
				names.FirstOrDefault().Name);
			confirm.IsEnabled = names.Length > 0;
			context.Text = keys.Count == 0 ? UiText.L("请添加至少一个字段。") :
				names.Length == pages.Length ? UiText.LF($"将处理 {names.Length} 个已勾选页面。") :
				UiText.LF($"将处理 {names.Length} 个页面。{pages.Length - names.Length} 个页面的名称为空或无效，将跳过。");
		}
	}

	private async Task<string> AppendDrawingDirectoryBookmarksAsync(PdfDocument document, TabSession session,
		IReadOnlyList<(int Page, string Name)> names, Func<bool> current)
	{
		await LoadBookmarksForDocAsync();
		if (!current())
			throw new OperationCanceledException();
		if (SignedDocumentEditingBlocked(document))
			return TxtStatus.Text;
		if (session.BookmarkLoadError is { } error)
			throw new IOException(UiText.L("无法追加书签：") + error);

		var before = _bookmarks.Select(item => item.ToOutlineItem()).ToList();
		var after = RegionBookmarkText.CloneTree(before);
		var existing = FlattenOutlineItems(after).Select(item => (item.Page, item.Title)).ToHashSet();
		int added = 0;
		foreach (var (page, name) in names)
		{
			if (!existing.Add((page - 1, name)))
				continue;
			after.Add(new OutlineItem { Page = page - 1, Title = name });
			added++;
		}
		if (added == 0)
			return UiText.L("所选页面已有相同书签。");

		CommitRegionBookmarks(session, before, after);
		return UiText.LF($"已生成 {added} 个书签，可整批撤销。Ctrl+S 保存。");
	}
}
