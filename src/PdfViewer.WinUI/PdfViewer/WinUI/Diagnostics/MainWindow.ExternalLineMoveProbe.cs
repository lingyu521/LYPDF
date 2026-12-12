#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task VerifyExternalLineMoveAsync(string directory, string log)
	{
		string input = Path.Combine(directory, "external-line-move-input.pdf");
		string output = Path.Combine(directory, "external-line-moved.pdf");
		byte[] originalHash = SHA256.HashData(File.ReadAllBytes(input));
		File.Copy(input, output, overwrite: true);
		await OpenRevuShapeProbeDocumentAsync(output);
		await RegionWaitAsync(() => _doc?.LoadedExternalAnnotations is { Count: > 0 } && AnnotationOrderAvailable,
			"load the untouched external annotation inventory");
		var original = _doc!.LoadedExternalAnnotations!.ToArray();
		var cases = original.Where(item => item.CanTranslateAsWhole && !item.IsLocked && item.LineEndpoints != null).ToArray();
		RegionCheck(cases.Length > 0, "find native lines whose whole-object appearance can be translated");
		var offsets = new Dictionary<(int Page, int Index), PdfPoint>();
		var results = new List<object>();

		foreach (var item in cases)
		{
			var (start, end) = item.LineEndpoints!.Value;
			string id = $"page {item.Page + 1}, slot {item.Index}";
			GoToFitPage(item.Page);
			await RegionWaitAsync(() => _page == item.Page && AnnotationOrderAvailable, $"activate {id}");
			var motion = new PdfPoint(13.25, 10.5);
			var origin = ToDip(new((start.X + end.X) / 2, (start.Y + end.Y) / 2));
			var target = ToDip(new((start.X + end.X) / 2 + motion.X, (start.Y + end.Y) / 2 + motion.Y));
			PdfDocument before = _doc!;

			if (offsets.Count == 0)
			{
				SetCursorMode(CursorMode.Hand);
				ClearExternalPointerSelection();
				RegionCheck(!TryBeginExternalLineMove(origin, null), "an unselected line still lets the Hand tool pan");
				await PickExternalAnnotationFromHandAsync(origin);
				RegionCheck(ExternalPointerMarkup?.Index == item.Index, "Hand click selects the original native line");
				RegionCheck(TryBeginExternalLineMove(origin, ExternalPointerMarkup) && UpdateGeomDrag(target),
					"Hand can drag the previously selected native line");
				RegionCheck(CancelGeomDrag() && ExternalPointerMarkup?.Index == item.Index &&
					ReferenceEquals(before, _doc) && !_s.HasUnsavedChanges,
					"cancelling the drag retains selection without mutating the PDF");
				RegionCheck(TryBeginExternalLineMove(origin, ExternalPointerMarkup) &&
					await FinishExternalLineMoveAsync(target), "Hand commits a whole-object movement");
				await CheckSelection(item, motion, "Hand drag");
				await _undo.UndoAsync();
				await CheckSelection(item, default, "Hand undo");
				SetCursorMode(CursorMode.Select);
				before = _doc!;
			}

			RegionCheck(TryBeginExternalLineMove(origin, null) &&
				GeomDrag.ExternalLine == _geomDrag && ExternalPointerMarkup?.Index == item.Index,
				$"hit and select the original appearance at {id}");
			RegionCheck(!await FinishExternalLineMoveAsync(origin) && ReferenceEquals(before, _doc),
				$"a click alone leaves geometry intact at {id}");
			RegionCheck(TryBeginExternalLineMove(origin, null) && UpdateGeomDrag(target) &&
				_externalPointerFrame is { } frame &&
				CloseExternalMoveNumber(Canvas.GetLeft(frame), ViewportZoomMath.PtToDip(item.Area.X + motion.X)) &&
				CloseExternalMoveNumber(Canvas.GetTop(frame), ViewportZoomMath.PtToDip(item.Area.Y + motion.Y)),
				$"show the destination outline before publishing {id}");
			RegionCheck(await FinishExternalLineMoveAsync(target) && _s.HasUnsavedChanges &&
				!ReferenceEquals(before, _doc) && _undo.CanUndo, $"commit one native translation at {id}");
			await CheckSelection(item, motion, "drag");
			await _undo.UndoAsync();
			await CheckSelection(item, default, "undo");
			await _undo.RedoAsync();
			await CheckSelection(item, motion, "redo");
			offsets.Add((item.Page, item.Index), motion);
			results.Add(new { item.Page, item.Index, item.Subject, DeltaX = motion.X, DeltaY = motion.Y });
		}

		RegionCheck(originalHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(output))),
			"native translations remain pending until Save");
		await RegionWaitAsync(() => _s.BookmarkReadOperations == 0 && AnnotationOrderAvailable, "ready to save native moves");
		RegionCheck(await SaveCurrentPdfAsync() && !_s.HasUnsavedChanges, "save the native moves with the normal save command");
		await CloseSessionAsync(_s, activateAfter: true);
		await OpenRevuShapeProbeDocumentAsync(output);
		await RegionWaitAsync(() => _doc?.LoadedExternalAnnotations?.Count == original.Length,
			"load the same native annotation slots after reopening");
		foreach (var item in original)
		{
			var actual = _doc!.LoadedExternalAnnotations!.Single(mark => mark.Page == item.Page && mark.Index == item.Index);
			RegionCheck(ExternalMoveMatches(item, actual, offsets.GetValueOrDefault((item.Page, item.Index))),
				$"preserve geometry and native properties after reopen at page {item.Page + 1}, slot {item.Index}");
		}
		RegionCheck(originalHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(input))), "leave the source PDF unchanged");
		File.WriteAllText(log, JsonSerializer.Serialize(new
		{
			Passed = true, File = output, OriginalSHA256 = Convert.ToHexString(originalHash),
			Cases = results, NativeInventory = original.Length, Pointer = true, HandMoveAndCancel = true,
			UndoRedo = true, SaveAndReopen = true
		}, new JsonSerializerOptions { WriteIndented = true }));

		async Task CheckSelection(ExternalPdfAnnotation item, PdfPoint delta, string phase)
		{
			await RegionWaitAsync(() => _doc?.LoadedExternalAnnotations?.Count == original.Length &&
				ExternalPointerMarkup is { } selected && selected.Index == item.Index &&
				ExternalMoveMatches(item, selected, delta) && AnnotationOrderAvailable,
				$"retain geometry and selection after {phase} at page {item.Page + 1}, slot {item.Index}");
		}
	}

	private static bool ExternalMoveMatches(ExternalPdfAnnotation original, ExternalPdfAnnotation actual, PdfPoint delta)
	{
		if (!CloseExternalMoveNumber(original.Area.X + delta.X, actual.Area.X) ||
			!CloseExternalMoveNumber(original.Area.Y + delta.Y, actual.Area.Y) ||
			!CloseExternalMoveNumber(original.Area.Width, actual.Area.Width) ||
			!CloseExternalMoveNumber(original.Area.Height, actual.Area.Height))
			return false;
		if (original.LineEndpoints is { } before)
		{
			if (actual.LineEndpoints is not { } after ||
				!CloseExternalMoveNumber(before.Start.X + delta.X, after.Start.X) ||
				!CloseExternalMoveNumber(before.Start.Y + delta.Y, after.Start.Y) ||
				!CloseExternalMoveNumber(before.End.X + delta.X, after.End.X) ||
				!CloseExternalMoveNumber(before.End.Y + delta.Y, after.End.Y))
				return false;
		}
		return original with { Area = actual.Area, LineEndpoints = actual.LineEndpoints } == actual;
	}

	private static bool CloseExternalMoveNumber(double expected, double actual) => Math.Abs(expected - actual) <= .04;

	private async Task VerifyExternalLineEndpointsAsync(string directory, string log)
	{
		string input = Path.Combine(directory, "external-line-endpoints-input.pdf");
		string output = Path.Combine(directory, "external-line-endpoints-edited.pdf");
		byte[] originalHash = SHA256.HashData(File.ReadAllBytes(input));
		File.Copy(input, output, overwrite: true);
		await OpenRevuShapeProbeDocumentAsync(output);
		await RegionWaitAsync(() => _doc?.LoadedExternalAnnotations is { Count: > 0 } && AnnotationOrderAvailable,
			"load native annotation editing capabilities");
		SetCursorMode(CursorMode.Select);
		MenuSnapContent.IsChecked = false;
		_gridSnapEnabled = false;

		var original = _doc!.LoadedExternalAnnotations!.ToArray();
		string[] rails = ["Double", "Road", "Tracks"];
		string[] graphics = ["Fenceline Circle", "Fenceline Square", "Insulation", "Zig Zag"];
		string[] labels = ["Gas", "Hot Water"];
		string? phase = Environment.GetEnvironmentVariable("LYPDF_EXTERNAL_LINE_ENDPOINT_PROFILE");
		string[] covered = phase switch
		{
			"graphics" => graphics,
			"extended" => [..graphics, ..labels],
			_ => rails
		};
		var eligible = original.Where(item => item.CanEditLineEndpoints).ToArray();
		var cases = eligible.Where(item => covered.Contains(item.StyledLineName, StringComparer.Ordinal)).ToArray();
		RegionCheck(cases.Select(item => item.StyledLineName).Order(StringComparer.Ordinal)
			.SequenceEqual(covered.Order(StringComparer.Ordinal)), "enable the expected native endpoint styles");
		if (phase is "graphics" or "extended")
		{
			RegionCheck(eligible.Length == rails.Length + covered.Length &&
				rails.All(name => eligible.Any(item => item.StyledLineName == name)),
				"retain support for all previously verified endpoint profiles");
		}
		RegionCheck(original.Count(item => item.CanTranslateAsWhole) == 9, "retain whole-object moves for all nine styles");
		var changed = new List<ExternalPdfAnnotation>();
		for (int index = 0; index < cases.Length; index++)
		{
			var item = cases[index];
			var (start, end) = item.LineEndpoints!.Value;
			bool editStart = index % 2 == 0;
			var active = editStart ? start : end;
			var other = editStart ? end : start;
			var target = new PdfPoint(active.X + .14 * (other.X - active.X),
				active.Y + .14 * (other.Y - active.Y) + (index == 1 ? 22 : -18));
			var expected = editStart ? (target, end) : (start, target);
			GoToFitPage(item.Page);
			await RegionWaitAsync(() => _page == item.Page && AnnotationOrderAvailable, "activate the line page");
			var before = _doc!;
			var live = before.LoadedExternalAnnotations!.Single(row => row.Page == item.Page && row.Index == item.Index);
			SetExternalPointerMarkup(before, live);
			RegionCheck(_externalLineStartHandle != null && _externalLineEndHandle != null, "draw both endpoint handles");
			var pointer = ToDip(active);
			var moved = ToDip(target);
			bool BeginEdit() => TryBeginExternalLineMove(pointer, ExternalPointerMarkup) && ExternalLineEndpointEditActive;
			RegionCheck(BeginEdit() && UpdateGeomDrag(moved) && _externalLineGuide?.Visibility == Visibility.Visible,
				$"use the endpoint preview for {item.StyledLineName}");
			RegionCheck(CancelGeomDrag() && _externalLineGuide?.Visibility == Visibility.Collapsed &&
				ReferenceEquals(_doc, before) && SameEndpoints(ExternalPointerMarkup!, (start, end)),
				$"cancel restores the exact endpoints of {item.StyledLineName}");
			RegionCheck(BeginEdit() && UpdateGeomDrag(moved) && await FinishExternalLineMoveAsync(moved),
				$"commit the endpoint drag for {item.StyledLineName}");
			await WaitSelection(expected, "drag");
			await _undo.UndoAsync();
			await WaitSelection((start, end), "undo");
			await _undo.RedoAsync();
			await WaitSelection(expected, "redo");
			changed.Add(ExternalPointerMarkup!);

			async Task WaitSelection((PdfPoint Start, PdfPoint End) ends, string phase)
			{
				await RegionWaitAsync(() => ExternalPointerMarkup is { } selected && selected.Index == item.Index &&
					selected.CanEditLineEndpoints && selected.StyledLineName == item.StyledLineName &&
					SameEndpoints(selected, ends) && AnnotationOrderAvailable, $"{phase} {item.StyledLineName}");
			}
		}

		RegionCheck(originalHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(output))), "keep the disk PDF until Save");
		await RegionWaitAsync(() => _s.BookmarkReadOperations == 0 && AnnotationOrderAvailable, "ready to save endpoint edits");
		RegionCheck(await SaveCurrentPdfAsync() && !_s.HasUnsavedChanges, "save the new native endpoint geometry");
		await CloseSessionAsync(_s, activateAfter: true);
		await OpenRevuShapeProbeDocumentAsync(output);
		await RegionWaitAsync(() => _doc?.LoadedExternalAnnotations?.Count == original.Length, "read the saved annotation inventory");
		foreach (var edited in changed)
		{
			var reopened = _doc!.LoadedExternalAnnotations!.Single(row => row.Page == edited.Page && row.Index == edited.Index);
			RegionCheck(reopened.CanEditLineEndpoints && reopened.StyledLineName == edited.StyledLineName &&
				SameEndpoints(reopened, edited.LineEndpoints!.Value), $"reopen editable {edited.StyledLineName}");
		}
		RegionCheck(originalHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(input))), "keep the source PDF unchanged");
		File.WriteAllText(log, JsonSerializer.Serialize(new
		{
			Passed = true, File = output, OriginalSHA256 = Convert.ToHexString(originalHash),
			Cases = changed.Select(item => new { item.Page, item.Index, item.StyledLineName, item.LineEndpoints }),
			NativeInventory = original.Length, Cancel = true, UndoRedo = true, SaveAndReopen = true
		}, new JsonSerializerOptions { WriteIndented = true, IncludeFields = true }));
	}

	private static bool SameEndpoints(ExternalPdfAnnotation row, (PdfPoint Start, PdfPoint End) ends) =>
		row.LineEndpoints is { } points &&
		CloseExternalMoveNumber(points.Start.X, ends.Start.X) && CloseExternalMoveNumber(points.Start.Y, ends.Start.Y) &&
		CloseExternalMoveNumber(points.End.X, ends.End.X) && CloseExternalMoveNumber(points.End.Y, ends.End.Y);
}
#endif
