// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using PdfViewer.Ocr;
using PdfViewer.Services.Drawings;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private ContentDialog? _migrationDialog;
	private sealed record MigrationVersion(TabSession Session, PdfDocument Document, int Content, long Revision)
	{
		internal static MigrationVersion Capture(TabSession s) => new(s, s.Doc!, s.Doc!.ContentVersion, s.AnnotationPreviewRevision);
		internal bool Current => Session.Doc == Document && !Document.IsDisposed && Document.ContentVersion == Content &&
			Session.AnnotationPreviewRevision == Revision;
	}

	private void MenuMigrateAnnotations_Click(object sender, RoutedEventArgs e) => RunWindowCommand(ShowMigrationAsync);

	private async Task ShowMigrationAsync()
	{
		if (CannotStartFlatten || DialogHost.IsOpen || _migrationDialog != null || _doc == null || SignedDocumentEditingBlocked()) return;
		FinishInlineText();
		if (_contentTextEditor != null && !await CompleteContentTextAsync()) return;
		if (_doc == null || CannotStartFlatten || DialogHost.IsOpen || SignedDocumentEditingBlocked()) return;
		var destination = MigrationVersion.Capture(_s);
		var sources = _book.Sessions.Where(s => s != _s && s.Doc is { IsDisposed: false } && s.Doc != _doc).ToArray();
		string title = FlatText("批注迁移", "Migrate annotations");
		if (sources.Length == 0)
		{
			await DialogHost.ShowAsync(new ContentDialog { Title = title, CloseButtonText = UiText.L("关闭"),
				Content = FlatText("请在同一窗口打开两份 PDF，切换到接收批注的文档，再选择「批注迁移」。",
					"Open both PDFs in this window. Switch to the destination and choose Migrate annotations.") }, RootGrid);
			return;
		}

		var source = Picker(FlatText("来源文档", "Source PDF"), "migrationSource");
		foreach (var s in sources)
		{
			var item = new ComboBoxItem { Content = $"{s.DisplayName}  ·  {s.Doc!.PageCount} " + FlatText("页", "pages"), Tag = s };
			ToolTipService.SetToolTip(item, s.TabTooltip);
			source.Items.Add(item);
		}
		source.SelectedIndex = 0;
		var target = new TextBox { Header = FlatText("目标文档（当前）", "Destination (current)"), IsReadOnly = true,
			Text = $"{_s.DisplayName}  ·  {_doc.PageCount} " + FlatText("页", "pages") };
		ToolTipService.SetToolTip(target, _s.TabTooltip);
		var mode = Picker(FlatText("对应方式", "Match by"), "migrationMode");
		mode.ItemsSource = new[] { FlatText("按页码", "Page number"), FlatText("按图号", "Drawing number"), FlatText("自定义", "Custom") };
		mode.SelectedIndex = 0;
		var range = new TextBox { Header = FlatText("来源页码（* 为全部）", "Source pages (* for all)"), Text = "*",
			Tag = "migrationRange", PlaceholderText = "1-5,8" };
		var custom = new TextBox { Header = FlatText("来源页 = 目标页（可换行）", "Source = destination (one pair per line)"),
			PlaceholderText = "1-3=5-7, 4=2", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 86, Tag = "migrationCustom" };
		var scheme = Picker(FlatText("图号来源", "Drawing number source"), "migrationScheme");
		scheme.Items.Add(new ComboBoxItem { Content = FlatText("页面标签为图号", "Use page labels as drawing numbers") });
		string? catalogError = null;
		try
		{
			foreach (var s in UsableDrawingSchemes(DrawingTemplates.ReadCatalog()))
				scheme.Items.Add(new ComboBoxItem { Content = s.Name, Tag = s.Id });
		}
		catch (Exception ex) { catalogError = DrawingTemplateError(ex); }
		scheme.SelectedIndex = 0;
		var kind = Picker(FlatText("批注类型", "Type"), "migrationKind");
		var author = Picker(FlatText("批注作者", "Author"), "migrationAuthor");
		var hint = Caption();
		var status = Caption();
		status.Tag = "migrationStatus";
		var form = new StackPanel { Spacing = 7, Width = Math.Clamp(RootGrid.ActualWidth - 142, 320, 740) };
		var filters = new StackPanel { Spacing = 6 };
		filters.Children.Add(Row(source, target));
		var mappings = Row(mode, range, scheme);
		Grid.SetColumnSpan(range, 2);
		FlatPut(mappings, custom, 1);
		Grid.SetColumnSpan(custom, 2);
		filters.Children.Add(mappings);
		filters.Children.Add(Row(kind, author));
		filters.Children.Add(hint);
		form.Children.Add(filters);
		var list = MigrationPreviewList();
		var table = FlatGrid(-1);
		FlatRows(table, 0, 1);
		var head = FlatGrid(62, 66, -1, 56, 56, -1.6);
		head.Background = ContractBrush("HeaderBg");
		head.Padding = new Thickness(10,5,24,5);
		var headers = new[] { FlatText("源页","From"), FlatText("目标页","To"), FlatText("图号","Drawing no."),
			FlatText("批注","Marks"), FlatText("回复","Replies"), FlatText("预检结果","Review") };
		for (int i = 0; i < headers.Length; i++)
		{
			var block = FlatLabel(headers[i]);
			block.Foreground = ContractBrush("HeaderFg");
			FlatPut(head, block, i);
		}
		FlatPut(table, head);
		FlatPut(table, list, 0, 1);
		table.Height = Math.Clamp(RootGrid.ActualHeight - 532, 102, 245);
		form.Children.Add(FlatFrame(this, table));
		form.Children.Add(status);
		var dialog = new ContentDialog
		{
			Title = title, Content = new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
				MaxHeight = Math.Max(240, RootGrid.ActualHeight - 198) },
			PrimaryButtonText = FlatText("复制批注", "Copy annotations"), IsPrimaryButtonEnabled = false,
			SecondaryButtonText = FlatText("预检对应关系", "Preview"), CloseButtonText = UiText.L("取消"),
			DefaultButton = ContentDialogButton.None, PrimaryButtonStyle = (Style)Application.Current.Resources["AccentButtonStyle"]
		};
		dialog.Resources["ContentDialogMaxWidth"] = 880d;
		MovableDialog.Enable(dialog, title);
		AnnotationPageCopy[] plan = [];
		MigrationVersion? origin = null;
		CancellationTokenSource? running = null;
		int total = 0;
		(int Source, int Mode, string Range, int Scheme, int Kind, int Author) Inputs() =>
			(source.SelectedIndex, mode.SelectedIndex, mode.SelectedIndex == 2 ? custom.Text : range.Text,
				scheme.SelectedIndex, kind.SelectedIndex, author.SelectedIndex);
		var reviewed = Inputs();
		source.SelectionChanged += (_, _) => Reload();
		mode.SelectionChanged += (_, _) => Reset();
		kind.SelectionChanged += (_, _) => Reset();
		author.SelectionChanged += (_, _) => Reset();
		scheme.SelectionChanged += (_, _) => Reset();
		// TextChanged is deferred by WinUI and can run after a fast preview has completed.
		// Invalidate synchronously and recheck the exact input again at commit.
		range.TextChanging += (_, _) => Reset();
		custom.TextChanging += (_, _) => Reset();
		dialog.Closing += (_, args) =>
		{
			if (running == null) return;
			args.Cancel = true;
			running.Cancel();
			status.Text = FlatText("正在停止…", "Stopping…");
		};
		dialog.SecondaryButtonClick += (sender, args) =>
		{
			args.Cancel = true;
			if (running == null) _ = ReviewAsync();
		};
		dialog.PrimaryButtonClick += (_, args) =>
		{
			args.Cancel = true;
			if (running != null || plan.Length == 0 || reviewed != Inputs() || !Current() || CannotStartFlatten || SignedDocumentEditingBlocked())
			{
				Reset();
				status.Text = FlattenSourceChanged().Message;
				return;
			}
			try
			{
				CommitAnnotationsToPages(destination.Session, plan);
				TxtStatus.Text = FlatText($"已向 {plan.Length} 页复制 {total} 项批注。可整批撤销，Ctrl+S 保存。",
					$"Copied {total} annotations to {plan.Length} pages. Undo as one action. Ctrl+S to save.");
				args.Cancel = false;
			}
			catch (Exception ex) { Reset(); status.Text = ex.Message; }
		};
		Reload();
		_migrationDialog = dialog;
		try { await DialogHost.ShowAsync(dialog, RootGrid); }
		finally { running?.Cancel(); _migrationDialog = null; }

		TabSession Source() => (TabSession)((ComboBoxItem)source.SelectedItem).Tag;
		bool Current() => !_shutdownRequested && _s == destination.Session && destination.Current &&
			origin is { Current: true } && _book.Sessions.Contains(origin.Session) && origin.Session == Source();

		void Reload()
		{
			var items = AnnotationFlattenPlan.Inspect(Source().AnnotsByPage, []);
			kind.Items.Clear();
			author.Items.Clear();
			kind.Items.Add(new ComboBoxItem { Content = UiText.L("全部类型") });
			author.Items.Add(new ComboBoxItem { Content = FlatText("全部作者", "All authors") });
			foreach (var key in items.Select(i => i.Kind).Distinct().Order())
				kind.Items.Add(new ComboBoxItem { Content = FlattenLabel(key).Label, Tag = key });
			foreach (var name in items.SelectMany(i => i.Authors).Distinct().Order())
				author.Items.Add(new ComboBoxItem { Content = FlattenAuthor(name), Tag = name });
			kind.SelectedIndex = author.SelectedIndex = 0;
			range.Text = "*";
			custom.Text = "";
			Reset();
		}

		void Reset()
		{
			plan = [];
			list.ItemsSource = null;
			dialog.IsPrimaryButtonEnabled = false;
			bool drawing = mode.SelectedIndex == 1;
			scheme.Visibility = drawing ? Visibility.Visible : Visibility.Collapsed;
			range.Visibility = mode.SelectedIndex == 2 ? Visibility.Collapsed : Visibility.Visible;
			custom.Visibility = mode.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
			Grid.SetColumnSpan(range, drawing ? 1 : 2);
			hint.Text = mode.SelectedIndex switch
			{
				1 when scheme.SelectedIndex == 0 => catalogError ?? FlatText("按完整页面标签匹配。也可选择图框样板读取图号。空白或重复图号跳过。",
					"Match full page labels or choose a title block template. Blank or duplicate numbers are skipped."),
				1 => FlatText("读取两份文档的图框。仅匹配两边唯一且无需复核的图号。", "Read both title blocks. Only unique, verified numbers match."),
				2 => FlatText("示例  1-3=5-7, 4=2。两边页数须一致，目标页不能重复。", "Example  1-3=5-7, 4=2. Use equal ranges and distinct destinations."),
				_ => FlatText("按实际页序号一一对应。图幅不同时按可见页面右下角对齐，保持纸面尺寸。", "Match physical page numbers. Preserve size and align at the visible bottom right.")
			};
			status.Text = FlatText("先预检再复制。批注组和回复随原批注迁移，只读外部批注请先转换。目标页已有批注保留。",
				"Preview before copying. Groups and threads stay intact. Convert read-only markups first. Existing annotations are kept.");
		}

		async Task ReviewAsync()
		{
			using var operation = new CancellationTokenSource();
			var token = operation.Token;
			running = operation;
			Reset();
			filters.IsHitTestVisible = false;
			foreach (Control control in new Control[] { source, mode, kind, author, range, custom, scheme }) control.IsEnabled = false;
			dialog.IsSecondaryButtonEnabled = false;
			try
			{
				if (Source().Doc == null) throw FlattenSourceChanged();
				reviewed = Inputs();
				origin = MigrationVersion.Capture(Source());
				if (!Current()) throw FlattenSourceChanged();
				var from = origin;
				string? type = (kind.SelectedItem as ComboBoxItem)?.Tag as string;
				string? user = (author.SelectedItem as ComboBoxItem)?.Tag as string;
				int n = from.Document.PageCount, m = destination.Document.PageCount;
				MigrationPair[] pairs;
				if (mode.SelectedIndex == 2) pairs = AnnotationMigration.Custom(custom.Text, n, m);
				else
				{
					if (!AnnotationFlattenPlan.TryPages(range.Text, n, out var pages)) throw new FormatException();
					if (mode.SelectedIndex == 0) pairs = AnnotationMigration.ByPage(pages, m);
					else
					{
						string? id = ((ComboBoxItem)scheme.SelectedItem).Tag as string;
						string[] left = await NumbersAsync(from, id, FlatText("来源", "Source"));
						token.ThrowIfCancellationRequested();
						string[] right = await NumbersAsync(destination, id, FlatText("目标", "Destination"));
						pairs = AnnotationMigration.ByNumber(pages, left, right);
					}
				}
				status.Text = FlatText("正在核对批注、回复和页面尺寸…", "Checking annotations, threads and page geometry…");
				if (!Current()) throw FlattenSourceChanged();
				var selected = pairs.Select(p => p.Source).ToHashSet();
				var data = from.Session.AnnotsByPage.Where(e => selected.Contains(e.Key)).ToDictionary(e => e.Key, e => e.Value.ToList());
				(Dictionary<int, AnnotationPageFrame> left, Dictionary<int, AnnotationPageFrame> right, ExternalPdfAnnotation[] external) frames;
				var matched = pairs.Where(p => p.Target.HasValue).ToArray();
				using (await PdfiumGate.EnterAsync(token))
				{
					if (!Current()) throw FlattenSourceChanged();
					var geometry = await Task.Run(() =>
					{
						var left = Frames(from.Document, matched.Select(p => p.Source));
						var right = Frames(destination.Document, matched.Select(p => p.Target!.Value));
						var external = from.Document.ReadExternalAnnotations(token).Where(a => selected.Contains(a.Page)).ToArray();
						return (left, right, external);
					}, token);
					frames = geometry;
				}
				if (!Current()) throw FlattenSourceChanged();
				var rows = await Task.Run(() => AnnotationMigration.Prepare(pairs, data, frames.external, frames.left, frames.right, type, user, token), token);
				token.ThrowIfCancellationRequested();
				if (!Current()) throw FlattenSourceChanged();
				if (reviewed != Inputs()) throw FlattenSourceChanged();
				list.ItemsSource = rows.Select(MigrationLine).ToArray();
				plan = rows.Where(r => r.Copy != null).Select(r => r.Copy!).ToArray();
				total = rows.Sum(r => r.Count);
				int replies = rows.Sum(r => r.Replies), skipped = rows.Sum(r => r.Skipped), outside = rows.Count(r => r.Outside);
				status.Text = FlatText($"可复制 {plan.Length}/{rows.Count} 页，{total} 项批注，{replies} 条回复。跳过或筛除 {skipped} 项，{outside} 页可能超出图幅。复制后可整批撤销。",
					$"{plan.Length}/{rows.Count} pages, {total} markups, {replies} replies. {skipped} skipped or filtered. {outside} pages may overflow. Undo as one action.");
				dialog.IsPrimaryButtonEnabled = plan.Length != 0;

				Dictionary<int, AnnotationPageFrame> Frames(PdfDocument doc, IEnumerable<int> indices) =>
					indices.Distinct().ToDictionary(p => p, p => { token.ThrowIfCancellationRequested(); return AnnotationPageFrame.Read(doc, p); });

				async Task<string[]> NumbersAsync(MigrationVersion doc, string? schemeId, string caption)
				{
					if (!Current()) throw FlattenSourceChanged();
					var all = Enumerable.Range(0, doc.Document.PageCount).ToArray();
					if (schemeId == null)
					{
						using (await PdfiumGate.EnterAsync(token))
						{
							if (!Current()) throw FlattenSourceChanged();
							return all.Select(doc.Document.GetPageLabel).ToArray();
						}
					}
					var service = new DrawingSetDirectoryService(DrawingTemplates, DrawingInfo);
					var progress = new Progress<(int Done,int Total)>(p =>
					{
						if (operation == running && !token.IsCancellationRequested)
							status.Text = $"{caption}  ·  {p.Done}/{p.Total}";
					});
					bool Live() => !token.IsCancellationRequested && doc.Current;
					var assignments = await Task.Run(() => service.RecommendAsync(doc.Document, doc.Content, Live, all, token, progress, schemeId), token);
					var values = await Task.Run(() => service.ReadAsync(doc.Document, doc.Content, Live, assignments,
						OcrStrategy.PreferNative, token, progress, new HashSet<string> { "drawingNumber" }), token);
					string[] numbers = Enumerable.Repeat("", all.Length).ToArray();
					foreach (var result in values)
					{
						var field = result.Information?.Fields.FirstOrDefault(f => f.Key == "drawingNumber");
						if (field is { NeedsReview: false } && string.IsNullOrEmpty(result.Error))
							numbers[result.Match.Page - 1] = field.Value ?? "";
					}
					return numbers;
				}
			}
			catch (FormatException)
			{
				status.Text = mode.SelectedIndex == 2 ? FlatText("请检查页码、范围长度和重复目标页。示例  1-3=5-7, 4=2", "Check page limits, range lengths and duplicate destinations. Example  1-3=5-7, 4=2") :
					FlatText("请填写有效的来源页码，例如 1-5,8。", "Enter a valid source range such as 1-5,8.");
			}
			catch (OperationCanceledException) { status.Text = FlatText("预检已停止，未修改文档。", "Review stopped. No changes made."); }
			catch (AnnotationPageApplyLimitException) { status.Text = FlatText("批注或图片过多，请缩小范围或按类型、作者分批迁移。", "Reduce the page range or filter by author or type."); }
			catch (Exception ex) { status.Text = ex.Message; }
			finally
			{
				running = null;
				filters.IsHitTestVisible = true;
				foreach (Control control in new Control[] { source, mode, kind, author, range, custom, scheme }) control.IsEnabled = true;
				dialog.IsSecondaryButtonEnabled = true;
			}
		}

		static Grid Row(params FrameworkElement[] items)
		{
			var row = FlatGrid(items.Select(_ => -1d).ToArray());
			row.ColumnSpacing = 10;
			for (int i = 0; i < items.Length; i++) FlatPut(row, items[i], i);
			return row;
		}
		static TextBlock Caption() => new() { FontSize = UiTypography.Compact, TextWrapping = TextWrapping.Wrap };
		static ComboBox Picker(string header, string tag) => new() { Header = header, Tag = tag, HorizontalAlignment = HorizontalAlignment.Stretch };
	}

	public sealed record MigrationPreviewLine(string From, string To, string Drawing, string Count, string Replies, string Result, string Help);

	private static MigrationPreviewLine MigrationLine(MigrationPage row)
	{
		string message = row.Pair.Match switch
		{
			MigrationMatch.DuplicateSource => FlatText("来源图号重复", "Duplicate in source"),
			MigrationMatch.DuplicateTarget => FlatText("目标图号重复", "Duplicate in destination"),
			MigrationMatch.MissingNumber => FlatText("图号缺失或待复核", "Missing or uncertain number"),
			MigrationMatch.NoTarget => FlatText("无对应目标页", "No matching page"),
			_ when row.Outside => FlatText("注意，可能超出图幅", "May extend beyond page"),
			_ when row.Skipped != 0 => FlatText($"跳过或筛除 {row.Skipped} 项", $"{row.Skipped} skipped or filtered"),
			_ when row.Count == 0 => FlatText("无可复制批注", "No eligible markups"),
			_ => FlatText("可复制", "Ready")
		};
		return new((row.Pair.Source + 1).ToString(), (row.Pair.Target + 1)?.ToString() ?? "—", row.Pair.Number,
			row.Count.ToString(), row.Replies.ToString(), message, $"{row.Pair.Number}  {message}".Trim());
	}

	private static ListView MigrationPreviewList()
	{
		var style = new Style(typeof(ListViewItem));
		style.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 27d));
		style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
		style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
		return new ListView
		{
			Tag = "migrationPreview", SelectionMode = ListViewSelectionMode.None, ItemContainerStyle = style,
			ItemTemplate = (DataTemplate)XamlReader.Load("""
				<DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
				  <Grid Padding="10,4,24,4" ToolTipService.ToolTip="{Binding Help}">
				    <Grid.ColumnDefinitions><ColumnDefinition Width="62"/><ColumnDefinition Width="66"/><ColumnDefinition/>
				      <ColumnDefinition Width="56"/><ColumnDefinition Width="56"/><ColumnDefinition Width="1.6*"/></Grid.ColumnDefinitions>
				    <TextBlock Text="{Binding From}" FontSize="{ThemeResource UiCompactFontSize}"/>
				    <TextBlock Grid.Column="1" Text="{Binding To}" FontSize="{ThemeResource UiCompactFontSize}"/>
				    <TextBlock Grid.Column="2" Text="{Binding Drawing}" FontSize="{ThemeResource UiCompactFontSize}" TextTrimming="CharacterEllipsis"/>
				    <TextBlock Grid.Column="3" Text="{Binding Count}" FontSize="{ThemeResource UiCompactFontSize}"/>
				    <TextBlock Grid.Column="4" Text="{Binding Replies}" FontSize="{ThemeResource UiCompactFontSize}"/>
				    <TextBlock Grid.Column="5" Text="{Binding Result}" FontSize="{ThemeResource UiCompactFontSize}" TextTrimming="CharacterEllipsis"/>
				  </Grid>
				</DataTemplate>
				""")
		};
	}
}
