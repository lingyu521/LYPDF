// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PdfViewer.Services.App;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;
using WinUI.TableView;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	// Sessions own ephemeral filters and selections. Local settings contain only
	// column layout, sort direction and geometry, never search terms or PDF paths.
	private sealed class AnnotationViewState
	{
		public bool Issues;
		public string Search = "", Category = "", Unit = "";
		public int Kind;
		public string[] Expanded = [], Selected = [];
		public double X, Y;
	}
	private readonly ConditionalWeakTable<TabSession, AnnotationViewState> _annotationViews = new();
	private TabSession? _annotationViewSession;
	private AnnotationViewState _annotationView = new();
	private bool _showIssues, _restoreAllView, _layoutAnnotationColumns, _manualAnnotationWidths;
	private bool _annotationReady, _annotationDraftPrompt;
	private long _annotationMoveVersion, _annotationCenterVersion;
	private DispatcherQueueTimer? _annotationLayoutSave;
	private TextBox? _annotationLastInput;

	private void InitializeAnnotationWorkspace()
	{
		AnnoTitle.Text = DraftText("批注清单", "Markup list");
		BtnAnnoShowWindow.Content = DraftText("显示清单", "Show list");
		BtnAnnoDockBack.Content = BtnAnnoReturn.Content = DraftText("收回到底部", "Dock below");
		BtnAnnoChooseColumns.Content = DraftText("列", "Columns");
		AutomationProperties.SetName(BtnAnnoPopOut, DraftText("弹出清单", "Pop out list"));
		ToolTipService.SetToolTip(BtnAnnoPopOut, DraftText("弹出清单", "Pop out list"));
		AnnoTitleBar.SizeChanged += (_, _) => UpdateAnnotationTitleBar();
		PanelAnnotHost.GotFocus += (_, e) =>
		{
			if (e.OriginalSource is TextBox input) _annotationLastInput = input;
		};
		InitializeAnnotationColumns();
		_annotationReady = true;
		ApplyAnnotationView();
		UpdateAnnotationFilterNotice();
	}

	private void UpdateAnnotationTitleBar()
	{
		bool narrow = AnnoTitleBar.ActualWidth < 510;
		bool floating = _annotationWindow != null;
		AnnoTitle.Visibility = _annotationPaneCollapsed ? Visibility.Visible : Visibility.Collapsed;
		AnnoViewAll.Visibility = AnnoViewIssues.Visibility = _annotationPaneCollapsed ? Visibility.Collapsed : Visibility.Visible;
		AnnoViewAll.Content = narrow ? DraftText("全部", "All") : DraftText("全部批注", "All markups");
		AnnoViewIssues.Content = narrow ? DraftText("校审", "Issues") : DraftText("校审问题", "Review issues");
		BtnAnnoPopOut.Content = narrow ? "↗" : DraftText("弹出清单", "Pop out list");
		BtnAnnoPopOut.Visibility = BtnAnnoCollapse.Visibility = floating ? Visibility.Collapsed : Visibility.Visible;
		BtnAnnoClose.Visibility = BtnAnnoDock.Visibility = floating || _annotationPaneCollapsed ? Visibility.Collapsed : Visibility.Visible;
		BtnAnnoReturn.Visibility = floating ? Visibility.Visible : Visibility.Collapsed;
		AnnoIssueCount.Visibility = narrow && !_annotationPaneCollapsed ? Visibility.Collapsed : Visibility.Visible;
		ToolTipService.SetToolTip(AnnoViewIssues, AnnoIssueCount.Text);
	}

	private void AnnotationView_Click(object sender, RoutedEventArgs args)
	{
		_showIssues = ReferenceEquals(sender, AnnoViewIssues);
		ApplyAnnotationView();
	}

	partial void ShowIssuePanel()
	{
		if (_shutdownRequested || !_annotationReady) return;
		_showIssues = true;
		ApplyAnnotationView();
		if (_annotationWindow != null) ActivateAnnotationWindow();
		else SelectPanelTab(2);
	}

	private void ApplyAnnotationView()
	{
		if (!_annotationReady) return;
		bool show = _showIssues && !_annotationPaneCollapsed;
		if (show && AnnoIssueHost.Children.Count == 0) AnnoIssueHost.Children.Add(GetIssuePanel());
		AnnoViewAll.IsChecked = !_showIssues;
		AnnoViewIssues.IsChecked = _showIssues;
		AnnoIssueHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
		AnnoAllHost.Visibility = !_showIssues && !_annotationPaneCollapsed ? Visibility.Visible : Visibility.Collapsed;
		UpdateAnnotationTitleBar();
		if (show) RefreshIssuePanel();
		else if (!_annotationPaneCollapsed) UpdateAnnotationFilterNotice();
	}

	private void RefreshAnnotationWorkspace()
	{
		if (!_annotationReady || _shutdownRequested) return;
		if (_annotationViewSession != _book.Active)
		{
			_annotationMoveVersion++;
			_annotationCenterVersion++;
			_annotationLastInput = null;
			_annotationView.Issues = _showIssues;
			_annotationView.Search = AnnoFilterSearch.Text;
			_annotationView.Kind = Math.Max(0, AnnoFilterKind.SelectedIndex);
			_annotationView.Category = (AnnoFilterCategory.SelectedItem as AnnotationFilterChoice)?.Key ?? "";
			_annotationView.Unit = (AnnoFilterUnit.SelectedItem as AnnotationFilterChoice)?.Key ?? "";
			_annotationView.Expanded = _expandedAnnotationGroups.ToArray();
			_annotationView.Selected = AnnoListPanel.SelectedItems.OfType<AnnoRow>().Select(r => r.Key).ToArray();
			if (FindDescendant<ScrollViewer>(AnnoListPanel) is { } scroller)
			{
				_annotationView.X = scroller.HorizontalOffset;
				_annotationView.Y = scroller.VerticalOffset;
			}
			_annotationFilterTimer?.Stop();
			_annotationViewSession = _book.Active;
			_annotationView = _annotationViewSession == null ? new AnnotationViewState { Issues = _showIssues } :
				_annotationViews.GetValue(_annotationViewSession, _ => new AnnotationViewState { Issues = _showIssues });
			_showIssues = _annotationView.Issues;
			_expandedAnnotationGroups.Clear();
			_expandedAnnotationGroups.UnionWith(_annotationView.Expanded);
			_annotationListCrossPageSelection = false;
			_restoreAllView = true;
			ApplyAnnotationView();
		}
		RefreshAnnotationWindowTitle();
		if (PanelAnnotHost.Visibility == Visibility.Visible)
		{
			string summary = IssueCountText();
			if (AnnoIssueCount.Text != summary)
			{
				AnnoIssueCount.Text = AnnoStripCount.Text = summary;
				ToolTipService.SetToolTip(AnnoViewIssues, summary);
			}
		}
		RefreshIssuePanel();
	}

	private void RestoreAnnotationFilters()
	{
		if (!_restoreAllView) return;
		_annotationFilterUpdating = true;
		try
		{
			AnnoFilterSearch.Text = _annotationView.Search;
			AnnoFilterKind.SelectedIndex = _annotationView.Kind;
			Restore(AnnoFilterCategory, _annotationView.Category);
			Restore(AnnoFilterUnit, _annotationView.Unit);
		}
		finally { _annotationFilterUpdating = false; }

		static void Restore(ComboBox combo, string key)
		{
			if (combo.ItemsSource is AnnotationFilterChoice[] choices)
				combo.SelectedItem = choices.FirstOrDefault(x => x.Key == key) ?? choices[0];
		}
	}

	private void RestoreAnnotationSelection()
	{
		if (!_restoreAllView) return;
		_restoreAllView = false;
		var state = _annotationView;
		var keys = state.Selected.ToHashSet(StringComparer.Ordinal);
		bool updating = _annoPanelUpdating;
		_annoPanelUpdating = true;
		try
		{
			AnnoListPanel.SelectedItems.Clear();
			foreach (var row in _annotationRows.Where(r => keys.Contains(r.Key))) AnnoListPanel.SelectedItems.Add(row);
			_annotationListCrossPageSelection = AnnoListPanel.SelectedItems.OfType<AnnoRow>().Any(r => r.Page != _page);
		}
		finally { _annoPanelUpdating = updating; }
		DispatcherQueue.TryEnqueue(() =>
		{
			if (_shutdownRequested || _annotationView != state || !AnnoListPanel.IsLoaded) return;
			FindDescendant<ScrollViewer>(AnnoListPanel)?.ChangeView(state.X, state.Y, null, true);
		});
	}

	private Action CaptureAnnotationControls()
	{
		long version = ++_annotationMoveVersion;
		var session = _book.Active;
		var focus = _annotationLastInput is { IsLoaded: true } input && IsDescendantOf(input, PanelAnnotHost)
			? input : null;
		int start = focus?.SelectionStart ?? 0, length = focus?.SelectionLength ?? 0;
		var viewports = new List<(ScrollViewer Scroll, double X, double Y)>();
		if (FindDescendant<ScrollViewer>(AnnoListPanel) is { } all) viewports.Add((all, all.HorizontalOffset, all.VerticalOffset));
		if (FindDescendant<ScrollViewer>(AnnoIssueHost) is { } issues) viewports.Add((issues, issues.HorizontalOffset, issues.VerticalOffset));
		return () => DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
		{
			if (_shutdownRequested || _book.Active != session || version != _annotationMoveVersion) return;
			PanelAnnotHost.UpdateLayout();
			foreach (var (scroll, x, y) in viewports)
				if (scroll.IsLoaded) scroll.ChangeView(x, y, null, true);
			if (focus?.IsLoaded == true && !DialogHost.IsOpen && focus.IsEnabled &&
				focus.Focus(FocusState.Programmatic))
				focus.Select(Math.Min(start, focus.Text.Length), Math.Min(length, Math.Max(0, focus.Text.Length - start)));
		});
	}

	private int _annotationPauses;

	private IDisposable SuspendAnnotationEditing() => new AnnotationPause(this);

	private sealed class AnnotationPause : IDisposable
	{
		private readonly MainWindow _owner;

		public AnnotationPause(MainWindow owner)
		{
			_owner = owner;
			if (++owner._annotationPauses != 1) return;
			owner.AnnoIssueHost.IsHitTestVisible = owner.AnnoAllHost.IsHitTestVisible = false;
			owner.AnnoIssueHost.AllowFocusOnInteraction = owner.AnnoAllHost.AllowFocusOnInteraction = false;
			if (owner._annotationWindowRoot is { } host) host.IsEnabled = false;
		}

		public void Dispose()
		{
			if (--_owner._annotationPauses != 0 || _owner._shutdownRequested) return;
			_owner.AnnoIssueHost.IsHitTestVisible = _owner.AnnoAllHost.IsHitTestVisible = true;
			_owner.AnnoIssueHost.AllowFocusOnInteraction = _owner.AnnoAllHost.AllowFocusOnInteraction = true;
			if (_owner._annotationWindowRoot is { } host) host.IsEnabled = !_owner._annotationHasModal;
		}
	}

	private async Task<bool> CanLeaveIssueSessionAsync()
	{
		if (_annotationDraftPrompt) return false;
		if (!HasIssueDraft) return true;
		if (DialogHost.IsOpen || _shutdownRequested) return false;
		var session = _book.Active;
		_annotationDraftPrompt = true;
		try
		{
			return await ConfirmIssueDraftAsync() && !_shutdownRequested && session == _book.Active && !HasIssueDraft;
		}
		finally { _annotationDraftPrompt = false; }
	}

	private void FollowAnnotationSelection()
	{
		_annotationCenterVersion++;
		SyncIssueSelection();
		if (!_annotationReady || _annoPanelUpdating || _showIssues || _annotationPaneCollapsed ||
			_annotationRowSession != _book.Active || PanelAnnotHost.Visibility != Visibility.Visible) return;
		UpdateAnnotationFilterNotice();
		var row = SelectedAnnotationRow();
		if (row != null && AnnoListPanel.IsLoaded && !ClipboardListFocus()) AnnoListPanel.ScrollIntoView(row);
	}

	private AnnoRow? SelectedAnnotationRow() => _selSpec is not { } selected ? null :
		_annotationRows.FirstOrDefault(r => r.Page == _page && r.External == null && r.Members.Contains(selected));

	private void UpdateAnnotationFilterNotice()
	{
		if (!_annotationReady) return;
		bool outside = _selSpec is { } selected && SelectedAnnotationRow() == null &&
			_allAnnotationRows.Any(r => r.Page == _page && r.External == null && r.Members.Contains(selected));
		BtnAnnoFilterReset.Content = outside ? DraftText("筛选外 · 显示全部", "Outside filter · Show all") : DraftText("清除", "Clear");
		BtnAnnoFilterReset.IsEnabled = outside || !string.IsNullOrEmpty(AnnoFilterSearch.Text) ||
			AnnoFilterKind.SelectedIndex > 0 || AnnoFilterUnit.SelectedIndex > 0 || AnnoFilterCategory.SelectedIndex > 0;
	}

	private void AnnotationClearFilter_Click(object sender, RoutedEventArgs args)
	{
		_annotationFilterUpdating = true;
		try
		{
			AnnoFilterSearch.Text = "";
			AnnoFilterKind.SelectedIndex = AnnoFilterCategory.SelectedIndex = AnnoFilterUnit.SelectedIndex = 0;
		}
		finally { _annotationFilterUpdating = false; }
		ApplyAnnotationTableFilter();
		SyncAnnotationListSelection();
		FollowAnnotationSelection();
	}

	private void QueueAnnotationCenter(AnnoRow row)
	{
		long version = ++_annotationCenterVersion;
		var session = _book.Active;
		DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
		{
			if (version != _annotationCenterVersion || _shutdownRequested || _book.Active != session || row.Page != _page ||
				_selSpec != row.Spec || !_annotationRows.Contains(row) || !AnnoListPanel.SelectedItems.Contains(row) ||
				_showIssues || !AnnoListPanel.IsLoaded || EditingReview != null) return;
			if (_viewerPreferences.AnnotationListFit)
			{
				FitAnnotationRow(row);
				return;
			}
			var members = row.IsGroup ? row.Members : [row.Spec];
			var boxes = members.Select(AnnotBoundsPt).Where(b => b.X1 >= b.X0 && b.Y1 >= b.Y0).ToArray();
			if (boxes.Length == 0) return;
			var dip = ToDip(new PdfPoint((boxes.Min(b => b.X0) + boxes.Max(b => b.X1)) / 2,
				(boxes.Min(b => b.Y0) + boxes.Max(b => b.Y1)) / 2));
			if (!double.IsFinite(dip.X + dip.Y)) return;
			CenterContentPoint(dip);
			ScheduleTileFill();
		});
	}

	partial void LoadIssueLayout(IssueTracker panel)
	{
		var prefs = _viewerPreferences;
		panel.ApplyLayout(prefs.IssueColumns?.Where(c => c != null && double.IsFinite(c.Width) && c.Width >= 0)
			.Select(c => (c.Width, c.Order, c.Visible)).ToArray(), prefs.IssueSortColumn, prefs.IssueSortDescending, prefs.IssueFit);
	}

	partial void SaveIssueLayout(IssueTracker panel)
	{
		var prefs = _viewerPreferences;
		prefs.IssueColumns = panel.Layout().Select(c => new ViewerPreferences.AnnotationColumn(c.Width, c.Order, c.Visible)).ToArray();
		prefs.IssueSortColumn = panel.SortColumn;
		prefs.IssueSortDescending = panel.Descending;
		prefs.IssueFit = panel.Fit;
		QueueAnnotationLayoutSave();
	}

	private void InitializeAnnotationColumns()
	{
		var columns = AnnoListPanel.Columns;
		var prefs = _viewerPreferences;
		if (prefs.AnnotationListColumns is { } settings && settings.Length == columns.Count &&
			settings.All(p => p != null && p.Order >= 0 && p.Order < columns.Count && p.Width >= 0 && double.IsFinite(p.Width)) &&
			settings.Select(p => p.Order).Distinct().Count() == columns.Count)
		{
			for (int i = 0; i < columns.Count; i++)
			{
				var col = columns[i];
				var setting = settings[i];
				col.Visibility = i == 0 || setting.Visible ? Visibility.Visible : Visibility.Collapsed;
				col.Order = setting.Order;
				if (setting.Width > 0)
				{
					col.Width = new GridLength(Math.Clamp(setting.Width, col.MinWidth ?? 32, col.MaxWidth ?? 1000));
					if (i < 2) _manualAnnotationWidths = true;
				}
			}
		}
		int sorted = prefs.AnnotationListSortColumn;
		if ((uint)sorted < columns.Count && _annotationSortFields.ContainsKey(columns[sorted]))
		{
			_annotationSortColumn = columns[sorted];
			_annotationSortDirection = prefs.AnnotationListSortDescending ? SortDirection.Descending : SortDirection.Ascending;
			_annotationSortColumn.SortDirection = _annotationSortDirection;
		}
		foreach (var col in columns)
		{
			col.RegisterPropertyChangedCallback(TableViewColumn.WidthProperty, (_, _) =>
			{
				if (_layoutAnnotationColumns || _shutdownRequested) return;
				if (col == columns[0] || col == columns[1]) _manualAnnotationWidths = true;
				QueueAnnotationLayoutSave();
			});
		}
		AnnoListPanel.ColumnReordered += (_, _) => QueueAnnotationLayoutSave();
	}

	private void QueueAnnotationLayoutSave()
	{
		if (!_annotationReady || _shutdownRequested) return;
		if (_annotationLayoutSave == null)
		{
			_annotationLayoutSave = DispatcherQueue.CreateTimer();
			_annotationLayoutSave.IsRepeating = false;
			_annotationLayoutSave.Interval = TimeSpan.FromMilliseconds(400);
			_annotationLayoutSave.Tick += (_, _) => SaveAnnotationPreferences();
		}
		_annotationLayoutSave.Stop();
		_annotationLayoutSave.Start();
	}

	private void SaveAnnotationPreferences()
	{
		if (!_annotationReady) return;
		_annotationLayoutSave?.Stop();
		var columns = AnnoListPanel.Columns;
		var ordered = columns.OrderBy(c => c.Order).ToList();
		_viewerPreferences.AnnotationListColumns = columns.Select((c, i) => new ViewerPreferences.AnnotationColumn(
			i < 2 && !_manualAnnotationWidths ? 0 : c.Width.Value, ordered.IndexOf(c), c.Visibility == Visibility.Visible)).ToArray();
		_viewerPreferences.AnnotationListSortColumn = _annotationSortColumn == null ? -1 : columns.IndexOf(_annotationSortColumn);
		_viewerPreferences.AnnotationListSortDescending = _annotationSortDirection == SortDirection.Descending;
		try { _viewerPreferences.Save(); }
		catch (Exception error) { Logger.Exception("Annotation preferences", error); }
	}

	private void AnnotationColumns_Click(object sender, RoutedEventArgs args)
	{
		var menu = new MenuFlyout();
		var fit = new ToggleMenuFlyoutItem
		{
			Text = DraftText("定位时适合批注", "Fit markup when locating"),
			IsChecked = _viewerPreferences.AnnotationListFit
		};
		fit.Click += (_, _) =>
		{
			_viewerPreferences.AnnotationListFit = fit.IsChecked;
			SaveAnnotationPreferences();
		};
		menu.Items.Add(fit);
		menu.Items.Add(new MenuFlyoutSeparator());
		foreach (var column in AnnoListPanel.Columns.Skip(1).OrderBy(c => c.Order))
		{
			var item = new ToggleMenuFlyoutItem { Text = column.Header?.ToString() ?? "", IsChecked = column.Visibility == Visibility.Visible };
			item.Click += (_, _) =>
			{
				column.Visibility = item.IsChecked ? Visibility.Visible : Visibility.Collapsed;
				ResizeAnnotationIdentityColumns();
				SaveAnnotationPreferences();
			};
			menu.Items.Add(item);
		}
		menu.ShowAt(BtnAnnoChooseColumns);
	}

	private void DisposeAnnotationWorkspace()
	{
		if (_annotationLayoutSave?.IsRunning == true) SaveAnnotationPreferences();
		ReturnAnnotationPanel(disposing: true);
		_annotationLastInput = null;
		_annotationViewSession = null;
		DisposeIssuePanel();
	}
}
