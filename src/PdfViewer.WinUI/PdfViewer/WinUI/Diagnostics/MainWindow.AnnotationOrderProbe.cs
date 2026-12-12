#if DEBUG
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Annotations;
using PdfViewer.Localization;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunAnnotationOrderProbeAsync(string directory)
	{
		string proof = Path.Combine(directory, "annotation-order.json");
		string ownedPath = Path.Combine(directory, "owned.pdf");
		string externalPath = Path.Combine(directory, "external.pdf");
		try
		{
			RegionCheck(_doc?.FilePath == ownedPath && _doc.PageCount >= 2, "isolated two-page owned fixture");
			SetCursorMode(CursorMode.Select);
			SetAnnotTool(null);
			SetContinuousReading(false);
			GoToFitPage(0);
			await RegionWaitAsync(() => _s.BookmarkReadOperations == 0 && AnnotationOrderAvailable, "owned document ready");
			var (a, b, c, d) = (Box("A", 0xffff0000), Box("B", 0xff00ff00), Box("C", 0xff0000ff), Box("D", 0xffffff00));
			AnnotsHere.AddRange([a, b, c, d]);
			AfterAnnotChange();
			RegionCheck(await SaveCurrentPdfAsync(), "save starting annotation objects before reordering");
			File.Copy(ownedPath, Path.Combine(directory, "owned-before.pdf"));
			a = AnnotsHere.Single(item => item.Note == "A");
			b = AnnotsHere.Single(item => item.Note == "B");
			c = AnnotsHere.Single(item => item.Note == "C");
			d = AnnotsHere.Single(item => item.Note == "D");
			SelectAnnotationSet([b], b);
			var at = ToDip(new PdfPoint(100, 100));
			RegionCheck(HitTestAnnot(at) == d, "initial hit tests the topmost shape");
			var menu = BuildAnnotationContextMenu(fromList: false);
			RegionCheck(menu.Items.OfType<MenuFlyoutItem>().Select(item => item.Text).ToHashSet().IsSupersetOf(
				new[] { UiText.L("剪切批注"), UiText.L("复制批注"), UiText.L("粘贴批注"), UiText.L("打开备注"), UiText.L("设为默认样式"), UiText.L("属性") }),
				"canvas context exposes clipboard, notes, style and properties");
			RegionCheck(AnnotationOrderCommands.All(item => RootGrid.KeyboardAccelerators.Any(accelerator =>
				accelerator.Key == item.Key && accelerator.Modifiers == (Windows.System.VirtualKeyModifiers.Control |
					(item.Shift ? Windows.System.VirtualKeyModifiers.Shift : Windows.System.VirtualKeyModifiers.None)))),
				"all four bracket commands are registered");
			await InvokeOwnedAsync(AnnotationOrder.Forward);
			VerifyOwned("ACBD");
			await InvokeOwnedAsync(AnnotationOrder.Backward);
			VerifyOwned("ABCD");
			await InvokeOwnedAsync(AnnotationOrder.Front);
			VerifyOwned("ACDB");
			RegionCheck(HitTestAnnot(at) == b && !MenuOrderItem(BuildAnnotationContextMenu(false), AnnotationOrder.Forward).IsEnabled,
				"render hit test follows the raised object and forward is unavailable at the top");
			await InvokeOwnedAsync(AnnotationOrder.Back);
			VerifyOwned("BACD");
			RegionCheck(!MenuOrderItem(BuildAnnotationContextMenu(false), AnnotationOrder.Backward).IsEnabled,
				"backward is unavailable at the bottom");
			await _undo.UndoAsync();
			VerifyOwned("ACDB");
			await _undo.RedoAsync();
			VerifyOwned("BACD");
			RegionCheck(PlanOwnedAnnotationOrder([(0, a), (1, d)], AnnotationOrder.Front) == null, "cross-page selection refused");

			InvokeMenuItem(BuildAnnotationContextMenu(false).Items.OfType<MenuFlyoutItem>()
				.Single(item => item.Text == UiText.L("打开备注")));
			ContentDialog? noteDialog = null;
			await RegionWaitAsync(() =>
			{
				noteDialog = VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot)
					.SelectMany(popup => TypographyVisuals(popup.Child)).OfType<ContentDialog>()
					.FirstOrDefault(dialog => TypographyVisuals(dialog).OfType<TextBox>().Any(box => box.Name == "AnnotationNoteText"));
				return noteDialog != null;
			}, "annotation note dialog is open");
			TypographyVisuals(noteDialog!).OfType<TextBox>().Single(box => box.Name == "AnnotationNoteText").Text = "A new note";
			InvokeRegionButton(TypographyVisuals(noteDialog!).OfType<Button>().Single(button => button.Name == "PrimaryButton"));
			await RegionWaitAsync(() => b.Note == "A new note", "note is saved to the selected annotation");
			await _undo.UndoAsync();
			VerifyOwned("BACD");

			a.GroupId = b.GroupId = "order-probe";
			SelectAnnotationSet([b], b);
			a.Locked = true;
			RegionCheck(AnnotationOrderCommands.All(item => !MenuOrderItem(BuildAnnotationContextMenu(false), item.Command).IsEnabled),
				"one locked group member blocks the command");
			a.Locked = false;
			await InvokeOwnedAsync(AnnotationOrder.Front);
			VerifyOwned("CDBA");
			RegionCheck(EnterAnnotationGroupEditing(b), "enter group editing");
			await InvokeOwnedAsync(AnnotationOrder.Forward);
			VerifyOwned("CDAB");
			ExitAnnotationGroupEditing();
			RegionCheck(_s.HasUnsavedChanges && await SaveCurrentPdfAsync() && !_s.HasUnsavedChanges, "persist managed order");
			await CloseSessionAsync(_s, activateAfter: true);
			RegionCheck(await OpenPdfAsync(ownedPath), "reopen the managed PDF");
			VerifyOwned("CDAB");
			RegionCheck(AnnotsHere.Count(item => item.GroupId == "order-probe") == 2,
				"the group and its objects survive reopening");
			await CloseSessionAsync(_s, activateAfter: true);

			byte[] originalHash = SHA256.HashData(File.ReadAllBytes(externalPath));
			RegionCheck(await OpenPdfAsync(externalPath), "open disposable Bluebeam copy");
			GoToFitPage(0);
			// StandardLineInterop can expose five of the original 209 marks as editable lines.
			await RegionWaitAsync(() => _doc?.LoadedExternalAnnotations is { } loaded &&
				loaded.Count + AnnotsHere.Count == 209 && _annotationRows.Count == 209 &&
				_annotationRows.Count(row => row.External != null) == loaded.Count &&
				_s.BookmarkReadOperations == 0, "complete annotation inventory");
			var sharedIds = AnnotsHere.Select(mark => mark.Id).ToHashSet(StringComparer.Ordinal);
			RegionCheck(AnnotsHere.Count is 0 or 5 && AnnotsHere.Count == sharedIds.Count &&
				AnnotsHere.All(mark => mark.Type == "line"), "each shared line is editable exactly once");
			var original = _doc!.LoadedExternalAnnotations!.ToArray();
			int locked = original.Count(item => item.IsLocked);
			int groupMembers = original.Count(item => item.GroupParentIndex >= 0);
			RegionCheck(locked == 35 && groupMembers == 26 && _annotationRows.Count(row => row.External != null && row.Locked) == 35,
				"external flags and native relationships reach the UI");
			var lockedItem = original.First(item => item.IsLocked);
			RegionCheck(!MenuOrderItem(BuildExternalAnnotationContextMenu(lockedItem, Target(lockedItem), true), AnnotationOrder.Front).IsEnabled,
				"original PDF lock disables stacking");
			var groupItem = original.First(item => item.GroupParentIndex >= 0 &&
				PlanExternalAnnotationOrder(Target(item), AnnotationOrder.Front) is { Selected.Length: > 1 });
			var expected = PlanExternalAnnotationOrder(Target(groupItem), AnnotationOrder.Front)!;
			RegionCheck(await ChangeExternalAnnotationOrderAsync(Target(groupItem), AnnotationOrder.Front), "move a native group together");
			RegionCheck(_externalAnnotationOrder?.Selected.SequenceEqual(expected.NewSelection) == true, "preserve movement selection after publication");
			await _undo.UndoAsync();
			await RegionWaitAsync(() => _doc!.LoadedExternalAnnotations?.Count == original.Length, "refresh inventory after undo");
			RegionCheck(_doc!.LoadedExternalAnnotations!.Zip(original).All(pair => SameMarkup(pair.First, pair.Second)),
				"undo restores complete native ordering and polyline vertices");

			var editable = _annotationRows.First(row => row.External is { } item &&
				item.GroupParentIndex < 0 && item.Area.Width > 0 &&
				PlanExternalAnnotationOrder(Target(item), AnnotationOrder.Front) is { Selected.Length: 1 });
			var editableMark = editable.External!;
			AnnoListPanel.SelectedItem = editable;
			var target = ExternalOrderFromList()!;
			int expectedSlot = PlanExternalAnnotationOrder(target, AnnotationOrder.Front)!.NewSelection.Single();
			var externalMenu = BuildExternalAnnotationContextMenu(editableMark, target, fromList: true);
			PdfDocument previousDocument = _doc!;
			InvokeMenuItem(MenuOrderItem(externalMenu, AnnotationOrder.Front));
			await RegionWaitAsync(() => _doc != previousDocument && !_pageEditInFlight && _s.HasUnsavedChanges, "native move through context menu");
			RegionCheck(ExternalOrderFromList()?.Selected.Single() == expectedSlot, "the table follows the object to its new native slot");
			var nextMenu = BuildExternalAnnotationContextMenu(
				_doc!.LoadedExternalAnnotations!.Single(item => item.Index == expectedSlot), ExternalOrderFromList(), fromList: true);
			InvokeMenuItem(MenuOrderItem(nextMenu, AnnotationOrder.Backward));
			await RegionWaitAsync(() => !_pageEditInFlight && ExternalOrderFromList()?.Selected.Single() != expectedSlot,
				"second menu command moves the same object");
			await _undo.UndoAsync();
			RegionCheck(ExternalOrderFromList()?.Selected.Single() == expectedSlot, "undo restores the selected object at the previous slot");
			RegionCheck(originalHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(externalPath))), "native reorder is pending until explicitly saved");
			await _undo.UndoAsync();
			await _undo.RedoAsync();
			await RegionWaitAsync(() => _s.BookmarkReadOperations == 0 && _doc!.LoadedExternalAnnotations?.Count == original.Length, "ready to save native order");
			RegionCheck(await SaveCurrentPdfAsync() && !_s.HasUnsavedChanges, "Save commits external order");
			await CloseSessionAsync(_s, activateAfter: true);
			RegionCheck(await OpenPdfAsync(externalPath), "reopen native reordered PDF");
			await RegionWaitAsync(() => _doc!.LoadedExternalAnnotations?.Count == original.Length, "native order after reopen");
			var reopened = _doc!.LoadedExternalAnnotations!;
			var top = reopened.Last(item => !item.IsReply);
			RegionCheck(SameMarkup(top with { Index = editableMark.Index }, editableMark) &&
				reopened.Count(item => item.IsLocked) == locked && AnnotsHere.Count == sharedIds.Count &&
				sharedIds.SetEquals(AnnotsHere.Select(mark => mark.Id)), "native top, flags and shared lines round trip");
			// Let window shutdown drain the final tab without starting a new home-page refresh.
			var fixtureSession = _s;
			int externalCount = reopened.Count;
			int movedIndex = top.Index;
			string success = JsonSerializer.Serialize(new
			{
				Passed = true, FixtureClosed = true, WindowClosed = true, OwnedMenuCommands = 4, ShortcutsRegistered = 4, OwnedVisualHitTest = true,
				OwnedGroups = true, NoteDialog = true, NativeGroups = true, NativeMenu = true, NativeSelectionRetained = true,
				UndoRedo = true, SaveAndReopen = true,
				TotalCount = externalCount + sharedIds.Count, SharedLines = sharedIds.Count,
				ExternalCount = externalCount, ExternalLocked = locked, ExternalUnlocked = externalCount - locked,
				ExternalGroupMembers = groupMembers, MovedOriginalIndex = editableMark.Index, MovedSavedIndex = movedIndex
			});
			Closed += (_, _) =>
			{
				if (_shutdownComplete && _book.Count == 0 && fixtureSession.Doc == null)
					File.WriteAllText(proof, success);
			};
			await RequestWindowCloseAsync().WaitAsync(TimeSpan.FromSeconds(30));
			RegionCheck(_shutdownComplete, "order test completed an orderly window shutdown");
		}
		catch (Exception error)
		{
			File.WriteAllText(proof, JsonSerializer.Serialize(new { Passed = false, Error = error.ToString() }));
			Environment.Exit(1);
		}

		// Reload allocates a new vertex list. Record equality alone compares the list by reference.
		static bool SameMarkup(ExternalPdfAnnotation current, ExternalPdfAnnotation snapshot) =>
			current with { PolylineVertices = snapshot.PolylineVertices } == snapshot &&
			(current.PolylineVertices ?? []).SequenceEqual(snapshot.PolylineVertices ?? []);

		void VerifyOwned(string order) =>
			RegionCheck(string.Concat(AnnotsHere.Select(item => item.Note)) == order, "owned stack is " + order);

		async Task InvokeOwnedAsync(AnnotationOrder command)
		{
			var item = MenuOrderItem(BuildAnnotationContextMenu(fromList: false), command);
			RegionCheck(item.KeyboardAcceleratorTextOverride == AnnotationOrderCommands.Single(item => item.Command == command).Shortcut,
				"matching keyboard text for " + command);
			InvokeMenuItem(item);
			await Task.Yield();
		}

		ExternalOrderTarget Target(ExternalPdfAnnotation item)
		{
			var document = _doc!;
			return new(_s, document, document.ContentVersion, item.Page,
				document.LoadedExternalAnnotations!.Where(candidate => candidate.Page == item.Page).ToArray(), [item.Index]);
		}
	}

	private static MenuFlyoutItem MenuOrderItem(MenuFlyout menu, AnnotationOrder command)
	{
		var subMenu = menu.Items.OfType<MenuFlyoutSubItem>().Single(item => AutomationProperties.GetAutomationId(item) == "AnnotationOrder");
		return subMenu.Items.OfType<MenuFlyoutItem>().Single(item => AutomationProperties.GetAutomationId(item) == "AnnotationOrder" + command);
	}

	private static void InvokeMenuItem(MenuFlyoutItem item)
	{
		RegionCheck(item.IsEnabled, "enabled menu command " + item.Text);
		var peer = new MenuFlyoutItemAutomationPeer(item);
		((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
	}

	private static AnnotSpec Box(string note, uint color) => new()
	{
		Type = "rect", Note = note, Color = color, FillColor = color, FillOpacity = 1,
		Pts = [new(50, 50), new(150, 150)]
	};
}
#endif
