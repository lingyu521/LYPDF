// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Annotations;
using PdfViewer.Services.Annotations;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;
using WinRT.Interop;
using IssueKey = PdfViewer.Annotations.AnnotationIssueKey;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private IssueTracker? _issueTracker;
	private IssueVersion? _issueCountVersion;
	private string _issueCountText = "";

	partial void ShowIssuePanel();
	partial void LoadIssueLayout(IssueTracker panel);
	partial void SaveIssueLayout(IssueTracker panel);

	private Task ShowIssueTrackerAsync()
	{
		ShowIssuePanel();
		return Task.CompletedTask;
	}

	private FrameworkElement GetIssuePanel() => (_issueTracker ??= new IssueTracker(this)).Surface;
	private void RefreshIssuePanel() => _issueTracker?.QueueRefresh();
	private void SyncIssueSelection() => _issueTracker?.FollowSelection();
	private void StepIssue(int direction) => _issueTracker?.Step(direction);
	private bool HasIssueDraft => _book.Active != null && _issueTracker?.HasDraft == true;
	private Task<bool> ConfirmIssueDraftAsync() => _issueTracker?.ConfirmDraftAsync() ?? Task.FromResult(true);

	private void DisposeIssuePanel()
	{
		_issueTracker?.Dispose();
		_issueTracker = null;
		_issueCountVersion = null;
	}

	private string IssueCountText()
	{
		if (_doc is not { IsDisposed: false } doc || _shutdownRequested)
		{
			_issueCountVersion = null;
			return "";
		}
		if (_issueCountVersion != null && IssueCurrent(_issueCountVersion)) return _issueCountText;
		_issueCountVersion = new(_s, doc, doc.ContentVersion, _s.AnnotationPreviewRevision);
		int total = 0, open = 0;
		foreach (var page in _s.AnnotsByPage.Values)
			foreach (var item in page)
				if (item.TrackingIssue is { History.IsDefaultOrEmpty: false } issue)
				{
					total++;
					if (issue.Current.Status != AnnotationIssueStatus.Resolved) open++;
				}
		return _issueCountText = total == 0 ? FlatText("暂无问题", "No issues") :
			FlatText($"未解决 {open} / {total}", $"{open} / {total} unresolved");
	}

	private sealed class IssueView
	{
		internal AnnotationIssueFilter Filter = new();
		internal int Sort = -1;
		internal bool Descending, Details;
		internal double Scroll;
		internal IssueKey? Selected;
		internal readonly HashSet<IssueKey> Checked = [];
		internal IssueDraft? Draft;
	}

	private sealed record IssueDraft(IssueVersion Version, AnnotationIssueRow Row, AnnotationIssueStatus Status,
		string Discipline, string Assignee, string Number, string Note);

	private sealed partial class IssueTracker : IDisposable
	{
		private readonly MainWindow _owner;
		private readonly ConditionalWeakTable<TabSession, IssueView> _views = new();
		private IssueView _state = new();
		private IssueVersion? _version;
		private AnnotationIssueRow[] _all = [], _visible = [], _candidates = [];
		private int _page = -1;
		private bool _disposed, _queued, _updating, _locating, _follow, _confirming;
		private int _initialSort = -1;
		private bool _initialDescending;
		private IssueKey? _outside;
		private CancellationTokenSource? _running;
		private readonly string[] _states = IssueStates();
		private readonly DispatcherTimer _delay = new() { Interval = TimeSpan.FromMilliseconds(130) };
		private readonly DispatcherTimer _jump = new() { Interval = TimeSpan.FromMilliseconds(70) };
		internal Grid Surface { get; } = IssueControl(FlatGrid(-1), "IssueTrackerDialog");

		internal IssueTracker(MainWindow owner)
		{
			_owner = owner;
			BuildPanel();
			_owner.LoadIssueLayout(this);
			_delay.Tick += OnFilter;
			_jump.Tick += OnJump;
			Surface.Loaded += (_, _) => QueueRefresh();
			QueueRefresh();
		}

		public void Dispose()
		{
			_disposed = true;
			_delay.Stop();
			_jump.Stop();
			_delay.Tick -= OnFilter;
			_jump.Tick -= OnJump;
			_running?.Cancel();
			_version = null;
			_views.Clear();
			_rows.ItemsSource = null;
			_all = _visible = _candidates = [];
		}

		private bool Current => !_disposed && _version != null && _owner.IssueCurrent(_version);
		private bool Idle => Current && !_delay.IsEnabled && !_confirming && _running == null;
		private AnnotationIssueRow? Selected => _rows.SelectedItem as AnnotationIssueRow;
		private ScrollViewer? RowScroll => TypographyVisuals(_rows).OfType<ScrollViewer>().FirstOrDefault();

		internal void QueueRefresh()
		{
			if (_disposed || _queued) return;
			_queued = _owner.DispatcherQueue.TryEnqueue(() =>
			{
				_queued = false;
				if (!_disposed && !_owner._shutdownRequested) RefreshNow();
			});
		}

		private void RefreshNow()
		{
			if (_disposed || _updating || _owner._shutdownRequested) return;
			var session = _owner._s;
			var doc = _owner._doc;
			bool switched = _version?.Session != session;
			bool changed = !Current;
			if (!changed && _owner._page == _page && !_follow) { UpdateActions(); return; }
			if (switched)
			{
				_state.Scroll = RowScroll?.VerticalOffset ?? 0;
				_state = _views.GetValue(session, _ => new IssueView { Sort = _initialSort, Descending = _initialDescending });
				_jump.Stop();
				_delay.Stop();
				_feedback.Text = "";
				_outside = null;
				LoadFilter();
			}
			if (doc == null || doc.IsDisposed || session.Doc != doc || _owner._book.Active != session)
			{
				Reset(FlatText("请先打开 PDF。", "Open a PDF first."));
				return;
			}
			try
			{
				if (changed)
				{
					_jump.Stop();
					_version = new(session, doc, doc.ContentVersion, session.AnnotationPreviewRevision);
					// Page labels are already cached by PdfDocument. Snapshot only textual
					// metadata on the owning thread, never hand mutable AnnotSpecs to workers.
					_all = AnnotationIssueRegister.Read(session.AnnotsByPage, doc.GetPageLabel);
					Rebuild();
					if (switched && _state.Scroll > 0)
					{
						var view = _state;
						_rows.DispatcherQueue.TryEnqueue(() =>
						{
							if (!_disposed && _state == view) RowScroll?.ChangeView(null, view.Scroll, null, true);
						});
					}
				}
				if (changed || _page != _owner._page)
				{
					_page = _owner._page;
					_candidates = !doc.HasSignatures && session.AnnotsByPage.TryGetValue(_page, out var items)
						? AnnotationIssueRegister.Page(_page, items, doc.GetPageLabel(_page), true)
							.Where(r => r.Issue == null && r.Editable).Take(AnnotationIssueRegister.MaxIssues).ToArray() : [];
					_choose.PlaceholderText = FlatText($"第 {_page+1} 页 · 选取未登记批注", $"Page {_page+1} · Select markup");
					_choose.ItemsSource = _candidates.Select((r, i) =>
						$"{i + 1}  ·  {ShortHeading(r)}  ·  {IssueShort(r.Original.Author, 50)}").ToArray();
					_choose.SelectedIndex = _candidates.Length == 1 ? 0 : -1;
				}
				if (_follow || switched && !_state.Details && _state.Selected == null) FollowCurrentMark();
				_follow = false;
				UpdateActions();
			}
			catch (InvalidDataException ex)
			{
				Reset(FlatText("无法完整读取清单。", "Could not read the complete issue list. ") + ex.Message);
			}
		}

		private void Reset(string message)
		{
			_follow = false;
			_jump.Stop();
			_version = null;
			_all = _visible = _candidates = [];
			_page = -1;
			_rows.ItemsSource = null;
			_choose.ItemsSource = null;
			_summary.Text = "";
			_empty.Text = message;
			_empty.Visibility = Visibility.Visible;
			_editor.Visibility = Visibility.Collapsed;
			UpdateActions();
		}

		private static string ShortHeading(AnnotationIssueRow row)
		{
			var text = IssueShort(row.Description, 160).Replace('\r', ' ').Replace('\n', ' ');
			return text.Length == 0 ? FlatText("无描述", "No description") : text;
		}

		private void OnFilter(object sender, object args)
		{
			_delay.Stop();
			if (!Current) { QueueRefresh(); return; }
			Rebuild();
		}

		private void FilterChanged()
		{
			if (_updating || !Current) return;
			int status = _status.SelectedIndex;
			_state.Filter = new(_discipline.Text, _person.Text,
				status >= 2 ? (AnnotationIssueStatus)(status - 2) : null, _drawing.Text,
				status == 1, _assignee.Text, _keyword.Text);
			_state.Checked.Clear();
			_feedback.Text = "";
			_jump.Stop();
			_delay.Stop();
			_delay.Start();
			UpdateActions();
		}

		private void LoadFilter()
		{
			_updating = true;
			try
			{
				var filter = _state.Filter;
				_status.SelectedIndex = _compactStatus.SelectedIndex = filter.Status.HasValue ? (int)filter.Status + 2 : filter.UnresolvedOnly ? 1 : 0;
				_discipline.Text = filter.Discipline;
				_person.Text = filter.Person;
				_drawing.Text = filter.DrawingNumber;
				_assignee.Text = filter.Assignee;
				_keyword.Text = filter.Keyword;
			}
			finally { _updating = false; }
		}

		private void ClearFilter()
		{
			if (!Current) return;
			_state.Filter = new();
			_state.Checked.Clear();
			if (_outside.HasValue && !HasDraft) _state.Selected = _outside;
			_outside = null;
			LoadFilter();
			_feedback.Text = "";
			_delay.Stop();
			Rebuild();
		}

		private void Rebuild()
		{
			_updating = true;
			try
			{
				_delay.Stop();
				var f = _state.Filter;
				var filter = f with { Keyword = f.Keyword.Trim(), Person = f.Person.Trim(), Assignee = f.Assignee.Trim(),
					DrawingNumber = f.DrawingNumber.Trim(), Discipline = f.Discipline.Trim() };
				_visible = Sort(_all.Where(filter.Matches)).ToArray();
				_state.Checked.IntersectWith(_visible.Select(IssueKey.Of));
				_rows.ItemsSource = _visible;
				_rows.SelectedIndex = _visible.Length == 0 ? -1 :
					Math.Max(0, Array.FindIndex(_visible, row => IssueKey.Of(row) == _state.Selected));
				_state.Selected = Selected is { } row ? IssueKey.Of(row) : null;
				if (_rows.SelectedItem is { } selected && _rows.SelectedIndex > 0) _rows.ScrollIntoView(selected);
				_empty.Text = _all.Length == 0
					? FlatText("暂无问题，可登记本页批注或在「全部批注」中右键登记。", "No issues. Track a markup on this page or from All annotations.")
					: FlatText("没有符合条件的问题，请清除筛选。", "No matches. Clear filters.");
				_empty.Visibility = _visible.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
				int open = _all.Count(r => r.Unresolved), matching = _visible.Count(r => r.Unresolved);
				string rate = _all.Length == 0 ? "" : $"{(double)(_all.Length-open)/_all.Length:P0}";
				_summary.Text = _all.Length == 0 ? FlatText("暂无问题", "No issues") :
					FlatText($"全册已解决 {_all.Length-open}/{_all.Length}（{rate}） · 筛选 {_visible.Length} 项，未解决 {matching} 项",
						$"{_all.Length-open}/{_all.Length} resolved ({rate}) · {_visible.Length} shown, {matching} unresolved");
				_filters.Content = filter == new AnnotationIssueFilter() ? FlatText("筛选", "Filter") : FlatText("筛选 ●", "Filter ●");
				_outside = null;
				LoadEditor();
			}
			finally { _updating = false; }
			UpdateActions();
		}

		private void Stop()
		{
			_running?.Cancel();
			_cancel.IsEnabled = false;
			_feedback.Text = FlatText("正在停止…", "Stopping…");
		}

		private async Task ExportAsync()
		{
			if (!Idle || !_export.IsEnabled || _owner.CannotStartFlatten || DialogHost.IsOpen) return;
			using var operation = new CancellationTokenSource();
			_running = operation;
			_owner._documentOutputBusy = true;
			var rows = _visible;
			var version = _version!;
			try
			{
				UpdateActions();
				string? path = Win32FileDialog.SelectNewPath(WindowNative.GetWindowHandle(_owner),
					FilePickers.DirOf(version.Session.FilePath), Path.GetFileNameWithoutExtension(version.Session.DisplayName) +
					FlatText("-问题清单", "-issues"), FlatText($"导出当前筛选（{rows.Length} 项）", $"Export {rows.Length} matching issues"),
					(FlatText("Excel 工作簿", "Excel workbook"), ".xlsx"));
				if (string.IsNullOrWhiteSpace(path)) throw new OperationCanceledException();
				if (!_owner.IssueCurrent(version)) throw FlattenSourceChanged();
				bool english = ExtractEnglish;
				_progress.Value = 0;
				_cancel.IsEnabled = true;
				_cancel.Visibility = _progress.Visibility = Visibility.Visible;
				_feedback.Text = FlatText("正在导出…", "Exporting…");
				var progress = new Progress<int>(p =>
				{
					if (!_disposed && _running == operation && !operation.IsCancellationRequested) _progress.Value = p;
				});
				await Task.Run(() => IssueWorkbook.Export(path, rows, english, operation.Token, progress,
					() => !_owner._shutdownRequested && version.Unchanged), operation.Token);
				if (!_disposed && _owner._s == version.Session)
					_feedback.Text = FlatText($"已导出 {rows.Length} 项  ·  {path}", $"Exported {rows.Length} issues  ·  {path}");
			}
			catch (OperationCanceledException) { _feedback.Text = FlatText("已取消，未完成导出。", "Canceled. Export not completed."); }
			catch (Exception ex) { _feedback.Text = FlatText("未完成导出。", "Export not completed. ") + ex.Message; }
			finally
			{
				_running = null;
				_owner._documentOutputBusy = false;
				_cancel.Visibility = _progress.Visibility = Visibility.Collapsed;
				if (!_disposed) UpdateActions();
			}
		}
	}
}
