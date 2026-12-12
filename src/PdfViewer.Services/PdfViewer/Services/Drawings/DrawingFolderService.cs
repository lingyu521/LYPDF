using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using PdfViewer.Drawings;
using PdfViewer.Ocr;
using PdfViewer.Services.Ocr;

namespace PdfViewer.Services.Drawings;

public sealed partial class DrawingFolderService
{
	private readonly DrawingTemplateStore _templates;

	private readonly DrawingInfoService _info;

	private readonly DrawingFolderExecutor _executor;

	private readonly DrawingTemplateUsageStore _usage;

	private const long MaximumSourceBytes = 268435456L;

	public DrawingFolderService(DrawingTemplateStore templates, DrawingInfoService? info = null, DrawingFolderExecutor? executor = null)
	{
		_templates = templates;
		_info = info ?? new DrawingInfoService();
		_executor = executor ?? new DrawingFolderExecutor();
		_usage = new DrawingTemplateUsageStore(templates.DirectoryPath);
	}

	public static DrawingInfoField? FindDisciplineField(DrawingInfoTemplate template) =>
		template.Fields.FirstOrDefault(field => field.Key.Equals("discipline", StringComparison.OrdinalIgnoreCase))
		?? template.Fields.FirstOrDefault(field => field.Name.Trim() is "专业" or "专业名称"
			|| field.Name.Trim().Equals("Discipline", StringComparison.OrdinalIgnoreCase));

	public void RememberTemplates(IEnumerable<DrawingFolderRow> rows)
	{
		_usage.Remember(rows);
	}

	public Task<DrawingFolderBatch> ScanAsync(DrawingFolderScanOptions options, DrawingFolderScheme? scheme = null,
		IProgress<DrawingFolderProgress>? progress = null, CancellationToken ct = default) =>
		ScanAsync(options, scheme, progress, ct, null);

	public async Task<DrawingFolderBatch> ScanAsync(DrawingFolderScanOptions options, DrawingFolderScheme? scheme,
		IProgress<DrawingFolderProgress>? progress, CancellationToken ct, string? templateSchemeId)
	{
		ValidateSchemeChoice(scheme, templateSchemeId);
		var batch = await ScanCoreAsync(options, scheme, progress, ct).ConfigureAwait(false);
		return ApplyScheme(batch, scheme, templateSchemeId);
	}

	private static async Task<DrawingFolderBatch> ScanCoreAsync(DrawingFolderScanOptions options, DrawingFolderScheme? scheme,
		IProgress<DrawingFolderProgress>? progress, CancellationToken ct,
		Func<string, CancellationToken, Task<byte[]>>? readSource = null, Func<string, IDisposable>? pinDirectory = null)
	{
		string root = Path.GetFullPath(options.SourceDirectory);
		bool flag = !Directory.Exists(root);
		if (!flag)
		{
			int maximumFiles = options.MaximumFiles;
			bool flag2 = ((maximumFiles < 1 || maximumFiles > 100000));
			flag = flag2;
		}
		if (flag)
		{
			throw new ArgumentException("Invalid source directory or file limit.");
		}
		string[] source = (options.ExcludedDirectories ?? Array.Empty<string>()).Select(Path.GetFullPath).ToArray();
		List<string> warnings = new List<string>();
		List<string> files = new List<string>();
		Stack<string> stack = new Stack<string>();
		stack.Push(root);
		while (stack.Count > 0)
		{
			ct.ThrowIfCancellationRequested();
			string dir = stack.Pop();
			if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
			{
				warnings.Add("reparseSkipped:" + dir);
			}
			else
			{
				if (source.Any((string p) => Inside(dir, p)))
				{
					continue;
				}
				try
				{
					using var pin = pinDirectory?.Invoke(dir);
					files.AddRange(from p in Directory.EnumerateFiles(dir)
						where Path.GetExtension(p).Equals(".pdf", StringComparison.OrdinalIgnoreCase)
						where (File.GetAttributes(p) & FileAttributes.ReparsePoint) == 0
						select p);
					if (files.Count > options.MaximumFiles)
					{
						throw new InvalidDataException("Drawing folder exceeds the configured file limit.");
					}
					if (!options.Recursive)
					{
						continue;
					}
					foreach (string item in Directory.EnumerateDirectories(dir).OrderByDescending((string p) => p, StringComparer.OrdinalIgnoreCase))
					{
						stack.Push(item);
					}
				}
				catch (UnauthorizedAccessException)
				{
					warnings.Add("directoryUnreadable:" + dir);
				}
			}
		}
		files.Sort(StringComparer.OrdinalIgnoreCase);
		List<DrawingFolderRow> rows = new List<DrawingFolderRow>();
		for (int i = 0; i < files.Count; i++)
		{
			ct.ThrowIfCancellationRequested();
			string path = files[i];
			DrawingFolderRow row = new DrawingFolderRow
			{
				SourcePath = path,
				RelativePath = Path.GetRelativePath(root, path)
			};
			try
			{
				byte[] bytes = await (readSource?.Invoke(path, ct) ?? ReadFrozenAsync(path, ct)).ConfigureAwait(false);
				FileInfo fileInfo = new FileInfo(path);
				row = row with
				{
					SourceLength = bytes.LongLength,
					SourceSha256 = Hash(bytes),
					SourceModifiedUtc = fileInfo.LastWriteTimeUtc
				};
				using (await PdfiumGate.EnterAsync(ct))
				{
					ct.ThrowIfCancellationRequested();
					try
					{
						using PdfDocument pdfDocument = new PdfDocument(bytes);
						row = row with
						{
							PageCount = pdfDocument.PageCount
						};
						if (pdfDocument.PageCount != 1)
						{
							row = row with
							{
								Status = DrawingFolderRowStatus.MultiPage,
								Included = false,
								Error = "singlePageRequired"
							};
						}
						else
						{
							DrawingFolderPageGeometry drawingFolderPageGeometry = DrawingFolderPageGeometryReader.Read(pdfDocument);
							DrawingFolderPaperMatch drawingFolderPaperMatch = DrawingFolderPaperCatalog.Recognize(drawingFolderPageGeometry.WidthMm, drawingFolderPageGeometry.HeightMm, scheme?.ToleranceMm ?? 2.0);
							string text = FormattableString.Invariant($"Custom:{Math.Min(drawingFolderPageGeometry.WidthMm, drawingFolderPageGeometry.HeightMm):0.###}x{Math.Max(drawingFolderPageGeometry.WidthMm, drawingFolderPageGeometry.HeightMm):0.###}");
							bool flag3 = Math.Abs(drawingFolderPageGeometry.VisibleWidthMm - ((drawingFolderPageGeometry.Rotation % 180 == 0) ? drawingFolderPageGeometry.WidthMm : drawingFolderPageGeometry.HeightMm)) > 0.1 || Math.Abs(drawingFolderPageGeometry.VisibleHeightMm - ((drawingFolderPageGeometry.Rotation % 180 == 0) ? drawingFolderPageGeometry.HeightMm : drawingFolderPageGeometry.WidthMm)) > 0.1;
							DrawingFolderRow drawingFolderRow = row with
							{
								WidthMm = drawingFolderPageGeometry.WidthMm,
								HeightMm = drawingFolderPageGeometry.HeightMm,
								VisibleWidthMm = drawingFolderPageGeometry.VisibleWidthMm,
								VisibleHeightMm = drawingFolderPageGeometry.VisibleHeightMm,
								Rotation = drawingFolderPageGeometry.Rotation,
								UserUnit = drawingFolderPageGeometry.UserUnit,
								Orientation = (((drawingFolderPageGeometry.Rotation % 180 == 0) ? (drawingFolderPageGeometry.WidthMm >= drawingFolderPageGeometry.HeightMm) : (drawingFolderPageGeometry.HeightMm >= drawingFolderPageGeometry.WidthMm)) ? "Landscape" : "Portrait"),
								PaperId = (drawingFolderPaperMatch.Paper?.Id ?? text),
								PaperName = (drawingFolderPaperMatch.Paper?.Name ?? "Custom"),
								PaperFamily = (drawingFolderPaperMatch.Paper?.Family ?? "Custom"),
								SizeErrorMm = drawingFolderPaperMatch.ErrorMm
							};
							IReadOnlyList<string> warnings2;
							if (!drawingFolderPaperMatch.Ambiguous)
							{
								if (!flag3)
								{
									IReadOnlyList<string> readOnlyList = Array.Empty<string>();
									warnings2 = readOnlyList;
								}
								else
								{
									IReadOnlyList<string> readOnlyList = ["croppedPage"];
									warnings2 = readOnlyList;
								}
							}
							else
							{
								IReadOnlyList<string> readOnlyList = ["ambiguousPaperSize"];
								warnings2 = readOnlyList;
							}
							drawingFolderRow = drawingFolderRow with { Warnings = warnings2 };
							row = drawingFolderRow;
						}
					}
					catch (InvalidOperationException ex2)
					{
						uint num = PdfiumNative.FPDF_GetLastError();
						flag = num - 4 <= 1;
						bool flag4 = flag || ex2.Message.Contains("错误码 4") || ex2.Message.Contains("错误码 5");
						row = row with
						{
							Included = false,
							Status = (flag4 ? DrawingFolderRowStatus.Encrypted : DrawingFolderRowStatus.Unreadable),
							Error = (flag4 ? "encrypted" : "invalidPdf")
						};
					}
				}
			}
			catch (OperationCanceledException)
			{
				throw;
			}
			catch (Exception ex4) when ((ex4 is IOException || ex4 is UnauthorizedAccessException || ex4 is ArgumentException || ex4 is NotSupportedException))
			{
				row = row with
				{
					Included = false,
					Status = DrawingFolderRowStatus.Unreadable,
					Error = ex4.Message
				};
			}
			rows.Add(row);
			progress?.Report(new DrawingFolderProgress("scan", i + 1, files.Count, row, path));
		}
		return new DrawingFolderBatch
		{
			SourceDirectory = root,
			Recursive = options.Recursive,
			Rows = rows,
			Warnings = warnings
		};
	}

	public DrawingFolderBatch ApplyScheme(DrawingFolderBatch batch, DrawingFolderScheme? scheme) => ApplyScheme(batch, scheme, null);

	public DrawingFolderBatch ApplyScheme(DrawingFolderBatch batch, DrawingFolderScheme? scheme, string? templateSchemeId)
	{
		ValidateSchemeChoice(scheme, templateSchemeId);
		if (scheme != null)
		{
			DrawingFolderSchemeStore.Validate(scheme);
		}
		IReadOnlyList<DrawingInfoTemplate> catalog;
		IReadOnlyList<DrawingTemplateUsageStore.Entry> usage;
		bool scoped = templateSchemeId != null;
		if (scoped)
		{
			var selected = _templates.ReadCatalog().Schemes.SingleOrDefault(candidate => candidate.Id == templateSchemeId)
				?? throw new InvalidDataException("The selected drawing template scheme is no longer available.");
			catalog = selected.Layouts.Where(layout => layout.State == DrawingTemplateStore.LayoutState.Ready)
				.Select(layout => layout.Template).OfType<DrawingInfoTemplate>().ToArray();
			usage = Array.Empty<DrawingTemplateUsageStore.Entry>();
		}
		else
		{
			catalog = _templates.List();
			usage = _usage.Read();
		}
		return batch with
		{
			Scheme = scheme,
			Rows = batch.Rows.Select(row => Match(row, scheme, catalog, usage, scoped)).ToArray()
		};
	}

	private static void ValidateSchemeChoice(DrawingFolderScheme? scheme, string? templateSchemeId)
	{
		if (scheme != null && templateSchemeId != null)
			throw new InvalidDataException("Select either a folder scheme or a drawing template scheme.");
	}

	private DrawingFolderRow Match(DrawingFolderRow row, DrawingFolderScheme? scheme, IReadOnlyList<DrawingInfoTemplate> catalog,
		IReadOnlyList<DrawingTemplateUsageStore.Entry> usage, bool scoped)
	{
		bool flag = row.PageCount != 1;
		if (!flag)
		{
			DrawingFolderRowStatus status = row.Status;
			bool flag2 = (uint)(status - 4) <= 2u;
			flag = flag2;
		}
		if (flag)
		{
			return row;
		}
		DrawingFolderTemplateReference selected = row.ManualTemplate;
		string matchRule = ((selected != null) ? "manual" : "missing");
		if (selected == null && scheme != null)
		{
			DrawingFolderSchemeRule[] array = (from r in scheme.Rules
				where !r.Family && r.PaperId.Equals(row.PaperId, StringComparison.OrdinalIgnoreCase) && (r.Orientation == null || r.Orientation == row.Orientation)
				orderby r.Orientation != null descending
				select r).ToArray();
			DrawingFolderSchemeRule[] array2 = (from r in scheme.Rules
				where r.Family && r.PaperId.Equals(row.PaperFamily, StringComparison.OrdinalIgnoreCase) && (r.Orientation == null || r.Orientation == row.Orientation)
				orderby r.Orientation != null descending
				select r).ToArray();
			if (array.Length != 0)
			{
				selected = array[0].Template;
				matchRule = "exact";
			}
			else if (array2.Length != 0)
			{
				selected = array2[0].Template;
				matchRule = "family";
			}
			else
			{
				selected = scheme.DefaultTemplate;
				matchRule = ((selected != null) ? "default" : "missing");
			}
		}
		if (selected == null && scheme == null)
		{
			var shared = catalog.Where(template => template.SharedLayout is { } layout && SharedMatches(layout, row)).Take(2).ToArray();
			if (shared.Length == 1)
			{
				selected = new DrawingFolderTemplateReference(shared[0].Id, shared[0].Revision);
				matchRule = "sharedPhysical";
			}
			else if (shared.Length > 1)
			{
				matchRule = "ambiguous";
			}
		}
		if (selected == null && scheme == null && matchRule != "ambiguous")
		{
			DrawingInfoTemplate[] matching = catalog.Where((DrawingInfoTemplate t) =>
			{
				DrawingTemplatePaper definitionPaper = t.DefinitionPaper;
				return t.SharedLayout == null && definitionPaper != null &&
					(scoped ? LegacyMatches(definitionPaper, row) : SamePhysicalPaper(definitionPaper, row));
			}).ToArray();
			DrawingTemplateUsageStore.Entry recent = usage.FirstOrDefault((DrawingTemplateUsageStore.Entry e) => e.PaperId.Equals(row.PaperId, StringComparison.OrdinalIgnoreCase) && e.Orientation == row.Orientation && matching.Any((DrawingInfoTemplate t) => t.Id == e.TemplateId && t.DefinitionPaper.Orientation == row.Orientation));
			DrawingInfoTemplate drawingInfoTemplate = ((recent != null) ? matching.First((DrawingInfoTemplate t) => t.Id == recent.TemplateId) : (from t in matching
				orderby t.DefinitionPaper.Orientation == row.Orientation descending, t.UpdatedAt descending
				select t).ThenBy((DrawingInfoTemplate t) => t.Id, StringComparer.Ordinal).FirstOrDefault());
			if (drawingInfoTemplate != null)
			{
				selected = new DrawingFolderTemplateReference(drawingInfoTemplate.Id, drawingInfoTemplate.Revision);
				matchRule = ((recent != null) ? "recent" : "paper");
			}
		}
		if (row.Warnings.Contains("ambiguousPaperSize") && row.ManualTemplate == null && matchRule != "sharedPhysical")
		{
			selected = null;
			matchRule = "ambiguous";
		}
		string error = "";
		var selectedTemplate = selected == null ? null : catalog.FirstOrDefault(template => template.Id == selected.Id && template.Revision == selected.Revision);
		if (selected != null && selectedTemplate == null)
		{
			error = "templateUnavailable";
			selected = null;
		}
		if (selectedTemplate?.SharedLayout is { } selectedLayout && !SharedMatches(selectedLayout, row) ||
			scoped && selectedTemplate is { SharedLayout: null } &&
			(selectedTemplate.DefinitionPaper is not { } paper || !LegacyMatches(paper, row)))
		{
			error = "frameMismatch";
			selected = null;
		}
		bool flag3 = row.Template != selected;
		DrawingFolderRow drawingFolderRow = row with
		{
			Template = selected,
			ManualTemplate = scoped && selectedTemplate == null ? null : row.ManualTemplate,
			MatchRule = matchRule,
			Error = error
		};
		IReadOnlyList<DrawingFolderField> fields;
		if (!flag3)
		{
			fields = row.Fields;
		}
		else
		{
			IReadOnlyList<DrawingFolderField> readOnlyList = Array.Empty<DrawingFolderField>();
			fields = readOnlyList;
		}
		drawingFolderRow = drawingFolderRow with { Fields = fields };
		drawingFolderRow = drawingFolderRow with { RevisionHistoryNeedsReview = !flag3 && row.RevisionHistoryNeedsReview };
		drawingFolderRow = drawingFolderRow with { RevisionHistory = (flag3 ? null : row.RevisionHistory) };
		drawingFolderRow = drawingFolderRow with { RevisionFieldKey = (flag3 ? null : row.RevisionFieldKey) };
		IReadOnlyList<string> warnings;
		if (!flag3)
		{
			warnings = row.Warnings;
		}
		else
		{
			IReadOnlyList<string> readOnlyList2 = row.Warnings.Where((string w) => (w == "croppedPage" || w == "ambiguousPaperSize")).ToArray();
			warnings = readOnlyList2;
		}
		drawingFolderRow = drawingFolderRow with { Warnings = warnings };
		drawingFolderRow = drawingFolderRow with { NewFileName = (flag3 ? "" : row.NewFileName) };
		drawingFolderRow = drawingFolderRow with { NameFieldKeys = (flag3 ? null : row.NameFieldKeys) };
		drawingFolderRow = drawingFolderRow with { ReviewConfirmed = !flag3 && row.ReviewConfirmed };
		drawingFolderRow = drawingFolderRow with { Status = ((selected == null) ? DrawingFolderRowStatus.Unmatched : ((!flag3 && row.Fields.Count != 0) ? row.Status : DrawingFolderRowStatus.Ready)) };
		return drawingFolderRow;
	}

	private static bool SharedMatches(DrawingSharedLayout layout, DrawingFolderRow row)
	{
		bool rotated = (row.ReadRotationQuarterTurns & 1) != 0;
		return layout.Matches(row.WidthMm, row.HeightMm,
			rotated ? row.VisibleHeightMm : row.VisibleWidthMm,
			rotated ? row.VisibleWidthMm : row.VisibleHeightMm);
	}

	private static bool LegacyMatches(DrawingTemplatePaper paper, DrawingFolderRow row)
	{
		bool rotated = (row.ReadRotationQuarterTurns & 1) != 0;
		double width = rotated ? row.VisibleHeightMm : row.VisibleWidthMm;
		double height = rotated ? row.VisibleWidthMm : row.VisibleHeightMm;
		if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0.0 || height <= 0.0)
			return false;
		string orientation = width >= height ? "Landscape" : "Portrait";
		return paper.Orientation == orientation && SamePhysicalPaper(paper, row);
	}

	private static bool SamePhysicalPaper(DrawingTemplatePaper paper, DrawingFolderRow row)
	{
		if (new double[4] { paper.WidthMm, paper.HeightMm, row.WidthMm, row.HeightMm }.Any((double value) => !double.IsFinite(value) || value <= 0.0))
		{
			return false;
		}
		if (!Consistent(paper.PaperId, paper.WidthMm, paper.HeightMm) || !Consistent(row.PaperId, row.WidthMm, row.HeightMm))
		{
			return false;
		}
		DrawingFolderPaperMatch drawingFolderPaperMatch = DrawingFolderPaperCatalog.Recognize(paper.WidthMm, paper.HeightMm);
		DrawingFolderPaperMatch drawingFolderPaperMatch2 = DrawingFolderPaperCatalog.Recognize(row.WidthMm, row.HeightMm);
		if (drawingFolderPaperMatch.Ambiguous || drawingFolderPaperMatch2.Ambiguous)
		{
			return false;
		}
		if (drawingFolderPaperMatch.Paper != null && drawingFolderPaperMatch2.Paper != null)
		{
			return drawingFolderPaperMatch.Paper.Id.Equals(drawingFolderPaperMatch2.Paper.Id, StringComparison.OrdinalIgnoreCase);
		}
		return Error(paper.WidthMm, paper.HeightMm, row.WidthMm, row.HeightMm) <= 2.0;
		static bool Consistent(string id, double width, double height)
		{
			DrawingFolderPaper drawingFolderPaper = DrawingFolderPaperCatalog.All.FirstOrDefault((DrawingFolderPaper value) => value.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
			if (drawingFolderPaper != null)
			{
				return Error(width, height, drawingFolderPaper.WidthMm, drawingFolderPaper.HeightMm) <= 2.0;
			}
			foreach (PageSizePreset item in PageSizePresets.All)
			{
				if (item.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
				{
					return Error(width, height, item.WidthMm, item.HeightMm) <= 2.0;
				}
			}
			return true;
		}
		static double Error(double width, double height, double referenceWidth, double referenceHeight)
		{
			return Math.Max(Math.Abs(Math.Min(width, height) - Math.Min(referenceWidth, referenceHeight)), Math.Abs(Math.Max(width, height) - Math.Max(referenceWidth, referenceHeight)));
		}
	}

	public Task<DrawingFolderBatch> ReadAsync(DrawingFolderBatch batch, IReadOnlyCollection<string>? rowIds = null, OcrStrategy strategy = OcrStrategy.PreferNative, IProgress<DrawingFolderProgress>? progress = null, CancellationToken ct = default, IReadOnlyCollection<string>? fieldKeys = null,
		Func<int, OcrService>? createWorkerOcr = null, int requestedWorkers = DrawingFolderOcrConcurrency.DefaultWorkers) =>
		ReadCoreAsync(batch, rowIds, strategy, progress, ct, fieldKeys, createWorkerOcr, requestedWorkers);

	private async Task<DrawingFolderBatch> ReadCoreAsync(DrawingFolderBatch batch, IReadOnlyCollection<string>? rowIds, OcrStrategy strategy,
		IProgress<DrawingFolderProgress>? progress, CancellationToken ct, IReadOnlyCollection<string>? fieldKeys,
		Func<int, OcrService>? createWorkerOcr, int requestedWorkers,
		Func<string, CancellationToken, Task<byte[]>>? readSource = null)
	{
		bool flag = fieldKeys != null;
		if (flag)
		{
			int count = fieldKeys.Count;
			bool flag2 = ((count < 1 || count > 3200));
			flag = flag2 || fieldKeys.Any(key => key != DrawingFolderNameOptions.Discipline &&
				(key == null || !Regex.IsMatch(key, "^[A-Za-z][A-Za-z0-9_]{0,39}$", RegexOptions.CultureInvariant)));
		}
		if (flag)
		{
			throw new ArgumentException("Select at least one valid drawing field.", "fieldKeys");
		}
		HashSet<string>? requested = fieldKeys?.ToHashSet(StringComparer.Ordinal);
		DrawingFolderRow[] rows = batch.Rows.ToArray();
		HashSet<string>? selectedIds = rowIds?.ToHashSet(StringComparer.Ordinal);
		int[] indexes = Enumerable.Range(0, rows.Length)
			.Where(index => rows[index].Included && (selectedIds == null || selectedIds.Contains(rows[index].Id)))
			.ToArray();
		if (indexes.Length == 0 || ct.IsCancellationRequested)
		{
			return batch;
		}

		bool useWorkerOcr = createWorkerOcr != null && strategy != OcrStrategy.NativeOnly;
		int workerCount = DrawingFolderOcrConcurrency.SingleWorker;
		if (useWorkerOcr)
		{
			int eligible = indexes.Count(index => rows[index].PageCount == 1 && rows[index].Template != null);
			long largestSource = indexes.Max(index => rows[index].SourceLength);
			workerCount = DrawingFolderOcrConcurrency.SelectWorkerCount(requestedWorkers, eligible, largestSource,
				Environment.ProcessorCount, AvailablePhysicalMemory());
			Logger.Info($"[DRAWING OCR] Workers {workerCount}/{DrawingFolderOcrConcurrency.Normalize(requestedWorkers)}, eligible PDFs {eligible}/{indexes.Length}.");
		}

		// Each worker owns its OCR session and extraction cache. Results are written back
		// by source index, and the UI sees the completed batch in its original order.
		int next = -1;
		int done = 0;
		object progressLock = new();
		Task[] workers = Enumerable.Range(0, workerCount).Select(_ => RunWorkerAsync()).ToArray();
		await Task.WhenAll(workers).ConfigureAwait(false);
		return batch with { Rows = rows };

		async Task RunWorkerAsync()
		{
			using OcrService? ocr = useWorkerOcr ? createWorkerOcr!(workerCount) : null;
			DrawingInfoService info = ocr == null ? _info : new DrawingInfoService(() => ocr);
			try
			{
				while (!ct.IsCancellationRequested)
				{
					int position = Interlocked.Increment(ref next);
					if (position >= indexes.Length)
					{
						return;
					}
					int index = indexes[position];
					await ReadRowAsync(index, info).ConfigureAwait(false);
					if (progress != null)
					{
						lock (progressLock)
						{
							progress.Report(new DrawingFolderProgress("read", ++done, indexes.Length, rows[index], rows[index].SourcePath));
						}
					}
				}
			}
			catch (OperationCanceledException)
			{
				// Keep the rows that finished before cancellation, including other workers.
			}
		}

		async Task ReadRowAsync(int i, DrawingInfoService info)
		{
			ct.ThrowIfCancellationRequested();
			DrawingFolderRow row = rows[i];
			if (row.PageCount != 1 || row.Template == null)
			{
				rows[i] = row with { Error = "templateRequired" };
				return;
			}
			try
			{
				DrawingInfoTemplate drawingInfoTemplate = _templates.Get(row.Template.Id, row.Template.Revision);
				string fingerprint = DrawingTemplateRules.Fingerprint(drawingInfoTemplate);
				DrawingInfoTemplate original = drawingInfoTemplate;
				DrawingInfoField? discipline = requested?.Contains(DrawingFolderNameOptions.Discipline) == true
					? FindDisciplineField(original) : null;
				DrawingInfoField[] array = original.Fields.Where(field =>
					requested == null || requested.Contains(field.Key) || field == discipline).ToArray();
				if (array.Length == 0)
				{
					return;
				}
				DrawingRevisionHistoryTemplate revisionHistory = original.RevisionHistory;
				bool readHistory = (object)revisionHistory != null && array.Any((DrawingInfoField field) => field.Key == revisionHistory.RevisionFieldKey);
				// Keep the title region available for native-text quality checks, even in a number-only read.
				DrawingInfoTemplate definition = original;
				string[]? selectedFields = requested == null ? null : array.Select(field => field.Key).ToArray();
				byte[] array2 = await (readSource?.Invoke(row.SourcePath, ct) ??
					ReadFrozenAsync(row.SourcePath, ct, row.SourceLength)).ConfigureAwait(false);
				if (Hash(array2) != row.SourceSha256 || array2.LongLength != row.SourceLength)
				{
					throw new IOException("sourceChanged");
				}
				if (row.UserUnit != 1.0 && definition.SharedLayout == null)
				{
					DrawingInfoTemplate drawingInfoTemplate2 = definition with
					{
						Fields = definition.Fields.Select((DrawingInfoField f) => f with
						{
							RegionFromCornerMm = Unit(f.RegionFromCornerMm)
						}).ToArray()
					};
					DrawingRevisionHistoryTemplate revisionHistory2 = definition.RevisionHistory;
					drawingInfoTemplate2 = drawingInfoTemplate2 with { RevisionHistory = (((object)revisionHistory2 != null) ? revisionHistory2 with
					{
						RegionFromCornerMm = Unit(revisionHistory2.RegionFromCornerMm)
					} : null) };
					definition = drawingInfoTemplate2;
				}
				DrawingTemplateRules.Validate(definition);
				DrawingPageInfo drawingPageInfo = (await info.ExtractFolderPageAsync(array2, definition, row.ReadRotationQuarterTurns, strategy, ct, selectedFields).ConfigureAwait(false)).Pages.Single();
				if (DrawingTemplateRules.Fingerprint(_templates.Get(original.Id, original.Revision)) != fingerprint)
				{
					throw new IOException("templateChanged");
				}
				Dictionary<string, DrawingFolderField> updated = drawingPageInfo.Fields.ToDictionary((DrawingFieldValue f) => f.Key, (DrawingFieldValue f) => new DrawingFolderField(f.Key, f.Name, f.RawText, f.Value, original.Fields.Single((DrawingInfoField d) => d.Key == f.Key).Required, f.Source, f.NeedsReview, f.Warnings, f.Confidence), StringComparer.Ordinal);
				DrawingFolderField[] array3 = (from field in original.Fields
					select updated.GetValueOrDefault(field.Key) ?? row.Fields.FirstOrDefault((DrawingFolderField old) => old.Key == field.Key) into field
					where field != null
					select field).Cast<DrawingFolderField>().ToArray();
				string revisionKey = original.RevisionHistory?.RevisionFieldKey;
				DrawingRevisionCheck historyEvidence;
				if (readHistory)
				{
					historyEvidence = drawingPageInfo.RevisionHistory;
				}
				else
				{
					historyEvidence = ((revisionKey != null) ? row.RevisionHistory : null);
				}
				if (historyEvidence != null && revisionKey != null)
				{
					string drawingRevision = (row.ManualValues.TryGetValue(revisionKey, out string value) ? (value ?? "") : (array3.FirstOrDefault((DrawingFolderField field) => field.Key == revisionKey)?.Value ?? ""));
					DrawingRevisionCheck drawingRevisionCheck = DrawingRevisionHistory.Compare(historyEvidence, drawingRevision);
					if (drawingRevisionCheck.DrawingRevision != historyEvidence.DrawingRevision || drawingRevisionCheck.NeedsReview != historyEvidence.NeedsReview || !drawingRevisionCheck.Warnings.SequenceEqual(historyEvidence.Warnings))
					{
						historyEvidence = drawingRevisionCheck;
					}
				}
				string[] warnings = row.Warnings.Where((string w) =>
				{
					bool flag4 = ((w == "croppedPage" || w == "ambiguousPaperSize"));
					return (flag4 || (requested != null && !readHistory)) && (historyEvidence == null || w != "revisionTableMismatch");
				}).Concat(drawingPageInfo.Warnings).Concat(historyEvidence?.Warnings ?? Array.Empty<string>())
					.Distinct()
					.ToArray();
				bool flag3 = historyEvidence?.NeedsReview ?? ((!readHistory) ? (original.RevisionHistory != null && (row.RevisionHistoryNeedsReview || row.Warnings.Any((string w) => w.StartsWith("revisionTable", StringComparison.Ordinal)))) : (drawingPageInfo.RevisionHistory?.NeedsReview ?? false));
				rows[i] = row with
				{
					Fields = array3,
					Error = "",
					ReviewConfirmed = false,
					Warnings = warnings,
					RevisionHistoryNeedsReview = flag3,
					RevisionHistory = historyEvidence,
					RevisionFieldKey = revisionKey,
					Status = ((array3.Any((DrawingFolderField f) => f.NeedsReview && !row.ManualValues.ContainsKey(f.Key)) | flag3) ? DrawingFolderRowStatus.NeedsReview : DrawingFolderRowStatus.Read)
				};
			}
			catch (Exception ex2) when ((ex2 is IOException || ex2 is UnauthorizedAccessException || ex2 is InvalidOperationException || ex2 is NotSupportedException || ex2 is ArgumentException))
			{
				rows[i] = row with
				{
					Status = DrawingFolderRowStatus.NeedsReview,
					Error = ex2.Message
				};
			}
			PdfRect Unit(PdfRect r)
			{
				return new PdfRect(r.X / row.UserUnit, r.Y / row.UserUnit, r.Width / row.UserUnit, r.Height / row.UserUnit);
			}
		}
	}

	internal static long AvailablePhysicalMemory()
	{
		var status = new PhysicalMemoryStatus { Length = (uint)Marshal.SizeOf<PhysicalMemoryStatus>() };
		return GlobalMemoryStatusEx(ref status) ? (long)status.AvailablePhysical : -1L;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct PhysicalMemoryStatus
	{
		public uint Length;
		public uint MemoryLoad;
		public ulong TotalPhysical;
		public ulong AvailablePhysical;
		public ulong TotalPageFile;
		public ulong AvailablePageFile;
		public ulong TotalVirtual;
		public ulong AvailableVirtual;
		public ulong AvailableExtendedVirtual;
	}

	[DllImport("kernel32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool GlobalMemoryStatusEx(ref PhysicalMemoryStatus status);

	public DrawingFolderBatch PreviewNames(DrawingFolderBatch batch, DrawingFolderNameOptions options) =>
		PreviewNames(batch, options, null);

	public DrawingFolderBatch PreviewNames(DrawingFolderBatch batch, DrawingFolderNameOptions options,
		IReadOnlyDictionary<DrawingFolderTemplateReference, DrawingInfoField>? disciplines)
	{
		bool flag = options.Fields == null;
		if (!flag)
		{
			int count = options.Fields.Count;
			bool flag2 = ((count < 1 || count > 34));
			flag = flag2;
		}
		bool flag3 = flag || options.Fields.Any(string.IsNullOrWhiteSpace) || options.Separator == null || options.Separator.Length > 16 || (options.Separators != null && (options.Separators.Count != options.Fields.Count - 1 || options.Separators.Any((string separator) => separator == null || separator.Length > 16))) || options.Prefix == null || options.Prefix.Length > 120 || options.Suffix == null || options.Suffix.Length > 120;
		if (!flag3)
		{
			int count = options.SequenceDigits;
			bool flag2 = ((count < 1 || count > 9));
			flag3 = flag2;
		}
		if (flag3 || options.SequenceStart < 0)
		{
			throw new ArgumentException("Invalid naming options.");
		}
		int sequence = options.SequenceStart;
		List<DrawingFolderRow> list = new List<DrawingFolderRow>();
		foreach (DrawingFolderRow row2 in batch.Rows)
		{
			DrawingFolderRow row = row2;
			string? disciplineKey = row.Template is { } reference
				? disciplines?.GetValueOrDefault(reference)?.Key : null;
			string?[] namingFields = options.Fields.Select(key =>
				key == DrawingFolderNameOptions.Discipline ? disciplineKey : key).ToArray();
			IEnumerable<(string, int)> enumerable = namingFields.Select((key, index) =>
				(Value: key == null ? "" : Part(key), Index: index));
			if (options.OmitEmptyFields)
			{
				enumerable = enumerable.Where(((string Value, int Index) part) => !string.IsNullOrWhiteSpace(part.Value));
			}
			StringBuilder stringBuilder = new StringBuilder();
			bool flag4 = true;
			foreach (var item in enumerable)
			{
				if (!flag4)
				{
					stringBuilder.Append(options.Separators?[item.Item2 - 1] ?? options.Separator);
				}
				stringBuilder.Append(item.Item1);
				flag4 = false;
			}
			string text = options.Prefix + stringBuilder?.ToString() + options.Suffix + ".pdf";
			List<string> list2 = DrawingFolderNames.Validate(text).ToList();
			string[] nameFieldKeys = namingFields.OfType<string>()
				.Where(key => key is not (DrawingFolderNameOptions.OriginalName or DrawingFolderNameOptions.Sequence))
				.Distinct(StringComparer.Ordinal).ToArray();
			if (nameFieldKeys.Any(key => !row.HasNamingField(key)))
			{
				list2.Add("unreadField");
			}
			list.Add(row with
			{
				NewFileName = text,
				NameFieldKeys = nameFieldKeys,
				NameIssues = list2
			});
			if (row.Included)
			{
				int count = sequence;
				sequence = count + 1;
			}
			string Part(string key)
			{
				if (!(key == "$original"))
				{
					if (!(key == "$sequence"))
					{
						return row.Value(key);
					}
					return sequence.ToString("D" + options.SequenceDigits, CultureInfo.InvariantCulture);
				}
				return Path.GetFileNameWithoutExtension(row.SourcePath);
			}
		}
		foreach (IGrouping<string, DrawingFolderRow> item2 in from g in list.Where((DrawingFolderRow r) => r.Included).GroupBy((DrawingFolderRow r) => r.NewFileName, StringComparer.OrdinalIgnoreCase)
			where g.Count() > 1
			select g)
		{
			foreach (DrawingFolderRow item3 in item2)
			{
				int index = list.IndexOf(item3);
				list[index] = item3 with
				{
					NameIssues = item3.NameIssues.Append("duplicateName").Distinct().ToArray()
				};
			}
		}
		return batch with
		{
			Rows = list
		};
	}

	public Task<DrawingFolderBatch> CheckNamesAsync(DrawingFolderBatch batch, DrawingFolderOutputOptions options, CancellationToken ct = default) =>
		CheckNamesAsync(batch, options, ct, null);

	internal async Task<DrawingFolderBatch> CheckNamesAsync(DrawingFolderBatch batch, DrawingFolderOutputOptions options,
		CancellationToken ct, Func<string, CancellationToken, Task<byte[]>>? readSource)
	{
		string root = DrawingFolderExecutor.NormalizeUserPath(batch.SourceDirectory);
		string output = ((options.Mode == DrawingFolderOutputMode.RenameInPlace) ? root : DrawingFolderExecutor.NormalizeUserPath(options.OutputDirectory));
		HashSet<string> blocked = (options.BlockedPaths ?? Array.Empty<string>()).Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
		DrawingFolderRow[] source = batch.Rows.Where((DrawingFolderRow r) => r.Included).ToArray();
		HashSet<string> sources = source.Select((DrawingFolderRow r) => Path.GetFullPath(r.SourcePath)).ToHashSet(StringComparer.OrdinalIgnoreCase);
		List<DrawingFolderRow> rows = new List<DrawingFolderRow>();
		foreach (DrawingFolderRow row in batch.Rows)
		{
			if (!row.Included)
			{
				rows.Add(row);
				continue;
			}
			ct.ThrowIfCancellationRequested();
			List<string> issues = DrawingFolderNames.Validate(row.NewFileName).ToList();
			string source2 = Path.GetFullPath(row.SourcePath);
			HashSet<string> namingKeys = (row.NameFieldKeys ?? row.Fields.Select((DrawingFolderField field) => field.Key).ToArray()).ToHashSet(StringComparer.Ordinal);
			DrawingFolderField[] source3 = row.Fields.Where((DrawingFolderField field) => namingKeys.Contains(field.Key)).ToArray();
			if (row.NameIssues.Contains("unreadField"))
			{
				issues.Add("unreadField");
			}
			string text = Path.Combine((options.Mode == DrawingFolderOutputMode.Copy) ? output : Path.GetDirectoryName(source2), row.NewFileName);
			if (!Inside(source2, root))
			{
				issues.Add("outsideSourceRoot");
			}
			string text2 = output;
			while (text2 != null && !Directory.Exists(text2) && !File.Exists(text2))
			{
				text2 = Path.GetDirectoryName(text2);
			}
			if (text2 == null || !Directory.Exists(text2) || File.Exists(output))
			{
				issues.Add("outputDirectoryUnavailable");
			}
			if (blocked.Contains(source2) || blocked.Contains(text))
			{
				issues.Add("openInLypdf");
			}
			if (row.PageCount != 1 || (row.NameFieldKeys == null && (row.Template == null || row.Fields.Count == 0)) || namingKeys.Any(key => !row.HasNamingField(key)))
			{
				issues.Add("notRead");
			}
			if (row.Error.Length > 0 && !(options.AllowNeedsReview && row.CanUseManualNameAfterReadError))
			{
				issues.Add(row.Error);
			}
			if (!options.AllowNeedsReview && source3.Any((DrawingFolderField f) => f.Required && string.IsNullOrWhiteSpace(row.Value(f.Key))))
			{
				issues.Add("requiredEmpty");
			}
			if (!options.AllowNeedsReview && !row.ReviewConfirmed && source3.Any((DrawingFolderField f) => f.NeedsReview && !row.ManualValues.ContainsKey(f.Key)))
			{
				issues.Add("needsReview");
			}
			if (row.Template != null)
			{
				try
				{
					DrawingInfoTemplate drawingInfoTemplate = _templates.Get(row.Template.Id, row.Template.Revision);
					if (!options.AllowNeedsReview && drawingInfoTemplate.Fields.Any((DrawingInfoField f) => namingKeys.Contains(f.Key) && f.Pattern.Length > 0 && !Regex.IsMatch(row.Value(f.Key), f.Pattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(50L))))
					{
						issues.Add("patternMismatch");
					}
					if (!options.AllowNeedsReview && !row.ReviewConfirmed && (row.RevisionHistoryNeedsReview || row.Warnings.Any((string w) => w.StartsWith("revisionTable", StringComparison.Ordinal))) && (row.NameFieldKeys == null || namingKeys.Contains(drawingInfoTemplate.RevisionHistory?.RevisionFieldKey ?? "revision")))
					{
						issues.Add("needsReview");
					}
				}
				catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is JsonException))
				{
					issues.Add("templateUnavailable");
				}
			}
			if (text.Length > 259)
			{
				issues.Add("pathTooLong");
			}
			if (Directory.Exists(text) || (File.Exists(text) && (options.Mode == DrawingFolderOutputMode.Copy || !sources.Contains(text))))
			{
				issues.Add("targetExists");
			}
			try
			{
				byte[] array = await (readSource?.Invoke(source2, ct) ?? ReadFrozenAsync(source2, ct)).ConfigureAwait(false);
				if (array.LongLength != row.SourceLength || Hash(array) != row.SourceSha256)
				{
					issues.Add("sourceChanged");
				}
				if (options.Mode == DrawingFolderOutputMode.RenameInPlace)
				{
					using (new FileStream(source2, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
					{
					}
				}
			}
			catch (Exception ex2) when ((ex2 is IOException || ex2 is UnauthorizedAccessException))
			{
				issues.Add("sourceUnavailable");
			}
			rows.Add(row with
			{
				NameIssues = issues.Distinct().ToArray()
			});
		}
		foreach (IGrouping<string, DrawingFolderRow> item in from g in rows.Where((DrawingFolderRow r) => r.Included).GroupBy((DrawingFolderRow r) => Path.Combine((options.Mode == DrawingFolderOutputMode.Copy) ? output : Path.GetDirectoryName(r.SourcePath), r.NewFileName), StringComparer.OrdinalIgnoreCase)
			where g.Count() > 1
			select g)
		{
			foreach (DrawingFolderRow item2 in item)
			{
				int index = rows.IndexOf(item2);
				rows[index] = item2 with
				{
					NameIssues = item2.NameIssues.Append("duplicateName").Distinct().ToArray()
				};
			}
		}
		return batch with
		{
			Rows = rows
		};
	}

	public async Task<DrawingFolderOperationPlan> PrepareAsync(DrawingFolderBatch batch, DrawingFolderOutputOptions options, CancellationToken ct = default) =>
		BuildCheckedPlan(await CheckNamesAsync(batch, options, ct).ConfigureAwait(false), options);

	internal static DrawingFolderOperationPlan BuildCheckedPlan(DrawingFolderBatch batch, DrawingFolderOutputOptions options)
	{
		DrawingFolderRow[] array = batch.Rows.Where((DrawingFolderRow r) => r.Included).ToArray();
		if (array.Length == 0)
		{
			throw new InvalidDataException("No drawings selected.");
		}
		if (array.Any((DrawingFolderRow r) => r.NameIssues.Count > 0))
		{
			throw new InvalidDataException(string.Join("; ", from r in array
				where r.NameIssues.Count > 0
				select r.RelativePath + ": " + string.Join(",", r.NameIssues)));
		}
		DrawingFolderOperationPlan drawingFolderOperationPlan = new DrawingFolderOperationPlan
		{
			BatchId = batch.Id,
			SourceDirectory = batch.SourceDirectory,
			OutputDirectory = ((options.Mode == DrawingFolderOutputMode.Copy) ? Path.GetFullPath(options.OutputDirectory) : batch.SourceDirectory),
			Mode = options.Mode,
			Entries = array.Select((DrawingFolderRow r) => new DrawingFolderOperationEntry(r.Id, r.SourcePath, Path.Combine((options.Mode == DrawingFolderOutputMode.Copy) ? Path.GetFullPath(options.OutputDirectory) : Path.GetDirectoryName(r.SourcePath), r.NewFileName), r.SourceSha256, r.SourceLength)).ToArray()
		};
		return drawingFolderOperationPlan with
		{
			PlanHash = DrawingFolderExecutor.ComputePlanHash(drawingFolderOperationPlan)
		};
	}

	public Task<DrawingFolderOperationResult> ExecuteAsync(DrawingFolderOperationPlan plan, IReadOnlyCollection<string>? blockedPaths = null, IProgress<DrawingFolderProgress>? progress = null, CancellationToken ct = default(CancellationToken))
	{
		return _executor.ExecuteAsync(plan, blockedPaths, progress, ct);
	}

	public Task<DrawingFolderOperationResult> UndoAsync(string journalPath, IReadOnlyCollection<string>? blockedPaths = null, IProgress<DrawingFolderProgress>? progress = null, CancellationToken ct = default(CancellationToken))
	{
		return _executor.UndoAsync(journalPath, blockedPaths, progress, ct);
	}

	private static string Hash(byte[] bytes)
	{
		return Convert.ToHexString(SHA256.HashData(bytes));
	}

	private static bool Inside(string path, string root)
	{
		if (!path.Equals(root, StringComparison.OrdinalIgnoreCase))
		{
			return path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
		}
		return true;
	}

	public static async Task<RenderedBitmap> ReadPreviewAsync(DrawingFolderRow row, CancellationToken ct, int longEdgePixels = 960)
	{
		byte[] bytes = await ReadFrozenAsync(row.SourcePath, ct, row.SourceLength).ConfigureAwait(false);
		if (Hash(bytes) != row.SourceSha256)
			throw new IOException("sourceChanged");

		using (await PdfiumGate.EnterAsync(ct).ConfigureAwait(false))
		{
			ct.ThrowIfCancellationRequested();
			using var document = new PdfDocument(bytes);
			if (document.PageCount == 0)
				throw new IOException("sourceUnavailable");
			var (width, height) = document.GetPageSize(0);
			double edge = Math.Max(width, height);
			if (!double.IsFinite(edge) || width <= 0 || height <= 0)
				throw new IOException("sourceUnavailable");
			int previewPixels = Math.Clamp(longEdgePixels, 960, 3072);
			int previewWidth = (int)Math.Floor(width / edge * previewPixels);
			return previewWidth > 0
				? document.RenderThumbnail(0, previewWidth)
				: document.Render(0, previewPixels * .75 / edge, 0);
		}
	}

	private static async Task<byte[]> ReadFrozenAsync(string path, CancellationToken ct, long? expectedLength = null)
	{
		using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
		long length = stream.Length;
		if (expectedLength.HasValue && expectedLength.Value != length)
		{
			throw new IOException("sourceChanged");
		}
		if (length <= 0 || length > MaximumSourceBytes)
		{
			throw new IOException("sourceSizeLimit");
		}
		byte[] bytes = new byte[checked((int)length)];
		await stream.ReadExactlyAsync(bytes, ct);
		return bytes;
	}
}
