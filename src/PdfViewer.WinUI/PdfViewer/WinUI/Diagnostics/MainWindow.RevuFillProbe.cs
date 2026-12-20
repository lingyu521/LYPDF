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
			var source=Path.Combine(directory, "markup-source.pdf");
			File.Copy(source, copy);
			RegionCheck(await OpenPdfAsync(copy), "open Revu fill fixture");
			SetContinuousReading(false);
			GoToFitPage(0);
			await WaitForTextProbeLayoutAsync();
			SetCursorMode(CursorMode.Select);
			SetAnnotTool(null);
			SelectPanelTab(3);
			// A bit per editable shape, in PDF order or in the order returned by Revu.
			string expected = Environment.GetEnvironmentVariable("LYPDF_REVU_FILL_STATES") ?? "101010";
			var shapes = AnnotsHere.Where(a => HasShapeFillProperties(a) && !a.Locked && a.HasFillContent).ToList();
			var ids = Environment.GetEnvironmentVariable("LYPDF_REVU_FILL_IDS")?.Split(',', StringSplitOptions.TrimEntries);
			if (ids != null)
			{
				RegionCheck(ids.Length == expected.Length && ids.All(id => id.Length != 0) &&
					ids.Distinct(StringComparer.Ordinal).Count() == ids.Length, "unique Revu fixture IDs");
				shapes = ids.Select(id => shapes.Single(a => a.Id == id)).ToList();
			}
			var width = Environment.GetEnvironmentVariable("LYPDF_REVU_FILL_WIDTH");
			var group = Environment.GetEnvironmentVariable("LYPDF_REVU_LABEL_IDS")?.Split(',', StringSplitOptions.TrimEntries);
			object? groupResult = null;
			if (group != null)
			{
				RegionCheck(group.Length == 2 && group[0] != group[1], "expected two group members");
				var oval = AnnotsHere.Single(a => a.Id == group[0]);
				var label = AnnotsHere.Single(a => a.Id == group[1]);
				RegionCheck(oval.Type == "ellipse" && label.Type == "text" && !string.IsNullOrEmpty(oval.GroupId)
					&& label.GroupId == oval.GroupId && AnnotsHere.Count(a => a.GroupId == oval.GroupId) == 2,
					"Revu text and ellipse belong to one group");
				int before = _undo.UndoCount;
				double incoming = double.Parse(Environment.GetEnvironmentVariable("LYPDF_REVU_LABEL_WIDTH")!,
					System.Globalization.CultureInfo.InvariantCulture);
				RegionCheck(Math.Abs(oval.Thickness - incoming) < .001 &&
					label.Text == Environment.GetEnvironmentVariable("LYPDF_REVU_LABEL_TEXT"), "read external edits");
				RegionCheck(EnterAnnotationGroupEditing(oval), "edit ellipse within group");
				ApplyThicknessMm(oval, (incoming + 1) * 25.4 / 72);
				RegionCheck(_undo.UndoCount == before + 1 && Math.Abs(oval.Thickness - incoming - 1) < .001,
					"one history entry for a group member");
				ExitAnnotationGroupEditing();
				await _undo.UndoAsync();
				RegionCheck(Math.Abs(oval.Thickness - incoming) < .001, "undo member edit");
				await _undo.RedoAsync();
				RegionCheck(Math.Abs(oval.Thickness - incoming - 1) < .001 && label.GroupId == oval.GroupId, "redo member edit");
				groupResult = new { oval.GroupId, label.Text, oval.Color, incoming, oval.Thickness };
			}
			RegionCheck(expected.Length > 0 && shapes.Count == expected.Length && expected.All(c => c is '0' or '1'),
				"all Revu fills are editable");
			var originals = shapes.Select(a => (a.Id, a.FillStyle, a.FillColor, a.HatchColor, a.FillOpacity)).ToArray();
			for (int i = 0; i < shapes.Count; ++i)
			{
				var shape = shapes[i];
				bool initial = expected[i] == '1';
				SelectAnnot(shape);
				state.Add(new { shape.Id, shape.Type, shape.Thickness, shape.IsFillHighlight, shape.FillStyle, shape.FillOpacity,
					Checked = PropFillHighlight.IsChecked, Enabled = PropFillHighlight.IsEnabled });
				RegionCheck(PropFillHighlight.IsEnabled && PropFillGroup.Visibility == Visibility.Visible,
					"Revu fill checkbox is available");
				Check(shape, i, initial);
				if (i == 0) await Capture("before");
				int depth = _undo.UndoCount;
				PropFillHighlight.IsChecked = !initial;
				RegionCheck(_undo.UndoCount == depth+1, "only one history entry");
				ApplyFillHighlight(!initial);
				RegionCheck(_undo.UndoCount == depth+1, "no new history on identical value");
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
			RegionCheck(File.ReadAllBytes(copy).SequenceEqual(File.ReadAllBytes(source)), "no premature disk write");
			RegionCheck(await SaveCurrentPdfAsync(), "save highlight changes");
			if (ids != null)
			{
				int last = originals.Length - 1;
				await _undo.UndoAsync();
				var savedMark = AnnotsHere.Single(a => a.Id == originals[last].Id);
				SelectAnnot(savedMark);
				await RegionWaitAsync(() => !_stylePresentationQueued, "undo after save");
				Check(savedMark, last, expected[last] == '1');
				await _undo.RedoAsync();
				savedMark = AnnotsHere.Single(a => a.Id == originals[last].Id);
				SelectAnnot(savedMark);
				await RegionWaitAsync(() => !_stylePresentationQueued, "redo after save");
				Check(savedMark, last, expected[last] == '0');
			}
			RegionCheck(await OpenPdfAsync(copy, forceReload: true), "reopen highlight edits");
			for (int i = 0; i < originals.Length; ++i)
			{
				var mark = AnnotsHere.Single(a => a.Id == originals[i].Id);
				SelectAnnot(mark);
				Check(mark, i, expected[i] == '0');
			}
			if (group != null)
			{
				var oval = AnnotsHere.Single(a => a.Id == group[0]);
				var label = AnnotsHere.Single(a => a.Id == group[1]);
				RegionCheck(!string.IsNullOrEmpty(oval.GroupId) && oval.GroupId == label.GroupId &&
					label.Text == Environment.GetEnvironmentVariable("LYPDF_REVU_LABEL_TEXT") &&
					Math.Abs(oval.Thickness - double.Parse(Environment.GetEnvironmentVariable("LYPDF_REVU_LABEL_WIDTH")!,
						System.Globalization.CultureInfo.InvariantCulture) - 1) < .001, "group survives save and reload");
			}
			File.WriteAllText(report, JsonSerializer.Serialize(new { Passed = true, state, expected, groupResult }));
			Environment.Exit(0);

			void Check(AnnotSpec mark, int index, bool on)
			{
				var original = originals[index];
				if (width != null)
					RegionCheck(Math.Abs(mark.Thickness - double.Parse(width, System.Globalization.CultureInfo.InvariantCulture)) < .001,
						$"shape {index} retains Revu line width");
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
