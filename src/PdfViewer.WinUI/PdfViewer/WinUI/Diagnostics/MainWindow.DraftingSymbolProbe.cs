using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PdfViewer.Annotations;
using PdfViewer.WinUI.Dialogs;
using WinRT.Interop;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private Action<TextBox>? _prepareDraftInputForProbe;

	private async Task RunDraftWeTypeProbeAsync(string directory)
	{
		string resultPath = Path.Combine(directory,"wetype-live-result.json");
		string statePath = Path.Combine(directory,"wetype-live-state.json");
		bool usedSta = false;
		try
		{
			string file = _doc.FilePath;
			RegionCheck(Path.GetFullPath(file).Equals(Path.GetFullPath(Path.Combine(directory,"wetype-fixture.pdf")),
				StringComparison.OrdinalIgnoreCase), "draft IME probe requires its private copy");
			var kind = Environment.GetEnvironmentVariable("LYPDF_WETYPE_DRAFT_KIND") ?? "Level";
			var tool = DraftingSymbols.ToolbarTools.Single(t => t.Kind.ToString() == kind);
			SetContinuousReading(false);
			GoToFitPage(0);
			await WaitForTextProbeLayoutAsync();
			SetAnnotTool(tool.Key);
			PickDraft(tool,new(100,160));
			if (tool.Variable) PickDraft(tool,new(260,90));
			var member = GetSelectedAnnotationSet().First();
			var id = member.GroupId;
			string blurCase = Environment.GetEnvironmentVariable("LYPDF_WETYPE_BLUR_CASE") ?? "None";
			bool blur = blurCase is "AfterSpace" or "CancelComposition";
			string? request = blur ? $"wetype-blur-{Guid.NewGuid():N}.request" : null;
			string seed = blur ? "原文" : "";
			string expected = blurCase == "CancelComposition" ? seed : seed + "你好";
			if (blur)
			{
				var initial = DraftSelection(GetSelectedAnnotationSet(),out var original)!;
				initial.Values[0] = seed;
				RegionCheck(ChangeDraft(original,initial),"seed the full label and its vector appearance");
			}
			else GetSelectedAnnotationSet().Single(a => a.Draft?.Field == 0).Text = "";
			_prepareDraftInputForProbe = field => { field.Select(field.Text.Length,0); _prepareDraftInputForProbe = null; };
			nint owner = WindowNative.GetWindowHandle(this);
			uint uiThread = GetTestImeWindowProcess(owner, out _);
			if (GetForegroundWindow() != owner) BringToFront();
			await RegionWaitAsync(() => GetForegroundWindow() == owner,"live test owns foreground before opening dialog");
			// Diagnostic only, on the temporary test window's UI thread. Never set the desktop default.
			int profile = WeTypeInputProfile.CarryToCurrentThread(new(0x0804,new("607FDF85-FCC8-4DBD-A365-41296F980C9C"),0));
			var editing = EditDraftAsync(member);
			ContentDialog? dialog = null;
			await RegionWaitAsync(() =>
			{
				dialog = VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot)
					.SelectMany(p => TypographyVisuals(p.Child)).OfType<ContentDialog>()
					.FirstOrDefault(d => TypographyVisuals(d).OfType<TextBox>().Any(b => b.Header != null));
				return dialog != null;
			},"draft field dialog");
			var box = TypographyVisuals(dialog!).OfType<TextBox>().First(b => b.Header != null);
			if (_draftFieldInput == null) box.Focus(FocusState.Programmatic);
			File.WriteAllText(Path.Combine(directory,"wetype-live-ready.json"), JsonSerializer.Serialize(new {
				Pid = Environment.ProcessId, OwnerHwnd = owner.ToInt64(), UiThreadId = uiThread, RequestedEditor = "sta",
				Kind = kind, ProfileResult = profile, ActiveWeType = WeTypeInputProfile.IsActive(),
				Seeded = blur, BlurCase = blurCase, FinishRequest = request
			}));
			long deadline = Environment.TickCount64 + 45000;
			string? priorState = null;
			while ((!usedSta || _draftFieldInput != null) && Environment.TickCount64 < deadline)
			{
				var sta = _draftFieldInput;
				nint popup = sta?.WindowHwnd ?? 0, edit = sta?.EditorHwnd ?? 0;
				uint thread = GetTestImeWindowProcess(edit, out uint editPid);
				uint popupThread = GetTestImeWindowProcess(popup, out uint popupPid);
				nint popupOwner = popup == 0 ? 0 : GetProbeImeOwner(popup, 4);
				bool detached = popup != 0 && edit != 0 && thread != 0 && popupThread == thread && thread != uiThread &&
					editPid == Environment.ProcessId && popupPid == editPid && popupOwner == 0 && GetProbeImeRoot(edit, 2) == popup;
				bool foreground = detached && GetForegroundWindow() == popup;
				bool focused = foreground && ProbeThreadFocus(thread) == edit;
				usedSta |= focused && sta?.ActiveWeType == true;
				if (request != null && File.Exists(Path.Combine(directory,request)))
				{
					RegionCheck(focused && sta?.ActiveWeType == true,"verified test field before Apply");
					break;
				}
				string state = JsonSerializer.Serialize(new { ActiveWeType = sta?.ActiveWeType == true, Foreground = foreground,
					EditorFocused = focused, Native = detached, Sta = detached, DetachedTopLevel = detached,
					PopupOwnerHwnd = popupOwner.ToInt64(), PopupHwnd = popup.ToInt64(), EditorHwnd = edit.ToInt64(),
					EditorThreadId = thread, UiThreadId = uiThread, Composing = sta?.Composing, OwnerForeground = GetForegroundWindow() == owner,
					BoxFocused = ReferenceEquals(Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(dialog.XamlRoot),box),
					OwnerWeType = WeTypeInputProfile.IsActive(), DraftText = sta?.ReadSnapshot().Text ?? box.Text });
				if (state != priorState)
				{
					File.WriteAllText(statePath + ".tmp", state);
					File.Move(statePath + ".tmp", statePath, true);
					priorState = state;
				}
				await Task.Delay(60);
			}
			RegionCheck(usedSta && (blur ? _draftFieldInput != null : _draftFieldInput == null && box.Text == expected),
				"real WeType selection returned to draft field");
			long finishTick = Environment.TickCount64;
			InvokeRegionButton(TypographyVisuals(dialog!).OfType<Button>().Single(b => b.Name == "PrimaryButton"));
			await editing;
			RegionCheck(AnnotsHere.Any(a => a.GroupId == id && a.Text == expected), "commit draft label");
			await RegionWaitAsync(() => _s.BookmarkReadOperations == 0,"finish reads");
			RegionCheck(await SaveCurrentPdfAsync() && await OpenPdfAsync(file,forceReload:true),"save draft and reopen");
			var saved = DraftSelection(AnnotsHere.Where(a => a.GroupId == id),out _);
			RegionCheck(saved?.Values[0] == expected,"reopen confirmed word");
			File.WriteAllText(resultPath,JsonSerializer.Serialize(new { Passed=true, UsedSta=usedSta, AnnotationCommitted=true,
				SavedAndReopened=true, Kind=kind, Text=saved!.Values[0], Seeded=blur, BlurCase=blurCase,
				FinishedFromUi=blur, FinishTick=finishTick }));
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			File.WriteAllText(resultPath, JsonSerializer.Serialize(new { Passed=false, UsedSta=usedSta, AnnotationCommitted=false,
				SavedAndReopened=false, Error=error.ToString() }));
			Environment.Exit(1);
		}
	}

	private async Task VerifySymbolColorsAsync(string directory, string original, Func<UIElement, string, Task> capture)
	{
		string file = Path.Combine(directory, "colors.pdf");
		File.Copy(original, file);
		RegionCheck(await OpenPdfAsync(file), "open disposable symbol color sheet");
		await WaitForTextProbeLayoutAsync();
		var initial = AnnotsHere.ToDictionary(a => a.Id, a => (a.Color, a.FillColor, a.Thickness, a.FillOpacity));
		var groups = AnnotsHere.GroupBy(a => a.Draft!.Kind).ToDictionary(g => g.Key, g => g.OrderBy(a => a.Draft!.Index).ToArray());
		static void Choose(ComboBox box, uint color) => box.SelectedItem =
			box.Items.OfType<ComboBoxItem>().First(item => item.Tag is uint tag && tag == color);
		static bool Shows(ComboBox box, uint color) => box.SelectedItem is ComboBoxItem { Tag: uint tag } && tag == color;
		const uint blue = 0xff1269a5, standardInk = 0xffff007f;
		uint accent = 0xff000000u | AciPalette.GetRgb(160);
		uint label = 0xff000000u | AciPalette.GetRgb(14);
		bool Matches(AnnotSpec item, uint ink, uint text)
		{
			var old = initial[item.Id];
			return item.Color == (item.Type == "text" ? text : ink) &&
				item.FillColor == (old.FillColor == 0 ? 0 : ink) && item.Thickness == old.Thickness && item.FillOpacity == old.FillOpacity;
		}

		foreach (var (kind, parts) in groups)
		{
			SelectAnnot(null);
			SelectAnnotationAtPointer(parts[^1], false);
			ShowPointerAnnotationProperties();
			bool hasText = parts.Any(a => a.Type == "text");
			RegionCheck(PropGroupAppearance.Visibility == Visibility.Visible && PropMemberAppearance.Visibility == Visibility.Collapsed &&
				PropGroupInk.IsEnabled && Shows(PropGroupInk, standardInk) && PropGroupText.IsEnabled == hasText &&
				(!hasText || Shows(PropGroupText, DraftingSymbols.TextInk)) && !PropGeoW.IsEnabled && !PropSetDefault.IsEnabled,
				"group property availability " + kind);
			int undo = _undo.UndoCount;
			Choose(PropGroupInk, accent);
			RegionCheck(_undo.UndoCount == undo + 1 && parts.All(a => Matches(a, accent, DraftingSymbols.TextInk)),
				"whole symbol ink without touching labels " + kind);
			if (hasText)
			{
				Choose(PropGroupText, label);
				RegionCheck(_undo.UndoCount == undo + 2 && parts.All(a => Matches(a, accent, label)), "independent text " + kind);
				await _undo.UndoAsync();
			}
			await _undo.UndoAsync();
			RegionCheck(parts.All(a => Matches(a, standardInk, DraftingSymbols.TextInk)), "undo group colors " + kind);
		}
		var entrance = groups[DraftKind.BuildingEntrance];
		var access = groups[DraftKind.Accessibility];
		SelectAnnotationSet(entrance, entrance[0]);
		string width = PropGeoW.Text;
		SelectAnnotationSet(entrance, entrance[^1]);
		RegionCheck(width == PropGeoW.Text && PropGroupInk.IsEnabled, "same properties when clicking label and shape");
		RegionCheck(EnterAnnotationGroupEditing(entrance[0]) && PropGroupAppearance.Visibility == Visibility.Collapsed &&
			PropMemberAppearance.Visibility == Visibility.Visible && ExitAnnotationGroupEditing(), "member properties remain editable");
		RegionCheck(UngroupSelectedAnnotations() && GroupSelectedAnnotations() &&
			PropGroupAppearance.Visibility == Visibility.Collapsed && entrance.All(a => a.Draft == null), "manual regroup uses ordinary properties");
		SelectAnnotationSet([.. entrance, .. access]);
		RegionCheck(PropGroupAppearance.Visibility == Visibility.Collapsed, "mixed selection uses ordinary properties");
		await _undo.UndoAsync();
		await _undo.UndoAsync();
		SelectAnnotationSet(entrance);
		RegionCheck(PropGroupAppearance.Visibility == Visibility.Visible, "undo regroup restores native symbol");
		PropLock.IsChecked = true;
		await RegionWaitAsync(() => !PropGroupInk.IsEnabled && !PropGroupText.IsEnabled && !PropGroupEdit.IsEnabled,
			"locked fields disabled");
		PropLock.IsChecked = false;
		await RegionWaitAsync(() => PropGroupInk.IsEnabled, "unlock group");
		Choose(PropGroupInk, accent);
		SelectAnnotationSet(AnnotsHere);
		RegionCheck(PropGroupInk.SelectedIndex == -1 && !PropGroupEdit.IsEnabled && PropGroupText.IsEnabled, "mixed group colors");
		Choose(PropGroupInk, CustomColorSentinel);
		await RegionWaitAsync(() => _propertyColorDialog?.IsLoaded == true, "symbol RGB picker");
		var dlg = _propertyColorDialog!;
		dlg.TestEditor.SelectTrueColor(true);
		dlg.TestEditor.SetHex("#1269A5");
		InvokeRegionButton(TypographyVisuals(dlg).OfType<Button>().Single(b => b.Name == "PrimaryButton"));
		await RegionWaitAsync(() => !DialogHost.IsOpen && Shows(PropGroupInk, blue), "apply custom symbol RGB");
		RegionCheck(AnnotsHere.All(a => Matches(a, blue, DraftingSymbols.TextInk)), "all shapes, holes and line weights");
		await _undo.UndoAsync();
		RegionCheck(entrance[0].Color == accent && access[0].Color == standardInk, "restore different colors in one undo");
		await _undo.RedoAsync();
		SelectAnnotationSet(access);
		await capture(SidePanel, "color-access");
		SelectAnnotationSet(entrance, entrance[^1]);
		await capture(SidePanel, "color-entrance");
		Choose(PropGroupText, CustomColorSentinel);
		await RegionWaitAsync(() => _propertyColorDialog?.IsLoaded == true, "label RGB picker");
		_propertyColorDialog!.Hide();
		await RegionWaitAsync(() => !DialogHost.IsOpen && Shows(PropGroupText, DraftingSymbols.TextInk), "cancel label picker");
		SelectAnnotationSet(AnnotsHere);
		Choose(PropGroupText, label);
		RegionCheck(AnnotsHere.All(a => Matches(a, blue, label)), "change all labels");
		SelectAnnot(null);
		await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "finish color sheet reads");
		RegionCheck(await SaveCurrentPdfAsync() && await OpenPdfAsync(file, forceReload: true), "save and reopen group colors");
		await WaitForTextProbeLayoutAsync();
		RegionCheck(AnnotsHere.Count == initial.Count && DraftingSymbols.ReadGroups(AnnotsHere).Count == groups.Count &&
			AnnotsHere.All(a => Matches(a, blue, label)), "every symbol color persists");
		await capture(ContentHost, "color-sheet");
		var sign = DraftSelection(AnnotsHere.Where(a => a.Draft?.Kind == DraftKind.BuildingEntrance), out var signParts)!;
		RegionCheck(ChangeDraft(signParts, sign.WithScale(1.5).WithFacing(15) with { Values = ["东门"] }) &&
			signParts[0].FillColor == blue && signParts[^1].Color == label, "retain colors through resizing, rotation and rename");
		var index = DraftSelection(AnnotsHere.Where(a => a.Draft?.Kind == DraftKind.Elevations), out var indexParts)!;
		RegionCheck(!indexParts[3].HasFillContent && ChangeDraft(indexParts, index with { Values = ["A", "B", "C", "D"] }) &&
			indexParts[3].FillColor == blue && indexParts[4].Color == label, "refilled direction follows group ink");
		SelectAnnotationSet(signParts);
		int count = AnnotsHere.Count;
		PropDelete_Click(PropDelete, new RoutedEventArgs());
		RegionCheck(AnnotsHere.Count == count - signParts.Length, "delete entire symbol from properties");
		await _undo.UndoAsync();
		RegionCheck(AnnotsHere.Count == count, "undo group deletion");
	}

	private async Task VerifyTwoCornerRectanglesAsync(string directory, Func<UIElement, string, Task> capture)
	{
		string file = Path.Combine(directory, "rectangles.pdf");
		await Task.Run(() => PdfBlankDocument.WriteNew(file, 520, 300, 2));
		RegionCheck(await OpenPdfAsync(file), "open two-corner test sheet");
		SetContinuousReading(false);
		GoToFitPage(0);
		await WaitForTextProbeLayoutAsync();
		MenuSnapContent.IsChecked = _gridSnapEnabled = _orthoEnabled = false;
		const uint ink = 0xffff007f;
		static bool StockShape(AnnotSpec a) => a.Color == ink && a.HatchColor == ink && a.FillColor == 0 &&
			a.FillStyle == FillStyles.Hatch && a.FillLineWidth == HatchPatternOps.StandardWidth && a.Thickness == AnnotSpec.DefaultStrokePoints;
		RegionCheck(AciPalette.FindIndex(ink) == 230 && _annotStroke == ink, "ACI 230 pen");
		AnnotTool_Click(TglAnnotRect, new RoutedEventArgs());
		AnnotPointerPressed((40, 50));
		AnnotPointerMoved((185, 210));
		AnnotPointerReleased((185, 210));
		RefreshMultiPointPreview();
		RegionCheck(AnnotsHere.Count == 0 && !_annotDragging && _polyPts.Count == 1 &&
			_multiPointPreview!.Children.OfType<Microsoft.UI.Xaml.Shapes.Rectangle>().Any() &&
			!_multiPointPreview.Children.OfType<Microsoft.UI.Xaml.Shapes.Polyline>().Any(), "release previews a box, never a diagonal");
		AnnotPointerPressed((40, 50));
		AnnotPointerPressed((40, 220));
		AnnotPointerPressed((185, 50));
		AnnotMultiPointFinish();
		RegionCheck(_polyPts.Count == 1 && AnnotsHere.Count == 0 && TryUndoAnnotationDraft() && _polyPts.Count == 0,
			"invalid second corners preserve the start for undo");
		AnnotPointerPressed((60, 100));
		AnnotPointerMoved((145, 180));
		FinishDrawingAndSelect();
		RegionCheck(_annotTool == null && !_multiPointPreviewPending && _multiPointPreview == null && AnnotsHere.Count == 0, "cancel rectangle");
		SetAnnotTool("rect");
		AnnotPointerPressed((60, 90));
		SetAnnotTool("ellipse");
		RegionCheck(_polyPts.Count == 0, "switch tools clears rectangle draft");
		AnnotPointerPressed((50, 80));
		AnnotPointerReleased((140, 110));
		RegionCheck(AnnotsHere is [{ Type: "ellipse" }], "ellipse still uses a drag");
		await _undo.UndoAsync();
		SetAnnotTool("rect");
		AnnotPointerPressed((60, 90));
		GoToFitPage(1);
		RegionCheck(_annotTool == null && _polyPts.Count == 0, "page change discards first corner");
		GoToFitPage(0);
		foreach (double zoom in new[] { .15, 1, 4.5, 16 })
		{
			_zoom = zoom;
			ApplyGeometry();
			SetAnnotTool("rect");
			AnnotPointerPressed((250, 150));
			AnnotPointerReleased((250, 150));
			AnnotPointerPressed((100, 150 - 1 / DrawingPixelsPerPoint));
			RegionCheck(AnnotsHere.Count == 0 && _polyPts.Count == 1, "ignore jitter at " + zoom);
			AnnotPointerMoved((210, 131));
			AnnotPointerPressed((100, 55));
			RegionCheck(AnnotsHere is [{ Type: "rect" } rect] && _selSpec == rect && StockShape(rect) &&
				rect.Pts.SequenceEqual(new PdfPoint[] { new(250, 150), new(100, 55) }) && !_multiPointPreviewPending,
				"reverse corners use the last click at " + zoom);
			await _undo.UndoAsync();
		}
		GoToFitPage(0);
		_contentSnap = new ContentSnapIndex([new ContentSnapIndex.Segment(new(45, 65), new(220, 65))]);
		_contentSnapKey = (_doc, _page, _doc!.ContentVersion);
		MenuSnapContent.IsChecked = true;
		SetAnnotTool("rect");
		AnnotPointerPressed((45.1, 65.1));
		AnnotPointerReleased((45.1, 65.1));
		AnnotPointerPressed((220, 65 + 5 / DrawingPixelsPerPoint));
		RegionCheck(AnnotsHere is [{ Type: "rect" } narrow] && narrow.Pts[1].Y > narrow.Pts[0].Y,
			"snapping must not collapse the rectangle");
		await _undo.UndoAsync();
		MenuSnapContent.IsChecked = false;
		SetAnnotTool("rect");
		AnnotPointerPressed((40, 60));
		AnnotPointerReleased((40, 60));
		AnnotPointerMoved((160, 190));
		RefreshMultiPointPreview();
		AnnotPointerPressed((215, 230));
		RegionCheck(_annotTool == null && AnnotsHere is [{ Type: "rect" }] && StockShape(AnnotsHere[0]), "rectangle stock hatch");
		Scroller.Focus(FocusState.Programmatic);
		RegionCheck(TryHandleAnnotationDrawingEnter() && _annotTool == "rect", "repeat rectangle with Enter");
		FinishDrawingAndSelect();
		SetAnnotTool("polygon");
		foreach (var p in new[] { (280d,60d), (465d,60d), (465d,230d), (280d,230d) }) AnnotPointerPressed(p);
		AnnotMultiPointFinish();
		RegionCheck(AnnotsHere.Count == 2 && AnnotsHere[1].Type == "polygon" && AnnotsHere.All(StockShape), "matching polygon and rectangle");
		await _undo.UndoAsync();
		await _undo.RedoAsync();
		SelectAnnot(null);
		foreach (var shape in AnnotsHere) shape.Author = "LYPDF";
		await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "finish rectangle sheet reads");
		RegionCheck(await SaveCurrentPdfAsync() && await OpenPdfAsync(file, forceReload: true), "reopen rectangle and polygon");
		GoToFitPage(0);
		await WaitForTextProbeLayoutAsync();
		RegionCheck(AnnotsHere is [{ Type: "rect", Pts.Count: 2 }, { Type: "polygon", Pts.Count: 4 }] &&
			AnnotsHere.All(StockShape), "both stock hatches and editable corners persist");
		await capture(ContentHost, "rectangle-and-polygon");
	}

	private async Task RunDraftingSymbolProbeAsync(string directory)
	{
		var file = Path.Combine(directory,"symbols.pdf");
		var proof = Path.Combine(directory,"symbols.json");
		var log = new List<string>();
		int stretched = 0;
		try
		{
			const double mm = DraftingSymbols.Mm;
			await VerifyTwoCornerRectanglesAsync(directory, Capture);
			await Task.Run(() => PdfBlankDocument.WriteNew(file, 270*mm, 146*mm, 1));
			RegionCheck(await OpenPdfAsync(file), "open isolated drawing sheet");
			SetContinuousReading(false);
			GoToFitPage(0);
			await WaitForTextProbeLayoutAsync();
			RegionCheck(_draftButtons.Count == 28 && _draftButtons.All(b => !Equals(b.Tag,"draft.MultilineLevel") && b.Content is Microsoft.UI.Xaml.Controls.Canvas),
				"28 symbol buttons including doors, grid bubble and accessibility");
			RegionCheck(_draftButtons.All(b => ((Canvas)b.Content).Children.OfType<Microsoft.UI.Xaml.Shapes.Path>()
				.Any(p => p.Stroke is SolidColorBrush brush && brush.Color == ToColor(0xffa94d45u))),
				"drafting icons retain the original accent independently of new symbol color");
			await Capture(_toolbarFrames["Drafting"].Content,"icons");
			var breakButton = _draftButtons.Single(b => Equals(b.Tag, "draft.Break"));
			RegionCheck(CurrentPageMeasurementScale == null, "blank page has no scale");
			AnnotTool_Click(breakButton,new RoutedEventArgs());
			RegionCheck(_annotTool == "draft.Break" && !DialogHost.IsOpen, "no calibration required");
			AnnotPointerPressed((30*mm,12*mm));
			AnnotPointerPressed((30*mm,64*mm));
			RegionCheck(DraftSelection(GetSelectedAnnotationSet(),out _) is { Scale: 1 } &&
				CurrentPageMeasurementScale == null, "draw at 100% without setting a scale");
			await _undo.UndoAsync();
			RegionCheck(CurrentPageMeasurementScale == null && AnnotsHere.Count == 0, "undo placement on a blank page");
			AnnotTool_Click(breakButton,new RoutedEventArgs());
			AnnotPointerPressed((30*mm,12*mm));
			AnnotPointerMoved((45*mm,32*mm));
			RegionCheck(TryUndoAnnotationDraft() && _draftStart == null && _annotTool == "draft.Break", "undo first point");
			AnnotPointerPressed((30*mm,12*mm));
			FinishDrawingAndSelect();
			RegionCheck(_annotTool == null && _draftStart == null && AnnotsHere.Count == 0 &&
				StampGhostLayer.Children.Count == 0,"cancel without residual graphics");
			foreach (double denominator in new[] { 50d, 100d, 200d, 500d })
			{
				ApplyPageMeasurementScale(MeasurementScale.FromRatio(denominator));
				foreach (var t in DraftingSymbols.Tools)
				{
					var scaled = DraftAt(t,new(50*mm,50*mm));
					var check = DraftingSymbols.Build(scaled, MeasureDraftText);
					RegionCheck(DraftingSymbols.Read(check) is { Scale: 1 } && scaled.EnlargedLevel == t.IsLevel,
						$"fixed 100% for {t.Kind} at 1:{denominator}");
				}
				await _undo.UndoAsync();
			}
			RegionCheck(CurrentPageMeasurementScale == null && AnnotsHere.Count == 0, "undo all calibrations");
			var positions = new (double X, double Y)[] {
				(14,21),(43,21),(72,21),(100,21),(137,21),(154,21),(171,21),(101,75),
				(13,43),(85,43),(83,66),(25,73),(78,85),(229,94),(254,94+16.0/3),(254,135),(229,129),(137,81),(161,81),
				(193,15),(216,18),(244,14),(12,102),(16,137),(82,136),(155,116),(155,137),
				(136,40),(136,57) };
			foreach (var tool in DraftingSymbols.Tools)
			{
				var (x,y) = positions[log.Count];
				var start = new PdfPoint(x*mm,y*mm);
				var end = start.Offset(tool.X*mm,tool.Y*mm);
				if (tool.Kind == DraftKind.MultilineLevel)
				{
					// Exercise old group 23 through the same layout and file pipeline, without a toolbar button.
					PickDraft(tool,start);
					log.Add(tool.Kind.ToString());
					continue;
				}
				var button = _draftButtons.Single(b => Equals(b.Tag,tool.Key));
				int undo = _undo.UndoCount, count = AnnotsHere.Count;
				AnnotTool_Click(button,new RoutedEventArgs());
				RegionCheck(button.IsChecked == true && _annotTool == tool.Key, "activate " + tool.Kind);
				AnnotPointerMoved((start.X,start.Y));
				RegionCheck(StampGhostLayer.Children.Count > 0, "preview " + tool.Kind);
				AnnotPointerPressed((start.X,start.Y));
				if (tool.Variable)
				{
					RegionCheck(AnnotsHere.Count == count && _draftStart != null, "wait for end " + tool.Kind);
					AnnotPointerMoved((end.X,end.Y));
					AnnotPointerPressed((end.X,end.Y));
				}
				RegionCheck(_undo.UndoCount == undo+1 && _annotTool == null && PropGroupEdit.IsEnabled && PropGroupAppearance.Visibility == Visibility.Visible,
					"group undo and property panel " + tool.Kind);
				var model = DraftSelection(GetSelectedAnnotationSet(),out var parts);
				RegionCheck(model?.Tool.Kind == tool.Kind && parts.Length >= 2 && parts.Length+count == AnnotsHere.Count,
					"group selection " + tool.Kind);
				if (tool.Variable)
				{
					RegionCheck(Math.Abs(model!.Length/mm - model.Millimetres) < .001, "whole mm placement " + tool.Kind);
					var longer = model.WithLength((model.Millimetres + 7.2)*mm);
					await RegionWaitAsync(() => !AnnotationMultiSelectionDown(), "wait for released modifiers");
					RegionCheck(TryBeginGeomDrag(ToDip(model.End)) && _geomDrag == GeomDrag.Draft,"pick grip " + tool.Kind);
					UpdateGeomDrag(ToDip(longer.End));
					EndGeomDrag(ToDip(longer.End));
					RegionCheck(Math.Abs(DraftingSymbols.Read(parts)!.Length/mm-longer.Millimetres)<.001,"stretch " + tool.Kind);
					await _undo.UndoAsync();
					RegionCheck(Math.Abs(DraftingSymbols.Read(parts)!.Length-model.Length)<.1,"restore span " + tool.Kind);
					stretched++;
				}
				if (tool.IsLevel)
				{
					var text = parts.Single(a => a.Type == "text");
					RegionCheck(text.FontFamily == "Microsoft YaHei" && Math.Abs(text.FontSize-10)<.001 &&
						text.TextWrapLineScale == 1, "10 pt single-spaced YaHei " + tool.Kind);
				}
				if (tool.Kind == DraftKind.Level)
				{
					await _undo.UndoAsync();
					RegionCheck(AnnotsHere.Count == count,"undo group placement");
					await _undo.RedoAsync();
					RegionCheck(AnnotsHere.Count == count+parts.Length,"redo group placement");
				}
				log.Add(tool.Kind.ToString());
				File.WriteAllText(proof,JsonSerializer.Serialize(new { Passed = false, log, stretched }));
			}
			SelectAnnot(null);
			RegionCheck(CurrentPageMeasurementScale == null, "placing all tools leaves scale unset");
			// The example sheet is shared separately. Never use a local profile name in it.
			foreach (var part in AnnotsHere) part.Author = "LYPDF";
			await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "finish background reads");
			RegionCheck(await SaveCurrentPdfAsync() && await OpenPdfAsync(file,forceReload:true),"save and reopen");
			await WaitForTextProbeLayoutAsync();
			var groups = AnnotsHere.GroupBy(a => a.GroupId).ToArray();
			RegionCheck(groups.Length == log.Count && groups.All(g =>
				DraftSelection(g,out _) is { Scale: 1 } saved && saved.EnlargedLevel == saved.Tool.IsLevel), "reopen complete symbol groups");
			await Capture(ContentHost,"sheet");
			foreach (var kind in new[] { DraftKind.SiteEntrance, DraftKind.BuildingEntrance, DraftKind.GridAxis, DraftKind.Accessibility })
			{
				var saved = DraftSelection(groups.Single(g => g.First().Draft?.Kind == kind),out var sign)!;
				bool access = kind == DraftKind.Accessibility;
				bool grid = kind == DraftKind.GridAxis;
				var editSign = EditDraftAsync(sign[0]);
				var signDialog = await WaitForSymbolDialogAsync(access ? 1 : grid ? 3 : 2);
				var elements = TypographyVisuals(signDialog).ToList();
				var inputs = elements.OfType<NumberBox>().ToList();
				var label = elements.OfType<TextBox>().SingleOrDefault(t => t.Header != null);
				RegionCheck(access ? label == null : label is { AcceptsReturn: false } && label.Text == saved.Values[0],
					"single line symbol label " + kind);
				if (label != null) label.Text = grid ? "A-1" : "东门";
				if (saved.Tool.Entrance) inputs.First().Value = 135;
				if (grid) inputs[1].Value = 32.5;
				inputs.Last().Value = 150;
				if (grid) RegionCheck(inputs.First().Value == 27, "grid span scales from the center");
				await Capture(signDialog,kind.ToString());
				InvokeRegionButton(elements.OfType<Button>().Single(b => b.Name == "PrimaryButton"));
				await editSign;
				var updated = DraftingSymbols.Read(sign)!;
				RegionCheck(updated.Scale == 1.5 && Distance(updated.Start,saved.Start) < .001, "fixed sign anchor " + kind);
				if (access)
					RegionCheck(sign.Length == 4 && !sign[0].HasFillContent && sign.Skip(2).All(p => p.CurveSegments?.Count == 6) &&
						Math.Abs(sign[0].Thickness-1.44*mm)<.001, "transparent accessible sign and rounded paths");
				else if (grid)
					RegionCheck(sign[2].Text == "A-1" && Math.Abs(Distance(updated.Start,sign[1].Pts[0])-7.5*mm)<.001 &&
						Math.Abs(updated.Length - 27*mm)<.001 && Math.Abs(updated.FacingDegrees - 32.5)<.001, "grid rotation and span after resizing");
				else
					RegionCheck(updated.DirectionAngle == 135 && sign[1].Text == "东门" &&
						Math.Abs(sign[1].Rotation + 45)<.001 && sign[0].HasFillContent,"oriented solid entrance " + kind);
				await _undo.UndoAsync();
				RegionCheck(DraftingSymbols.Read(sign) is { Scale: 1, DirectionAngle: 0 } back &&
					back.Values.SequenceEqual(saved.Values), "undo " + kind);
			}
			foreach (var kind in new[] { DraftKind.SingleFireDoor, DraftKind.DoubleFireDoor })
			{
				var original = DraftSelection(groups.Single(g => g.First().Draft?.Kind == kind), out var door)!;
				var editDoor = EditDraftAsync(door[^1]);
				var doorDialog = await WaitForSymbolDialogAsync(3);
				var inputs = TypographyVisuals(doorDialog).OfType<NumberBox>().ToList();
				TypographyVisuals(doorDialog).OfType<TextBox>().Single(t => t.Header != null).Text = "FM乙1221";
				inputs[0].Value = 16;
				inputs[1].Value = 20;
				await Capture(doorDialog,kind.ToString());
				InvokeRegionButton(TypographyVisuals(doorDialog).OfType<Button>().Single(b => b.Name == "PrimaryButton"));
				await editDoor;
				var updated = DraftingSymbols.Read(door)!;
				RegionCheck(Math.Abs(updated.FacingDegrees - 20)<.001 && updated.Millimetres == 16 && door[^1].Text == "FM乙1221" &&
					door[1].CurveSegments?.Count == 2, "edit door width, angle and label " + kind);
				await _undo.UndoAsync();
				RegionCheck(door[^1].Text == original.Values[0],"undo door mark");
			}
			var interior = groups.Single(g => g.First().Draft?.Kind == DraftKind.Elevations);
			var directions = DraftSelection(interior,out var directionalParts)!;
			RegionCheck(interior.Count(a => a.CurveSegments?.Count == 1) == 4,"four concave corners after reopen");
			var editIndex = EditDraftAsync(directionalParts[0]);
			var indexDialog = await WaitForSymbolDialogAsync(2);
			TypographyVisuals(indexDialog).OfType<NumberBox>().First().Value = -37.5;
			await Capture(indexDialog,"InteriorRotation");
			InvokeRegionButton(TypographyVisuals(indexDialog).OfType<Button>().Single(b => b.Name == "PrimaryButton"));
			await editIndex;
			RegionCheck(DraftingSymbols.Read(directionalParts)!.FacingDegrees == -37.5 && directionalParts[4].Rotation == 0,
				"index rotates but letters stay upright");
			await _undo.UndoAsync();
			var originalTip = directionalParts[3].CurveSegments![0].Control1;
			RegionCheck(ChangeDraft(directionalParts,directions with { Scale = 1.5 }) &&
				Math.Abs(Distance(directionalParts[3].CurveSegments![0].Control1,directions.Start) /
					Distance(originalTip,directions.Start) - 1.5) < .001, "scale all corner control points");
			await _undo.UndoAsync();
			var numbered = groups.Single(g => g.First().Draft?.Kind == DraftKind.Detail);
			var title = DraftSelection(numbered,out var titleParts)!;
			double priorRatio = titleParts[3].Pts[0].X;
			RegionCheck(ChangeDraft(titleParts,title with { Values = ["2","标准层平面布置图","1:50"] }) &&
				titleParts[3].Pts[0].X > priorRatio && titleParts[2].Pts[1].X <= titleParts[3].Pts[0].X+.001,
				"number and scale follow the title width");
			await _undo.UndoAsync();
			var multi = groups.Single(g => g.First().Draft?.Kind == DraftKind.MultilineLevel);
			var rows = DraftSelection(multi,out var rowParts)!;
			RegionCheck(rows.Values.Single() == "16.250\n16.100（结）" && rowParts.Length == 3 &&
				rowParts[2].Pts[1].X < rowParts[1].Pts[1].X, "notes extend beyond the level rule");
			var editRows = EditDraftAsync(rowParts[0]);
			var rowDialog = await WaitForSymbolDialogAsync(1);
			var rowBox = TypographyVisuals(rowDialog).OfType<TextBox>().Single(b => b.Header != null);
			await Capture(rowDialog,"level-rows");
			RegionCheck(rowBox.AcceptsReturn && rowDialog.DefaultButton == ContentDialogButton.None &&
				rowBox.Text.ReplaceLineEndings("\n") == rows.Values[0], $"Enter inserts a level row ({rowBox.AcceptsReturn}, {rowDialog.DefaultButton}, {rowBox.Text.Length})");
			const string threeRows = "+106.250\n16.100（结）\n-2.350（底）";
			var priorHeight = rowParts[1].TextBoxHeight;
			rowBox.Text = threeRows.ReplaceLineEndings("\r\n");
			InvokeRegionButton(TypographyVisuals(rowDialog).OfType<Button>().Single(b => b.Name == "PrimaryButton"));
			await editRows;
			RegionCheck(rowParts[1].Text == threeRows && rowParts[1].TextBoxHeight > priorHeight &&
				Distance(DraftingSymbols.Read(rowParts)!.Start,rows.Start) < .001, "add rows with a fixed reference point");
			await _undo.UndoAsync();
			RegionCheck(rowParts[1].Text == rows.Values[0] && rowParts[1].TextBoxHeight == priorHeight, "undo added level");
			var single = groups.Single(g => g.First().Draft?.Kind == DraftKind.Level);
			var one = DraftSelection(single,out var oneParts)!;
			RegionCheck(ChangeDraft(oneParts, one with { Values = [threeRows] }) && oneParts[1].Text == threeRows,
				"add levels to an existing architectural elevation");
			await _undo.UndoAsync();
			RegionCheck(oneParts[1].Text == one.Values[0], "restore single elevation");
			foreach (var kind in new[] { DraftKind.Outdoor, DraftKind.Slab })
			{
				var level = DraftSelection(groups.Single(g => g.First().Draft?.Kind == kind),out var levelParts)!;
				var change = EditDraftAsync(levelParts[0]);
				var fieldDialog = await WaitForSymbolDialogAsync(1);
				var field = TypographyVisuals(fieldDialog).OfType<TextBox>().Single(b => b.Header != null);
				RegionCheck(field.AcceptsReturn && fieldDialog.DefaultButton == ContentDialogButton.None, "level rows " + kind);
				field.Text = threeRows.ReplaceLineEndings("\r\n");
				InvokeRegionButton(TypographyVisuals(fieldDialog).OfType<Button>().Single(b => b.Name == "PrimaryButton"));
				await change;
				RegionCheck(DraftingSymbols.Read(levelParts)!.Values[0] == threeRows, "edit three rows " + kind);
				await _undo.UndoAsync();
				RegionCheck(DraftingSymbols.Read(levelParts)!.Values[0] == level.Values[0], "undo level rows " + kind);
			}
			var hollow = groups.Single(g => g.First().Draft?.Kind == DraftKind.CenterLevel);
			var triangle = DraftSelection(hollow,out var triangleParts)!;
			RegionCheck(triangle.Scale == 1 && Math.Abs(triangleParts[0].Pts.Max(p => p.X) -
				triangleParts[0].Pts.Min(p => p.X) - 7.2*mm) < .001, "7.2 mm triangle at 100% after reopen");
			var editLevel = EditDraftAsync(triangleParts[0]);
			var levelDialog = await WaitForSymbolDialogAsync(1);
			var levelSize = TypographyVisuals(levelDialog).OfType<NumberBox>().Single();
			RegionCheck(levelSize.Value == 100, "enlarged level is displayed as 100%");
			await Capture(levelDialog,"level-size");
			var originalFont = triangleParts[1].FontSize;
			levelSize.Value = 150;
			InvokeRegionButton(TypographyVisuals(levelDialog).OfType<Button>().Single(b => b.Name == "PrimaryButton"));
			await editLevel;
			RegionCheck(Math.Abs(triangleParts[1].FontSize - 1.5*originalFont) < .001 &&
				Math.Abs(triangleParts[0].Pts[1].X - triangle.Start.X - 5.4*mm) < .001, "150% of new baseline");
			await _undo.UndoAsync();
			RegionCheck(Math.Abs(triangleParts[1].FontSize - originalFont) < .001 &&
				DraftingSymbols.Read(triangleParts) is { Scale: 1, EnlargedLevel: true }, "undo level size to 100%");
			RegionCheck(triangleParts is [{ Type:"polygon", HasFillContent:false }, { Type:"text" }] &&
				ChangeDraft(triangleParts,triangle with { Tool = DraftingSymbols.Tools.Single(t => t.Kind == DraftKind.SolidCenterLevel) }) &&
				triangleParts[0].HasFillContent && triangleParts[0].FillColor == DraftingSymbols.Ink, "switch triangle fill");
			await _undo.UndoAsync();
			RegionCheck(!triangleParts[0].HasFillContent && triangleParts[0].Draft?.Kind == DraftKind.CenterLevel, "undo triangle fill");
			foreach (var g in groups.Where(g => g.First().Draft?.Kind is DraftKind.FullArrow or DraftKind.HalfArrow or DraftKind.ArrowNote or DraftKind.DotNote))
			{
				var layout = DraftSelection(g,out var arrow)!;
				RegionCheck(arrow is [{ ArrowTail: not ArrowStyles.None }, { Type:"text" }, { Type:"text" }] &&
					arrow[0].Type == (layout.Tool.StraightArrow ? "line" : "polyline") &&
					arrow[0].ImportedPolylineStroke?.Start?.HalfWidthPoints != null, "one marked stroke and two labels");
				var size = arrow[0].ImportedPolylineStroke!.Start.HalfWidthPoints;
				RegionCheck(ChangeDraft(arrow,layout.WithScale(1.2)) &&
					Math.Abs(arrow[0].ImportedPolylineStroke!.Start.HalfWidthPoints!.Value-size!.Value*1.2) < .001, "scale line marker");
				await _undo.UndoAsync();
				RegionCheck(arrow[0].ImportedPolylineStroke!.Start.HalfWidthPoints == size, "undo line marker scale");
			}
			var section = groups.Single(g => g.First().Draft?.Kind == DraftKind.Section);
			DraftSelection(section,out var members);
			var hit = members[0].Pts[0];
			RegionCheck(OpenAnnotationPropertiesAt(ToDip(hit)), "double-click section stroke");
			var active = await WaitForSymbolDialogAsync(2);
			var controls = TypographyVisuals(active).ToList();
			controls.OfType<TextBox>().Single(box => box.Header != null).Text = "7";
			var distance = controls.OfType<NumberBox>().First();
			RegionCheck(distance.SmallChange == 1 && distance.Value == 62, "whole millimetre spin step");
			var percent = controls.OfType<NumberBox>().Last();
			RegionCheck(percent.Value == 100, "default symbol size is 100%");
			percent.Value = 200;
			RegionCheck(distance.Value == 124, "size updates distance immediately");
			percent.Value = 100;
			RegionCheck(distance.Value == 62, "restore original distance");
			distance.Value = 75.38388197;
			RegionCheck(distance.Value == 75, "round fractional millimetres");
			percent.Value = 200;
			RegionCheck(distance.Value == 150, "manual length becomes the new scaling reference");
			await Capture(active,"edit");
			InvokeRegionButton(controls.OfType<Button>().Single(button => button.Name == "PrimaryButton"));
			await RegionWaitAsync(() => members.Count(a => a.Text == "7") == 2 &&
				Math.Abs(DraftingSymbols.Read(members)!.Length/mm - 150) < .01 &&
				Math.Abs(DraftingSymbols.Read(members)!.Scale-2) < .001,"paired section labels and length");
			await _undo.UndoAsync();
			RegionCheck(members.Count(a => a.Text == "1") == 2,"undo paired labels");
			RegionCheck(UngroupSelectedAnnotations() && members.All(a => a.GroupId == null),"ungroup into editable primitives");
			await _undo.UndoAsync();
			RegionCheck(DraftingSymbols.Read(members) != null, "undo ungroup");
			var north = groups.Single(g => g.First().Draft?.Kind == DraftKind.North);
			var compass = DraftSelection(north,out var northParts)!;
			RegionCheck(ChangeDraft(northParts,compass with { DirectionAngle = 90 }) &&
				Math.Abs(northParts[1].Pts[0].X - compass.Start.X - 12*mm) < .01 &&
				northParts[2].Rotation == 0, "north rotates while text stays upright");
			await _undo.UndoAsync();
			SelectAnnot(null);
			// Exercise replacement and detach on a second file, leaving the reference sheet intact.
			var detachedFile = Path.Combine(directory,"detach.pdf");
			string replacementPath = Path.Combine(directory,"replacement.pdf");
			await Task.Run(() => PdfBlankDocument.WriteNew(detachedFile, 270*mm, 146*mm, 1));
			using (await PdfiumGate.EnterAsync())
			{
				using var source = new PdfDocument(file);
				using var target = new PdfDocument(detachedFile);
				var replacement = PdfPageReplacement.Replace(target, new PdfAssemblyInput(source,[0],"symbols"),[0]);
				File.WriteAllBytes(replacementPath, replacement);
			}
			File.Copy(replacementPath, detachedFile, overwrite:true);
			RegionCheck(await OpenPdfAsync(detachedFile), "open ungroup copy");
			await WaitForTextProbeLayoutAsync();
			var separate = AnnotsHere.Where(a => a.Draft?.Kind == DraftKind.Section).ToArray();
			var reloadedSection = DraftSelection(separate, out var importedParts);
			RegionCheck(reloadedSection != null && importedParts[0].Id != members[0].Id &&
				importedParts[0].GroupId != members[0].GroupId, "renew member and group IDs after replacement");
			var beforeBlank = DraftSelection(AnnotsHere.Where(a => a.Draft?.Kind == DraftKind.Elevations),out var dirs)!;
			var editDirections = EditDraftAsync(dirs[0]);
			var dirDialog = await WaitForSymbolDialogAsync(2);
			var directionBoxes = TypographyVisuals(dirDialog).OfType<TextBox>().Where(b => b.Header != null).ToList();
			RegionCheck(directionBoxes.Count == 4, "four optional directions");
			directionBoxes[0].Text = " ";
			directionBoxes[3].Text = "";
			InvokeRegionButton(TypographyVisuals(dirDialog).OfType<Button>().Single(b => b.Name == "PrimaryButton"));
			await editDirections;
			bool TopLeftBlank(AnnotSpec[] d) => DraftingSymbols.Read(d)?.Values.SequenceEqual(new[] { "", "B", "C", "" }) == true &&
				!d[3].HasFillContent && d[5].HasFillContent && d[7].HasFillContent && !d[9].HasFillContent &&
				d[4].TextOutline is not { Count: > 0 } && d[10].TextOutline is not { Count: > 0 };
			RegionCheck(TopLeftBlank(dirs), "clear two labels and matching wedges");
			await _undo.UndoAsync();
			RegionCheck(dirs[3].HasFillContent && dirs[9].HasFillContent && dirs[4].Text == "A" && dirs[10].Text == "D", "undo blank");
			await _undo.RedoAsync();
			RegionCheck(TopLeftBlank(dirs), "redo blank");
			foreach (var type in new[] { DraftKind.Level, DraftKind.Outdoor, DraftKind.Slab })
			{
				var group = DraftSelection(AnnotsHere.Where(a => a.Draft?.Kind == type),out var shared)!;
				RegionCheck(ChangeDraft(shared,group with { Values = ["16.250\n16.100（结）"] }), "shared elevation labels");
			}
			var replacedRows = DraftSelection(AnnotsHere.Where(a => a.Draft?.Kind == DraftKind.MultilineLevel),out var multiParts)!;
			RegionCheck(ChangeDraft(multiParts, replacedRows with { Values = [threeRows] }), "change elevation count on copy");
			RegionCheck(ChangeDraft(importedParts,reloadedSection! with { Values = ["8"] }),"change linked group on copy");
			await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "finish replacement reads");
			RegionCheck(await SaveCurrentPdfAsync() && await OpenPdfAsync(detachedFile,forceReload:true),"save edited group");
			await WaitForTextProbeLayoutAsync();
			File.Copy(detachedFile, Path.Combine(directory,"edited.pdf"), overwrite:true);
			separate = AnnotsHere.Where(a => a.Draft?.Kind == DraftKind.Section).ToArray();
			RegionCheck(separate.Count(a => a.Text == "8") == 2 && DraftingSymbols.Read(separate) != null,"reopen edited group");
			RegionCheck(DraftSelection(AnnotsHere.Where(a => a.Draft?.Kind == DraftKind.MultilineLevel),out _)?.Values[0] == threeRows,
				"reopen three level rows");
			DraftSelection(AnnotsHere.Where(a => a.Draft?.Kind == DraftKind.Elevations),out var reloadedDirs);
			RegionCheck(TopLeftBlank(reloadedDirs), "empty directions survive reopening");
			RegionCheck(ChangeDraft(reloadedDirs,beforeBlank with { Values = ["上","右","下","左"] }) &&
				reloadedDirs.Where(a => a.Type == "polygon").All(a => a.HasFillContent), "refill all directions");
			SelectAnnotationSet(separate);
			RegionCheck(separate.Length == members.Length && UngroupSelectedAnnotations(), "ungroup section copy");
			await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "finish ungroup copy reads");
			RegionCheck(await SaveCurrentPdfAsync() && await OpenPdfAsync(detachedFile,forceReload:true),"save detached members");
			await WaitForTextProbeLayoutAsync();
			RegionCheck(AnnotsHere.Count(a => a.GroupId == null) == separate.Length &&
				AnnotsHere.Where(a => a.GroupId != null).GroupBy(a => a.GroupId).Count(g => DraftingSymbols.Read(g.ToArray()) != null) == groups.Length-1,
				"only the selected section was detached");
			RegionCheck(AnnotsHere.Where(a => a.Draft?.Kind == DraftKind.Elevations && a.Type == "polygon").Count(a => a.HasFillContent) == 4,
				"all directions filled after saving");
			// Repeat the actual grip path on a disposable copy; leave the reference sheet untouched.
			var rotatedFile = Path.Combine(directory,"rotated.pdf");
			File.Copy(file,rotatedFile);
			RegionCheck(await OpenPdfAsync(rotatedFile), "open rotation sample");
			await WaitForTextProbeLayoutAsync();
			var rotations = new[] { (DraftKind.Elevations,45), (DraftKind.SiteEntrance,30), (DraftKind.BuildingEntrance,-30),
				(DraftKind.GridAxis,30), (DraftKind.SingleFireDoor,-15), (DraftKind.DoubleFireDoor,15) };
			foreach (var (kind,angle) in rotations)
			{
				var layout = DraftSelection(AnnotsHere.Where(a => a.Draft?.Kind == kind),out var parts)!;
				if (kind == DraftKind.Elevations)
				{
					RegionCheck(ChangeDraft(parts,layout with { Values = ["","B","C","D"] }),"clear top before rotation");
					layout = DraftingSymbols.Read(parts)!;
				}
				SelectAnnotationSet(parts);
				await RegionWaitAsync(() => !AnnotationMultiSelectionDown(),"release modifiers before rotation");
				var grip = DraftRotationGrip(layout).Knob;
				var goal = AnnotationPlacement.Rotate(grip,layout.Start,angle + 2);
				int prior = _undo.UndoCount;
				RegionCheck(TryBeginGeomDrag(ToDip(grip)) && _draftStretch?.RotateFrom != null,"pick rotation grip " + kind);
				UpdateGeomDrag(ToDip(goal),curveAngleSnapOverride:true);
				RegionCheck(StampGhostLayer.Children.Count > 0 && CancelGeomDrag() && _undo.UndoCount == prior &&
					StampGhostLayer.Children.Count == 0 && Math.Abs(DraftingSymbols.Read(parts)!.FacingDegrees)<.001,"cancel rotation " + kind);
				RegionCheck(TryBeginGeomDrag(ToDip(grip)),"pick rotation grip again " + kind);
				UpdateGeomDrag(ToDip(goal),curveAngleSnapOverride:true);
				EndGeomDrag(ToDip(goal),curveAngleSnapOverride:true);
				var moved = DraftingSymbols.Read(parts)!;
				RegionCheck(_undo.UndoCount == prior+1 && Math.Abs(moved.FacingDegrees-angle)<.001 &&
					Math.Abs(moved.Length-layout.Length)<.001 && Distance(moved.Start,layout.Start)<.001, "rotate without stretch " + kind);
				await _undo.UndoAsync();
				RegionCheck(Math.Abs(DraftingSymbols.Read(parts)!.FacingDegrees)<.001,"undo rotation " + kind);
				await _undo.RedoAsync();
				RegionCheck(Math.Abs(DraftingSymbols.Read(parts)!.FacingDegrees-angle)<.001,"redo rotation " + kind);
				if (kind == DraftKind.GridAxis) await Capture(ContentHost,"Grip");
			}
			SelectAnnot(null);
			await RegionWaitAsync(() => _s.BookmarkReadOperations == 0,"finish rotation copy reads");
			RegionCheck(await SaveCurrentPdfAsync() && await OpenPdfAsync(rotatedFile,forceReload:true),"save rotated symbols");
			await WaitForTextProbeLayoutAsync();
			foreach (var (kind,angle) in rotations)
			{
				var layout = DraftSelection(AnnotsHere.Where(a => a.Draft?.Kind == kind),out var parts)!;
				RegionCheck(Math.Abs(layout.FacingDegrees-angle)<.001, "rotation persists " + kind);
				if (kind == DraftKind.Elevations)
					RegionCheck(!parts[3].HasFillContent && parts[4].Text == "" && parts[6].Text == "B" && parts[6].Rotation == 0,
						"rotated blank corner persists");
			}
			await VerifySymbolColorsAsync(directory, rotatedFile, Capture);
			bool docking = Environment.GetEnvironmentVariable("LYPDF_DRAFT_DOCKING") == "1";
			if (docking)
			{
				Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,"_qa"));
				await VerifyAdaptiveToolbarDockingAsync();
			}
			File.WriteAllText(proof,JsonSerializer.Serialize(new { Passed = true, log, stretched, docking, colorGroups = groups.Length, rotated = rotations.Length, groups = groups.Length, parts = AnnotsHere.Count }));
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			File.WriteAllText(proof,JsonSerializer.Serialize(new { Passed = false, Error = error.ToString(), log, stretched }));
			Environment.Exit(1);
		}
		async Task<ContentDialog> WaitForSymbolDialogAsync(int numberBoxes)
		{
			ContentDialog? active = null;
			await RegionWaitAsync(() =>
			{
				active = VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot)
					.SelectMany(popup => TypographyVisuals(popup.Child)).OfType<ContentDialog>()
					.FirstOrDefault(item => TypographyVisuals(item).OfType<NumberBox>().Count() == numberBoxes);
				return active != null;
			}, "symbol dialog is visible");
			return active!;
		}
		async Task Capture(UIElement target,string name)
		{
			RootGrid.UpdateLayout();
			await Task.Delay(125);
			var bitmap = new RenderTargetBitmap();
			await bitmap.RenderAsync(target);
			File.WriteAllBytes(Path.Combine(directory,name+".png"),await NativeAnnotationClipboard.EncodePngAsync(
				(await bitmap.GetPixelsAsync()).ToArray(),bitmap.PixelWidth,bitmap.PixelHeight,96,96));
		}
	}
}
