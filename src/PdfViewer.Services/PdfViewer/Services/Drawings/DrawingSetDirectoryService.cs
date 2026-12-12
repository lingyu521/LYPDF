using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PdfViewer.Drawings;
using PdfViewer.Ocr;
using PdfViewer.Services.Ocr;

namespace PdfViewer.Services.Drawings;

public sealed class DrawingSetDirectoryService(DrawingTemplateStore templates, DrawingInfoService info)
{
	private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
	{
		public void Report(T value)
		{
			report(value);
		}
	}

	public async Task<DrawingSetPageMatch[]> RecommendAsync(PdfDocument document, int version, Func<bool> current, IReadOnlyList<int> pages, CancellationToken ct = default(CancellationToken), IProgress<(int Done, int Total)>? progress = null, string? templateSchemeId = null)
	{
		int[] selected = pages.ToArray();
		List<DrawingSetPageMatch> result = new List<DrawingSetPageMatch>();
		using (await PdfiumGate.EnterAsync(ct))
		{
			Check();
			if (selected.Length == 0 || selected.Distinct().Count() != selected.Length || selected.Any((int num2) => num2 < 0 || num2 >= document.PageCount))
			{
				throw new ArgumentException("Select distinct valid pages.", "pages");
			}
		}
		int[] array = selected;
		foreach (int page in array)
		{
			DrawingFolderRow paper;
			using (await PdfiumGate.EnterAsync(ct))
			{
				Check();
				try
				{
					DrawingFolderPageGeometry drawingFolderPageGeometry = DrawingFolderPageGeometryReader.Read(document, page);
					DrawingFolderPaperMatch drawingFolderPaperMatch = DrawingFolderPaperCatalog.Recognize(drawingFolderPageGeometry.WidthMm, drawingFolderPageGeometry.HeightMm);
					bool flag = Math.Abs(drawingFolderPageGeometry.VisibleWidthMm - ((drawingFolderPageGeometry.Rotation % 180 == 0) ? drawingFolderPageGeometry.WidthMm : drawingFolderPageGeometry.HeightMm)) > 0.1 || Math.Abs(drawingFolderPageGeometry.VisibleHeightMm - ((drawingFolderPageGeometry.Rotation % 180 == 0) ? drawingFolderPageGeometry.HeightMm : drawingFolderPageGeometry.WidthMm)) > 0.1;
					DrawingFolderRow drawingFolderRow = new DrawingFolderRow
					{
						Id = "page-" + (page + 1),
						PageCount = 1,
						WidthMm = drawingFolderPageGeometry.WidthMm,
						HeightMm = drawingFolderPageGeometry.HeightMm,
						VisibleWidthMm = drawingFolderPageGeometry.VisibleWidthMm,
						VisibleHeightMm = drawingFolderPageGeometry.VisibleHeightMm,
						Rotation = drawingFolderPageGeometry.Rotation,
						UserUnit = drawingFolderPageGeometry.UserUnit,
						Orientation = ((drawingFolderPageGeometry.VisibleWidthMm >= drawingFolderPageGeometry.VisibleHeightMm) ? "Landscape" : "Portrait"),
						PaperId = (drawingFolderPaperMatch.Paper?.Id ?? FormattableString.Invariant($"Custom:{Math.Min(drawingFolderPageGeometry.WidthMm, drawingFolderPageGeometry.HeightMm):0.###}x{Math.Max(drawingFolderPageGeometry.WidthMm, drawingFolderPageGeometry.HeightMm):0.###}")),
						PaperName = (drawingFolderPaperMatch.Paper?.Name ?? "Custom"),
						PaperFamily = (drawingFolderPaperMatch.Paper?.Family ?? "Custom"),
						SizeErrorMm = drawingFolderPaperMatch.ErrorMm
					};
					IReadOnlyList<string> warnings;
					if (!drawingFolderPaperMatch.Ambiguous)
					{
						if (!flag)
						{
							IReadOnlyList<string> readOnlyList = Array.Empty<string>();
							warnings = readOnlyList;
						}
						else
						{
							IReadOnlyList<string> readOnlyList = ["croppedPage"];
							warnings = readOnlyList;
						}
					}
					else
					{
						IReadOnlyList<string> readOnlyList = ["ambiguousPaperSize"];
						warnings = readOnlyList;
					}
					drawingFolderRow = drawingFolderRow with { Warnings = warnings };
					paper = drawingFolderRow;
				}
				catch (Exception ex) when ((ex is IOException || ex is InvalidDataException || ex is NotSupportedException))
				{
					paper = new DrawingFolderRow
					{
						Id = "page-" + (page + 1),
						PageCount = 1,
						Status = DrawingFolderRowStatus.Unreadable,
						Included = false,
						Error = "pageGeometryUnavailable"
					};
				}
			}
			result.Add(new DrawingSetPageMatch(page + 1, paper));
			progress?.Report((result.Count, selected.Length));
		}
		Check();
		DrawingSetPageMatch[] matched = MatchScheme(result, templateSchemeId);
		Check();
		return matched;
		void Check()
		{
			ct.ThrowIfCancellationRequested();
			if (document.IsDisposed || document.ContentVersion != version || !current())
			{
				throw new OperationCanceledException(ct);
			}
		}
	}

	public DrawingSetPageMatch[] MatchScheme(IReadOnlyList<DrawingSetPageMatch> assignments, string? templateSchemeId)
	{
		var batch = new DrawingFolderBatch { Rows = assignments.Select(page => page.Paper).ToArray() };
		var matched = new DrawingFolderService(templates, info).ApplyScheme(batch, null, templateSchemeId);
		return assignments.Select((page, index) => page with { Paper = matched.Rows[index] }).ToArray();
	}

	public async Task<DrawingSetPageResult[]> ReadAsync(PdfDocument document, int version, Func<bool> current,
		IReadOnlyList<DrawingSetPageMatch> assignments, OcrStrategy strategy, CancellationToken ct = default,
		IProgress<(int Done, int Total)>? progress = null, IReadOnlySet<string>? requestedFields = null,
		Func<int, OcrService>? createWorkerOcr = null, int requestedWorkers = DrawingFolderOcrConcurrency.SingleWorker,
		Action<int>? reportWorkerCount = null)
	{
		DrawingSetPageMatch[] selected = assignments.ToArray();
		DrawingSetPageMatch[] matched = selected.Where(HasReadableTemplate).ToArray();
		PdfDocument readDocument = document;
		try
		{
			using (await PdfiumGate.EnterAsync(ct))
			{
				Check();
				if (selected.Length == 0 || selected.Select(page => page.Page).Distinct().Count() != selected.Length ||
					selected.Any(page => page.Page < 1 || page.Page > document.PageCount || !double.IsFinite(page.Paper.UserUnit) || page.Paper.UserUnit <= 0))
					throw new ArgumentException("Invalid page assignments.", nameof(assignments));
				if (matched.Any(page => page.Paper.ReadRotationQuarterTurns != 0))
				{
					readDocument = CreateRotatableCopy(document);
					foreach (var page in matched.Where(page => page.Paper.ReadRotationQuarterTurns != 0))
					{
						Check();
						readDocument.SetPageRotation(page.Page - 1, (document.GetPageRotation(page.Page - 1) + page.Paper.ReadRotationQuarterTurns) % 4);
					}
				}
			}

			int workers = createWorkerOcr == null || strategy == OcrStrategy.NativeOnly ? DrawingFolderOcrConcurrency.SingleWorker :
				DrawingFolderOcrConcurrency.SelectWorkerCount(requestedWorkers, matched.Length, 0,
					Environment.ProcessorCount, DrawingFolderService.AvailablePhysicalMemory());
			reportWorkerCount?.Invoke(workers);
			if (workers == DrawingFolderOcrConcurrency.SingleWorker)
				return await ReadAssignedPagesAsync(info, readDocument, selected, strategy, IsCurrent, ct, progress, requestedFields).ConfigureAwait(false);

			int[] completed = new int[workers];
			object progressLock = new();
			var partitions = await Task.WhenAll(Enumerable.Range(0, workers).Select(RunWorkerAsync)).ConfigureAwait(false);
			Check();
			var byPage = partitions.SelectMany(results => results).ToDictionary(result => result.Match.Page);
			return selected.Select(page => byPage.TryGetValue(page.Page, out var result) ? result : Unread(page)).ToArray();

			async Task<DrawingSetPageResult[]> RunWorkerAsync(int worker)
			{
				using OcrService ocr = createWorkerOcr!(workers);
				var workerInfo = new DrawingInfoService(() => ocr);
				var pages = matched.Where((_, index) => index % workers == worker).ToArray();
				var workerProgress = progress == null ? null : new InlineProgress<(int Done, int Total)>(update =>
				{
					lock (progressLock)
					{
						completed[worker] = update.Done;
						progress.Report((completed.Sum(), matched.Length));
					}
				});
				return await ReadAssignedPagesAsync(workerInfo, readDocument, pages, strategy, IsCurrent, ct, workerProgress, requestedFields).ConfigureAwait(false);
			}
		}
		finally
		{
			if (readDocument != document)
			{
				using (await PdfiumGate.EnterAsync())
					readDocument.Dispose();
			}
		}

		bool IsCurrent() => !document.IsDisposed && document.ContentVersion == version && current();
		void Check()
		{
			ct.ThrowIfCancellationRequested();
			if (!IsCurrent())
				throw new OperationCanceledException(ct);
		}
	}

	private static PdfDocument CreateRotatableCopy(PdfDocument document)
	{
		if (document.HasSignatures)
			return new PdfDocument(document.GetOriginalBytes());
		using var output = new MemoryStream();
		if (!PdfiumSave.SaveTo(document.DocPtr, output).ok)
			throw new IOException("Could not create a drawing-read snapshot.");
		return new PdfDocument(output.ToArray());
	}

	private static bool HasReadableTemplate(DrawingSetPageMatch page) =>
		page.Paper.Template != null && page.Paper.Status != DrawingFolderRowStatus.Unreadable;

	private static DrawingSetPageResult Unread(DrawingSetPageMatch page) =>
		new(page, null, "", page.Paper.Error.Length > 0 ? page.Paper.Error : "templateRequired");

	private async Task<DrawingSetPageResult[]> ReadAssignedPagesAsync(DrawingInfoService workerInfo, PdfDocument document,
		DrawingSetPageMatch[] selected, OcrStrategy strategy, Func<bool> current, CancellationToken ct,
		IProgress<(int Done, int Total)>? progress, IReadOnlySet<string>? requestedFields)
	{
		int version = document.ContentVersion;
		Dictionary<int, DrawingSetPageMatch> byPage = selected.ToDictionary((DrawingSetPageMatch page) => page.Page);
		Dictionary<int, DrawingSetPageResult> output = selected.ToDictionary(page => page.Page, Unread);
		DrawingSetPageMatch[] matched = selected.Where(HasReadableTemplate).ToArray();
		int done = 0;
		foreach (IGrouping<(string, int, double), DrawingSetPageMatch> group in from page in matched
			group page by (Id: page.Paper.Template.Id, Revision: page.Paper.Template.Revision, UserUnit: page.Paper.UserUnit))
		{
			Check();
			string name = "";
			try
			{
				DrawingInfoTemplate original = templates.Get(group.Key.Item1, group.Key.Item2);
				name = original.Name;
				string fingerprint = DrawingTemplateRules.Fingerprint(original);
				double unit = group.Key.Item3;
				DrawingInfoTemplate drawingInfoTemplate;
				if (unit != 1.0)
				{
					drawingInfoTemplate = original with
					{
						Fields = original.Fields.Select((DrawingInfoField field) => field with
						{
							RegionFromCornerMm = Scale(field.RegionFromCornerMm)
						}).ToArray()
					};
					DrawingInfoTemplate drawingInfoTemplate2 = drawingInfoTemplate;
					DrawingRevisionHistoryTemplate revisionHistory = original.RevisionHistory;
					drawingInfoTemplate2 = drawingInfoTemplate2 with { RevisionHistory = (((object)revisionHistory != null) ? revisionHistory with
					{
						RegionFromCornerMm = Scale(revisionHistory.RegionFromCornerMm)
					} : null) };
				}
				else
				{
					drawingInfoTemplate = original;
				}
				DrawingInfoTemplate template = drawingInfoTemplate;
				int before = done;
				InlineProgress<(int, int)> progress2 = ((progress == null) ? null : new InlineProgress<(int, int)>(((int Done, int Total) p) =>
				{
					progress.Report((before + p.Done, matched.Length));
				}));
				var layoutFields = requestedFields == null ? null : template.Fields
					.Select(field => field.Key).Where(requestedFields.Contains).ToArray();
				DrawingInfoReport drawingInfoReport = await workerInfo.ExtractFromDocumentAsync(document, version, current, template, group.Select((DrawingSetPageMatch p) => p.Page - 1).ToArray(), strategy, ct, progress2, layoutFields).ConfigureAwait(continueOnCapturedContext: false);
				Check();
				if (DrawingTemplateRules.Fingerprint(templates.Get(original.Id, original.Revision)) != fingerprint)
				{
					throw new IOException("templateChanged");
				}
				foreach (DrawingPageInfo page in drawingInfoReport.Pages)
				{
					output[page.Page] = new DrawingSetPageResult(byPage[page.Page], page, name);
				}
				PdfRect Scale(PdfRect r)
				{
					return new PdfRect(r.X / unit, r.Y / unit, r.Width / unit, r.Height / unit);
				}
			}
			catch (Exception ex) when ((ex is IOException || ex is InvalidDataException || ex is NotSupportedException))
			{
				foreach (DrawingSetPageMatch item in group)
				{
					output[item.Page] = new DrawingSetPageResult(item, null, name, (ex.Message == "templateChanged") ? "templateChanged" : "drawingReadFailed");
				}
			}
			done += group.Count();
			progress?.Report((done, matched.Length));
		}
		Check();
		return selected.Select((DrawingSetPageMatch page) => output[page.Page]).ToArray();
		void Check()
		{
			ct.ThrowIfCancellationRequested();
			if (document.IsDisposed || document.ContentVersion != version || !current())
			{
				throw new OperationCanceledException(ct);
			}
		}
	}

	public static byte[] Csv(IReadOnlyList<DrawingSetPageResult> pages, string sourceName)
	{
		(string Key, string Name)[] fields = (from field in pages.SelectMany((DrawingSetPageResult page) => page.Information?.Fields ?? Array.Empty<DrawingFieldValue>())
			select (Key: field.Key, Name: field.Name)).Distinct().ToArray();
		IEnumerable<string> source = new string[8] { "source", "page", "pageSize", "widthMm", "heightMm", "template", "readStatus", "needsReview" }.Concat(fields.Select(Header)).Concat(new string[4] { "revisionHistory", "latestRevision", "missingRevisions", "revisionChecks" });
		List<string> list = new List<string> { string.Join(",", source.Select(Cell)) };
		foreach (DrawingSetPageResult page in pages)
		{
			DrawingPageInfo information = page.Information;
			Dictionary<(string Key, string Name), string> values = information?.Fields.ToDictionary((DrawingFieldValue field) => (Key: field.Key, Name: field.Name), (DrawingFieldValue field) => field.Value) ?? new Dictionary<(string, string), string>();
			IEnumerable<string> source2 = new string[8]
			{
				sourceName,
				page.Match.Page.ToString(CultureInfo.InvariantCulture),
				page.Match.Paper.PaperName,
				page.Match.Paper.VisibleWidthMm.ToString("0.###", CultureInfo.InvariantCulture),
				page.Match.Paper.VisibleHeightMm.ToString("0.###", CultureInfo.InvariantCulture),
				page.TemplateName,
				(information != null) ? "read" : page.Error,
				((object)information == null || information.NeedsReview) ? "true" : "false"
			}.Concat(fields.Select(((string Key, string Name) field) => values.GetValueOrDefault(field, ""))).Concat(new string[4]
			{
				string.Join(" / ", information?.RevisionHistory?.Entries ?? Array.Empty<string>()),
				information?.RevisionHistory?.LatestRevision ?? "",
				string.Join(" / ", information?.RevisionHistory?.MissingRevisions ?? Array.Empty<string>()),
				string.Join(" / ", information?.RevisionHistory?.Warnings ?? Array.Empty<string>())
			});
			list.Add(string.Join(",", source2.Select(Cell)));
		}
		return Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(string.Join("\r\n", list) + "\r\n")).ToArray();
		static string Cell(string value)
		{
			if (value.TrimStart().StartsWith('=') || value.TrimStart().StartsWith('+') || value.TrimStart().StartsWith('-') || value.TrimStart().StartsWith('@') || value.StartsWith('\t') || value.StartsWith('\r'))
			{
				value = "'" + value;
			}
			return "\"" + value.Replace("\"", "\"\"") + "\"";
		}
		string Header((string Key, string Name) field)
		{
			if (fields.Count(((string Key, string Name) other) => other.Name == field.Name) <= 1)
			{
				return field.Name;
			}
			return field.Name + " [" + field.Key + "]";
		}
	}
}
