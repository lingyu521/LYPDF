using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PdfViewer.WinUI.Sessions;
using PdfViewer.Annotations;
using Windows.Foundation;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunLinksProbeAsync(string directory)
	{
		if (Environment.GetEnvironmentVariable("LYPDF_TEXT_LINKS_PROBE") == "1")
		{
			await RunTextLinksProbeAsync(directory);
			return;
		}
		string resultPath = Path.Combine(directory, "pdf-links.json");
		try
		{
			TabSession session = _s;
			var sourcePath = session.FilePath!;
			string originalHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(sourcePath)));
			string? historySample = Environment.GetEnvironmentVariable("LYPDF_HISTORY_SAMPLE");
			void VerifyHistory(bool firstOn)
			{
				var first = session.AnnotsByPage[0].Single();
				var second = session.AnnotsByPage[1].Single();
				RegionCheck(first.Id == "item" && second.Id == (historySample == "distinct" ? "other" : "item")
					&& first.Pts[0].X == 12 && second.Pts[0].X == 27 &&
					first.IsFillHighlight == firstOn && second.IsFillHighlight, "page-local history values");
			}
			if (historySample != null)
			{
				VerifyHistory(true);
				int layer;
				using (await PdfiumGate.EnterAsync())
					layer = PdfLayers.Read(_doc).Single(l => l.Name == "First").Index;
				await DeleteLayerContentAsync(session, _doc, _doc.ContentVersion, [layer], default);
				RegionCheck(session.AnnotsByPage[0].Count == 0 && session.AnnotsByPage[1].Single().Pts[0].X == 27,
					"layer deletion leaves same-named markup on the other page");
				await session.Undo.UndoAsync();
				VerifyHistory(true);
				SelectAnnot(session.AnnotsByPage[0].Single());
				PropFillHighlight.IsChecked = false;
				VerifyHistory(false);
				SelectAnnot(null);
			}
			var initial = await ReadPageAsync(0);
			RegionCheck(initial.Length == 3, "existing links include URI, named destination and custom action");
			RegionCheck(initial[0].Target.Address == "https://example.org/original" &&
				initial[0].Contains(new PdfPoint(35, 62)) && !initial[0].Contains(new PdfPoint(35, 88)),
				"quadpoints and cropped page hit test");
			RegionCheck(initial[1].Target is { Kind: PdfLinkKind.Page, Page: 1, Destination.View: BookmarkView.FitH },
				"named destination and exact page view");
			RegionCheck(!PdfLinks.TryUri("file:///C:/anything", out _) && !PdfLinks.TryUri("javascript:0", out _) &&
				PdfLinks.TryUri("mailto:sample@example.org", out _), "external scheme validation");

			// The same route used after a reader click resolves and navigates the existing destination.
			var click = new LinkClick(_doc, 0, _doc.ContentVersion, 0, default, new PdfPoint(40, 142));
			await FollowReadingLinkAsync(click);
			RegionCheck(_page == 1, "existing link navigates to the named destination");
			GoToPage(0);

			Task create = RunLinkWorkflowAsync(create: true);
			await RegionWaitAsync(() => _bookmarkPick != null, "new link activated region picking");
			RootGrid.UpdateLayout();
			var transform = SelectionLayer.TransformToVisual(ContentHost);
			Point FromPage(double x, double y) => transform.TransformPoint(new Point(ViewportZoomMath.PtToDip(x), ViewportZoomMath.PtToDip(y)));
			RegionCheck(BeginBookmarkPick(FromPage(145, 75)) && MoveBookmarkPick(FromPage(193, 97), finish: true), "pick link area on rotated page");
			ContentDialog editor = await AwaitDialogAsync("PdfLinkTargetPage");
			FindLinkControl<TextBox>(editor, "PdfLinkTargetPage").Text = "99";
			InvokeRegionButton(FindLinkControl<Button>(editor, "PrimaryButton"));
			await Task.Delay(100);
			RegionCheck(!create.IsCompleted && editor.IsLoaded, "invalid destination keeps the editor open");
			FindLinkControl<TextBox>(editor, "PdfLinkTargetPage").Text = "2";
			InvokeRegionButton(FindLinkControl<Button>(editor, "PrimaryButton"));
			await create.WaitAsync(TimeSpan.FromSeconds(20));
			var withNew = await ReadPageAsync(0);
			RegionCheck(withNew.Length == 4 && withNew[^1].Target is { Kind: PdfLinkKind.Page, Page: 1, Destination.View: BookmarkView.Fit } &&
				Math.Abs(withNew[^1].Area.X - 145) < .2 && Math.Abs(withNew[^1].Area.Y - 75) < .2 &&
				Math.Abs(withNew[^1].Area.Width - 48) < .2 && Math.Abs(withNew[^1].Area.Height - 22) < .2,
				"new Link annotation resolves and writes rectangle in cropped rotated coordinates");

			if (historySample != null)
			{
				VerifyHistory(false);
				var first = session.AnnotsByPage[0].Single();
				await session.Undo.UndoAsync();
				VerifyHistory(false);
				await session.Undo.UndoAsync();
				VerifyHistory(true);
				await session.Undo.RedoAsync();
				await session.Undo.RedoAsync();
				VerifyHistory(false);
				RegionCheck(ReferenceEquals(first, session.AnnotsByPage[0].Single()), "restored original object reference");
			}

			using (await PdfiumGate.EnterAsync())
			{
				File.WriteAllBytes(Path.Combine(directory, "new-internal-link.pdf"), SnapshotBytes(session.Doc!)!);
			}

			Task edit = RunLinkWorkflowAsync(create: false);
			var manager = await AwaitManagerAsync(5);
			manager.List.SelectedIndex = 3;
			InvokeRegionButton(FindLinkControl<Button>(manager.Dialog, "PdfLinkEdit"));
			editor = await AwaitDialogAsync("PdfLinkTargetUri");
			TypographyVisuals(editor).OfType<ComboBox>().Single().SelectedIndex = 1;
			FindLinkControl<TextBox>(editor, "PdfLinkTargetUri").Text = "https://example.org/updated?q=1";
			InvokeRegionButton(FindLinkControl<Button>(editor, "PrimaryButton"));
			manager = await AwaitManagerAsync(5);
			InvokeRegionButton(FindLinkControl<Button>(manager.Dialog, "CloseButton"));
			await edit.WaitAsync(TimeSpan.FromSeconds(20));
			RegionCheck((await ReadPageAsync(0))[^1].Target.Address == "https://example.org/updated?q=1", "edit destination in manager");

			Task redraw = RunLinkWorkflowAsync(create: false);
			manager = await AwaitManagerAsync(5);
			manager.List.SelectedIndex = 3;
			InvokeRegionButton(FindLinkControl<Button>(manager.Dialog, "PdfLinkRedraw"));
			await RegionWaitAsync(() => _bookmarkPick != null, "link manager enables area editing");
			RootGrid.UpdateLayout();
			transform = SelectionLayer.TransformToVisual(ContentHost);
			RegionCheck(BeginBookmarkPick(FromPage(156, 88)) && MoveBookmarkPick(FromPage(208, 112), finish: true), "redraw existing link area");
			manager = await AwaitManagerAsync(5);
			InvokeRegionButton(FindLinkControl<Button>(manager.Dialog, "CloseButton"));
			await redraw.WaitAsync(TimeSpan.FromSeconds(20));
			var redrawn = (await ReadPageAsync(0))[^1];
			RegionCheck(Math.Abs(redrawn.Area.X - 156) < .2 && Math.Abs(redrawn.Area.Y - 88) < .2 &&
				redrawn.Target.Address == "https://example.org/updated?q=1", "redrawing preserves URL action");

			Task delete = RunLinkWorkflowAsync(create: false);
			manager = await AwaitManagerAsync(5);
			var filter = FindLinkControl<CheckBox>(manager.Dialog, "PdfLinkCurrentOnly");
			filter.IsChecked = true;
			RegionCheck(manager.List.Items.Count == 4, "current-page filter excludes a link from page 2");
			manager.List.SelectedIndex = 0;
			InvokeRegionButton(FindLinkControl<Button>(manager.Dialog, "PdfLinkDelete"));
			manager = await AwaitManagerAsync(3);
			InvokeRegionButton(FindLinkControl<Button>(manager.Dialog, "CloseButton"));
			await delete.WaitAsync(TimeSpan.FromSeconds(20));
			var remaining = await ReadPageAsync(0);
			RegionCheck(remaining.Length == 3 && remaining.All(link => link.Target.Address != "https://example.org/original"),
				"selected external Link is deleted, other links exist");
			RegionCheck(remaining[0].Target is { Kind: PdfLinkKind.Page, Destination.View: BookmarkView.FitH } &&
				remaining[1].Target.Kind == PdfLinkKind.Other, "named and unsupported actions are retained");
			await session.Undo.UndoAsync();
			RegionCheck((await ReadPageAsync(0)).Any(link => link.Target.Address == "https://example.org/original"), "Undo restores the deleted link");
			await session.Undo.RedoAsync();
			RegionCheck((await ReadPageAsync(0)).Length == 3, "Redo removes the same link again");

			var custom = (await ReadPageAsync(0)).Single(link => link.Target.Kind == PdfLinkKind.Other);
			PdfDocument beforeContextDelete = _doc;
			var context = CreateLinkContextMenu(session, _doc, _doc.ContentVersion, custom);
			var contextItems = context.Items.OfType<MenuFlyoutItem>().ToArray();
			RegionCheck(!contextItems[0].IsEnabled && contextItems[1].IsEnabled, "unsupported action can be deleted without being run");
			var contextDelete = new Microsoft.UI.Xaml.Automation.Peers.MenuFlyoutItemAutomationPeer(contextItems[1]);
			((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)contextDelete.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
			await RegionWaitAsync(() => !ReferenceEquals(_doc, beforeContextDelete) && !_pageEditInFlight && session.Undo.IsDirty, "context delete completes");
			RegionCheck((await ReadPageAsync(0)).Length == 2, "context delete removes the selected native link");
			await session.Undo.UndoAsync();
			RegionCheck((await ReadPageAsync(0)).Length == 3, "context delete is undoable");

			RegionCheck(originalHash == Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(sourcePath))), "pending operations have not written original bytes");
			RegionCheck(session.HasUnsavedAnnotations && await SaveCurrentPdfAsync() && !session.HasUnsavedAnnotations,
				"regular Save writes link changes and clears the dirty state");
			using (await PdfiumGate.EnterAsync())
			{
				using var reopened = new PdfDocument(sourcePath);
				if (historySample != null)
				{
					var marks = AnnotPdfReader.Read(reopened);
					RegionCheck(!marks[0].Single().IsFillHighlight && marks[1].Single().IsFillHighlight &&
						marks[0].Single().Pts[0].X == 12 && marks[1].Single().Pts[0].X == 27, "reopened history values");
				}
				var saved = PdfLinks.ReadPage(reopened, 0);
				RegionCheck(saved.Count == 3 && saved[^1].Target.Address == "https://example.org/updated?q=1" &&
					PdfLinks.ReadPage(reopened, 1).Single().Target.Address == "https://example.org/other-page",
					"reopen preserves the edited link and unrelated page link");
				nint page = PdfiumNative.FPDF_LoadPageMetadata(reopened.DocPtr, 0);
				try
				{
					nint square = PdfiumNative.FPDFPage_GetAnnot(page, 0);
					try
					{
						RegionCheck(PdfiumNative.FPDFPage_GetAnnotCount(page) == 4 && PdfiumNative.FPDFAnnot_GetSubtype(square) == 5,
							"unrelated Square annotation survived deletion and saving");
					}
					finally { PdfiumNative.FPDFPage_CloseAnnot(square); }
				}
				finally { PdfiumNative.FPDF_ClosePage(page); }
			}

			Task batchDelete = RunLinkWorkflowAsync(create: false);
			manager = await AwaitManagerAsync(4);
			RegionCheck(manager.List.SelectionMode == ListViewSelectionMode.Extended, "link list uses native Ctrl and Shift extended selection");
			InvokeRegionButton(FindLinkControl<Button>(manager.Dialog, "PdfLinkSelectAll"));
			RegionCheck(manager.List.SelectedItems.Count == 4 &&
				!FindLinkControl<Button>(manager.Dialog, "PdfLinkEdit").IsEnabled, "select all includes every listed link across pages");
			manager.List.SelectedItems.Remove(manager.List.Items[2]);
			RegionCheck(manager.List.SelectedItems.Count == 3, "batch deletion retains unselected link in the same page");
			InvokeRegionButton(FindLinkControl<Button>(manager.Dialog, "PdfLinkDelete"));
			manager = await AwaitManagerAsync(1);
			InvokeRegionButton(FindLinkControl<Button>(manager.Dialog, "CloseButton"));
			await batchDelete.WaitAsync(TimeSpan.FromSeconds(20));
			RegionCheck((await ReadPageAsync(0)).Single().Target.Address == "https://example.org/updated?q=1" &&
				(await ReadPageAsync(1)).Length == 0, "only the three selected native links were deleted");
			await session.Undo.UndoAsync();
			RegionCheck((await ReadPageAsync(0)).Length == 3 && (await ReadPageAsync(1)).Length == 1, "one undo restores the full batch");
			await session.Undo.RedoAsync();
			RegionCheck((await ReadPageAsync(0)).Length == 1 && (await ReadPageAsync(1)).Length == 0, "one redo removes the full batch again");
			RegionCheck(await SaveCurrentPdfAsync(), "save a batch deletion");
			using (await PdfiumGate.EnterAsync())
			{
				using var reopened = new PdfDocument(sourcePath);
				RegionCheck(PdfLinks.ReadPage(reopened, 0).Count == 1 && PdfLinks.ReadPage(reopened, 1).Count == 0,
					"reopen retains batch delete result");
				nint page = PdfiumNative.FPDF_LoadPageMetadata(reopened.DocPtr, 0);
				try { RegionCheck(PdfiumNative.FPDFPage_GetAnnotCount(page) == 2, "batch deletion retained the unrelated Square annotation"); }
				finally { PdfiumNative.FPDF_ClosePage(page); }
			}

			File.WriteAllText(resultPath, JsonSerializer.Serialize(new
			{
				Passed = true, HistorySample = historySample, CroppedRotatedArea = true, ExistingNamedDestination = true, QuadHitTest = true,
				InvalidTargetRejected = true, UriValidation = true, MenuCreate = true, ManagerEdit = true, ManagerRedraw = true,
				ManagerDelete = true, ContextDelete = true, CurrentPageFilter = true, UndoRedo = true,
				BatchDeleteAcrossPages = true, BatchUndoRedo = true, NativeExtendedSelection = true,
				PreservedUnrelatedLinksAndMarkup = true, SavedAndReopened = true
			}));
			Environment.Exit(0);

			async Task<PdfLinkAnnotation[]> ReadPageAsync(int page)
			{
				using (await PdfiumGate.EnterAsync())
				{
					return PdfLinks.ReadPage(session.Doc!, page).ToArray();
				}
			}
		}
		catch (Exception error)
		{
			File.WriteAllText(resultPath, JsonSerializer.Serialize(new { Passed = false, Error = error.ToString() }));
			Environment.Exit(1);
		}
	}

	private async Task RunTextLinksProbeAsync(string directory)
	{
		string resultPath = Path.Combine(directory, "pdf-text-links.json");
		try
		{
			string sample = _s.FilePath!;
			string before = HashFile(sample);
			var clock = System.Diagnostics.Stopwatch.StartNew();
			Task managerTask = RunLinkWorkflowAsync(create: false);
			var manager = await AwaitManagerAsync(154);
			double managerMilliseconds = clock.Elapsed.TotalMilliseconds;
			var rows = manager.List.Items.Cast<LinkRow>().ToArray();
			RegionCheck(_doc.PageCount == 154 && rows.Select(row => row.Link.Page).SequenceEqual(Enumerable.Range(0, 154)) &&
				rows.All(row => !row.Link.IsAnnotation && !row.Link.Visible && row.Link.Target.Address == "http://www.weboos.com/"),
				"one invisible text URL on each of the 154 sample pages");
			RegionCheck(!FindLinkControl<Button>(manager.Dialog, "PdfLinkEdit").IsEnabled &&
				FindLinkControl<Button>(manager.Dialog, "PdfLinkDelete").IsEnabled &&
				!FindLinkControl<Button>(manager.Dialog, "PdfLinkRedraw").IsEnabled &&
				FindLinkControl<Button>(manager.Dialog, "PdfLinkOpen").IsEnabled,
				"detected text URL can open or enter the distinct watermark removal flow");
			var filter = FindLinkControl<CheckBox>(manager.Dialog, "PdfLinkCurrentOnly");
			filter.IsChecked = true;
			RegionCheck(manager.List.Items.Count == 1, "current-page filter also applies to detected links");
			InvokeRegionButton(FindLinkControl<Button>(manager.Dialog, "CloseButton"));
			await managerTask.WaitAsync(TimeSpan.FromSeconds(20));
			var watermark = rows[0].Link;
			RegionCheck(watermark.Area.Width > 600 && await ReadLinkAtAsync(_s, _doc, 0, _doc.ContentVersion,
				new PdfPoint(watermark.Area.X + watermark.Area.Width / 2, watermark.Area.Y + watermark.Area.Height / 2)) == null,
				"invisible watermark does not intercept a click inside its bounds");
			managerTask = RunLinkWorkflowAsync(create: false);
			manager = await AwaitManagerAsync(154);
			InvokeRegionButton(FindLinkControl<Button>(manager.Dialog, "PdfLinkSelectAll"));
			RegionCheck(manager.List.SelectedItems.Count == 154 && FindLinkControl<Button>(manager.Dialog, "PdfLinkDelete").IsEnabled,
				"all 154 detected text URLs can be selected for watermark removal");
			InvokeRegionButton(FindLinkControl<Button>(manager.Dialog, "PdfLinkIgnore"));
			await RegionWaitAsync(() => manager.List.Items.Count == 0, "all 154 text results are hidden");
			InvokeRegionButton(FindLinkControl<Button>(manager.Dialog, "CloseButton"));
			await managerTask.WaitAsync(TimeSpan.FromSeconds(20));
			managerTask = RunLinkWorkflowAsync(create: false);
			manager = await AwaitManagerAsync(0);
			await RegionWaitAsync(() => FindLinkControl<CheckBox>(manager.Dialog, "PdfLinkShowIgnored").IsEnabled,
				"ignore settings are reloaded from disk");
			FindLinkControl<CheckBox>(manager.Dialog, "PdfLinkShowIgnored").IsChecked = true;
			RegionCheck(manager.List.Items.Count == 154, "show ignored brings the 154 hidden rows back into the list");
			InvokeRegionButton(FindLinkControl<Button>(manager.Dialog, "PdfLinkSelectAll"));
			RegionCheck(!FindLinkControl<Button>(manager.Dialog, "PdfLinkOpen").IsEnabled, "ignored addresses cannot be opened from the manager");
			InvokeRegionButton(FindLinkControl<Button>(manager.Dialog, "PdfLinkRestoreIgnored"));
			await RegionWaitAsync(() => !FindLinkControl<CheckBox>(manager.Dialog, "PdfLinkShowIgnored").IsEnabled &&
				manager.List.Items.Count == 154, "all 154 addresses restored");
			InvokeRegionButton(FindLinkControl<Button>(manager.Dialog, "CloseButton"));
			await managerTask.WaitAsync(TimeSpan.FromSeconds(20));
			RegionCheck(before == HashFile(sample) && !_s.HasUnsavedAnnotations && !_s.Undo.IsDirty,
				"detection did not edit the sample document");

			RegionCheck(await OpenPdfAsync(Path.Combine(directory, "text-url-fixture.pdf")), "open visible and invisible URL fixture");
			managerTask = RunLinkWorkflowAsync(create: false);
			manager = await AwaitManagerAsync(7);
			rows = manager.List.Items.Cast<LinkRow>().ToArray();
			InvokeRegionButton(FindLinkControl<Button>(manager.Dialog, "CloseButton"));
			await managerTask.WaitAsync(TimeSpan.FromSeconds(20));
			PdfLinkAnnotation FindText(string address) => rows.Single(row =>
				!row.Link.IsAnnotation && row.Link.Target.Address == "http://" + address + "/").Link;
			Task<PdfLinkAnnotation?> ClickFirstGlyph(PdfLinkAnnotation link)
			{
				var glyph = link.Quads[0];
				return ReadLinkAtAsync(_s, _doc, 0, _doc.ContentVersion,
					new PdfPoint(glyph.Average(point => point.X), glyph.Average(point => point.Y)));
			}

			RegionCheck((await ClickFirstGlyph(FindText("www.visible.example"))) is { IsAnnotation: false, Visible: true },
				"visible URL is clickable at the glyph");
			RegionCheck((await ClickFirstGlyph(FindText("www.stroke.example"))) is { IsAnnotation: false, Visible: true },
				"stroke-only text is clickable");
			RegionCheck(!FindText("www.hidden.example").Visible && !FindText("www.transparent.example").Visible,
				"invisible text mode and zero opacity produce no page hit area");
			RegionCheck((await ClickFirstGlyph(FindText("www.overlap.example"))) is
				{ IsAnnotation: true, Target.Address: "https://example.org/explicit" }, "explicit annotation takes precedence over inferred URL");
			RegionCheck(rows.Count(row => row.Link.Target.Address == "http://www.duplicate.example/") == 1 &&
				rows.Single(row => row.Link.Target.Address == "http://www.duplicate.example/").Link.IsAnnotation,
				"the same target over the same text is listed once");

			managerTask = RunLinkWorkflowAsync(create: false);
			manager = await AwaitManagerAsync(7);
			manager.List.SelectedItem = manager.List.Items.Cast<LinkRow>()
				.Single(row => row.Link.Target.Address == "http://www.visible.example/");
			InvokeRegionButton(FindLinkControl<Button>(manager.Dialog, "PdfLinkIgnore"));
			await RegionWaitAsync(() => manager.List.Items.Count == 6, "ignore one URL without hiding other entries");
			InvokeRegionButton(FindLinkControl<Button>(manager.Dialog, "CloseButton"));
			await managerTask.WaitAsync(TimeSpan.FromSeconds(20));
			RegionCheck(await ClickFirstGlyph(FindText("www.visible.example")) == null &&
				await ClickFirstGlyph(FindText("www.stroke.example")) != null, "ignored text no longer intercepts page clicks");


			File.WriteAllText(resultPath, JsonSerializer.Serialize(new
			{
				Passed = true, Pages = 154, DetectedTextUrls = 154, OriginalAnnotationCount = 0,
				ManagerMilliseconds = managerMilliseconds, SourceCopyHash = before, Unmodified = true,
				InvisibleTextHasNoClickTarget = true, VisibleAndStrokeTextClickable = true,
				ExplicitLinkPrecedence = true, DuplicateTargetMerged = true, CurrentPageFilter = true,
				IgnoreAllAndRestore = true, IgnorePersistsAcrossManagerReopen = true, IgnoresOnlySelectedTextHits = true
			}));
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			File.WriteAllText(resultPath, JsonSerializer.Serialize(new { Passed = false, Error = error.ToString() }));
			Environment.Exit(1);
		}

		static string HashFile(string path)
		{
			using var input = File.OpenRead(path);
			return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input));
		}
	}

	private async Task<ContentDialog> AwaitDialogAsync(string elementName)
	{
		ContentDialog? result = null;
		await RegionWaitAsync(() =>
		{
			result = OpenLinkDialogs().FirstOrDefault(dialog =>
				TypographyVisuals(dialog).OfType<FrameworkElement>().Any(item => item.Name == elementName));
			return result != null;
		}, "link dialog with " + elementName);
		return result!;
	}

	private async Task<(ContentDialog Dialog, ListView List)> AwaitManagerAsync(int count)
	{
		ContentDialog? result = null;
		ListView? list = null;
		await RegionWaitAsync(() =>
		{
			result = OpenLinkDialogs().FirstOrDefault(dialog => TypographyVisuals(dialog).OfType<ListView>()
				.Any(view => view.Name == "PdfLinkList" && view.Items.Count == count));
			if (result != null)
			{
				list = FindLinkControl<ListView>(result, "PdfLinkList");
			}
			return list != null;
		}, $"link manager lists {count} items");
		return (result!, list!);
	}

	private static T FindLinkControl<T>(DependencyObject dialog, string name) where T : FrameworkElement =>
		TypographyVisuals(dialog).OfType<T>().Single(control => control.Name == name);

	private System.Collections.Generic.IEnumerable<ContentDialog> OpenLinkDialogs() =>
		VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot).Where(popup => popup.IsOpen)
			.SelectMany(popup => TypographyVisuals(popup.Child)).OfType<ContentDialog>().Where(dialog => dialog.IsLoaded);
}
