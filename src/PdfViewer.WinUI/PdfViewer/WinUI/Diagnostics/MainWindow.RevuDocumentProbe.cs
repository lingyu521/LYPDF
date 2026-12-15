#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using PdfViewer.Annotations;
using PdfViewer.Services.Annotations;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	// Exercise the editor, property panel, file writer and a fresh PDFium reader
	// on a private copy. Keep source text and IDs out of the diagnostic logs.
	private async Task VerifyRevuDocumentAsync(string directory, string log)
	{
		string pdf = Path.Combine(directory, "roundtrip.pdf");
		File.Copy(Path.Combine(directory, "markup-source.pdf"), pdf);
		RegionCheck(await OpenPdfAsync(pdf), "open markup fixture");
		SetContinuousReading(false);
		SetCursorMode(CursorMode.Select);
		await RegionWaitAsync(() => _doc?.LoadedExternalAnnotations is { Count: > 0 } && AnnotationOrderAvailable &&
			Scroller.ActualWidth > 100 && _s.BookmarkReadOperations == 0, "load document");
		RegionCheck(!_s.HasUnsavedAnnotations, "clean on open");
		var pages = new List<object>();
		var edits = new List<(int Page, string Id, string Value, double Width)>();
		int missed = 0, clipped = 0;
		foreach (int page in _s.AnnotsByPage.Keys.Order().ToArray())
		{
			GoToPage(page);
			GoToFitPage(page);
			await RegionWaitAsync(() => _page == page && InContentBox(ToDip(new(100, 100))), "show markup page");
			SelectAnnot(null);
			var labels = AnnotsHere.Where(s => s.Type == "text" && s.GroupId != null).ToArray();
			int labelHits = labels.Count(s => HitTestAnnot(ToDip(Middle(s))) == s);
			var targets = AnnotsHere.Where(s => s.Type == "text" && s.WrapText && s.GroupId == null && !s.Locked).ToArray();
			int centers = 0, alternate = 0, count = 0;
			foreach (var target in targets)
			{
				SelectAnnot(null);
				var point = ToDip(Middle(target));
				if (HitTestAnnot(point) == target) centers++;
				else
				{
					var points = from x in new[] { .25, .5, .75 } from y in new[] { .25, .5, .75 }
						select ToDip(AnnotationPlacement.Rotate(target.Pts[0].Offset(
							target.TextBoxMinWidth * x, target.TextBoxHeight * y), target.Pts[0], target.Rotation));
					if (!points.Any(p => HitTestAnnot(p) == target)) { missed++; continue; }
					point = points.First(p => HitTestAnnot(p) == target);
					alternate++;
				}
				string where = $"page {page + 1} edit {count + 1}";
				RegionCheck(OpenAnnotationPropertiesAt(point) && _inlineTextSpec == target &&
					_inlineTextEditor?.TextWrapping == TextWrapping.Wrap, "wrapped editor " + where);
				RegionCheck(PropMarkupType.Text == AnnotationName(target), "type " + where);
				double width = target.TextBoxMinWidth;
				string value = (target.Text ?? "").TrimEnd() + " QA";
				SetInlineText(value);
				FinishInlineText();
				RegionCheck(target.Text == value && target.TextOutline?.Count > 0 &&
					Math.Abs(target.TextBoxWidth.GetValueOrDefault() - width) < .01, "commit " + where);
				if (!Fits(target)) clipped++;
				edits.Add((page, target.Id, value, width));
				count++;
				if (count % 6 == 0) await Task.Delay(10);
			}
			pages.Add(new { Page = page + 1, Groups = labels.Length, labelHits, Frames = targets.Length,
				Leaders = targets.Count(a => a.HasCallout), centers, alternate, Edited = count });
			File.WriteAllText(Path.Combine(directory, "hits.json"), JsonSerializer.Serialize(new { pages, missed, clipped }));
		}
		await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "prepare document save");
		RegionCheck(edits.Count > 0 && await SaveCurrentPdfAsync(), "save all text edits");
		using (await PdfiumGate.EnterAsync())
		{
			using var reopened = new PdfDocument(pdf);
			var read = AnnotPdfReader.Read(reopened);
			foreach (var edit in edits)
			{
				var text = read[edit.Page].Single(s => s.Id == edit.Id);
				RegionCheck(text.Text == edit.Value && text.WrapText && text.TextOutline?.Count > 0 &&
					Math.Abs(text.TextBoxWidth.GetValueOrDefault() - edit.Width) < .01 && Fits(text),
					"recover edited frame on page " + (edit.Page + 1));
			}
		}
		RegionCheck(missed == 0 && clipped == 0, "check missed selections and clipping");
		File.WriteAllText(log, JsonSerializer.Serialize(new { Passed = true, Edits = edits.Count, pages, missed, clipped }));

		static PdfPoint Middle(AnnotSpec s) => new((s.Pts[0].X + s.Pts[1].X) / 2, (s.Pts[0].Y + s.Pts[1].Y) / 2);
		static bool Fits(AnnotSpec s) => FormattedTextOutlineProvider.Get(s) is { } outline &&
			outline.Polys.SelectMany(p => p).All(p => p.X <= s.TextBoxWidth + .5 && p.Y <= s.TextBoxHeight + .5);
	}
}
#endif
