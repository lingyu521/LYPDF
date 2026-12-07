using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PdfViewer.Drawings;
using PdfViewer.Ocr;

namespace PdfViewer.Services.Drawings;

public sealed partial class DrawingFolderService
{
	private static readonly string[] RenameFields =
		[DrawingFolderNameOptions.Discipline, "drawingNumber", "revision", "drawingTitle"];

	private sealed record FrameCandidate(DrawingInfoTemplate Template, DrawingFolderRow Row);

	private sealed record FrameReading(FrameCandidate Candidate, DrawingFolderRow Row, int Score);

	internal async Task<DrawingFolderBatch> RecognizeForRenameAsync(DrawingFolderScanOptions options,
		DrawingTemplateStore.Scheme scheme, OcrStrategy strategy, Func<string, CancellationToken, Task<byte[]>> readSource,
		Func<string, IDisposable> pinDirectory, IProgress<DrawingFolderProgress> progress, CancellationToken ct)
	{
		var available = scheme.Layouts.Where(layout => layout.State == DrawingTemplateStore.LayoutState.Ready)
			.Select(layout => layout.Template).OfType<DrawingInfoTemplate>()
			.Where(template => template.Fields.Any(field => field.Key == "drawingNumber") &&
				template.Fields.Any(field => field.Key == "drawingTitle")).ToArray();
		var scanned = await ScanCoreAsync(options, null, progress, ct, readSource, pinDirectory).ConfigureAwait(false);
		var rows = new List<DrawingFolderRow>(scanned.Rows.Count);
		foreach (var row in scanned.Rows)
		{
			ct.ThrowIfCancellationRequested();
			rows.Add(row.Included
				? await RecognizeFrameAsync(scanned, row, available, strategy, readSource, ct).ConfigureAwait(false)
				: row);
			progress.Report(new DrawingFolderProgress("read", rows.Count, scanned.Rows.Count, rows[^1], row.SourcePath));
		}

		var references = rows.Select(row => row.Template).OfType<DrawingFolderTemplateReference>().ToHashSet();
		var disciplines = available.Where(template => references.Contains(new DrawingFolderTemplateReference(template.Id, template.Revision)) &&
				FindDisciplineField(template) != null)
			.ToDictionary(template => new DrawingFolderTemplateReference(template.Id, template.Revision),
				template => FindDisciplineField(template)!);
		return PreviewNames(scanned with { Rows = rows }, new DrawingFolderNameOptions
		{
			Fields = RenameFields,
			Separator = "_"
		}, disciplines);
	}

	private async Task<DrawingFolderRow> RecognizeFrameAsync(DrawingFolderBatch batch, DrawingFolderRow row,
		IReadOnlyList<DrawingInfoTemplate> templates, OcrStrategy strategy,
		Func<string, CancellationToken, Task<byte[]>> readSource, CancellationToken ct)
	{
		var candidates = (from rotation in Enumerable.Range(0, 4)
			from template in templates
			let rotated = row with
			{
				ReadRotationQuarterTurns = rotation,
				Template = new DrawingFolderTemplateReference(template.Id, template.Revision),
				MatchRule = template.SharedLayout == null ? "paperAndText" : "sharedPhysicalAndText"
			}
			where template.SharedLayout is { } layout
				? SharedMatches(layout, rotated)
				: template.DefinitionPaper is { } paper && LegacyMatches(paper, rotated)
			orderby rotation, template.SharedLayout != null descending, template.UpdatedAt descending, template.Id
			select new FrameCandidate(template, rotated)).ToArray();
		if (candidates.Length == 0)
		{
			return row with { Status = DrawingFolderRowStatus.Unmatched, Included = false, Error = "templateRequired" };
		}

		byte[] bytes = await readSource(row.SourcePath, ct).ConfigureAwait(false);
		if (bytes.LongLength != row.SourceLength || Hash(bytes) != row.SourceSha256)
		{
			throw new IOException("sourceChanged: " + row.RelativePath);
		}
		var readings = strategy == OcrStrategy.ForceOcr
			? await ReadCandidatesAsync(candidates, strategy).ConfigureAwait(false)
			: await ReadCandidatesAsync(candidates, OcrStrategy.NativeOnly).ConfigureAwait(false);
		if (strategy == OcrStrategy.PreferNative)
		{
			var nativeBest = Best(readings);
			// When native text identifies the sheet, use OCR verification only on the best candidates.
			// Image-only sheets still get a full search across their matched orientations.
			var shortlist = nativeBest != null && DrawingInfoService.IsDrawingCode(nativeBest.Row.Value("drawingNumber"))
				? readings.Where(result => result.Score == nativeBest.Score).Select(result => result.Candidate)
				: candidates;
			readings = await ReadCandidatesAsync(shortlist, strategy).ConfigureAwait(false);
			if (Best(readings) == null && nativeBest != null)
			{
				readings = await ReadCandidatesAsync(candidates, strategy).ConfigureAwait(false);
			}
		}
		var best = Best(readings);
		if (best == null)
		{
			var partial = readings.OrderByDescending(result => result.Row.Fields.Count(field => !string.IsNullOrWhiteSpace(field.Value))).First();
			return partial.Row with { Status = DrawingFolderRowStatus.NeedsReview, Included = false,
				Error = partial.Row.Error.Length == 0 ? "unrecognizedDrawingName" : partial.Row.Error };
		}

		var recognized = best.Row;
		var warnings = recognized.Warnings.ToList();
		if (readings.Any(result => result.Score == best.Score && NameParts(result) != NameParts(best)))
			warnings.Add("ambiguousDrawingFrame");
		if (!DrawingInfoService.IsDrawingCode(recognized.Value("drawingNumber")))
			warnings.Add("drawingNumberFormatReview");
		if (FindDisciplineField(best.Candidate.Template) is not { } discipline || string.IsNullOrWhiteSpace(recognized.Value(discipline.Key)))
			warnings.Add("disciplineMissing");
		if (string.IsNullOrWhiteSpace(recognized.Value("revision")))
			warnings.Add("revisionMissing");
		if (!recognized.HasNamingField("revision"))
		{
			recognized = recognized with { Fields = recognized.Fields.Append(
				new DrawingFolderField("revision", "版本", "", "", false, "undefined", true, ["revisionMissing"])).ToArray() };
		}
		return recognized with
		{
			Status = warnings.Count > recognized.Warnings.Count ? DrawingFolderRowStatus.NeedsReview : recognized.Status,
			Warnings = warnings.Distinct().ToArray()
		};

		async Task<FrameReading[]> ReadCandidatesAsync(IEnumerable<FrameCandidate> candidatesToRead, OcrStrategy extraction)
		{
			var results = new List<FrameReading>();
			foreach (var candidate in candidatesToRead)
			{
				ct.ThrowIfCancellationRequested();
				var inspected = await ReadCoreAsync(batch with { Rows = [candidate.Row] }, null, extraction, null,
					ct, RenameFields, null, 1, (_, _) => Task.FromResult(bytes)).ConfigureAwait(false);
				ct.ThrowIfCancellationRequested();
				var value = inspected.Rows.Single();
				var parts = NameParts(new FrameReading(candidate, value, 0));
				int score = value.Error.Length != 0 || string.IsNullOrWhiteSpace(parts.Number) ||
					string.IsNullOrWhiteSpace(parts.Title) ? -1 :
					(DrawingInfoService.IsDrawingCode(parts.Number) ? 24 : 0)
					+ (string.IsNullOrWhiteSpace(parts.Discipline) ? 0 : 4)
					+ (string.IsNullOrWhiteSpace(parts.Revision) ? 0 : 4)
					+ value.Fields.Count(field => !string.IsNullOrWhiteSpace(field.Value) && !field.NeedsReview)
					- (value.RevisionHistoryNeedsReview ? 2 : 0);
				results.Add(new FrameReading(candidate, value, score));
			}
			return results.ToArray();
		}

		static FrameReading? Best(IEnumerable<FrameReading> results) =>
			results.Where(result => result.Score >= 0).OrderByDescending(result => result.Score).FirstOrDefault();

		static (string Discipline, string Number, string Revision, string Title) NameParts(FrameReading reading) =>
			(FindDisciplineField(reading.Candidate.Template) is { } field ? reading.Row.Value(field.Key) : "",
				reading.Row.Value("drawingNumber"), reading.Row.Value("revision"), reading.Row.Value("drawingTitle"));
	}
}
