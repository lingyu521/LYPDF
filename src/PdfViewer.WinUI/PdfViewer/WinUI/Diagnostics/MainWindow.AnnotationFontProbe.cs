using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media.Imaging;
using PdfViewer.Annotations;
using PdfViewer.Services.Annotations;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunAnnotationFontProbeAsync(string directory)
	{
		var rows = new List<object>();
		var real = new List<object>();
		int roundtrip = 0;
		var result = Path.Combine(directory, "annotation-fonts.json");
		try
		{
			var path = Path.Combine(directory, "font-sample.pdf");
			await Task.Run(() => PdfBlankDocument.WriteNew(path, 400, 330, 1));
			RegionCheck(await OpenPdfAsync(path), "open isolated font fixture");
			SetContinuousReading(false);
			GoToFitPage(0);
			await WaitForTextProbeLayoutAsync();
			foreach (var kind in new[] { AnnotationCallout.None, AnnotationCallout.Arrow, AnnotationCallout.Cloud })
			foreach (var family in new[] { "KaiTi", "SimSun", "NSimSun", "SimHei", "Microsoft YaHei", "Arial", "Times New Roman", "Segoe UI", "Consolas", "FangSong", "missing", "uniform", "mixed", "legacy" })
			{
				bool mixed = family == "mixed";
				bool imported = family == "KaiTi" || family == "SimSun";
				var a = new AnnotSpec
				{
					Type = "text", Text = "校舍楼梯 Ab12", FontFamily = mixed ? "KaiTi" : family == "uniform" ? "SimHei" : family == "legacy" ? "Arial" : family,
					FontSize = 24, Color = 0xFF00BA00, Callout = kind,
					CalloutStrokeColor = 0xFF3165AA, CalloutCloudStrokeColor = 0xFF3165AA,
					TextFrame = true, TextFrameColor = 0xFF3165AA, TextBoxMinWidth = 226, TextBoxMinHeight = 48,
					TextWrapLineScale = imported && kind != AnnotationCallout.None ? 1.25 : 0,
					TextRuns = mixed ? [new(2, 2, "SimHei", 19), new(5, 4, "Arial", 22)] : family == "uniform" ? [new(0, 9, "楷体", 21)] : null,
					Pts = [new(108, 92), new(334, 140)]
				};
				if (kind != AnnotationCallout.None) a.Pts.AddRange([new(80, 116), new(25, 195)]);
				if (kind == AnnotationCallout.Cloud) a.Pts.Add(new(86, 245));
				RegionCheck(RegenerateText(a), "generate text outline");
				if (family == "legacy")
				{
					var legacy = TextOutlineProvider.Get(a.Text, "Arial", 24)!;
					a.TextOutline = TextContours(a, legacy);
				}
				if (imported) { a.TextOutline = null; a.TextContentHeight = a.TextContentWidth = null; }
				var contours = a.TextOutline;
				var runs = a.TextRuns;
				int undo = _undo.UndoCount;
				AnnotsHere.Add(a);
				RebuildAnnotLayer();
				var before = await GreenInkBandsAsync(null);
				SelectAnnot(a);
				var panelFont = PropTextFont.SelectedItem as string;
				var panelSize = PropTextSize.Value;
				SelectAnnot(null);
				await Capture("read");
				RegionCheck(OpenAnnotationPropertiesAt(ToDip(new PdfPoint(146, 107))), "double-click text");
				var during = await GreenInkBandsAsync(null);
				await Capture("edit");
				var editor = _inlineTextEditor!;
				var formats = ReadInlineRuns(GetInlineText());
				var commandFont = PropTextFont.SelectedItem;
				FinishInlineText();
				RegionCheck(ReferenceEquals(contours, a.TextOutline) && ReferenceEquals(runs, a.TextRuns) && _undo.UndoCount == undo,
					"visiting an annotation does not rewrite its appearance or create undo history");
				rows.Add(new { kind = kind.ToString(), family, before, during, formats, panelFont, panelSize, commandFont,
					control = editor.FontFamily.Source, editor.FontSize, zoom = _zoom, scale = RootGrid.XamlRoot.RasterizationScale });
				RegionCheck(before.Length == 1 && during.Length == 1 &&
					Math.Abs(before[0].Left - during[0].Left) <= 4 && Math.Abs(before[0].Right - during[0].Right) <= 4 &&
					Math.Abs(before[0].Top - during[0].Top) <= 4 && Math.Abs(before[0].Bottom - during[0].Bottom) <= 4,
					$"{kind} {family} reading and editor ink extents");
				RegionCheck(!editor.IsTextScaleFactorEnabled && panelFont == FormattedTextOutlineProvider.InstalledName(formats[0].FontFamily)
					&& Math.Abs(panelSize - formats[0].FontSize) <= .05, $"{kind} {family} effective property font");
				if (family is "Arial" or "Times New Roman" or "Segoe UI" or "Consolas" or "legacy")
					RegionCheck(formats.Count == 2 && formats[0].FontFamily == "Microsoft YaHei" && formats[0].Length == 4 &&
						formats[1].FontFamily == a.FontFamily, "only the missing Chinese glyphs take the fallback");
				if (mixed) RegionCheck(formats.Count == 4 && formats[1] == new TextFormatRun(2, 2, "SimHei", 19) &&
					formats[3] == new TextFormatRun(5, 4, "Arial", 22), "explicit mixed runs and gaps survive template load");
				SelectAnnot(null);
				AnnotsHere.Remove(a);
				RebuildAnnotLayer();
				async Task Capture(string mode)
				{
					var bitmap = new RenderTargetBitmap();
					await bitmap.RenderAsync(ContentHost);
					var bytes = (await bitmap.GetPixelsAsync()).ToArray();
					File.WriteAllBytes(Path.Combine(directory, $"{kind}-{family}-{mode}.png"),
						await NativeAnnotationClipboard.EncodePngAsync(bytes, bitmap.PixelWidth, bitmap.PixelHeight, 96, 96));
				}
			}
			var saved = new List<AnnotSpec>();
			foreach (var kind in new[] { AnnotationCallout.None, AnnotationCallout.Arrow, AnnotationCallout.Cloud })
			{
				double top = 30 + (int)kind * 87;
				var a = new AnnotSpec { Type = "text", Text = "中文ABC", Callout = kind, FontFamily = "SimHei", FontSize = 18,
					TextFrame = true, Pts = [new(110, top), new(320, top + 48)] };
				if (kind != AnnotationCallout.None) a.Pts.AddRange([new(82, top + 10), new(30, top + 35)]);
				if (kind == AnnotationCallout.Cloud) a.Pts.Add(new(72, top + 68));
				RegionCheck(RegenerateText(a), "create an editable sample");
				CommitSpec(a);
				BeginInlineText(a);
				await RegionWaitAsync(() => _inlineTextEditor?.IsLoaded == true, "load font editing control");
				var selection = _inlineTextEditor!.Document.Selection;
				selection.SetRange(0, 5);
				ChangeTextFormat("Arial", 21);
				selection.SetRange(5, 5);
				selection.SetText(Microsoft.UI.Text.TextSetOptions.None, "D");
				FinishInlineText();
				RegionCheck(a.Text == "中文ABCD" && a.TextRuns is { Count: 2 } written &&
					written[0].FontFamily == "Microsoft YaHei" && written[0].Length == 2 &&
					written[1] == new TextFormatRun(2, 4, "Arial", 21), $"change font and insert text in {kind}");
				saved.Add(a);
			}
			await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "ready to save fonts");
			RegionCheck(await SaveCurrentPdfAsync() && await OpenPdfAsync(path, forceReload: true), "save and reopen font fixture");
			foreach (var expected in saved)
			{
				var found = AnnotsHere.Single(a => a.Id == expected.Id);
				RegionCheck(found.Callout == expected.Callout && found.Text == expected.Text &&
					found.TextRuns!.SequenceEqual(expected.TextRuns!) && found.TextOutline is { Count: > 0 }, "roundtrip font runs");
				BeginInlineText(found);
				await RegionWaitAsync(() => _inlineTextEditor?.IsLoaded == true, "load reopened editor");
				RegionCheck(ReadInlineRuns(GetInlineText()).SequenceEqual(expected.TextRuns!), "reopen mixed text in editor");
				FinishInlineText();
				roundtrip++;
			}

			// Optional local drawing copy. Record style and counts only, never its
			// content or page images. Do not write back to the drawing.
			string source = Path.Combine(directory, "font-source.pdf");
			if (File.Exists(source))
			{
				RegionCheck(await OpenPdfAsync(source), "open drawing copy");
				SetContinuousReading(false);
				var samples = _annotsByPage.SelectMany(page => page.Value
					.Where(a => a.Type == "text" && !a.Locked && !string.IsNullOrWhiteSpace(a.Text))
					.Select(a => (Page: page.Key, Spec: a)))
					.GroupBy(x => new { x.Spec.Callout, x.Spec.FontFamily, x.Spec.FontSize, x.Spec.WrapText }).ToArray();
				RegionCheck(samples.Length > 0, "drawing contains editable text");
				foreach (var group in samples)
				{
					var (page, item) = group.First();
					if (_page != page) GoToFitPage(page);
					await RegionWaitAsync(() => _page == page && AnnotsHere.Contains(item), "drawing page selected");
					int undo = _undo.UndoCount;
					var original = item.TextRuns;
					var contours = item.TextOutline;
					BeginInlineText(item);
					await RegionWaitAsync(() => _inlineTextEditor?.IsLoaded == true, "drawing annotation editor");
					var displayed = ReadInlineRuns(GetInlineText());
					var expected = AnnotationTypeface.Resolve(item);
					bool matches = displayed.Count > 0 && displayed.All(run => expected.Any(r =>
						r.Start <= run.Start && r.Start + r.Length >= run.Start + run.Length &&
						FormattedTextOutlineProvider.InstalledName(r.FontFamily) == FormattedTextOutlineProvider.InstalledName(run.FontFamily) &&
						Math.Abs(r.FontSize - run.FontSize) <= 0.05));
					FinishInlineText();
					real.Add(new { group.Key, Count = group.Count(), matches, Runs = displayed.Count });
					RegionCheck(matches && _undo.UndoCount == undo && ReferenceEquals(item.TextRuns, original) &&
						ReferenceEquals(item.TextOutline, contours), "drawing typeface, size and no-op edit");
				}
			}
			File.WriteAllText(result, JsonSerializer.Serialize(new { Passed = true, rows, roundtrip, real }));
			Environment.Exit(0);
		}
		catch (Exception ex)
		{
			File.WriteAllText(result, JsonSerializer.Serialize(new { Passed = false, Error = ex.ToString(), rows, real, roundtrip }));
			Environment.Exit(1);
		}
	}
}
