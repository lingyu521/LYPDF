// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Annotations;
using PdfViewer.Drawings;
using PdfViewer.WinUI.Dialogs;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private bool RevisionBlocked => CannotStartFlatten || DialogHost.IsOpen || _annotationApplyDialog != null ||
		_review != null || _closePromptActive || _restoreInFlight > 0 || _pendingOpenRequests > 0 ||
		_colorWorkflowRunning || _pickingLayer || _overlayOn || _inlineTextEditor != null || _contentTextEditor != null ||
		ContinuousInteractionInProgress || _draftStart != null || _calloutCloudReady || _marqueeActive ||
		_dragging || _pendingLeader != null || _imageLeaderSource != null;

	private async Task ShowRevisionReviewAsync()
	{
		if (RevisionBlocked)
		{
			TxtStatus.Text = FlatText("请先结束当前操作，再核对换版。", "Finish the current operation before comparing revisions.");
			return;
		}
		var sources = _book.Sessions.Where(s => s != _s && s.Doc is { IsDisposed: false } && s.Doc != _doc).ToArray();
		if (_doc is not { IsDisposed: false } || sources.Length == 0)
		{
			await DialogHost.ShowAsync(new ContentDialog { Title = RevisionWorkflow.Title,
				CloseButtonText = FlatText("关闭", "Close"),
				Content = FlatText("请在同一窗口打开新旧两份 PDF，切换到新版后再核对换版。",
					"Open both PDFs in this window and switch to the new version first.") }, RootGrid);
			return;
		}
		var workflow = new RevisionWorkflow(this, MigrationVersion.Capture(_s), sources);
		await workflow.ShowAsync();
	}

	private static string RevisionShift(PdfPoint offset, AnnotationPageFrame frame)
	{
		double mm = frame.UserUnit * 25.4 / 72;
		return FlatText("平移", "Shift") + $" X {offset.X * mm:+0.###;-0.###;0}  Y {offset.Y * mm:+0.###;-0.###;0} mm";
	}

	private sealed partial class DrawingReview
	{
		private (MigrationVersion Old, MigrationVersion New, MigrationPair Pair)? _initialRevision;

		internal void SetRevisionPair(MigrationVersion old, MigrationVersion newer, MigrationPair pair) =>
			_initialRevision = (old, newer, pair);

		private bool StartRevisionPair()
		{
			if (_initialRevision is not { } start) return false;
			int a = _sources.FindIndex(s => s.Session == start.New.Session);
			int b = _sources.FindIndex(s => s.Session == start.Old.Session);
			if (a < 0 || b < 0 || !start.Old.Current || !start.New.Current) throw FlattenSourceChanged();
			A.Files.SelectedIndex = a;
			B.Files.SelectedIndex = b;
			ShowHint();
			return true;
		}

		private int RevisionPage(Side side, Source source, int index)
		{
			if (_initialRevision is not { } start || side.Generation != 1) return index;
			var version = side.Second ? start.Old : start.New;
			int page = side.Second ? start.Pair.Source : start.Pair.Target!.Value;
			if (source.Session != version.Session || !version.Current || (uint)page >= version.Document.PageCount)
				throw FlattenSourceChanged();
			return page;
		}
	}

	private sealed partial class RevisionWorkflow
	{
		internal static string Title => FlatText("整册换版核对", "Review drawing revisions");
		private enum Next { Close, Overlay, Axis, Migrate }
		private readonly MainWindow _owner;
		private readonly MigrationVersion _new;
		private MigrationVersion? _old;
		private DrawingRevisionBook? _book;
		private Next _next;
		private CancellationTokenSource? _running;
		private MigrationReader Reader => new(_owner, Check, Progress);
		private bool Current => !_owner._shutdownRequested && !_owner._closePromptActive &&
			_owner._s == _new.Session && _owner._book.Active == _new.Session && _new.Current &&
			_old is { Current: true } && _owner._book.Sessions.Contains(_old.Session) &&
			(_source.SelectedItem as ComboBoxItem)?.Tag == _old.Session;

		private void Check(CancellationToken token)
		{
			token.ThrowIfCancellationRequested();
			if (!Current) throw FlattenSourceChanged();
		}

		internal async Task ShowAsync()
		{
			while (!_owner.RevisionBlocked && _new.Current)
			{
				_next = Next.Close;
				await OpenAsync(_dialog);
				if (_next == Next.Close || _owner.RevisionBlocked) break;
				if (!Current || _book == null) { Expired(); break; }
				var selected = Selected;
				if (_next == Next.Migrate)
				{
					var approved = _book.Confirmed;
					if (approved.Length == 0 || _owner.SignedDocumentEditingBlocked()) break;
					var batch = new AnnotationBatchDialog(_owner, _new, null, true, [_old!.Session]);
					batch.UseConfirmedPairs(_old, approved);
					_owner._migrationDialog = batch.Dialog;
					try { await OpenAsync(batch.Dialog); }
					finally { batch.Stop(); _owner._migrationDialog = null; }
					if (batch.Committed) return;
				}
				else if (selected is { Match: RevisionMatch.Paired })
				{
					if (_next == Next.Overlay) await OverlayAsync(selected.Pair);
					else
					{
						var axis = new RevisionAxis(this, selected);
						try { await OpenAsync(axis.Dialog); }
						finally { axis.Release(); }
					}
				}
				if (!Current) { Expired(); break; }
				Refresh(selected);
			}

			void Expired()
			{
				if (!_owner._shutdownRequested && !_owner._closePromptActive)
					_owner.TxtStatus.Text = FlatText("文档、批注或当前标签已变化，请重新配对。",
						"The document, annotations or active tab changed. Match the books again.");
			}
		}

		private async Task OpenAsync(ContentDialog dialog)
		{
			_owner._annotationApplyDialog = dialog;
			try { await DialogHost.ShowAsync(dialog, _owner.RootGrid); }
			finally
			{
				if (_owner._annotationApplyDialog == dialog) _owner._annotationApplyDialog = null;
			}
		}

		private async Task OverlayAsync(MigrationPair pair)
		{
			var work = _owner._review = new DrawingReview(_owner, ReviewMode.Overlay);
			work.SetRevisionPair(_old!, _new, pair);
			try { await work.ShowAsync(); }
			finally
			{
				work.Close(true);
				if (_owner._review == work) _owner._review = null;
				await work.ReleaseAsync();
			}
		}

		private async Task<DrawingRevisionSample> CaptureAsync(MigrationVersion version, int page,
			bool forAlignment, CancellationToken token)
		{
			Check(token);
			using (await PdfiumGate.EnterAsync(token))
			{
				Check(token);
				var sample = await Task.Run(() => DrawingRevisionSample.Capture(version.Document, page, forAlignment, token), token);
				Check(token);
				return sample;
			}
		}

		private async Task MatchAsync(CancellationToken token)
		{
			string? id = (_scheme.SelectedItem as ComboBoxItem)?.Tag as string;
			var old = await Reader.NumbersAsync(_old!, id, FlatText("旧版图号", "Old numbers"), token);
			var newer = await Reader.NumbersAsync(_new, id, FlatText("新版图号", "New numbers"), token);
			var book = await Task.Run(() => new DrawingRevisionBook(old, newer), token);
			Check(token);
			_book = book;
			_filter.SelectedIndex = 0;
			Refresh(null);
			_status.Text = FlatText("双击页对可叠图。仅已确认页对参与迁移。检查范围按旧版实际页码。",
				"Double-click a pair for overlay. Only confirmed pairs migrate. Enter physical page numbers in the old PDF.");
		}

		private async Task CompareAsync(CancellationToken token)
		{
			var book = _book!;
			var range = _range.Text.Trim();
			int[] pages = PdfExtractionSelection.Parse(range == "*" ? "all" : range, book.OldCount, ExtractEnglish).Pages
				.Where(p => book[p].New.HasValue).ToArray();
			if (pages.Length == 0)
			{
				_status.Text = FlatText("所选旧页没有已配对的新版页。", "No pairs in this range.");
				return;
			}
			string caption = FlatText("正在抽查底图", "Sampling base drawings");
			int done = 0, failed = 0, suspected = 0;
			var selected = Selected;
			try
			{
				Progress(token, caption, 0, pages.Length);
				foreach (int page in pages)
				{
					var row = book[page];
					RevisionDifference result;
					try
					{
						result = await ComparePairAsync(row.Pair, token);
					}
					catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
					{
						Check(token);
						result = RevisionDifference.Failed;
					}
					Check(token);
					book.SetDifference(row, result);
					if (result == RevisionDifference.Failed) failed++;
					if (result == RevisionDifference.Suspected) suspected++;
					Progress(token, caption, ++done, pages.Length);
				}
			}
			finally
			{
				Refresh(selected);
				_status.Text = (token.IsCancellationRequested ? FlatText("已取消 · ", "Stopped · ") : "") +
					FlatText($"已检查 {done}/{pages.Length} · 疑似 {suspected} · 失败 {failed}。仅抽查底图，细节请叠图核对。",
						$"Checked {done}/{pages.Length} · {suspected} suspected · {failed} failed. Base drawings only. Verify details in overlay.");
			}
		}

		// The loop only retains the result enum. Do not accumulate render tasks or image buffers.
		private async Task<RevisionDifference> ComparePairAsync(MigrationPair pair, CancellationToken token)
		{
			var a = await CaptureAsync(_old!, pair.Source, false, token);
			var b = await CaptureAsync(_new, pair.Target!.Value, false, token);
			return a.Compare(b, token);
		}
	}
}
