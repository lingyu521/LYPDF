// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using PdfViewer.Drawings;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed partial class RevisionWorkflow
	{
		private readonly ContentDialog _dialog = Id(new ContentDialog(), "RevisionDialog");
		private readonly ComboBox _source = Picker("RevisionSource");
		private readonly ComboBox _scheme = Picker("RevisionScheme");
		private readonly ComboBox _filter = Picker("RevisionFilter");
		private readonly Button _pair = Command("RevisionPair", FlatText("自动配对", "Match"));
		private readonly Button _remap = Command("RevisionRemap", FlatText("改配", "Reassign"));
		private readonly Button _skip = Command("RevisionSkip", FlatText("跳过", "Skip"));
		private readonly Button _confirm = Command("RevisionConfirm", FlatText("确认页对", "Confirm pair"));
		private readonly Button _overlay = Command("RevisionOverlay", FlatText("叠图", "Overlay"));
		private readonly Button _correct = Command("RevisionCorrect", FlatText("校正批注落点", "Align annotations"));
		private readonly Button _check = Command("RevisionCheck", FlatText("检查差异", "Compare"));
		private readonly TextBox _target = Id(new TextBox { PlaceholderText = FlatText("新版页码", "New page"),
			MaxLength = 9, MinWidth = 86 }, "RevisionTargetPage");
		private readonly TextBox _range = Id(new TextBox { Text = "*", PlaceholderText = "1,3-5", MinWidth = 100 }, "RevisionRange");
		private readonly TextBlock _summary = Caption();
		private readonly TextBlock _status = Id(Caption(), "RevisionStatus");
		private readonly TextBlock _progress = Id(Caption(), "RevisionProgress");
		private readonly ListView _rows = Id(new ListView { SelectionMode = ListViewSelectionMode.Single }, "RevisionRows");
		private readonly bool _narrow;
		private DrawingRevisionRow? Selected => _rows.SelectedItem as DrawingRevisionRow;
		private readonly string[] _states = [FlatText("已配对", "Paired"), FlatText("新版新增", "New"),
			FlatText("旧版未匹配", "Old only"), FlatText("空号", "Blank"), FlatText("重名", "Duplicate"),
			FlatText("已跳过", "Skipped"), FlatText("新版待改配", "Released")];

		private static T Id<T>(T element, string id) where T : FrameworkElement
		{
			AutomationProperties.SetAutomationId(element, id);
			return element;
		}

		private static ComboBox Picker(string id) => Id(new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch,
			HorizontalContentAlignment = HorizontalAlignment.Stretch, MinWidth = 0 }, id);
		private static Button Command(string id, string text) => Id(new Button { Content = text }, id);
		private static TextBlock Caption() => new() { FontSize = UiTypography.Compact, TextWrapping = TextWrapping.Wrap,
			VerticalAlignment = VerticalAlignment.Center };

		private static void Buttons(ContentDialog dialog, string primary, string secondary, string close)
		{
			foreach (var button in TypographyVisuals(dialog).OfType<Button>())
			{
				string? id = button.Name switch { "PrimaryButton" => primary, "SecondaryButton" => secondary,
					"CloseButton" => close, _ => null };
				if (id != null) Id(button, id);
			}
		}

		internal RevisionWorkflow(MainWindow owner, MigrationVersion newer, TabSession[] sources)
		{
			_owner = owner;
			_new = newer;
			double width = Math.Clamp(owner.RootGrid.ActualWidth - 144, 300, 980);
			_narrow = width < 730;
			_dialog.Title = Title;
			_dialog.Resources["ContentDialogMaxWidth"] = 1080d;
			_dialog.PrimaryButtonText = FlatText("预检迁移…", "Preview migration…");
			_dialog.SecondaryButtonText = FlatText("取消检查", "Stop");
			_dialog.CloseButtonText = FlatText("关闭", "Close");
			_dialog.DefaultButton = ContentDialogButton.None;
			_dialog.PrimaryButtonStyle = (Style)Application.Current.Resources["AccentButtonStyle"];
			MovableDialog.Enable(_dialog, Title);
			foreach (var session in sources)
			{
				var choice = new ComboBoxItem { Content = FileName(session), Tag = session };
				ToolTipService.SetToolTip(choice, session.TabTooltip);
				_source.Items.Add(choice);
			}
			_source.Header = FlatText("旧版 · 来源", "Old · source");
			_source.SelectedIndex = 0;
			var target = new TextBox { Header = FlatText("新版 · 当前文档", "New · current PDF"),
				Text = FileName(newer.Session), IsReadOnly = true };
			ToolTipService.SetToolTip(target, newer.Session.TabTooltip);
			_scheme.Header = FlatText("图号来源", "Drawing numbers");
			_scheme.Items.Add(new ComboBoxItem { Content = FlatText("页面标签", "Page labels") });
			try
			{
				foreach (var scheme in UsableDrawingSchemes(owner.DrawingTemplates.ReadCatalog()))
					_scheme.Items.Add(new ComboBoxItem { Content = scheme.Name, Tag = scheme.Id });
			}
			catch (Exception ex) { _status.Text = DrawingTemplateError(ex); }
			_scheme.SelectedIndex = 0;
			_filter.ItemsSource = new[] { FlatText("全部", "All") }.Concat(_states).ToArray();
			_filter.SelectedIndex = 0;
			AutomationProperties.SetName(_filter, FlatText("按配对状态筛选", "Filter by pairing"));
			AutomationProperties.SetName(_target, _target.PlaceholderText);
			AutomationProperties.SetName(_range, FlatText("旧版实际页码", "Old page numbers"));
			AutomationProperties.SetName(_rows, FlatText("换版页对", "Drawing revision pairs"));
			var style = new Style(typeof(ListViewItem));
			style.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 32d));
			style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 3, 20, 3)));
			style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
			_rows.ItemContainerStyle = style;
			_rows.ItemTemplate = (DataTemplate)XamlReader.Load("""<DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"><Grid/></DataTemplate>""");
			_rows.Height = Math.Clamp(owner.RootGrid.ActualHeight - (_narrow ? 580 : 470), 140, 420);
			var body = new StackPanel { Width = width, Spacing = 7 };
			_pair.VerticalAlignment = VerticalAlignment.Bottom;
			if (_narrow)
			{
				body.Children.Add(Line([-1, -1], _source, target));
				body.Children.Add(Line([-1, 0], _scheme, _pair));
			}
			else body.Children.Add(Line([-1, -1, -.7, 0], _source, target, _scheme, _pair));
			var rangeLabel = FlatLabel(FlatText("旧页（* 全部）", "Old pages (* all)"));
			if (_narrow) body.Children.Add(_filter);
			body.Children.Add(_narrow ? Line([0, -1, 0], rangeLabel, _range, _check) :
				Line([-.7, 0, -1, 0], _filter, rangeLabel, _range, _check));
			body.Children.Add(_summary);
			var header = Columns(FlatText("图号", "Number"), FlatText("旧页 → 新页", "Old → new"),
				FlatText("配对状态", "Pairing"), FlatText("底图差异", "Drawing check"));
			header.Margin = new(9, 0, 21, 0);
			body.Children.Add(header);
			body.Children.Add(FlatFrame(owner, _rows));
			if (_narrow)
			{
				body.Children.Add(Line([-1, 0, 0], _target, _remap, _skip));
				body.Children.Add(Line([0, 0, 0], _overlay, _correct, _confirm));
			}
			else body.Children.Add(Line([-1, 0, 0, 0, 0, 0], _target, _remap, _skip, _overlay, _correct, _confirm));
			body.Children.Add(_progress);
			body.Children.Add(_status);
			_dialog.Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
				HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = Math.Max(240, owner.RootGrid.ActualHeight - 204) };
			var watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
			watch.Tick += (_, _) =>
			{
				if (_running == null && _book != null && !Current) Valid();
			};
			_dialog.Opened += (_, _) =>
			{
				Buttons(_dialog, "RevisionMigrate", "RevisionStop", "RevisionClose");
				watch.Start();
			};
			_dialog.Closed += (_, _) => watch.Stop();
			_dialog.Closing += (_, e) =>
			{
				if (_running == null) return;
				e.Cancel = true;
				_running.Cancel();
			};
			_dialog.PrimaryButtonClick += (_, e) =>
			{
				e.Cancel = !Valid() || _confirmed == 0;
				if (!e.Cancel) _next = Next.Migrate;
			};
			_dialog.SecondaryButtonClick += (_, e) => { e.Cancel = true; _running?.Cancel(); };
			_source.SelectionChanged += (_, _) => Reset();
			_scheme.SelectionChanged += (_, _) => Reset();
			_filter.SelectionChanged += (_, _) => Refresh(Selected);
			_rows.ContainerContentChanging += BuildRow;
			_rows.SelectionChanged += (_, _) => { _target.Text = (Selected?.New + 1)?.ToString() ?? ""; Enable(); };
			_rows.DoubleTapped += (_, e) =>
			{
				var container = FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject);
				int index = container == null ? -1 : _rows.IndexFromContainer(container);
				if (index < 0) return;
				_rows.SelectedIndex = index;
				Continue(Next.Overlay);
			};
			_pair.Click += (_, _) => _ = RunAsync(true);
			_check.Click += (_, _) => _ = RunAsync(false);
			_overlay.Click += (_, _) => Continue(Next.Overlay);
			_correct.Click += (_, _) => Continue(Next.Axis);
			_remap.Click += (_, _) => Edit(_remap);
			_skip.Click += (_, _) => Edit(_skip);
			_confirm.Click += (_, _) => Edit(_confirm);
			if (_status.Text.Length == 0) _status.Text = FlatText("选择旧版和图号来源，点击「自动配对」。仅匹配两侧均唯一的完整图号。",
				"Select an old PDF and click Match. Numbers must be unique in both books.");
			Refresh(null);

			static string FileName(TabSession s) => $"{s.DisplayName}  ·  {s.Doc!.PageCount} " + FlatText("页", "pages");
		}

		private static Grid Line(double[] widths, params FrameworkElement[] items)
		{
			var line = FlatGrid(widths);
			line.ColumnSpacing = 8;
			for (int i = 0; i < items.Length; i++) FlatPut(line, items[i], i);
			return line;
		}

		private Grid Columns(string number, string pages, string pairing, string result)
		{
			if (!_narrow) return Line([-1.15, -.8, -1.2, -1.1], FlatLabel(number), FlatLabel(pages), FlatLabel(pairing), FlatLabel(result));
			var grid = Line([-1, -1], FlatLabel(number), FlatLabel(pages));
			FlatRows(grid, 0, 0);
			FlatPut(grid, FlatLabel(pairing), 0, 1);
			FlatPut(grid, FlatLabel(result), 1, 1);
			return grid;
		}

		private void BuildRow(ListViewBase sender, ContainerContentChangingEventArgs e)
		{
			if (e.ItemContainer.ContentTemplateRoot is not Grid root) return;
			root.Children.Clear();
			if (e.InRecycleQueue || e.Item is not DrawingRevisionRow row) return;
			string number = row.Number.Length == 0 ? "—" : row.Number;
			if (row.Manual && row.New is int index && _book?.NewNumber(index) is { } other && other != row.Number)
				number += " → " + (other.Length > 0 ? other : "—");
			string pages = $"{(row.Old + 1)?.ToString() ?? "—"}  →  {(row.New + 1)?.ToString() ?? "—"}";
			string pairing = row.Manual ? FlatText("手动", "Manual") : _states[(int)row.Match];
			if (row.Confirmed) pairing += FlatText(" · 已确认", " · Confirmed");
			if (!row.Offset.Equals(default)) pairing += FlatText(" · 校正", " · Shifted");
			string result = row.Difference switch
			{
				RevisionDifference.Failed => FlatText("检查失败", "Check failed"),
				RevisionDifference.Suspected => FlatText("疑似有差异", "Possible change"),
				RevisionDifference.SampleMatches => FlatText("抽样未见差异", "Sample matches"),
				_ => FlatText("未检查", "Unchecked")
			};
			root.Children.Add(Columns(number, pages, pairing, result));
			string full = $"{number}  {pages}  {pairing}  {result}";
			ToolTipService.SetToolTip(root, full);
			AutomationProperties.SetName(e.ItemContainer, full);
			Id(e.ItemContainer, row.Old is int old ? $"RevisionOld_{old + 1}" : $"RevisionNew_{row.New + 1}");
			e.Handled = true;
		}
	}
}
