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
			Check(MenuCleanShx.Icon is PathIcon && MenuFlattenScopes.Items.Count == 4, "independent SHX menu and three flatten commands");
			GoToFitPage(0);
			await Task.Delay(250);
			var before = Hash(path);
			AnnotSpec Mark(string id, string author, string kind, int x) => new() { Id = id, Type = kind, Author = author,
				Pts = [new(x, 50), new(x + 50, 110)] };
			_annotsByPage[0] = [Mark("first-A", "A", "rect", 50), Mark("first-B", "B", "rect", 150), Mark("line-A", "A", "line", 250)];
			_annotsByPage[1] = [Mark("second-A", "A", "rect", 50)];
			var pageTask = ShowFlattenAsync(FlattenScope.Page);
			var pageDialog = await Find("flattenPage");
			foreach (string tag in new[] { "flatKind:line", "flatAuthor:B" })
			{
				var box = TypographyVisuals(pageDialog).OfType<CheckBox>().Single(c => Equals(c.Tag, tag));
				((IToggleProvider)new CheckBoxAutomationPeer(box).GetPattern(PatternInterface.Toggle)).Toggle();
				await Task.Delay(120);
			}
			await CaptureDialogAsync(pageDialog, Path.Combine(directory, "page.png"));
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
			await CaptureDialogAsync(batch._dialog, Path.Combine(directory, "batch.png"));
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
			var whole = FlattenAllAsync();
			var wholeDialog = await Find("flattenDocument");
			Check(wholeDialog.PrimaryButtonText.Contains('3'), "whole document ignores SHX");
			await ClickDocumentProbeDialogAsync(() => wholeDialog, "CloseButton");
			await whole;
			Check(Hash(path) == current, "cancel preserves source");
			var clean = CleanShxAsync();
			var confirm = await Find("cleanInvisibleShx");
			await CaptureDialogAsync(confirm, Path.Combine(directory, "shx.png"));
			await ClickDocumentProbeDialogAsync(() => confirm, "PrimaryButton");
			await clean;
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
			var drawing = Path.Combine(directory, "drawing.pdf");
			int managed = 0, native = 0, touched = 0;
			if (File.Exists(drawing))
			{
				string digest = Hash(drawing);
				Check(await OpenPdfAsync(drawing), "open isolated drawing");
				await RegionWaitAsync(() => _doc?.PageCount > 2 && _s.BookmarkReadOperations == 0, "ready drawing");
				var doc = _doc!;
				int pageCount = doc.PageCount;
				var original = await InspectFlattenAsync(drawing, _s);
				var editable = original.Items.Where(i => i.Protection == FlattenProtection.None).ToArray();
				managed = editable.Length;
				native = original.Items.Count(i => i.Protection == FlattenProtection.External);
				if (managed > 0)
				{
					string output = Path.Combine(directory, "whole-copy.pdf");
					await PrepareFlattenAsync(original, editable, output, null, default);
					var reopened = await InspectFlattenAsync(output, null);
					Check(reopened.Pages == pageCount && reopened.Items.Count == original.Items.Count - managed,
						"whole drawing preserves unsupported objects");
				}
				var parts = DraftingSymbols.Build(DraftingSymbols.At(DraftingSymbols.Tools.First(t => t.Kind == DraftKind.Level),
					new(120, 150)), MeasureDraftText);
				if (!_annotsByPage.TryGetValue(2, out var marks)) _annotsByPage.Add(2, marks = []);
				foreach (var part in parts) { part.Author = "Draft"; marks.Add(part); }
				var keep = Mark("probe-preserve", "Other", "rect", 250);
				marks.Add(keep);
				var snapshot = await InspectFlattenAsync(drawing, _s);
				var target = snapshot.Items.Single(i => i.Page == 2 && i.Members.Contains(parts[0].Id));
				Check(target.Kind == "draft:Level" && target.Members.Length == parts.Count, "symbol is one complete selection");
				string copy = Path.Combine(directory, "third-page.pdf");
				await PrepareFlattenAsync(snapshot, [target], copy, null, default);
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
				try { await PrepareFlattenAsync(snapshot, [target], conflict, null, default); }
				catch (IOException) { }
				Check(File.ReadAllText(conflict) == "existing", "copy never overwrites a conflicting destination");
			}
			File.WriteAllText(report, JsonSerializer.Serialize(new { Passed = true, checks, managed, native, touched }));
			Environment.Exit(0);
		}
		catch (Exception ex)
		{
			File.WriteAllText(report, JsonSerializer.Serialize(new { Passed = false, checks, Error = ex.ToString(), Status = TxtStatus.Text }));
			Environment.Exit(1);
		}
	}
}
