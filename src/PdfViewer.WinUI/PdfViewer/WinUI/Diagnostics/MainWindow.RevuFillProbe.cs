using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using PdfViewer.Annotations;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunRevuFillProbeAsync(string directory)
	{
		string report = Path.Combine(directory, "highlight.json");
		string copy = Path.Combine(directory, "edited.pdf");
		var state = new List<object>();
		try
		{
			File.Copy(Path.Combine(directory, "markup-source.pdf"), copy);
			RegionCheck(await OpenPdfAsync(copy), "open Revu fill fixture");
			SetContinuousReading(false);
			GoToFitPage(0);
			await WaitForTextProbeLayoutAsync();
			SetCursorMode(CursorMode.Select);
			SetAnnotTool(null);
			SelectPanelTab(3);
			// A bit per editable shape, in PDF order, supplied independently of the reader.
			string expected = Environment.GetEnvironmentVariable("LYPDF_REVU_FILL_STATES") ?? "101010";
			var shapes = AnnotsHere.Where(a => HasShapeFillProperties(a) && !a.Locked && a.HasFillContent).ToList();
			RegionCheck(expected.Length > 0 && shapes.Count == expected.Length && expected.All(c => c is '0' or '1'),
				"all Revu fills are editable");
			var originals = shapes.Select(a => (a.Id, a.FillStyle, a.FillColor, a.HatchColor, a.FillOpacity)).ToArray();
			for (int i = 0; i < shapes.Count; ++i)
			{
				var shape = shapes[i];
				bool initial = expected[i] == '1';
				SelectAnnot(shape);
				state.Add(new { shape.Id, shape.Type, shape.IsFillHighlight, shape.FillStyle, shape.FillOpacity,
					Checked = PropFillHighlight.IsChecked, Enabled = PropFillHighlight.IsEnabled });
				RegionCheck(PropFillHighlight.IsEnabled && PropFillGroup.Visibility == Visibility.Visible,
					"Revu fill checkbox is available");
				Check(shape, i, initial);
				if (i == 0) await Capture("before");
				PropFillHighlight.IsChecked = !initial;
				await RegionWaitAsync(() => !_stylePresentationQueued, "change highlight");
				Check(shape, i, !initial);
				if (i == 0) await Capture("after");
				await _undo.UndoAsync();
				SelectAnnot(shape);
				await RegionWaitAsync(() => !_stylePresentationQueued, "undo highlight");
				Check(shape, i, initial);
				await _undo.RedoAsync();
				SelectAnnot(shape);
				await RegionWaitAsync(() => !_stylePresentationQueued, "redo highlight");
				Check(shape, i, !initial);
			}
			await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "wait for document reads");
			RegionCheck(await SaveCurrentPdfAsync(), "save highlight changes");
			RegionCheck(await OpenPdfAsync(copy, forceReload: true), "reopen highlight edits");
			for (int i = 0; i < originals.Length; ++i)
			{
				var mark = AnnotsHere.Single(a => a.Id == originals[i].Id);
				SelectAnnot(mark);
				Check(mark, i, expected[i] == '0');
			}
			File.WriteAllText(report, JsonSerializer.Serialize(new { Passed = true, state, expected }));
			Environment.Exit(0);

			void Check(AnnotSpec mark, int index, bool on)
			{
				var original = originals[index];
				RegionCheck(mark.IsFillHighlight == on && PropFillHighlight.IsChecked == on &&
					mark.FillStyle == original.FillStyle && mark.FillColor == original.FillColor &&
					mark.HatchColor == original.HatchColor && Math.Abs(mark.FillOpacity - original.FillOpacity) < .00001,
					$"shape {index} highlight {on} independent of fill, pattern and opacity");
			}
		}
		catch (Exception ex)
		{
			File.WriteAllText(report, JsonSerializer.Serialize(new { Passed = false, state, Error = ex.ToString() }));
			Environment.Exit(1);
		}

		async Task Capture(string name)
		{
			RootGrid.UpdateLayout();
			await Task.Delay(120);
			var bitmap = new RenderTargetBitmap();
			await bitmap.RenderAsync(SidePanel);
			File.WriteAllBytes(Path.Combine(directory, name + ".png"), await NativeAnnotationClipboard.EncodePngAsync(
				(await bitmap.GetPixelsAsync()).ToArray(), bitmap.PixelWidth, bitmap.PixelHeight, 96, 96));
		}
	}
}
