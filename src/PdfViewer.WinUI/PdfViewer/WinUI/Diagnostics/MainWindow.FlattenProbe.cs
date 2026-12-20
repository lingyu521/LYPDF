// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Annotations;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunFlattenProbeAsync(string directory)
	{
		string report = Path.Combine(directory, "flatten-proof.json");
		var checks = new List<string>();
		void Check(bool value, string message) { RegionCheck(value, message); checks.Add(message); }
		string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
		async Task<ContentDialog> Find(string tag)
		{
			ContentDialog? dialog = null;
			await RegionWaitAsync(() => (dialog = VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot)
				.Select(p => p.Child).OfType<UIElement>().SelectMany(TypographyVisuals).OfType<ContentDialog>()
				.FirstOrDefault(d => Equals(d.Tag, tag))) != null, "dialog " + tag);
			await Task.Delay(220);
			return dialog!;
		}
		try
		{
			var path = Path.Combine(directory, "flatten-input.pdf");
			Check(_doc?.PageCount == 3 && _doc.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase), "isolated three-page fixture");
			Check(MenuCleanShx.Icon is PathIcon && MenuConvertShx.Icon is PathIcon && MenuFlattenScopes.Items.Count == 4,
				"two independent SHX menu commands and three flatten commands");
			await RegionWaitAsync(() => BtnConvertShx.Content is Image { Tag: "ShxToText" } && BtnCleanShx.Content is Image { Tag: "ShxClean" },
				"SHX toolbar images");
			Check(BtnConvertShx.IsEnabled && BtnCleanShx.IsEnabled && BtnConvertShx.ActualWidth > 0 && BtnCleanShx.ActualWidth > 0 &&
				DrawingToolbar.Children.Contains(BtnConvertShx) && DrawingToolbar.Children.Contains(BtnCleanShx), "two distinct SHX toolbar buttons");
			await CaptureDialogAsync(DrawingToolbar, Path.Combine(directory, "shx-toolbar.png"));
			async Task ConfirmConversion(bool apply)
			{
				InvokeRegionButton(BtnConvertShx);
				var dialog = await Find("convertInvisibleShx");
				Check(!string.IsNullOrEmpty(dialog.PrimaryButtonText), "conversion preflight");
				if (!apply) await CaptureDialogAsync(dialog, Path.Combine(directory, "convert.png"));
				await ClickDocumentProbeDialogAsync(() => dialog, apply ? "PrimaryButton" : "CloseButton");
				for (int i = 0; _flattenInFlight && i < 600; i++) await Task.Delay(50);
				Check(!_flattenInFlight, "SHX dialog command completed");
			}
			async Task VerifyLocation(PdfRect area, string kind)
			{
				await Task.Delay(250);
				RootGrid.UpdateLayout();
				var view = ReadingViewportRectangle();
				var transform = ContentHost.TransformToVisual(Scroller);
				var a = transform.TransformPoint(ToDip(new PdfPoint(area.X, area.Y)));
				var z = transform.TransformPoint(ToDip(new PdfPoint(area.X + area.Width, area.Y + area.Height)));
				double fill = Math.Max(Math.Abs(z.X - a.X) / view.Width, Math.Abs(z.Y - a.Y) / view.Height);
				double dx = (a.X + z.X - view.Width) / 2 - view.X, dy = (a.Y + z.Y - view.Height) / 2 - view.Y;
				Check(Math.Abs(dx) < 4 && Math.Abs(dy) < 4 && fill <= 0.85 && (fill >= 0.79 || _zoom >= MaxZoom - 0.01),
					$"{kind} zoom={_zoom:F2} fill={fill:P1} offset=({dx:F1},{dy:F1})");
			}
			GoToFitPage(0);
			await Task.Delay(250);
			var before = Hash(path);
			AnnotSpec Mark(string id, string author, string kind, int x) => new() { Id = id, Type = kind, Author = author,
				Pts = [new(x, 50), new(x + 50, 110)] };
			_annotsByPage[0] = [Mark("first-A", "A", "rect", 50), Mark("first-B", "B", "rect", 150), Mark("line-A", "A", "line", 250)];
			_annotsByPage[1] = [Mark("second-A", "A", "rect", 50)];
			SetContinuousReading(false);
			var first = _annotsByPage[0][0];
			first.Locked = true;
			var blocked = await ExecuteFlattenAsync(null, new HashSet<string> { first.Id }, 0);
			Check(blocked.Count == 0 && _flatSkipped == 1 && !string.IsNullOrEmpty(_flatError) &&
				!_stagedEdits.ContainsKey(_doc!) && Hash(path) == before, "locked selection creates no pending edit");
			first.Locked = false;
			AnnoLocate_Click(new Button { Tag = new AnnoRow { Spec = first, Page = 0 } }, null!);
			await VerifyLocation(new(50, 50, 50, 60), "managed at page edge");
			FitAnnotationRow(new AnnoRow { Spec = first, Page = 0, Members = _annotsByPage[0], IsGroup = true });
			await VerifyLocation(new(50, 50, 250, 60), "group bounds");
			FitAnnotationArea(new(80, 70, 210, 0));
			await VerifyLocation(new(80, 70, 210, 0), "horizontal stroke");
			FitAnnotationArea(new(120, 75, 2, 1));
			await VerifyLocation(new(120, 75, 2, 1), "small mark at zoom limit");
			SetContinuousReading(true);
			await Task.Delay(160);
			AnnoLocate_Click(new Button { Tag = new AnnoRow { Spec = _annotsByPage[1][0], Page = 1 } }, null!);
			await VerifyLocation(new(50, 50, 50, 60), "continuous rotated cross-page");
			ExternalPdfAnnotation nativeItem;
			using (await PdfiumGate.EnterAsync())
				nativeItem = _doc!.ReadExternalAnnotations().Single(a => a.IsCadShxText && !a.HasInvisibleCadShxAppearance);
			LocateExternalAnnotation(nativeItem);
			await VerifyLocation(nativeItem.Area, "external cross-page");
			ClearExternalPointerSelection();
			SetContinuousReading(false);
			GoToFitPage(0);
			await Task.Delay(150);
			if (Environment.GetEnvironmentVariable("LYPDF_FLATTEN_UI_MATRIX") == "1")
			{
				await CheckFlattenUiAsync(directory, path, Check, Find);
				Check(Hash(path) == before, "UI checks never write the active document");
			}
			var pageTask = ShowFlattenAsync(FlattenScope.Page);
			var pageDialog = await Find("flattenPage");
			foreach (string tag in new[] { "flatKind:line", "flatAuthor:B" })
			{
				var box = TypographyVisuals(pageDialog).OfType<CheckBox>().Single(c => Equals(c.Tag, tag));
				((IToggleProvider)new CheckBoxAutomationPeer(box).GetPattern(PatternInterface.Toggle)).Toggle();
				await Task.Delay(120);
			}
			await CaptureDialogAsync(Dialogs.MovableDialog.Ensure(pageDialog).Surface!, Path.Combine(directory, "page.png"));
			Check(pageDialog.PrimaryButtonText.Contains('1'), "one intersection in the actual page dialog");
			await ClickDocumentProbeDialogAsync(() => pageDialog, "PrimaryButton");
			await pageTask.WaitAsync(TimeSpan.FromSeconds(20));
			Check(Hash(path) != before && _annotsByPage[0].Count == 2 && _annotsByPage[0].All(a => a.Id != "first-A")
				&& _annotsByPage[1].Single().Id == "second-A", "page-scoped save and untouched second page");
			using (await PdfiumGate.EnterAsync())
			using (var saved = new PdfDocument(path))
			{
				Check(AnnotPdfReader.Read(saved).Values.Sum(p => p.Count) == 3 && saved.ReadExternalAnnotations().Count(a => a.IsCadShxText) == 2,
					"reopen preserves ordinary marks and both SHX objects");
				Check(PdfLayers.Read(saved).Any(l => l.Name == "LY-Marks"), "vector mark layer");
			}
			await _s.Undo.UndoAsync();
			Check(_annotsByPage[0].Count == 3, "undo page transaction");
			await _s.Undo.RedoAsync();
			Check(_annotsByPage[0].Count == 2, "redo page transaction");
			var current = Hash(path);
			var second = Path.Combine(directory, "second.pdf");
			File.Copy(path, second);
			var batch = new FlattenPanel(this, FlattenScope.Batch);
			Task batchTask = batch.ShowAsync();
			await Find("flattenBatch");
			await batch.CollectAsync(() => Task.FromResult<IEnumerable<string>>([path, second, path]));
			Check(batch._rows.Count == 2, "deduplicate selected files");
			var ranges = batch._rows.Select(row => row.RangeInput!).ToArray();
			ranges[0].Text = "3-1";
			Check(!batch._dialog.IsPrimaryButtonEnabled && batch._rows[0].Invalid, "bad range immediately blocks output");
			await batch.ProcessAsync();
			Check(!Directory.Exists(Path.Combine(directory, "扁平化")), "invalid range writes no file");
			ranges[0].Text = "2";
			ranges[1].Text = "1";
			await Task.Delay(200);
			await CaptureDialogAsync(Dialogs.MovableDialog.Ensure(batch._dialog).Surface!, Path.Combine(directory, "batch.png"));
			Check(batch._rows[0].Selected.Length == 1 && batch._rows[1].Selected.Length == 2, "per-file preview");
			await batch.ProcessAsync();
			Check(Hash(path) == current && Hash(second) == current, "source hashes unchanged");
			using (await PdfiumGate.EnterAsync())
			foreach (var row in batch._rows)
			{
				using var copy = new PdfDocument(row.Output!);
				var marks = AnnotPdfReader.Read(copy);
				Check(copy.PageCount == 3 && marks.Values.Sum(p => p.Count) == 3 - row.Selected.Length &&
					copy.ReadExternalAnnotations().Count(a => a.IsCadShxText) == 2, "verified separate complete copy");
			}
			batch._dialog.Hide();
			await batchTask;
			// Three initially identical files must still have independent plans and outputs.
			var batchPaths = new[] { "good-before.pdf", "changed.pdf", "good-after.pdf" }
				.Select(name => Path.Combine(directory, name)).ToArray();
			bool drawingBatch = Environment.GetEnvironmentVariable("LYPDF_FLATTEN_DRAWING_BATCH") == "1";
			var batchSource = drawingBatch ? Path.Combine(directory, "drawing.pdf") : path;
			var batchDigest = Hash(batchSource);
			foreach (var inputPath in batchPaths) File.Copy(batchSource, inputPath);
			var mixed = new FlattenPanel(this, FlattenScope.Batch);
			var mixedTask = mixed.ShowAsync();
			await Find("flattenBatch");
			await mixed.CollectAsync(() => Task.FromResult<IEnumerable<string>>(batchPaths));
			var jobs = mixed._rows.ToArray();
			Check(jobs.Length == 3 && jobs[0].Selected.Length > 0 &&
				jobs.All(r => r.Selected.Length == (drawingBatch ? jobs[0].Selected.Length : 3)), "three independent preflights");
			var guardPath = Path.Combine(directory, "must-not-exist.pdf");
			bool rejected = false;
			try { await PrepareFlattenAsync(jobs[0].File!, jobs[1].Plan, guardPath, null, default); }
			catch (InvalidOperationException) { rejected = true; }
			Check(rejected && !File.Exists(guardPath), "wrong source plan rejected before output");
			bool cancelled = false;
			try { await PrepareFlattenAsync(jobs[0].File!, jobs[0].Plan, guardPath, null, new System.Threading.CancellationToken(true)); }
			catch (OperationCanceledException) { cancelled = true; }
			Check(cancelled && !File.Exists(guardPath), "cancelled job creates no file");
			File.AppendAllText(batchPaths[1], "\n% change after preview\n");
			var changedHash = Hash(batchPaths[1]);
			await mixed.ProcessAsync();
			Check(File.Exists(jobs[0].Output) && !File.Exists(jobs[1].Output) && File.Exists(jobs[2].Output) &&
				Hash(batchPaths[0]) == batchDigest && Hash(batchPaths[1]) == changedHash && Hash(batchPaths[2]) == batchDigest,
				"stale middle file skipped with successful neighbors and unchanged inputs");
			var firstHash = Hash(jobs[0].Output!);
			var lastHash = Hash(jobs[2].Output!);
			Button? retry = null;
			await RegionWaitAsync(() => (retry = TypographyVisuals(mixed._dialog).OfType<Button>()
				.FirstOrDefault(b => Equals(b.Tag, "flatRetryFailed"))) is { ActualWidth: > 0, ActualHeight: > 0, IsEnabled: true },
				"failed-only retry button laid out");
			await CaptureDialogAsync(Dialogs.MovableDialog.Ensure(mixed._dialog).Surface!, Path.Combine(directory, "partial-result.png"));
			InvokeRegionButton(retry!);
			await RegionWaitAsync(() => mixed._rows.Count == 1 && mixed._dialog.IsPrimaryButtonEnabled, "wait for retry preflight");
			Check(mixed._rows.Single().Path == batchPaths[1], "retry includes only the failed file");
			await mixed.ProcessAsync();
			Check(File.Exists(mixed._rows.Single().Output) && Hash(jobs[0].Output!) == firstHash &&
				Hash(jobs[2].Output!) == lastHash && Hash(batchPaths[1]) == changedHash, "retry preserves previous copies and sources");
			if (drawingBatch)
			{
				var completed = new[] { jobs[0], mixed._rows.Single(), jobs[2] };
				var results = new List<object>();
				foreach (var job in completed)
				{
					var reopened = await InspectFlattenAsync(job.Output!, null);
					var source = job.File!;
					Check(reopened.Pages == source.Pages && reopened.Items.Count == source.Items.Count - job.Selected.Length,
						"reopen each complete batch copy after retry");
					results.Add(new { input = Path.GetFileName(job.Path), output = Path.GetFileName(job.Output),
						reopened.Pages, selected = job.Selected.Length, retained = reopened.Items.Count, hash = Hash(job.Output!) });
				}
				File.WriteAllText(Path.Combine(directory, "drawing-batch.json"), JsonSerializer.Serialize(results));
			}
			mixed._dialog.Hide();
			await mixedTask;
			var stopping = new FlattenPanel(this, FlattenScope.Batch);
			var stoppingTask = stopping.ShowAsync();
			var stopDialog = await Find("flattenBatch");
			await stopping.CollectAsync(() => Task.FromResult<IEnumerable<string>>(batchPaths));
			var destinations = stopping._rows.Select(r => r.Output).ToArray();
			using (await PdfiumGate.EnterAsync())
			{
				var blockedBatch = stopping.ProcessAsync();
				await ClickDocumentProbeDialogAsync(() => stopDialog, "CloseButton");
				await blockedBatch.WaitAsync(TimeSpan.FromSeconds(6));
			}
			Check(destinations.Length == 3 && destinations.All(p => p != null && !File.Exists(p)) &&
				Hash(batchPaths[0]) == batchDigest && Hash(batchPaths[1]) == changedHash && Hash(batchPaths[2]) == batchDigest,
				"stop during first job leaves running and queued files untouched");
			stopping._dialog.Hide();
			await stoppingTask;
			var whole = FlattenAllAsync();
			var wholeDialog = await Find("flattenDocument");
			await CaptureDialogAsync(Dialogs.MovableDialog.Ensure(wholeDialog).Surface!, Path.Combine(directory, "document.png"));
			Check(wholeDialog.PrimaryButtonText.Contains('3'), "whole document ignores SHX");
			await ClickDocumentProbeDialogAsync(() => wholeDialog, "CloseButton");
			await whole;
			Check(Hash(path) == current, "cancel preserves source");
			InvokeRegionButton(BtnCleanShx);
			var confirm = await Find("cleanInvisibleShx");
			await CaptureDialogAsync(confirm, Path.Combine(directory, "shx.png"));
			await ClickDocumentProbeDialogAsync(() => confirm, "PrimaryButton");
			await RegionWaitAsync(() => !_flattenInFlight, "clean button completed");
			using (await PdfiumGate.EnterAsync())
			using (var saved = new PdfDocument(path))
			{
				Check(saved.ReadExternalAnnotations().Count(a => a.IsCadShxText) == 1 &&
					saved.ReadExternalAnnotations().All(a => !a.HasInvisibleCadShxAppearance) &&
					AnnotPdfReader.Read(saved).Values.Sum(p => p.Count) == 3, "SHX cleanup keeps visible and editable annotations");
			}
			await _s.Undo.UndoAsync();
			using (await PdfiumGate.EnterAsync())
				Check(_doc!.ReadExternalAnnotations().Count(a => a.IsCadShxText) == 2, "undo independent SHX cleanup");
			var cleanHash = Hash(path);
			await ConfirmConversion(false);
			Check(Hash(path) == cleanHash, "cancel conversion leaves file intact");
			await ConfirmConversion(true);
			using (await PdfiumGate.EnterAsync())
			using (var saved = new PdfDocument(path))
			{
				Check(saved.Find("hidden").Count == 1 && saved.ReadExternalAnnotations().Single(a => a.IsCadShxText).Contents == "visible"
					&& AnnotPdfReader.Read(saved).Values.Sum(p => p.Count) == 3, "searchable hidden text and preserved ordinary and visible annotations");
				Check(PdfViewer.Ocr.PdfOcrTextLayer.Edit(saved, 0, null, default) == 0 && saved.Find("hidden").Count == 1,
					"OCR cleanup leaves converted text intact");
			}
			TxtFind.Text = "防火门";
			await FindDocumentAsync(1);
			Check(_documentFindHits.Count == 1 && _documentFindHits[0].Page == 0 && _documentFindHits[0].Rects.Length > 0,
				"Chinese text found by the reader with a highlight rectangle");
			TxtFind.Text = "";
			ClearDocumentFind();
			await _s.Undo.UndoAsync();
			using (await PdfiumGate.EnterAsync())
				Check(_doc!.ReadExternalAnnotations().Count(a => a.IsCadShxText) == 2 && _doc.Find("hidden").Count == 0, "undo SHX conversion");
			await _s.Undo.RedoAsync();
			using (await PdfiumGate.EnterAsync())
				Check(_doc!.Find("hidden").Count == 1 && !_doc.ReadExternalAnnotations().Any(PdfShxTextLayer.CanConvert), "redo leaves no duplicate candidate");
			var drawing = Path.Combine(directory, "drawing.pdf");
			int managed = 0, native = 0, touched = 0, matchedLeaders = 0, leaderSegments = 0;
			if (File.Exists(drawing))
			{
				string digest = Hash(drawing);
				Check(await OpenPdfAsync(drawing), "open isolated drawing");
				await RegionWaitAsync(() => _doc?.PageCount > 2 && _s.BookmarkReadOperations == 0, "ready drawing");
				var doc = _doc!;
				int pageCount = doc.PageCount;
				if (Environment.GetEnvironmentVariable("LYPDF_FLATTEN_UI_MATRIX") == "1")
				{
					var inspect = new FlattenPanel(this, FlattenScope.Document);
					var opened = inspect.ShowAsync();
					await Find("flattenDocument");
					await RegionWaitAsync(() => inspect._rows.Count == 1, "real drawing preflight");
					await Task.Delay(280);
					await CaptureDialogAsync(Dialogs.MovableDialog.Ensure(inspect._dialog).Surface!, Path.Combine(directory, "drawing-dialog.png"));
					inspect._dialog.Hide();
					await opened;
				}
				var original = await InspectFlattenAsync(drawing, _s);
				var editable = FlattenSelection.ByFilters(original.Items, null, null, null);
				managed = editable.Selected.Length;
				foreach (var member in _annotsByPage.Values.SelectMany(items => items).Where(a => a.ImportedCallout != null))
				{
					if (member.Callout != AnnotationCallout.Arrow || member.Arrow != ArrowStyles.Hollow ||
						member.CalloutAttachment != CalloutAttachment.Automatic || member.PrimaryLeaderRemoved) continue;
					var leaders = AnnotationCalloutGeometry.Leaders(member).ToArray();
					matchedLeaders++;
					Check(leaders.Length == 1 + member.ExtraLeaderCount && leaders.All(line =>
						line[1].Equals(member.Pts[2]) && AnnotationCalloutGeometry.Arrow(member, line).Count == 3),
						$"preserved callout {matchedLeaders} and its {leaders.Length} tips");
					leaderSegments += leaders.Length;
				}
				native = original.Items.Count(i => i.Protection == FlattenProtection.External);
				if (managed > 0)
				{
					string output = Path.Combine(directory, "whole-copy.pdf");
					await PrepareFlattenAsync(original, editable, output, null, default);
					var reopened = await InspectFlattenAsync(output, null);
					Check(reopened.Pages == pageCount && reopened.Items.Count == original.Items.Count - managed,
						"whole drawing preserves unsupported objects");
				}
				var preserved = FlattenSelection.ByFilters(original.Items, null, new HashSet<string> { "revu" }, null);
				var overlaps = preserved.Decisions.Where(d => d.Reason == FlattenProtection.Stacking).Select(d => d.Item).ToArray();
				Check(preserved.Selected.All(i => i.Kind == "revu") &&
					overlaps.All(item => !preserved.Selected.Contains(item)),
					$"groups only draw {preserved.Selected.Length} and keep {overlaps.Length}");
				foreach (var byPage in overlaps.GroupBy(o => o.Page))
				{
					var selectedIds = byPage.SelectMany(o => o.Members).ToHashSet();
					Check(FlattenSelection.ByMembers(original.Items, byPage.Key, null, selectedIds).Selected.IsEmpty,
						$"selecting overlapping labels alone also protects page {byPage.Key + 1}");
				}
				if (overlaps.Length > 0 && !preserved.Selected.IsEmpty)
				{
					string partial = Path.Combine(directory, "groups-only-copy.pdf");
					await PrepareFlattenAsync(original, preserved, partial, null, default);
					var rechecked = await InspectFlattenAsync(partial, null);
					Check(rechecked.Items.Count == original.Items.Count - preserved.Selected.Length &&
						overlaps.All(item => rechecked.Items.Any(other => other.Page == item.Page && other.Kind == item.Kind &&
							other.Members.ToHashSet().SetEquals(item.Members))), "filtered original underlays preserve overlapping labels and complete groups");
					Check(original.Items.Where(item => item.Path != null).All(item =>
						rechecked.Items.Any(other => other.Page == item.Page && other.Kind == item.Kind &&
							other.Members.SequenceEqual(item.Members))), "filtered original vector paths remain editable");
				}
				var parts = DraftingSymbols.Build(DraftingSymbols.At(DraftingSymbols.Tools.First(t => t.Kind == DraftKind.Level),
					new(120, 150)), MeasureDraftText);
				if (!_annotsByPage.TryGetValue(2, out var marks)) _annotsByPage.Add(2, marks = []);
				foreach (var part in parts) { part.Author = "Draft"; marks.Add(part); }
				var keep = Mark("probe-preserve", "Other", "rect", 250);
				marks.Add(keep);
				var snapshot = await InspectFlattenAsync(drawing, _s);
				var symbolPlan = FlattenSelection.ByMembers(snapshot.Items, 2, null, new HashSet<string> { parts[0].Id });
				// A fixed test point can now be above a retained native image, text box or fill.
				// Prove that protection first, then exercise the independent clear control.
				if (symbolPlan.Decisions is [{ Reason: FlattenProtection.Stacking } blockedSymbol])
				{
					Check(symbolPlan.Selected.IsEmpty && blockedSymbol.Item.Kind == "draft:Level" &&
						blockedSymbol.Item.Members.Length == parts.Count, "overlap protects the complete trial symbol");
					foreach (var part in parts) marks.Remove(part);
					// This control is in the destination's page coordinates, not the
					// relative position of the symbol on the source drawing.
					parts = DraftingSymbols.Build(DraftingSymbols.At(DraftingSymbols.Tools.First(t => t.Kind == DraftKind.Level),
						new(373, 362)), MeasureDraftText);
					foreach (var part in parts) { part.Author = "Draft"; marks.Add(part); }
					snapshot = await InspectFlattenAsync(drawing, _s);
					symbolPlan = FlattenSelection.ByMembers(snapshot.Items, 2, null, new HashSet<string> { parts[0].Id });
				}
				Check(symbolPlan.Selected.Length == 1, "clear control must be selectable: " +
					string.Join(", ", symbolPlan.Decisions.Select(d => d.Reason)));
				var target = symbolPlan.Selected.Single();
				Check(target.Kind == "draft:Level" && target.Members.Length == parts.Count, "symbol is one complete selection");
				string copy = Path.Combine(directory, "third-page.pdf");
				await PrepareFlattenAsync(snapshot, symbolPlan, copy, null, default);
				var after = await InspectFlattenAsync(copy, null);
				touched = target.Members.Length;
				Check(after.Pages == pageCount && after.Items.Count == original.Items.Count + 1 &&
					after.Items.Any(i => i.Page == 2 && i.Members.Contains(keep.Id)) &&
					after.Items.All(i => !i.Members.Intersect(target.Members).Any()) &&
					after.Items.Where(i => i.Page != 2).SelectMany(i => i.Members).Order().SequenceEqual(
						original.Items.Where(i => i.Page != 2).SelectMany(i => i.Members).Order()),
					"third-page selection keeps other pages, unselected mark and full document");
				Check(Hash(drawing) == digest && parts.All(marks.Contains) && _doc == doc, "copy leaves tab edits and file intact");
				var conflict = Path.Combine(directory, "collision.pdf");
				File.WriteAllText(conflict, "existing");
				try { await PrepareFlattenAsync(snapshot, symbolPlan, conflict, null, default); }
				catch (IOException) { }
				Check(File.ReadAllText(conflict) == "existing", "copy never overwrites a conflicting destination");
				var input = await InspectFlattenAsync(drawing, _s, ShxAction.Convert);
				if (input.Helpers > 0)
				{
					string conversionPath = Path.Combine(directory, "drawing-shx.pdf");
					File.Copy(drawing, conversionPath);
					Check(await OpenPdfAsync(conversionPath), "open independent SHX drawing copy");
					await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "SHX drawing ready");
					string? sample;
					using (await PdfiumGate.EnterAsync())
						sample = _doc!.ReadExternalAnnotations().Where(PdfShxTextLayer.CanConvert)
							.Select(a => a.Contents).FirstOrDefault(t => t.Length is >= 3 and <= 12 && t.All(c => c is >= '\u4e00' and <= '\u9fff'));
					await ConfirmConversion(true);
					using (await PdfiumGate.EnterAsync())
					using (var saved = new PdfDocument(conversionPath))
					{
						Check(saved.ReadExternalAnnotations().Count(a => a.IsCadShxText) == input.OtherShx &&
							!saved.ReadExternalAnnotations().Any(PdfShxTextLayer.CanConvert), $"drawing converted {input.Helpers} helpers");
						Check(Enumerable.Range(0, saved.PageCount).Any(i => !string.IsNullOrWhiteSpace(saved.GetText(i))),
							"drawing text extraction");
					}
					if (sample != null)
					{
						TxtFind.Text = sample;
						await FindDocumentAsync(1);
						Check(_documentFindHits.Count > 0, "reader locates a converted Chinese drawing label");
					}
					Check(Hash(drawing) == digest, "unconverted drawing hash unchanged");
				}
			}
			File.WriteAllText(report, JsonSerializer.Serialize(new { Passed = true, checks, managed, native, touched,
				matchedLeaders, leaderSegments, drawingBatch, coreHash = Hash(typeof(AnnotationFlattenPlan).Assembly.Location) }));
			Environment.Exit(0);
		}
		catch (Exception ex)
		{
			File.WriteAllText(report, JsonSerializer.Serialize(new { Passed = false, checks, Error = ex.ToString(), Status = TxtStatus.Text }));
			Environment.Exit(1);
		}
	}
}
