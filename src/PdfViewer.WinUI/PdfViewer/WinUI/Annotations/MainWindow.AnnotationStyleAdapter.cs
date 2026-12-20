// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using PdfViewer.UndoRedo;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private void ReportHistoryNotificationFailure(Exception error)
	{
		Logger.Exception("History notification", error);
		if (_shutdownRequested) return;
		DispatcherQueue.TryEnqueue(() =>
		{
			if (_shutdownRequested) return;
			TxtStatus.Text = UiText.CurrentLanguage == "en-US"
				? "History notification failed. Check the current document before repeating the action."
				: "操作记录通知失败，请先核对文档状态，避免重复操作。";
			QueueStylePresentation();
		});
	}

	private void ApplyFillHighlight(bool enabled)
	{
		if (_selSpec == null || SignedDocumentEditingBlocked()) { RefreshPropPanel(); return; }
		var session = _s;
		var document = session.Doc;
		if (document == null || document.IsDisposed) return;
		int page = _page, version = document.ContentVersion;
		long revision = session.AnnotationPreviewRevision;
		var side = _review?.Active;
		var anchor = _selSpec;
		// Group expansion can leave member-edit mode. Do it once, before taking the snapshot.
		var selected = GetSelectedAnnotationSet();
		var group = _annotationEditingGroupId;
		var inputs = selected.Select(a => FillTarget.Capture(page, a)).ToArray();
		var plan = AnnotationStylePolicy.PlanFillHighlight(page, inputs, enabled);

		void Reject(bool locked = false)
		{
			TxtStatus.Text = locked ? UiText.L("选中的批注或组内成员已锁定，请先解锁。") :
				UiText.CurrentLanguage == "en-US" ? "Selection changed or ambiguous. Reselect the annotation."
					: "批注选择已变化或标识重复，请重新选择。";
			RefreshPropPanel();
		}
		if (plan.Status == FillStatus.InvalidSelection) { Reject(); return; }
		if (Environment.GetEnvironmentVariable("LYPDF_COMPARE_FILL_PLANS") == "1")
		{
			// Compare the original per-member transformation without invoking its writer.
			bool locked = selected.Any(a => a.Locked);
			var legacy = selected.Select(a =>
			{
				var before = CaptureStyle(a);
				var after = StyleForMember(a, before, before, before with { IsFillHighlight = enabled });
				return new FillChange(a.Id, before.IsFillHighlight, after.IsFillHighlight);
			}).Where(change => change.Before != change.After).ToArray();
			if (locked != (plan.Status == FillStatus.Locked) || (!locked && !legacy.SequenceEqual(plan.Changes)))
				throw new InvalidOperationException("Fill highlight plan differs from the original style transformation.");
		}
		if (plan.Status == FillStatus.Locked) { Reject(true); return; }
		if (plan.Status == FillStatus.NoChange) { RefreshPropPanel(); return; }

		if (_s != session || session.Doc != document || document.IsDisposed || document.ContentVersion != version ||
			session.AnnotationPreviewRevision != revision || _page != page || anchor != _selSpec ||
			_review?.Active != side || (side != null && (!_review!.Editing || side.Index != page)) ||
			_annotationEditingGroupId != group || !selected.Contains(anchor) ||
			!session.AnnotsByPage.TryGetValue(page, out var current) ||
			!SelectionUnchanged() || !AnnotationStylePolicy.TryApply(plan, current, reverse: false, out var changed))
		{
			Reject();
			return;
		}
		RecordFillHighlight(session, plan, changed);
		TxtStatus.Text = plan.Changes.Length > 1
			? UiText.LF($"已修改 {plan.Changes.Length} 个批注的{UiText.L("高亮")}（可撤销）")
			: UiText.LF($"已修改{ToolName(anchor.Type)}的{UiText.L("高亮")}（可撤销）");

		bool SelectionUnchanged()
		{
			for (int i = 0; i < inputs.Length; ++i)
				if (FillTarget.Capture(page, selected[i]) != inputs[i]) return false;
			return true;
		}
	}

	// Retain only immutable changes, never the controls, old document, or selected objects.
	private void RecordFillHighlight(TabSession session, AnnotationStylePlan plan, AnnotSpec[] initial)
	{
		void Present(AnnotSpec[] changed)
		{
			try
			{
				PresentStyleChanges(session, plan.Page, changed, refreshRows: false);
			}
			catch (Exception error) { ReportHistoryNotificationFailure(error); }
		}

		void Replay(bool reverse)
		{
			if (!session.AnnotsByPage.TryGetValue(plan.Page, out var marks) ||
				!AnnotationStylePolicy.TryApply(plan, marks, reverse, out var changed))
				throw new IOException("The fill highlight history no longer matches this page.");
			Present(changed);
		}

		session.Undo.Push(new LambdaCommand(UiText.LF($"改{UiText.L("高亮")}"), _ => Replay(false), _ => Replay(true)));
		Present(initial);
	}

	private sealed record PendingStyles(TabSession Session, PdfDocument Document, int Page,
		AnnotationVisualScene? Scene, object? ReviewSide)
	{
		internal HashSet<AnnotSpec> Members { get; } = new(ReferenceEqualityComparer.Instance);
		internal bool Full;
		internal bool RefreshRows;
	}

	private PendingStyles? _pendingStyles;
	private bool _stylePresentationQueued => _pendingStyles != null;
	private long _stylePresentationRevision;

	private void PresentStyleChanges(TabSession session, int page, IReadOnlyCollection<AnnotSpec> changed, bool refreshRows)
	{
		if (session != _s || page != _page)
		{
			RefreshMovedAnnotationThumbnail(session, page);
			if (session == _s)
			{
				if (_facingPages) QueueSpreadRender();
				if (refreshRows) RefreshAnnoPanelList();
			}
			return;
		}
		QueueStylePresentation(changed, refreshRows);
	}

	private void QueueStylePresentation(IReadOnlyCollection<AnnotSpec>? changed = null, bool refreshRows = true)
	{
		if (_shutdownRequested || _doc is not { IsDisposed: false } doc) return;
		bool queued = _pendingStyles != null;
		if (_pendingStyles is not { } pending || pending.Session != _s || pending.Document != doc ||
			pending.Page != _page || !ReferenceEquals(pending.ReviewSide, _review?.Active))
		{
			if (_pendingStyles is { } old)
			{
				RefreshMovedAnnotationThumbnail(old.Session, old.Page);
				if (old.Session == _s && old.RefreshRows) refreshRows = true;
			}
			_pendingStyles = pending = new(_s, doc, _page, _annotationVisualScene, _review?.Active);
		}

		pending.RefreshRows |= refreshRows;
		if (changed == null || changed.Count == 0 || !ReferenceEquals(pending.Scene, _annotationVisualScene))
			pending.Full = true;
		else
		{
			_stylePresentationRevision++;
			foreach (var item in changed)
			{
				if (!AnnotationStylePolicy.CanRedrawIndividually(item) || pending.Members.Count >= 32)
				{
					pending.Full = true;
					break;
				}
				pending.Members.Add(item);
			}
		}
		if (!queued && !DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, FlushStylePresentation))
			_pendingStyles = null;
	}

	private void FlushStylePresentation()
	{
		var pending = _pendingStyles;
		_pendingStyles = null;
		if (pending == null || _shutdownRequested) return;
		RefreshMovedAnnotationThumbnail(pending.Session, pending.Page);
		if (pending.Session != _s || pending.Document != _doc || pending.Document.IsDisposed) return;
		if (_facingPages) QueueSpreadRender();
		if (pending.Page != _page || !ReferenceEquals(pending.ReviewSide, _review?.Active))
		{
			if (pending.RefreshRows) RefreshAnnoPanelList();
			return;
		}

		bool partial = !pending.Full && !_facingPages && _annotationMove == null && _geomDrag == GeomDrag.None &&
			ReferenceEquals(pending.Scene, _annotationVisualScene) && TryRefreshAnnotationVisuals(pending.Members);
		if (partial)
		{
			if (pending.RefreshRows) RefreshAnnoPanelList();
			InvalidateAnnotationControlSnap();
		}
		else RebuildAnnotLayer();
		ResizeInlineText();
		RefreshPropPanel();
	}
}
