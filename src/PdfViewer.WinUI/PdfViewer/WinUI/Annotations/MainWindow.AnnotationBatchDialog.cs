// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed partial class AnnotationBatchDialog
	{
		private readonly MainWindow _owner;
		private readonly MigrationVersion _destination;
		private MigrationVersion _origin;
		private readonly int _sourcePage;
		private readonly HashSet<string>? _selection;
		private bool Migrating => _selection == null;
		private readonly bool _narrow;
		internal ContentDialog Dialog { get; } = new();
		private readonly StackPanel _filters = new() { Spacing = 6 };
		private readonly ComboBox _scope;
		private readonly TextBox _range;
		private readonly TextBox _search = Identify(new TextBox { Header = FlatText("搜索名称或页码", "Search name or page") },
			"AnnotationBatchSearch");
		private readonly ListView _choices = Identify(CompactList(ListViewSelectionMode.Multiple), "AnnotationBatchChoices");
		private readonly TextBlock _selectedText = Caption();
		private readonly StackPanel _choiceArea = new() { Spacing = 4 };
		private readonly ComboBox _parity = Picker(FlatText("奇偶筛选", "Parity"), "AnnotationBatchParity");
		private readonly TextBox _exclude = Identify(new TextBox { Header = FlatText("排除页（实际页码）", "Exclude physical pages"),
			PlaceholderText = "2,6-8" }, "AnnotationBatchExclude");
		private readonly CheckBox _skip = Identify(new CheckBox { IsChecked = true, VerticalAlignment = VerticalAlignment.Bottom,
			Content = FlatText("跳过重复批注", "Skip duplicates") }, "AnnotationBatchSkipDuplicates");
		private readonly ListView _rows = Identify(CompactList(ListViewSelectionMode.Single), "AnnotationBatchRows");
		private readonly Canvas _placement = new() { Width = 168, Height = 108 };
		private readonly TextBlock _details = Identify(Caption(), "AnnotationBatchPlacement");
		private readonly TextBlock _status = Identify(Caption(), "AnnotationBatchStatus");
		private readonly ProgressBar _progress = Identify(new ProgressBar { Minimum = 0, Maximum = 1, VerticalAlignment = VerticalAlignment.Center },
			"AnnotationBatchProgress");
		private readonly Button _stop = Identify(new Button { Content = FlatText("停止", "Stop") }, "AnnotationBatchStop");
		private readonly Grid _progressArea = FlatGrid(-1, 0);
		private readonly HashSet<string> _marked = new(StringComparer.Ordinal);
		private sealed record Choice(string Display, int Page, ExtractionBookmark? Bookmark);
		private Choice[] _available = [];
		private bool _updatingList;
		private bool _hasChoices;
		private ExtractionBookmark[]? _outline;
		private List<OutlineItem>? _pending;

		internal AnnotationBatchDialog(MainWindow owner, MigrationVersion destination, HashSet<string>? selection,
			bool allPages, TabSession[] sources)
		{
			_owner = owner;
			_origin = _destination = destination;
			_selection = selection;
			_sourcePage = owner._page;
			double width = Math.Clamp(owner.RootGrid.ActualWidth - 144, 300, 824);
			_narrow = width < 630;
			_scope = Picker(Migrating ? FlatText("选择来源页", "Select source pages") : FlatText("应用页面", "Apply to"),
				"AnnotationBatchScope");
			_scope.Tag = Migrating ? "migrationScope" : "annotationApplyScope";
			_scope.ItemsSource = new[] { FlatText("全部页面", "All pages"), FlatText("实际页码", "Page numbers"),
				FlatText("书签目标页", "Bookmark targets"), FlatText("书签整章", "Bookmark chapters"), FlatText("页面标签", "Page labels") };
			_scope.SelectedIndex = Migrating || !allPages ? 1 : 0;
			_range = Identify(new TextBox { Header = FlatText("实际页码（* 为全部）", "Page numbers (* for all)"),
				Text = Migrating ? "*" : $"1-{destination.Document.PageCount}", PlaceholderText = "1-5,8" }, "AnnotationBatchRange");
			_range.Tag = Migrating ? "migrationRange" : "annotationApplyRange";
			_status.Tag = Migrating ? "migrationStatus" : "annotationApplyStatus";
			_parity.ItemsSource = new[] { FlatText("全部", "All"), FlatText("仅奇数页", "Odd pages"), FlatText("仅偶数页", "Even pages") };
			_parity.SelectedIndex = 0;
			if (Migrating) SetupMigration(sources);
			else _filters.Children.Add(Caption(FlatText(
				$"来源第 {_sourcePage + 1} 页，自动排除原页。按可见页面右下角对齐，保留纸面尺寸、批注组和回复。",
				$"Source page {_sourcePage + 1} is excluded. Keep size, groups and replies. Align at the visible bottom right.")));
			var field = new Grid();
			field.Children.Add(_range);
			field.Children.Add(_search);
			_filters.Children.Add(Row(_scope, field));
			_choices.Height = 118;
			AutomationProperties.SetName(_choices, FlatText("书签或页面标签，多选", "Bookmarks or labels, multiple selection"));
			var clear = Identify(new Button { Content = FlatText("清除选择", "Clear selection") }, "AnnotationBatchClear");
			clear.Click += (_, _) => { _marked.Clear(); FilterChoices(); };
			var selected = FlatGrid(-1, 0);
			FlatPut(selected, _selectedText);
			FlatPut(selected, clear, 1);
			_choiceArea.Children.Add(FlatFrame(owner, _choices));
			_choiceArea.Children.Add(selected);
			_filters.Children.Add(_choiceArea);
			_filters.Children.Add(Row(_parity, _exclude, _skip));
			_progressArea.ColumnSpacing = 8;
			_progressArea.Visibility = Visibility.Collapsed;
			FlatPut(_progressArea, _progress);
			FlatPut(_progressArea, _stop, 1);
			_stop.Click += (_, _) => Stop();
			_rows.Tag = Migrating ? "migrationPreview" : "annotationApplyPreview";
			_rows.Height = Math.Clamp(owner.RootGrid.ActualHeight - (Migrating ? 590 : 465), 144, 224);
			AutomationProperties.SetName(_rows, FlatText("逐页预检结果", "Page review"));
			var preview = new StackPanel { Spacing = 5, Padding = new Thickness(6) };
			preview.Children.Add(_placement);
			preview.Children.Add(_details);
			var table = _narrow ? FlatGrid(-1) : FlatGrid(-1, 210);
			table.ColumnSpacing = table.RowSpacing = 8;
			if (_narrow) FlatRows(table, 0, 0);
			FlatPut(table, FlatFrame(owner, _rows));
			FlatPut(table, FlatFrame(owner, preview), _narrow ? 0 : 1, _narrow ? 1 : 0);
			var content = new StackPanel { Spacing = 7, Width = width };
			content.Children.Add(_filters);
			content.Children.Add(_progressArea);
			content.Children.Add(_status);
			content.Children.Add(table);
			string title = Migrating ? FlatText("批注迁移", "Migrate annotations") : FlatText("应用批注到页面", "Apply annotations to pages");
			Dialog.Title = title;
			Dialog.Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
				HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = Math.Max(220, owner.RootGrid.ActualHeight - 204) };
			Dialog.PrimaryButtonText = Migrating ? FlatText("复制批注", "Copy annotations") : FlatText("应用", "Apply");
			Dialog.SecondaryButtonText = FlatText("预检", "Preview");
			Dialog.CloseButtonText = UiText.L("取消");
			Dialog.DefaultButton = ContentDialogButton.None;
			Dialog.PrimaryButtonStyle = (Style)Application.Current.Resources["AccentButtonStyle"];
			Dialog.Resources["ContentDialogMaxWidth"] = 920d;
			MovableDialog.Enable(Dialog, title);
			Dialog.Opened += (_, _) =>
			{
				foreach (var button in TypographyVisuals(Dialog).OfType<Button>())
				{
					string? id = button.Name switch { "PrimaryButton" => "AnnotationBatchCommit",
						"SecondaryButton" => "AnnotationBatchPreview", "CloseButton" => "AnnotationBatchCancel", _ => null };
					if (id != null) AutomationProperties.SetAutomationId(button, id);
				}
			};
			Dialog.Closing += (_, e) =>
			{
				if (_running == null) return;
				e.Cancel = true;
				Stop();
			};
			Dialog.SecondaryButtonClick += (sender, e) => { e.Cancel = true; _ = RunAsync(Step.Review); };
			Dialog.PrimaryButtonClick += (sender, e) => { e.Cancel = true; _ = RunAsync(Step.Commit); };
			_scope.SelectionChanged += (_, _) => ChangeScope();
			_range.TextChanging += (_, _) => Invalidate();
			_exclude.TextChanging += (_, _) => Invalidate();
			_parity.SelectionChanged += (_, _) => Invalidate();
			_skip.Checked += (_, _) => Invalidate();
			_skip.Unchecked += (_, _) => Invalidate();
			_search.TextChanging += (_, _) => FilterChoices();
			_choices.SelectionChanged += (_, e) =>
			{
				if (_updatingList) return;
				foreach (string removed in e.RemovedItems) _marked.Remove(removed);
				foreach (string added in e.AddedItems) _marked.Add(added);
				ChoiceCount();
				Invalidate();
			};
			_rows.SelectionChanged += (_, _) => DisplayPlacement();
			ChangeScope();
		}

		private void ChangeScope()
		{
			Invalidate();
			_marked.Clear();
			_available = [];
			_outline = null;
			_pending = null;
			_hasChoices = false;
			_search.Text = "";
			bool multiple = _scope.SelectedIndex >= 2;
			_range.Visibility = Show(_scope.SelectedIndex == 1);
			_range.IsEnabled = _scope.SelectedIndex == 1;
			_search.Visibility = _choiceArea.Visibility = Show(multiple);
			FilterChoices();
			if (multiple) _ = RunAsync(Step.Load);
		}

		private void FilterChoices()
		{
			Invalidate();
			string query = _search.Text.Trim();
			_updatingList = true;
			try
			{
				var visible = _available.Where(x => x.Display.Contains(query, StringComparison.OrdinalIgnoreCase))
					.Select(x => x.Display).ToArray();
				_choices.ItemsSource = visible;
				foreach (string value in visible.Where(_marked.Contains)) _choices.SelectedItems.Add(value);
				ChoiceCount();
			}
			finally { _updatingList = false; }
		}

		private void ChoiceCount()
		{
			int visible = _choices.Items.Count;
			_selectedText.Text = FlatText($"已选 {_marked.Count} 项（含隐藏项） · 显示 {visible}/{_available.Length}",
				$"{_marked.Count} selected including hidden · Showing {visible}/{_available.Length}");
		}

		private async Task LoadChoicesAsync(CancellationToken token)
		{
			var scope = _scope.SelectedIndex;
			int count = _origin.Document.PageCount;
			if (scope == 4)
			{
				var labels = await Reader.LabelsAsync(_origin, FlatText("页面标签", "Page labels"), token);
				Check(token);
				_available = labels.Select((label, page) => new Choice($"{page + 1}  ·  {label}", page, null))
					.Where(x => !string.IsNullOrWhiteSpace(labels[x.Page])).ToArray();
			}
			else
			{
				bool english = ExtractEnglish;
				_pending = _origin.Session.PendingBookmarks;
				var pending = _pending;
				using (await PdfiumGate.EnterAsync(token))
				{
					Check(token);
					_outline = await Task.Run(() => PdfExtractionSelection.Bookmarks(pending ??
						_origin.Document.GetBookmarksTree().Cast<OutlineItem>().ToList(), count, english), token);
				}
				Check(token);
				_available = _outline.Select((item, index) =>
				{
					string page = (scope == 3 ? item.ChapterError : item.TargetError) ??
						(scope == 3 ? $"{item.Page + 1}–{item.EndPage + 1}" : $"{item.Page + 1}");
					return new Choice($"{index + 1}.  {item.Path}  ·  {page}", item.Page, item);
				}).ToArray();
			}
			_hasChoices = true;
			FilterChoices();
			if (_available.Length == 0)
				_status.Text = FlatText("本文件没有可选项，请改用实际页码。", "No items available. Use page numbers.");
		}

		private int[] SelectedPages()
		{
			int count = _origin.Document.PageCount;
			var chosen = _available.Where(x => _marked.Contains(x.Display));
			ExtractionPages pages = _scope.SelectedIndex switch
			{
				0 => PdfExtractionSelection.Parse("all", count, ExtractEnglish),
				1 => PdfExtractionSelection.Parse(_range.Text.Trim() == "*" ? "all" : _range.Text, count, ExtractEnglish),
				2 or 3 => PdfExtractionSelection.FromBookmarks(chosen.Select(c => c.Bookmark!), _scope.SelectedIndex == 3, ExtractEnglish),
				4 => new(chosen.Select(c => c.Page).ToArray(), 0),
				_ => throw new FormatException()
			};
			return AnnotationBatchPlan.Filter(pages, count, _parity.SelectedIndex, _exclude.Text,
				Migrating ? null : _sourcePage, ExtractEnglish);
		}

		private FrameworkElement Row(params FrameworkElement[] controls)
		{
			if (_narrow)
			{
				var stack = new StackPanel { Spacing = 4 };
				foreach (var control in controls) stack.Children.Add(control);
				return stack;
			}
			var grid = FlatGrid(controls.Select(_ => -1d).ToArray());
			grid.ColumnSpacing = 10;
			for (int i = 0; i < controls.Length; i++) FlatPut(grid, controls[i], i);
			return grid;
		}

		private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
		private static TextBlock Caption(string text = "") => new() { Text = text, FontSize = UiTypography.Compact,
			TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
		private static T Identify<T>(T element, string id) where T : FrameworkElement
		{
			element.Tag = id;
			AutomationProperties.SetAutomationId(element, id);
			return element;
		}
		private static ComboBox Picker(string header, string id) => Identify(new ComboBox
			{ Header = header, HorizontalAlignment = HorizontalAlignment.Stretch }, id);
		private static ListView CompactList(ListViewSelectionMode selectionMode)
		{
			var style = new Style(typeof(ListViewItem));
			style.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 30d));
			style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6,3,20,3)));
			style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
			return new ListView { SelectionMode = selectionMode, ItemContainerStyle = style, ItemTemplate = (DataTemplate)XamlReader.Load("""
				<DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
				  <TextBlock Text="{Binding}" FontSize="{ThemeResource UiCompactFontSize}" TextWrapping="Wrap"/>
				</DataTemplate>
				""") };
		}
	}
}
