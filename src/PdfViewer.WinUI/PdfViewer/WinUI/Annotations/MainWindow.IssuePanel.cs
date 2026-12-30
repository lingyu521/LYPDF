// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using PdfViewer.Annotations;
using PdfViewer.WinUI.Dialogs;
using Windows.System;
using WinUI.TableView;
using IssueKey = PdfViewer.Annotations.AnnotationIssueKey;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed partial class IssueTracker
	{
		private readonly TextBox _keyword = Field("IssueFilterKeyword", FlatText("搜图号、描述、回复…", "Search drawings, text, replies…"));
		private readonly TextBox _discipline = Field("IssueFilterDiscipline", FlatText("专业", "Discipline"));
		private readonly TextBox _assignee = Field("IssueFilterAssignee", FlatText("责任人", "Assignee"));
		private readonly TextBox _person = Field("IssueFilterPerson", FlatText("人员（含提出人、回复人）", "Person incl. authors and replies"));
		private readonly TextBox _drawing = Field("IssueFilterDrawing", FlatText("图号", "Drawing no."));
		private readonly ComboBox _status = Combo("IssueFilterStatus", FlatText("状态", "Status"));
		private readonly ComboBox _compactStatus = Combo("IssueFilterCompactStatus", FlatText("状态", "Status"));
		private readonly ComboBox _choose = Combo("IssueCandidates", FlatText("选择批注", "Choose markup"));
		private readonly Button _filters = ActionButton("IssueFilters", FlatText("筛选", "Filter"));
		private readonly Button _clear = ActionButton("IssueClear", FlatText("清除", "Clear"));
		private readonly Button _previous = ActionButton("IssuePrevious", FlatText("上一条", "Previous"));
		private readonly Button _next = ActionButton("IssueNext", FlatText("下一条", "Next"));
		private readonly Button _mark = ActionButton("IssueMark", FlatText("标为问题…", "Track issue…"));
		private readonly Button _register = ActionButton("IssueRegister", FlatText("登记", "Track"));
		private readonly Button _review = ActionButton("IssueReview", FlatText("复审", "Review"));
		private readonly Button _locate = ActionButton("IssueLocate", FlatText("定位", "Locate"));
		private readonly Button _batch = ActionButton("IssueBatch", FlatText("批量修改", "Batch"));
		private readonly Button _export = ActionButton("IssueExport", FlatText("导出 Excel…", "Export Excel…"));
		private readonly Button _cancel = ActionButton("IssueExportCancel", FlatText("停止导出", "Cancel"));
		private readonly Button _showAll = ActionButton("IssueShowAll", FlatText("筛选外 · 显示全部", "Outside filter · Show all"));
		private readonly Button _more = ActionButton("IssueMore", FlatText("更多", "More"));
		private readonly CheckBox _fit = FlatCheck(FlatText("适合批注（默认保持倍率）", "Fit markup (default keeps zoom)"), false);
		private readonly CheckBox _checkAll = IssueControl(new DrawingTableCheckBox { MinWidth = 0, MinHeight = 24,
			HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(0) }, "IssueCheckAll");
		private readonly ProgressBar _progress = IssueControl(new ProgressBar { Maximum = 100, Width = 70,
			VerticalAlignment = VerticalAlignment.Center }, "IssueExportProgress");
		private readonly TextBlock _summary = IssueControl(FlatLabel(""), "IssueSummary");
		private readonly TextBlock _feedback = IssueControl(FlatLabel(""), "IssueExportStatus");
		private readonly TextBlock _empty = IssueControl(IssueCaption(), "IssueEmpty");
		private readonly StackPanel _columns = new() { Spacing = 2 };
		private readonly global::WinUI.TableView.TableView _rows = IssueControl(new global::WinUI.TableView.TableView
		{
			AutoGenerateColumns = false, IsReadOnly = true, CanFilterColumns = false, CanReorderColumns = true,
			CanResizeColumns = true, CanSortColumns = true, AllowLiveShaping = false, IsMultiSelectCheckBoxEnabled = false,
			SelectionMode = ListViewSelectionMode.Single, HeadersVisibility = TableViewHeadersVisibility.Columns,
			SelectionUnit = TableViewSelectionUnit.Row, RowHeight = 42, RowMinHeight = 36,
			RowHeaderMinWidth = 0, RowHeaderWidth = 0, FontSize = UiTypography.Compact,
			HorizontalContentAlignment = HorizontalAlignment.Stretch
		}, "IssueRows");
		private readonly List<TableViewColumn> _dataColumns = [];
		private readonly Dictionary<TableViewColumn, (CheckBox Show, int MinWidth)> _optional = [];
		private readonly List<(Button Source, Button Copy, int Width)> _overflow = [];
		private bool _restoringLayout;
		internal bool Fit => _fit.IsChecked == true;
		internal int SortColumn => _state.Sort;
		internal bool Descending => _state.Descending;

		internal (double Width, int Order, bool Visible)[] Layout()
		{
			var ordered = _rows.Columns.OrderBy(c => c.Order).ToList();
			return _rows.Columns.Select(c => (c.Width.IsAbsolute ? c.Width.Value : 0d, ordered.IndexOf(c),
				!_optional.TryGetValue(c, out var opt) || opt.Show.IsChecked == true)).ToArray();
		}

		internal void ApplyLayout((double Width, int Order, bool Visible)[]? layout, int sort, bool descending, bool fit)
		{
			_initialSort = (uint)sort < _dataColumns.Count ? sort : -1;
			_initialDescending = descending;
			_fit.IsChecked = fit;
			if (layout == null || layout.Length != _rows.Columns.Count ||
				layout.Any(c => !double.IsFinite(c.Width) || c.Width < 0 || (uint)c.Order >= layout.Length) ||
				layout.Select(c => c.Order).Distinct().Count() != layout.Length) return;
			_restoringLayout = true;
			try
			{
				for (int i = 0; i < layout.Length; ++i)
				{
					var col = _rows.Columns[i];
					col.Order = layout[i].Order;
					if (layout[i].Width > 0)
						col.Width = new GridLength(Math.Clamp(layout[i].Width, col.MinWidth ?? 32, col.MaxWidth ?? 1000));
					if (_optional.TryGetValue(col, out var opt)) opt.Show.IsChecked = layout[i].Visible;
				}
			}
			finally { _restoringLayout = false; }
		}

		private void SaveLayout()
		{
			if (_restoringLayout || _updating || _disposed || !_owner.RootGrid.IsLoaded) return;
			_initialSort = SortColumn;
			_initialDescending = Descending;
			_owner.SaveIssueLayout(this);
		}

		private static Button ActionButton(string id, string text) => IssueControl(new Button { Content = text, MinHeight = 28,
			Padding = new Thickness(8, 3, 8, 3), FontSize = UiTypography.Compact, VerticalAlignment = VerticalAlignment.Center }, id);

		private static TextBox Field(string id, string name, int max = 128)
		{
			var field = IssueControl(new TextBox { PlaceholderText = name, MaxLength = max, MinWidth = 0,
				MinHeight = 28, FontSize = UiTypography.Compact, Padding = new Thickness(7, 3, 7, 3) }, id);
			AutomationProperties.SetName(field, name);
			ToolTipService.SetToolTip(field, name);
			return field;
		}

		private static ComboBox Combo(string id, string name)
		{
			var field = IssueControl(new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch,
				MinWidth = 0, MinHeight = 28, FontSize = UiTypography.Compact,
				Padding = new Thickness(7, 3, 24, 3), PlaceholderText = name }, id);
			AutomationProperties.SetName(field, name);
			return field;
		}

		private static StackPanel Strip(params UIElement[] elements)
		{
			var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
			foreach (var item in elements) strip.Children.Add(item);
			return strip;
		}

		private void BuildPanel()
		{
			FlatRows(Surface, 0, 1, 0, 0);
			Surface.RowSpacing = 3;
			Surface.Padding = new Thickness(5, 2, 5, 2);
			var top = FlatGrid(-1, 0);
			top.ColumnSpacing = 4;
			FlatPut(top, _keyword);
			FlatPut(top, Strip(_status, _filters, _clear, _previous, _next, _review, _batch, _register, _export, _more), 1);
			FlatPut(Surface, top);
			_status.Width = ExtractEnglish ? 150 : 108;
			_status.ItemsSource = new[] { FlatText("全部状态", "All statuses"), FlatText("未解决", "Unresolved") }.Concat(_states).ToArray();
			_status.SelectedIndex = 0;
			_compactStatus.ItemsSource = _status.ItemsSource;
			_compactStatus.SelectedIndex = 0;
			_status.SelectionChanged += (_, _) => { _compactStatus.SelectedIndex = _status.SelectedIndex; FilterChanged(); };
			_compactStatus.SelectionChanged += (_, _) => _status.SelectedIndex = _compactStatus.SelectedIndex;
			var filter = new StackPanel { Width = 242, Spacing = 6 };
			filter.Children.Add(_compactStatus);
			foreach (var field in new[] { _discipline, _assignee, _drawing, _person })
			{
				filter.Children.Add(field);
				field.TextChanging += (_, _) => FilterChanged();
			}
			_keyword.TextChanging += (_, _) => FilterChanged();
			var clear = ActionButton("IssueFilterReset", FlatText("清除所有筛选", "Clear all filters"));
			clear.Click += (_, _) => { ClearFilter(); _filters.Flyout.Hide(); };
			filter.Children.Add(clear);
			_filters.Flyout = new Flyout { Content = filter };
			ToolTipService.SetToolTip(_filters, FlatText("按专业、责任人、图号和人员筛选", "Filter by discipline, assignee, drawing or person"));
			ToolTipService.SetToolTip(_previous, FlatText("上一条未解决", "Previous unresolved issue"));
			ToolTipService.SetToolTip(_next, FlatText("下一条未解决", "Next unresolved issue"));
			_showAll.Click += (_, _) => ClearFilter();
			_locate.Click += (_, _) => { _more.Flyout.Hide(); Request(Selected, false); };
			var more = new StackPanel { Spacing = 5, Width = 210 };
			_more.Flyout = new Flyout { Content = new ScrollViewer { Content = more, MaxHeight = 470 } };
			void Command(Button button, int width, Action action)
			{
				button.Click += (_, _) => action();
				var copy = ActionButton(button.Tag + "More", button.Content!.ToString()!);
				copy.Click += (_, _) => { _more.Flyout.Hide(); action(); };
				more.Children.Add(copy);
				_overflow.Add((button, copy, width + (ExtractEnglish ? 145 : 0)));
			}
			Command(_clear, 710, ClearFilter);
			Command(_previous, 510, () => Step(-1));
			Command(_next, 510, () => Step(1));
			Command(_review, 625, () => Request(Selected, true));
			Command(_batch, 595, () => _owner.RunWindowCommand(BatchAsync));
			Command(_export, 895, () => _owner.RunWindowCommand(ExportAsync));
			ToolTipService.SetToolTip(_export, FlatText("导出当前筛选及其回复和复审历史", "Export visible issues, replies and history"));
			var markForm = new StackPanel { Width = 254, Spacing = 6 };
			markForm.Children.Add(_choose);
			markForm.Children.Add(_mark);
			_register.Flyout = new Flyout { Content = markForm };
			_choose.SelectionChanged += (_, _) => UpdateActions();
			_mark.Click += (_, _) =>
			{
				if ((uint)_choose.SelectedIndex >= _candidates.Length) return;
				var row = _candidates[_choose.SelectedIndex];
				_register.Flyout.Hide();
				_owner.RunWindowCommand(() => RegisterAsync(row));
			};
			more.Children.Add(_locate);
			var undo = ActionButton("IssueUndo", FlatText("撤销", "Undo"));
			var redo = ActionButton("IssueRedo", FlatText("重做", "Redo"));
			undo.Click += (_, _) => { _more.Flyout.Hide(); if (ReadyToLeave()) _owner.UndoAnnot(); };
			redo.Click += (_, _) => { _more.Flyout.Hide(); if (ReadyToLeave()) _owner.RedoAnnot(); };
			more.Children.Add(Strip(undo, redo));
			more.Children.Add(IssueControl(_fit, "IssueFit"));
			_fit.Click += (_, _) => SaveLayout();
			more.Children.Add(FlatLabel(FlatText("显示列", "Visible columns"), true));
			more.Children.Add(_columns);
			BuildTable();
			foreach (var col in _rows.Columns)
				col.RegisterPropertyChangedCallback(TableViewColumn.WidthProperty, (_, _) => SaveLayout());
			_rows.ColumnReordered += (_, _) => SaveLayout();
			var main = FlatGrid(-1);
			FlatPut(main, _rows);
			_empty.HorizontalAlignment = HorizontalAlignment.Center;
			_empty.IsHitTestVisible = false;
			_empty.Margin = new Thickness(6, 30, 6, 2);
			FlatPut(main, _empty);
			FlatPut(Surface, FlatFrame(_owner, main), 0, 1);
			BuildEditor();
			FlatPut(Surface, _editor, 0, 2);
			var footer = FlatGrid(0, -1, 0);
			footer.ColumnSpacing = 6;
			FlatPut(footer, _summary);
			FlatPut(footer, _feedback, 1);
			FlatPut(footer, Strip(_showAll, _progress, _cancel), 2);
			FlatPut(Surface, footer, 0, 3);
			_cancel.Click += (_, _) => Stop();
			_cancel.Visibility = _progress.Visibility = _showAll.Visibility = Visibility.Collapsed;
			Surface.SizeChanged += (_, _) => Resize();
			Resize();
		}

		private void Resize()
		{
			double width = Surface.ActualWidth;
			if (width <= 0) return;
			bool narrow = width < (ExtractEnglish ? 510 : 385);
			_status.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
			_compactStatus.Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;
			_summary.MaxWidth = Math.Max(0, width * (_feedback.Text.Length == 0 && !_outside.HasValue ? .94 : .42));
			_status.Width = width < 450 ? 87 : ExtractEnglish ? 150 : 108;
			_clear.Padding = new Thickness(6, 3, 6, 3);
			_filters.Padding = _more.Padding = _register.Padding = width < 410 ? new Thickness(4, 3, 4, 3) : _clear.Padding;
			foreach (var (button, copy, minWidth) in _overflow)
			{
				button.Visibility = width >= minWidth ? Visibility.Visible : Visibility.Collapsed;
				copy.Visibility = width >= minWidth ? Visibility.Collapsed : Visibility.Visible;
			}
			foreach (var (column, option) in _optional)
				column.Visibility = option.Show.IsChecked == true && width >= option.MinWidth ? Visibility.Visible : Visibility.Collapsed;
			ResizeEditor();
		}

		private void BuildTable()
		{
			AutomationProperties.SetName(_rows, FlatText("校审问题，单击定位，双击复审", "Issues. Click to locate, double-click to review."));
			AutomationProperties.SetName(_checkAll, FlatText("勾选当前筛选全部问题", "Check all visible issues"));
			_checkAll.Click += (_, _) =>
			{
				if (!Idle) return;
				_state.Checked.Clear();
				if (_checkAll.IsChecked == true) _state.Checked.UnionWith(_visible.Select(IssueKey.Of));
				Rebuild();
			};
			_rows.Columns.Add(new DrawingValueColumn { Header = _checkAll, Width = new GridLength(45), MinWidth = 38,
				IsReadOnly = true, CanReorder = false, CanSort = false, Read = _ => "", Display = item =>
				{
					var row = (AnnotationIssueRow)item;
					var key = IssueKey.Of(row);
					var check = IssueControl(new DrawingTableCheckBox { IsChecked = _state.Checked.Contains(key),
						MinWidth = 0, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Center }, "IssueCheck");
					AutomationProperties.SetName(check, FlatText($"勾选第 {row.Page+1} 页 ", $"Check page {row.Page+1} ") + ShortHeading(row));
					check.Click += (_, _) =>
					{
						if (!Idle || !_visible.Any(r => ReferenceEquals(r, row))) return;
						if (check.IsChecked == true) _state.Checked.Add(key); else _state.Checked.Remove(key);
						UpdateActions();
					};
					return check;
				} });
			void Add(string title, int width, int minSpace = 0)
			{
				int index = _dataColumns.Count;
				var column = new DrawingValueColumn
				{
					Header = title, IsReadOnly = true, CanSort = true, CanResize = true, CanReorder = true,
					Width = width == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(width),
					MinWidth = width == 0 ? 125 : Math.Min(width, 55), Read = item => Cell((AnnotationIssueRow)item, index),
					Wrap = index < 2
				};
				_rows.Columns.Add(column);
				_dataColumns.Add(column);
				if (minSpace == 0) return;
				var toggle = FlatCheck(title, true);
				toggle.Click += (_, _) => { Resize(); SaveLayout(); };
				_optional.Add(column, (toggle, minSpace));
				_columns.Children.Add(toggle);
			}
			Add(FlatText("图号 / 页", "Drawing / p."), 112);
			Add(FlatText("问题描述", "Description"), 0);
			Add(FlatText("状态", "Status"), ExtractEnglish ? 148 : 91);
			Add(FlatText("专业", "Discipline"), 94, 650);
			Add(FlatText("责任人", "Assignee"), 102, 745);
			Add(FlatText("提出人", "Author"), 94, 850);
			Add(FlatText("回复", "Replies"), 68, 920);
			Add(FlatText("最近更新", "Updated"), 138, 1040);
			_rows.Columns.Add(new DrawingValueColumn { Header = FlatText("操作", "Action"), CanSort = false,
				Width = new GridLength(79), IsReadOnly = true, MinWidth = 64, Read = _ => "", Display = item =>
				{
					var button = ActionButton("IssueRowReview", FlatText("复审", "Review"));
					button.HorizontalAlignment = HorizontalAlignment.Center;
					button.Click += (_, _) => Request((AnnotationIssueRow)item, true);
					return button;
				} });
			_rows.Sorting += (_, e) =>
			{
				e.Handled = true;
				int index = _dataColumns.IndexOf(e.Column);
				if (index < 0 || !Idle) return;
				_state.Descending = _state.Sort == index && !_state.Descending;
				_state.Sort = index;
				Rebuild();
				SaveLayout();
			};
			_rows.ClearSorting += (_, e) =>
			{
				e.Handled = true;
				if (!Idle || _updating || _state.Sort < 0) return;
				_state.Sort = -1;
				Rebuild();
				SaveLayout();
			};
			_rows.AddHandler(UIElement.TappedEvent, new TappedEventHandler((_, e) => Hit(e.OriginalSource, false)), true);
			_rows.AddHandler(UIElement.DoubleTappedEvent, new DoubleTappedEventHandler((_, e) => Hit(e.OriginalSource, true)), true);
			_rows.PreviewKeyDown += (_, e) =>
			{
				if (e.Key is not (VirtualKey.Up or VirtualKey.Down or VirtualKey.Enter) ||
					e.OriginalSource is ButtonBase || _visible.Length == 0) return;
				e.Handled = true;
				int offset = e.Key == VirtualKey.Up ? -1 : e.Key == VirtualKey.Down ? 1 : 0;
				Request(_visible[Math.Clamp(_rows.SelectedIndex + offset, 0, _visible.Length-1)], offset == 0);
			};
			void Hit(object source, bool review)
			{
				if (source is not DependencyObject origin || FindAncestor<ButtonBase>(origin) != null ||
					FindAncestor<ListViewItem>(origin) is not { Content: AnnotationIssueRow target }) return;
				Request(target, review);
			}
		}

		private static DateTime Updated(AnnotationIssueRow row)
		{
			var review = row.Issue!.Current.RecordedAt.LocalDateTime;
			return row.Replies.Length != 0 && row.Replies[^1].Created > review ? row.Replies[^1].Created : review;
		}

		private string Cell(AnnotationIssueRow row, int column) => column switch
		{
			0 => (row.DrawingNumber.Length == 0 ? "" : IssueShort(row.DrawingNumber, 60) + " / ") + FlatText($"第 {row.Page+1} 页", $"p. {row.Page+1}"),
			1 => ShortHeading(row), 2 => _states[(int)row.Issue!.Current.Status],
			3 => row.Issue!.Current.Discipline, 4 => row.Issue!.Current.Assignee,
			5 => row.Original.Author, 6 => row.Replies.Length.ToString(), _ => Updated(row).ToString("yyyy-MM-dd HH:mm")
		};

		private IEnumerable<AnnotationIssueRow> Sort(IEnumerable<AnnotationIssueRow> rows)
		{
			int sort = _state.Sort;
			for (int i = 0; i < _dataColumns.Count; i++)
				_dataColumns[i].SortDirection = i != sort ? null : _state.Descending ? SortDirection.Descending : SortDirection.Ascending;
			if (sort == -1) return rows;
			IComparable Key(AnnotationIssueRow r) => sort switch
			{
				0 => r.Page, 2 => (int)r.Issue!.Current.Status, 6 => r.Replies.Length, 7 => Updated(r), _ => Cell(r, sort)
			};
			return _state.Descending ? rows.OrderByDescending(Key) : rows.OrderBy(Key);
		}

		private void UpdateActions()
		{
			if (_updating || _disposed) return;
			bool idle = Idle;
			_review.IsEnabled = _locate.IsEnabled = idle && Selected != null;
			_previous.IsEnabled = _next.IsEnabled = idle && _visible.Length > 0;
			_export.IsEnabled = idle && _visible.Length != 0;
			_mark.IsEnabled = idle && (uint)_choose.SelectedIndex < _candidates.Length;
			_register.IsEnabled = idle && _version?.Document.HasSignatures != true;
			_batch.IsEnabled = idle && _state.Checked.Count > 0;
			_batch.Content = _state.Checked.Count == 0 ? FlatText("批量修改", "Batch") :
				FlatText($"批量修改 · {_state.Checked.Count}", $"Batch · {_state.Checked.Count}");
			foreach (var (button, copy, _) in _overflow)
			{
				copy.IsEnabled = button.IsEnabled;
				copy.Content = button.Content;
			}
			_checkAll.IsEnabled = idle && _visible.Length > 0;
			_checkAll.IsChecked = _state.Checked.Count == 0 ? false : _state.Checked.Count == _visible.Length ? true : null;
			_showAll.Visibility = _outside.HasValue ? Visibility.Visible : Visibility.Collapsed;
			foreach (var field in new Control[] { _keyword, _status, _filters, _clear, _drawing, _discipline, _person, _assignee })
				field.IsEnabled = _running == null;
			UpdateEditor();
			Resize();
		}
	}
}
