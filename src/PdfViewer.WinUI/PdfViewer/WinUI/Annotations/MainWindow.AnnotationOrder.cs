using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using PdfViewer.UndoRedo;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;
using Windows.Foundation;
using Windows.System;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private enum AnnotationOrder { Front, Back, Forward, Backward }

	private sealed record ExternalOrderTarget(TabSession Session, PdfDocument Document, int Version,
		int Page, ExternalPdfAnnotation[] PageItems, int[] Selected, bool FromList = false)
	{
		public bool Matches(TabSession session, PdfDocument? document) =>
			Session == session && Document == document && !Document.IsDisposed && Document.ContentVersion == Version;
	}

	private ExternalOrderTarget? _externalAnnotationOrder;

	private static readonly (AnnotationOrder Command, VirtualKey Key, bool Shift, string Shortcut)[] AnnotationOrderCommands =
	[
		(AnnotationOrder.Front, (VirtualKey)0xdd, true, "Ctrl+Shift+]"),
		(AnnotationOrder.Back, (VirtualKey)0xdb, true, "Ctrl+Shift+["),
		(AnnotationOrder.Forward, (VirtualKey)0xdd, false, "Ctrl+]"),
		(AnnotationOrder.Backward, (VirtualKey)0xdb, false, "Ctrl+[")
	];

	private static string AnnotationOrderName(AnnotationOrder command) => command switch
	{
		AnnotationOrder.Front => UiText.L("置顶"),
		AnnotationOrder.Back => UiText.L("置底"),
		AnnotationOrder.Forward => UiText.L("上移一层"),
		_ => UiText.L("下移一层")
	};

	private void InitializeAnnotationOrderShortcuts()
	{
		foreach (var (command, key, shift, _) in AnnotationOrderCommands)
		{
			var accelerator = new KeyboardAccelerator
			{
				Key = key,
				Modifiers = VirtualKeyModifiers.Control | (shift ? VirtualKeyModifiers.Shift : VirtualKeyModifiers.None)
			};
			accelerator.Invoked += (_, args) =>
			{
				if (!ClipboardTextFocus() && AnnotationOrderAvailable)
					args.Handled = InvokeAnnotationOrderShortcut(command);
			};
			RootGrid.KeyboardAccelerators.Add(accelerator);
		}
		var cut = new KeyboardAccelerator { Key = VirtualKey.X, Modifiers = VirtualKeyModifiers.Control };
		cut.Invoked += (sender, args) =>
		{
			bool fromList = ClipboardListFocus();
			if (!ClipboardTextFocus() && CanCutAnnotations(fromList))
			{
				args.Handled = true;
				RunWindowCommand(() => CutAnnotationsAsync(fromList));
			}
		};
		RootGrid.KeyboardAccelerators.Add(cut);
		Scroller.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, args) =>
		{
			if (args.GetCurrentPoint(Scroller).Properties.IsLeftButtonPressed)
				_externalAnnotationOrder = null;
		}), handledEventsToo: true);
	}

	private bool AnnotationOrderAvailable => _doc is { IsDisposed: false, HasSignatures: false } &&
		!_shutdownRequested && !DialogHost.IsOpen && !_pageEditInFlight && _restoreInFlight == 0 &&
		!_saveRunning && !_saveRecoveryActive && !_historyRunning && !_eraseInFlight && !_flattenInFlight &&
		!_colorWorkflowRunning && !_documentOutputBusy && !_contentEditBusy && !_layerEditBusy &&
		!_annotationApplyBusy && !_pasteInFlight && _inlineTextEditor == null && _contentTextEditor == null &&
		!_overlayOn && _geomDrag == GeomDrag.None && !_annotDragging && _polyPts.Count == 0;

	private bool InvokeAnnotationOrderShortcut(AnnotationOrder command)
	{
		bool fromList = ClipboardListFocus();
		if (fromList && AnnoListPanel.SelectedItems.OfType<AnnoRow>().Any(row => row.External != null))
		{
			var external = ExternalOrderFromList();
			if (external == null)
				return false;
			RunWindowCommand(() => ChangeExternalAnnotationOrderAsync(external, command));
			return true;
		}
		var selection = ContextAnnotations(fromList);
		if (selection.Count != 0)
		{
			ChangeOwnedAnnotationOrder(selection, command);
			return true;
		}
		if (_externalAnnotationOrder is { } target && target.Matches(_s, _doc) && target.Page == _page)
		{
			RunWindowCommand(() => ChangeExternalAnnotationOrderAsync(target, command));
			return true;
		}
		return false;
	}

	private MenuFlyoutSubItem BuildAnnotationOrderMenu(Func<AnnotationOrder, bool> canMove, Action<AnnotationOrder> move)
	{
		var order = new MenuFlyoutSubItem { Text = UiText.L("叠放顺序") };
		AutomationProperties.SetAutomationId(order, "AnnotationOrder");
		foreach (var (command, _, _, shortcut) in AnnotationOrderCommands)
		{
			AnnotationOrder operation = command;
			var item = Item(AnnotationOrderName(operation), "", () => move(operation), canMove(operation));
			item.KeyboardAcceleratorTextOverride = shortcut;
			AutomationProperties.SetAutomationId(item, "AnnotationOrder" + operation);
			order.Items.Add(item);
		}
		return order;
	}

	// The lists run from back to front. Keep the relative order of the selected
	// objects and of the objects they pass. A step passes a whole adjacent group.
	private static T[]? ArrangeAnnotationStack<T, TGroup>(T[] before, IReadOnlySet<T> selected,
		AnnotationOrder command, Func<T, TGroup> group) where T : notnull where TGroup : notnull
	{
		if (selected.Count == 0 || selected.Count >= before.Length)
			return null;
		var moved = before.Where(selected.Contains).ToArray();
		if (moved.Length != selected.Count)
			return null;
		var remaining = before.Where(item => !selected.Contains(item)).ToList();
		int position;
		switch (command)
		{
		case AnnotationOrder.Front:
			position = remaining.Count;
			break;
		case AnnotationOrder.Back:
			position = 0;
			break;
		case AnnotationOrder.Forward:
			int last = Array.FindLastIndex(before, selected.Contains);
			if (last == before.Length - 1)
				return null;
			var above = group(before[last + 1]);
			position = remaining.FindLastIndex(item => EqualityComparer<TGroup>.Default.Equals(group(item), above)) + 1;
			break;
		default:
			int first = Array.FindIndex(before, selected.Contains);
			if (first == 0)
				return null;
			var below = group(before[first - 1]);
			position = remaining.FindIndex(item => EqualityComparer<TGroup>.Default.Equals(group(item), below));
			break;
		}
		remaining.InsertRange(position, moved);
		return remaining.SequenceEqual(before) ? null : remaining.ToArray();
	}

	private sealed record OwnedOrderChange(int Page, int[] Slots, string[] Before, string[] After);

	private OwnedOrderChange? PlanOwnedAnnotationOrder(IReadOnlyList<(int Page, AnnotSpec Spec)> selection, AnnotationOrder command)
	{
		if (!AnnotationOrderAvailable || selection.Count == 0 || selection.Any(item => item.Spec.Locked) ||
			selection.Any(item => item.Page != selection[0].Page))
			return null;
		int page = selection[0].Page;
		if (!_s.AnnotsByPage.TryGetValue(page, out var all))
			return null;
		bool groupEdit = AnnotationGroupEditActive && page == _page;
		var slots = Enumerable.Range(0, all.Count).Where(i => all[i].PageMeasurementScale == null &&
			all[i].ParentId == null && (!groupEdit || all[i].GroupId == _annotationEditingGroupId)).ToArray();
		var members = slots.Select(i => all[i]).ToDictionary(spec => spec.Id, StringComparer.Ordinal);
		var selected = selection.Select(item => item.Spec.Id).ToHashSet(StringComparer.Ordinal);
		var before = slots.Select(i => all[i].Id).ToArray();
		var after = ArrangeAnnotationStack(before, selected, command, id =>
			(groupEdit ? null : members[id].GroupId) is { Length: > 0 } group ? (true, group) : (false, id));
		return after == null ? null : new(page, slots, before, after);
	}

	private bool ChangeOwnedAnnotationOrder(IReadOnlyList<(int Page, AnnotSpec Spec)> selection, AnnotationOrder command)
	{
		if (PlanOwnedAnnotationOrder(selection, command) is not { } change)
			return false;
		TabSession session = _s;
		Apply(change.After);
		session.Undo.Push(new LambdaCommand(UiText.L("调整批注叠放顺序"), _ => Apply(change.After), _ => Apply(change.Before)));
		SyncTabs();
		TxtStatus.Text = UiText.L("已调整批注叠放顺序，可撤销。");
		return true;

		void Apply(string[] order)
		{
			var pageItems = session.AnnotsByPage[change.Page];
			// Resolve the current models by ID so a document snapshot undo can
			// restore other properties without being overwritten by this command.
			var members = change.Slots.Select(i => pageItems[i]).ToDictionary(item => item.Id, StringComparer.Ordinal);
			var sorted = order.Select(id => members[id]).ToArray();
			for (int i = 0; i < sorted.Length; i++)
				pageItems[change.Slots[i]] = sorted[i];
			if (session == _s)
			{
				AfterAnnotChange();
				RefreshMovedAnnotationThumbnail(session, change.Page);
			}
		}
	}

	private bool CanCutAnnotations(bool fromList)
	{
		if (!AnnotationOrderAvailable || (fromList && AnnoListPanel.SelectedItems.OfType<AnnoRow>().Any(row => row.External != null)))
			return false;
		var selection = ContextAnnotations(fromList);
		if (selection.Count == 0 || selection.Any(item => item.Page != _page || item.Spec.Locked))
			return false;
		var roots = selection.Select(item => item.Spec.Id).ToHashSet(StringComparer.Ordinal);
		return !DiscussionReplies(AnnotsHere, roots).Any(item => item.Locked);
	}

	private bool _annotationCutInFlight;

	private async Task CutAnnotationsAsync(bool fromList)
	{
		if (_annotationCutInFlight || !CanCutAnnotations(fromList))
			return;

		_annotationCutInFlight = true;
		try
		{
			Func<bool> current = CaptureAnnotationMenuGuard(fromList);
			// A later copy may already be replacing our clipboard payload.
			if (await CopyAnnotationsAsync(fromList) && _annotationCopyInFlight == null &&
				current() && CanCutAnnotations(fromList))
				DeleteAnnotationContext(fromList);
		}
		finally
		{
			_annotationCutInFlight = false;
		}
	}

	private ExternalOrderTarget? ExternalOrderFromList()
	{
		if (_doc is not { IsDisposed: false } document || document.LoadedExternalAnnotations is not { } inventory)
			return null;
		var selected = AnnoListPanel.SelectedItems.OfType<AnnoRow>().ToArray();
		if (selected.Length == 0 || selected.Any(row => row.External == null || row.Page != selected[0].Page))
			return null;
		int page = selected[0].Page;
		return new(_s, document, document.ContentVersion, page, inventory.Where(item => item.Page == page).ToArray(),
			selected.Select(row => row.External!.Index).ToArray(), FromList: true);
	}

	private async Task<(ExternalPdfAnnotation Annotation, ExternalOrderTarget Target)?> HitExternalAnnotationAsync(
		Point position, bool includeInvisibleCadText = true)
	{
		if (!_annotationsVisible || _doc is not { IsDisposed: false } document || _annotTool != null || _contentEditOn)
			return null;
		TabSession session = _s;
		int page = _page;
		int version = document.ContentVersion;
		var (x, y) = ToPagePt(position);
		ExternalPdfAnnotation[] candidates;
		if (document.LoadedExternalAnnotations is { } inventory)
			candidates = inventory.Where(item => item.Page == page).ToArray();
		else
		{
			using (await PdfiumGate.EnterAsync())
			{
				if (session != _s || document != _doc || document.IsDisposed || document.ContentVersion != version || page != _page)
					return null;
				candidates = document.ReadExternalAnnotationsOnPage(page).ToArray();
			}
		}
		if (!_annotationsVisible) return null;
		bool Hit(ExternalPdfAnnotation item) => !item.IsReply && (includeInvisibleCadText || !item.HasInvisibleCadShxAppearance) &&
			item.Area.Width > 0 && item.Area.Height > 0 &&
			x >= item.Area.X && y >= item.Area.Y && x <= item.Area.X + item.Area.Width && y <= item.Area.Y + item.Area.Height &&
			(!item.CanEditPolylineVertices || HitExternalLineGeometry(item, new PdfPoint(x, y)));
		var hit = candidates.LastOrDefault(item => !item.IsLocked && !item.HasInvisibleCadShxAppearance && Hit(item))
			?? candidates.LastOrDefault(item => !item.HasInvisibleCadShxAppearance && Hit(item))
			?? candidates.LastOrDefault(Hit);
		return hit == null ? null : (hit, new(session, document, version, page, candidates, [hit.Index]));
	}

	private MenuFlyout BuildExternalAnnotationContextMenu(ExternalPdfAnnotation item, ExternalOrderTarget? target, bool fromList)
	{
		var menu = new MenuFlyout();
		TabSession session = _s;
		PdfDocument? document = _doc;
		int version = document?.ContentVersion ?? -1;
		bool Current() => session == _s && document == _doc && document is { IsDisposed: false } && document.ContentVersion == version;
		menu.Items.Add(MenuItem(UiText.L("定位"), () =>
		{
			if (Current())
				LocateExternalAnnotation(item);
		}));
		var deletion = fromList ? ExternalDeleteRows() : new[] { item };
		var remove = MenuItem(UiText.L("删除所选批注"), () =>
		{
			if (Current() && (fromList ? deletion.SequenceEqual(ExternalDeleteRows()) : item.Page == _page))
				RunWindowCommand(() => DeleteExternalSelectionAsync(deletion));
		}, AnnotationOrderAvailable && deletion.Contains(item) && document?.CanDeleteExternalAnnotations(deletion) == true);
		AutomationProperties.SetAutomationId(remove, "ExternalAnnotationDelete");
		menu.Items.Add(remove);
		if (item.CanAdopt)
			menu.Items.Add(MenuItem(UiText.L("转为可编辑批注"), () =>
			{
				if (Current()) RunWindowCommand(() => AdoptExternalMarkupAsync(item, fromList));
			}));
		menu.Items.Add(BuildAnnotationOrderMenu(
			command => target != null && PlanExternalAnnotationOrder(target, command) != null,
			command =>
			{
				if (Current() && target != null && (fromList
					? ExternalOrderFromList() is { } latest && latest.Selected.ToHashSet().SetEquals(target.Selected) && latest.Page == target.Page
					: target.Page == _page))
					RunWindowCommand(() => ChangeExternalAnnotationOrderAsync(target, command));
			}));
		if (!item.IsReply)
		{
			var selected = ExternalLockSelection(item, fromList);
			bool locked = !selected.Any(annotation => annotation.IsLocked);
			var toggle = Item(locked ? UiText.L("锁定批注") : UiText.L("解锁批注"), "", () =>
			{
				if (Current())
					RunWindowCommand(() => ChangeExternalAnnotationLocksAsync(selected, locked, fromList));
			}, AnnotationOrderAvailable && document?.CanChangeExternalAnnotationLocks == true);
			AutomationProperties.SetAutomationId(toggle, "ExternalAnnotationLock");
			menu.Items.Add(toggle);
		}
		if (!string.IsNullOrWhiteSpace(item.Contents))
			menu.Items.Add(MenuItem(UiText.L("打开备注"), () =>
			{
				if (Current())
					RunWindowCommand(() => ShowAnnotationNoteAsync(item.Contents, null));
			}));
		menu.Items.Add(MenuItem(UiText.L("批注属性"), () =>
		{
			if (Current())
				RunWindowCommand(() => ShowExternalAnnotationPropertiesAsync(item, Current, fromList));
		}));
		return menu;
	}

	private sealed record ExternalOrderChange(int[] Order, int[] Selected, int[] NewSelection);

	private ExternalOrderChange? PlanExternalAnnotationOrder(ExternalOrderTarget target, AnnotationOrder command)
	{
		if (!AnnotationOrderAvailable || !target.Matches(_s, _doc) || !target.Document.CanReorderExternalAnnotations)
			return null;
		var members = target.PageItems.Where(item => !item.IsReply).ToDictionary(item => item.Index);
		if (target.Selected.Any(index => !members.ContainsKey(index)))
			return null;

		int Root(int index)
		{
			var seen = new HashSet<int>();
			while (members.TryGetValue(index, out var item) && item.GroupParentIndex >= 0)
			{
				if (!seen.Add(index))
					return -1;
				index = item.GroupParentIndex;
			}
			return members.ContainsKey(index) ? index : -1;
		}
		var before = members.Keys.Order().ToArray();
		var roots = before.ToDictionary(index => index, Root);
		var selectedRoots = target.Selected.Select(index => roots[index]).ToHashSet();
		if (selectedRoots.Contains(-1))
			return null;
		var selected = before.Where(index => selectedRoots.Contains(roots[index])).ToHashSet();
		if (selected.Any(index => members[index].IsLocked))
			return null;
		var order = ArrangeAnnotationStack(before, selected, command,
			index => roots[index] >= 0 ? roots[index] : index);
		if (order == null)
			return null;
		var newSelection = order.Select((index, position) => (index, position))
			.Where(item => selected.Contains(item.index)).Select(item => before[item.position]).ToArray();
		return new(order, selected.ToArray(), newSelection);
	}

	private async Task<bool> ChangeExternalAnnotationOrderAsync(ExternalOrderTarget target, AnnotationOrder command)
	{
		if (PlanExternalAnnotationOrder(target, command) is not { } change)
			return false;
		_pageEditInFlight = true;
		try
		{
			DocumentHistoryFrame before;
			byte[] changed;
			using (await PdfiumGate.EnterAsync())
			{
				if (!target.Matches(_s, _doc))
					return false;
				byte[] original = await Task.Run(() => SnapshotBytes(target.Document)
					?? throw new IOException(UiText.L("无法建立撤销快照。")));
				before = CaptureDocumentHistoryFrame(target.Session, original);
				changed = await Task.Run(() =>
				{
					using var copy = new PdfDocument(original, target.Document.FilePath);
					copy.ReorderExternalAnnotations(target.Page, change.Order, change.Selected.ToHashSet());
					return SnapshotBytes(copy) ?? throw new IOException(UiText.L("无法保存批注叠放顺序。"));
				});
			}
			var after = before with { Pdf = changed };
			await RestoreDocumentHistoryFrameAsync(target.Session, after, target.Document, target.Version, () =>
			{
				target.Session.Undo.RegisterHeavyType(typeof(DocumentSnapshotCommand));
				target.Session.Undo.Push(new DocumentSnapshotCommand(UiText.L("调整批注叠放顺序"),
					() => RestoreFrameAsync(after, change.NewSelection),
					() => RestoreFrameAsync(before, change.Selected)));
				SyncTabs();
			});
			await RestoreExternalOrderSelectionAsync(target, change.NewSelection);
			if (target.Session == _s)
			{
				TxtStatus.Text = UiText.L("已调整批注叠放顺序，可撤销。");
			}
			return true;
		}
		catch (Exception error)
		{
			Logger.Exception("External annotation order", error);
			if (target.Session == _s)
				TxtStatus.Text = UiText.L("批注叠放顺序调整失败。");
			return false;
		}
		finally
		{
			_pageEditInFlight = false;
		}

		async Task RestoreFrameAsync(DocumentHistoryFrame frame, int[] selection)
		{
			await RestoreDocumentHistoryFrameAsync(target.Session, frame);
			await RestoreExternalOrderSelectionAsync(target, selection);
		}
	}

	private async Task RestoreExternalOrderSelectionAsync(ExternalOrderTarget target, int[] selected)
	{
		if (target.Session != _s || _doc is not { IsDisposed: false } document)
			return;
		int version = document.ContentVersion;
		bool Current() => !_shutdownRequested && target.Session == _s && document == _doc &&
			!document.IsDisposed && document.ContentVersion == version;
		try
		{
			ExternalPdfAnnotation[] pageItems;
			using (await PdfiumGate.EnterAsync())
			{
				if (!Current())
					return;
				pageItems = target.FromList
					? await Task.Run(() => document.ReadExternalAnnotations().Where(item => item.Page == target.Page).ToArray())
					: document.ReadExternalAnnotationsOnPage(target.Page).ToArray();
			}
			if (!Current())
				return;
			_externalAnnotationOrder = new(_s, document, version, target.Page, pageItems, selected, target.FromList);
			if (!target.FromList)
				return;

			// A row is keyed by its native slot. Restore the moved objects at
			// their new slots, rather than leaving the previous slots selected.
			RefreshAnnotationRows();
			var indices = selected.ToHashSet();
			bool updating = _annoPanelUpdating;
			_annoPanelUpdating = true;
			try
			{
				AnnoListPanel.SelectedItems.Clear();
				foreach (var row in _annotationRows.Where(row => row.External is { } item &&
					item.Page == target.Page && indices.Contains(item.Index)))
					AnnoListPanel.SelectedItems.Add(row);
			}
			finally
			{
				_annoPanelUpdating = updating;
			}
		}
		catch (Exception error)
		{
			Logger.Exception("Restore external annotation selection", error);
		}
	}
}
