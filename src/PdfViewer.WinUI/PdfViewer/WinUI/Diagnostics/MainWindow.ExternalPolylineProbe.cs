#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task VerifyExternalPolylineAsync(string directory, string log)
	{
		string input = Path.Combine(directory, "styled-polyline-input.pdf");
		string output = Path.Combine(directory, "styled-polyline-edited.pdf");
		byte[] originalHash = SHA256.HashData(File.ReadAllBytes(input));
		File.Copy(input, output, overwrite: true);
		await OpenRevuShapeProbeDocumentAsync(output);
		await RegionWaitAsync(() => _doc?.LoadedExternalAnnotations is { Count: > 0 } && AnnotationOrderAvailable,
			"load the external polyline inventory");
		MenuSnapContent.IsChecked = false;
		_gridSnapEnabled = false;
		var original = _doc!.LoadedExternalAnnotations!.ToArray();
		var styled = original.Where(mark => mark.Subtype == PdfiumNative.FPDF_ANNOT_POLYLINE &&
			!string.IsNullOrEmpty(mark.StyledLineName)).ToArray();
		RegionCheck(styled.Length == 9 && styled.All(mark => mark.CanTranslateAsWhole && mark.PolylineVertices?.Count == 6),
			"load all nine six-vertex Revu polylines without projecting them to simple solid strokes");
		string[] expectedStyles = (Environment.GetEnvironmentVariable("LYPDF_COMPLEX_POLYLINE_EXPECTED_STYLES") ??
			"Double|Road|Tracks|Fenceline Circle|Fenceline Square|Zig Zag|Insulation|Gas|Hot Water")
			.Split('|', StringSplitOptions.RemoveEmptyEntries);
		var editable = styled.Where(mark => mark.CanEditPolylineVertices).ToArray();
		RegionCheck(editable.Select(mark => mark.StyledLineName).Order(StringComparer.Ordinal)
			.SequenceEqual(expectedStyles.Order(StringComparer.Ordinal)), "provide handles for the expected vector styles");
		var results = new List<ExternalPdfAnnotation>();
		foreach (var item in editable)
		{
			GoToFitPage(item.Page);
			await RegionWaitAsync(() => _page == item.Page && AnnotationOrderAvailable, "activate the styled polyline page");
			var before = _doc!;
			var live = before.LoadedExternalAnnotations!.Single(mark => mark.Index == item.Index && mark.Page == item.Page);
			var points = live.PolylineVertices!;
			int index = 1 + results.Count % (points.Count - 2);
			var anchor = points[index];
			var destination = anchor.Offset(8 + results.Count % 3, results.Count % 2 == 0 ? -9 : 7);
			var expected = points.ToArray();
			expected[index] = destination;
			var pointer = ToDip(anchor);
			var moved = ToDip(destination);

			SetCursorMode(results.Count == 0 ? CursorMode.Hand : CursorMode.Select);
			SetExternalPointerMarkup(before, live);
			RegionCheck(_externalLineHandles.Count == points.Count, "show one handle per PDF vertex");
			bool BeginVertex() => TryBeginExternalLineMove(pointer, ExternalPointerMarkup) && ExternalLineEndpointEditActive;
			RegionCheck(BeginVertex() && UpdateGeomDrag(moved) &&
				_externalLineGuide is { Visibility: Visibility.Visible } guide && guide.Points.Count == points.Count,
				$"preview the vertex edit for {item.StyledLineName}");
			RegionCheck(CancelGeomDrag() && _externalLineGuide?.Visibility == Visibility.Collapsed &&
				ReferenceEquals(_doc, before) && SameVertices(ExternalPointerMarkup!, points),
				$"cancel the edit for {item.StyledLineName}");

			if (results.Count == 0)
			{
				var a = points[0];
				var b = points[1];
				var middle = new PdfPoint((a.X + b.X) / 2, (a.Y + b.Y) / 2);
				var translated = points.Select(p => p.Offset(15, 11)).ToArray();
				RegionCheck(TryBeginExternalLineMove(ToDip(middle), ExternalPointerMarkup) && !ExternalLineEndpointEditActive &&
					await FinishExternalLineMoveAsync(ToDip(middle.Offset(15, 11))), "translate the complete appearance in Hand mode");
				await CheckSelection(translated, "whole move");
				await _undo.UndoAsync();
				await CheckSelection(points, "whole move undo");
			}

			RegionCheck(BeginVertex() && UpdateGeomDrag(moved) && await FinishExternalLineMoveAsync(moved),
				$"commit the vertex edit for {item.StyledLineName}");
			await CheckSelection(expected, "edit");
			await _undo.UndoAsync();
			await CheckSelection(points, "undo");
			await _undo.RedoAsync();
			await CheckSelection(expected, "redo");
			results.Add(ExternalPointerMarkup!);

			async Task CheckSelection(IReadOnlyList<PdfPoint> wanted, string phase)
			{
				await RegionWaitAsync(() => ExternalPointerMarkup is { } selected && selected.Index == item.Index &&
					selected.StyledLineName == item.StyledLineName && selected.CanEditPolylineVertices &&
					SameVertices(selected, wanted) && AnnotationOrderAvailable, $"{phase} {item.StyledLineName}");
			}
		}

		RegionCheck(originalHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(output))), "preserve the on-disk file until Save");
		await RegionWaitAsync(() => _s.BookmarkReadOperations == 0 && AnnotationOrderAvailable, "ready to save all native edits");
		RegionCheck(await SaveCurrentPdfAsync() && !_s.HasUnsavedChanges, "save the native polyline edits");
		await CloseSessionAsync(_s, activateAfter: true);
		await OpenRevuShapeProbeDocumentAsync(output);
		await RegionWaitAsync(() => _doc?.LoadedExternalAnnotations?.Count == original.Length, "load the same annotations after reopen");
		foreach (var edited in results)
		{
			var reopened = _doc!.LoadedExternalAnnotations!.Single(mark => mark.Index == edited.Index && mark.Page == edited.Page);
			RegionCheck(reopened.StyledLineName == edited.StyledLineName && reopened.CanEditPolylineVertices &&
				SameVertices(reopened, edited.PolylineVertices!), $"reopen editable {edited.StyledLineName}");
		}
		RegionCheck(originalHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(input))), "preserve the input PDF");
		File.WriteAllText(log, JsonSerializer.Serialize(new
		{
			Passed = true, File = output, OriginalSHA256 = Convert.ToHexString(originalHash),
			Cases = results.Select(item => new { item.Page, item.Index, item.StyledLineName, item.PolylineVertices }),
			NativeInventory = original.Length, WholeMove = true, Cancel = true, UndoRedo = true, SaveAndReopen = true
		}, new JsonSerializerOptions { WriteIndented = true }));
	}

	private static bool SameVertices(ExternalPdfAnnotation mark, IReadOnlyList<PdfPoint> expected) =>
		mark.PolylineVertices is { } actual && actual.Count == expected.Count &&
		actual.Zip(expected, (a, b) => CloseExternalMoveNumber(a.X, b.X) &&
			CloseExternalMoveNumber(a.Y, b.Y)).All(match => match);
}
#endif
