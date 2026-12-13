using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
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

public sealed class DrawingInfoService(Func<OcrService?>? ocrFactory = null)
{
	private sealed class DocumentIdentity
	{
		public string Id { get; } = Guid.NewGuid().ToString("N");
	}

	private readonly SemaphoreSlim _requests = new SemaphoreSlim(1, 1);

	private readonly Dictionary<string, DrawingInfoReport> _cache = new Dictionary<string, DrawingInfoReport>();

	private readonly ConditionalWeakTable<PdfDocument, DocumentIdentity> _documentIds = new ConditionalWeakTable<PdfDocument, DocumentIdentity>();

	private OcrService? _usedOcr;

	private const int MaxPages = 500;

	public async Task<DrawingInfoTemplate> CreateFieldTemplateAsync(byte[] source, int referencePage, IReadOnlyList<(string Key, string Name, PdfRect Region, bool Required, bool SingleLine, string Pattern)> fields, string name, CancellationToken ct, PdfRect? revisionHistoryDisplay = null, bool newestFirst = true, string firstRevision = "", string revisionFieldKey = "revision")
	{
		ct.ThrowIfCancellationRequested();
		byte[] bytes = Freeze(source);
		(string Key, string Name, PdfRect Region, bool Required, bool SingleLine, string Pattern)[] selectedFields = fields.ToArray();
		PdfDocument doc = null;
		DrawingInfoTemplate result;
		try
		{
			using (await PdfiumGate.EnterAsync(ct))
			{
				ct.ThrowIfCancellationRequested();
				doc = new PdfDocument(bytes);
				OcrPageFrame ocrPageFrame = OcrPdfRenderer.Frame(doc, referencePage);
				result = DrawingTemplateRules.CreateFieldTemplate(ocrPageFrame.CropPage, DrawingTemplatePaper.FromGeometry(DrawingFolderPageGeometryReader.Read(doc, referencePage)), selectedFields, name, revisionHistoryDisplay, newestFirst, firstRevision, revisionFieldKey);
			}
		}
		finally
		{
			if (doc != null)
			{
				using (await PdfiumGate.EnterAsync())
				{
					doc.Dispose();
				}
			}
		}
		return result;
	}

	public async Task<DrawingInfoReport> ExtractAsync(byte[] source, DrawingInfoTemplate template, IReadOnlyList<int>? pages, OcrStrategy strategy = OcrStrategy.PreferNative, CancellationToken ct = default(CancellationToken), IProgress<(int Done, int Total)>? progress = null)
	{
		ct.ThrowIfCancellationRequested();
		return await ExtractCoreAsync(Freeze(source), null, 0, null, template, pages, strategy, ct, progress).ConfigureAwait(continueOnCapturedContext: false);
	}

	public Task<DrawingInfoReport> ExtractFromDocumentAsync(PdfDocument document, int version, Func<bool> isCurrent, DrawingInfoTemplate template, IReadOnlyList<int>? pages, OcrStrategy strategy = OcrStrategy.PreferNative, CancellationToken ct = default(CancellationToken), IProgress<(int Done, int Total)>? progress = null, IReadOnlyCollection<string>? fieldKeys = null)
	{
		ArgumentNullException.ThrowIfNull(document, "document");
		ArgumentNullException.ThrowIfNull(isCurrent, "isCurrent");
		return ExtractCoreAsync(null, document, version, isCurrent, template, pages, strategy, ct, progress, fieldKeys);
	}

	internal Task<DrawingInfoReport> ExtractFolderPageAsync(byte[] source, DrawingInfoTemplate template, int rotationQuarterTurns,
		OcrStrategy strategy, CancellationToken ct, IReadOnlyCollection<string>? fieldKeys = null)
	{
		ct.ThrowIfCancellationRequested();
		return ExtractCoreAsync(Freeze(source), null, 0, null, template, [0], strategy, ct, null, fieldKeys,
			rotationQuarterTurns: ((rotationQuarterTurns % 4) + 4) % 4);
	}

	private async Task<DrawingInfoReport> ExtractCoreAsync(byte[]? bytes, PdfDocument? borrowedDocument, int version, Func<bool>? isCurrent, DrawingInfoTemplate template, IReadOnlyList<int>? pages, OcrStrategy strategy, CancellationToken ct, IProgress<(int Done, int Total)>? progress, IReadOnlyCollection<string>? fieldKeys = null, int rotationQuarterTurns = 0)
	{
		ct.ThrowIfCancellationRequested();
		DrawingTemplateRules.Validate(template);
		DrawingSharedLayout? shared = template.SharedLayout;
		template = DrawingTemplateStore.Parse(JsonSerializer.SerializeToUtf8Bytes(template, DrawingTemplateStore.JsonOptions));
		DrawingFieldReadPlan readPlan = DrawingFieldReadPlan.Create(template, (fieldKeys != null) ? fieldKeys.ToArray() : null);
		int[] selected = ((pages != null) ? pages.ToArray() : null);
		await _requests.WaitAsync(ct).ConfigureAwait(continueOnCapturedContext: false);
		PdfDocument doc = borrowedDocument;
		DrawingInfoReport result;
		try
		{
			int count;
			string hash;
			string cacheIdentity;
			using (await PdfiumGate.EnterAsync(ct))
			{
				Check();
				if (doc == null)
				{
					doc = new PdfDocument(bytes);
				}
				count = doc.PageCount;
				if (rotationQuarterTurns != 0 && borrowedDocument == null && count == 1)
				{
					doc.SetPageRotation(0, (doc.GetPageRotation(0) + rotationQuarterTurns) % 4);
				}
				hash = ((borrowedDocument == null) ? Convert.ToHexString(SHA256.HashData(bytes)) : doc.GetOriginalSha256());
				cacheIdentity = ((borrowedDocument == null) ? hash : ("loaded:" + _documentIds.GetValue(doc, (PdfDocument _) => new DocumentIdentity()).Id + ":" + version));
			}
			if (selected == null)
			{
				selected = Enumerable.Range(0, count).ToArray();
			}
			int num = ((borrowedDocument == null) ? 500 : count);
			if (selected.Length < 1 || selected.Length > num || selected.Distinct().Count() != selected.Length || selected.Any((int p) => p < 0 || p >= count))
			{
				throw new InvalidDataException((borrowedDocument == null) ? "Select 1–500 distinct valid pages." : "Select distinct valid pages.");
			}
			string fingerprint = DrawingTemplateRules.Fingerprint(template);
			string key = cacheIdentity + ":rotation=" + rotationQuarterTurns + ":" + fingerprint + ":" + strategy.ToString() + ":" + string.Join(",", selected) + ":" + (_usedOcr?.ModelVersion ?? "native") + ":fields=" + string.Join(",", readPlan.Fields.Select((DrawingInfoField drawingInfoField2) => drawingInfoField2.Key));
			if (_cache.TryGetValue(key, out DrawingInfoReport value))
			{
				Check();
				result = value with
				{
					FromCache = true
				};
			}
			else
			{
				List<DrawingPageInfo> rows = new List<DrawingPageInfo>();
				var titleField = template.Fields.FirstOrDefault(field => field.Key == "drawingTitle");
				int textBudget = 0;
				int[] array = selected;
				foreach (int page in array)
				{
					Check();
					PdfPoint? detectedCorner = null;
					double[] horizontal = Array.Empty<double>();
					double[] vertical = Array.Empty<double>();
					bool located = true;
					List<string> warnings = new List<string>();
					PdfTextSnapshot nativeSnapshot = null;
					HashSet<string> unmappedFields = new HashSet<string>(StringComparer.Ordinal);
					OcrPageFrame frame;
					PdfPoint corner;
					PdfPoint expectedCorner;
					double userUnit = 1;
					using (await PdfiumGate.EnterAsync(ct))
					{
						Check();
						frame = OcrPdfRenderer.Frame(doc, page);
						corner = new PdfPoint(frame.CropPage.DisplayWidth, frame.CropPage.DisplayHeight);
						expectedCorner = corner;
						if (shared != null)
						{
							DrawingFolderPageGeometry geometry = DrawingFolderPageGeometryReader.Read(doc, page, frame);
							userUnit = geometry.UserUnit;
							located = shared.Matches(geometry.WidthMm, geometry.HeightMm, geometry.VisibleWidthMm, geometry.VisibleHeightMm);
							if (!located)
								warnings.Add("frameMismatch");
						}
						if (located && readPlan.Fields.Length != 0 && strategy != OcrStrategy.ForceOcr)
						{
							PdfTextLayer pdfTextLayer = doc.AcquireTextLayer(page);
							if (pdfTextLayer != null)
							{
								nativeSnapshot = pdfTextLayer.Snapshot;
								DrawingInfoField[] fields = readPlan.Fields;
								foreach (DrawingInfoField drawingInfoField in fields)
								{
									if (pdfTextLayer.HasUnicodeMapError(ToMedia(FieldDisplay(drawingInfoField)), frame))
									{
										unmappedFields.Add(drawingInfoField.Key);
									}
								}
							}
						}
					}
					List<DrawingFieldValue> values = new List<DrawingFieldValue>();
					DrawingInfoField[] fields2 = readPlan.Fields;
					foreach (DrawingInfoField field in fields2)
					{
						Check();
						if (!located)
						{
							values.Add(new DrawingFieldValue(field.Key, field.Name, "", "", "unavailable", null, "", null, NeedsReview: true, ["frameMismatch"]));
							continue;
						}
						PdfRect display = FieldDisplay(field);
						if (!DrawingTemplateRules.Inside(display, new PdfRect(0.0, 0.0, frame.CropPage.DisplayWidth, frame.CropPage.DisplayHeight)))
						{
							values.Add(new DrawingFieldValue(field.Key, field.Name, "", "", "unavailable", null, "", display, NeedsReview: true, ["fieldOutOfPage"]));
							continue;
						}
						PdfRect media = ToMedia(display);
						OcrResult result2 = null;
						string native = "";
						List<string> fieldWarnings = new List<string>();
						if (strategy != OcrStrategy.ForceOcr)
						{
							native = nativeSnapshot?.ExtractRegionText(media, frame, !field.SingleLine, alignDrawingNumberUnderscores: field.Key == "drawingNumber") ?? "";
						}
						bool flag = OcrTextQuality.Usable(native) && !unmappedFields.Contains(field.Key);
						bool verifyTitle = strategy == OcrStrategy.PreferNative && flag && field.Key == "drawingTitle";
						bool verifyNumber = strategy == OcrStrategy.PreferNative && flag && field.SingleLine &&
							field.Key == "drawingNumber" && IsDrawingCode(DrawingNumber(native)) && nativeSnapshot != null &&
							(nativeSnapshot.HasOverprintedGlyphs(media, frame, userUnit) ||
								(titleField != null && nativeSnapshot.HasOverprintedGlyphs(ToMedia(FieldDisplay(titleField)), frame, userUnit)));
						if (strategy == OcrStrategy.ForceOcr || (strategy == OcrStrategy.PreferNative && (!flag || verifyTitle || verifyNumber)))
						{
							try
							{
								_usedOcr = ocrFactory?.Invoke();
								if (_usedOcr != null)
								{
									OcrResult recognized = await _usedOcr.RecognizeAsync(doc, version, page, media, OcrStrategy.ForceOcr, OcrQuality.SmallText, Current, ct, null, (!verifyTitle && field.SingleLine) ? OcrRecognitionMode.SingleLine : OcrRecognitionMode.Automatic, !verifyTitle && field.SingleLine, includeAnnotations: false, reuseCachedPage: true,
										correctDrawingNumberPunctuation: field.Key == "drawingNumber").ConfigureAwait(continueOnCapturedContext: false);
									if (field.Key == "drawingTitle")
										recognized = OrderFieldLines(recognized, frame);
									if (verifyNumber)
									{
										var verification = await VerifyDrawingNumberAsync(_usedOcr, doc, version, page, frame, media, native, recognized, Current, ct);
										result2 = verification.Result;
										if (verification.Conflict)
											fieldWarnings.Add("nativeTextConflict");
									}
									else if (!verifyTitle)
									{
										result2 = recognized;
										if (field.Key == "drawingNumber" && !field.SingleLine)
											result2 = await RetrySplitDrawingNumberAsync(_usedOcr, doc, version, page, frame, media, recognized, Current, ct).ConfigureAwait(false);
									}
									else if (!DrawingFieldText.SameRecognizedText(native, recognized.Text))
									{
										bool flag2 = recognized.Lines.Count > 0 && recognized.Lines.All((OcrLine line) => line.Confidence >= 0.98);
										if (flag2)
										{
											flag2 = await VerifyFieldLinesAsync(doc, version, page, media, recognized, Current, ct);
										}
										if (flag2)
										{
											result2 = recognized;
										}
										else
										{
											fieldWarnings.Add("nativeTextConflict");
										}
									}
									if (!verifyTitle && !verifyNumber && field.SingleLine && result2 != null)
									{
										IReadOnlyList<OcrLine> lines = result2.Lines;
										if (lines != null && lines.Count > 0 && lines.Any(line => line.Confidence < 0.95) &&
											lines.All(line => line.DrawingNumberCorrection == null))
										{
											OcrResult ocrResult = await _usedOcr.RecognizeAsync(doc, version, page, media, OcrStrategy.ForceOcr, OcrQuality.SmallText, Current, ct, null, OcrRecognitionMode.Automatic, trimLineWhitespace: false, includeAnnotations: false, reuseCachedPage: true).ConfigureAwait(continueOnCapturedContext: false);
											OcrLine[] array2 = ocrResult.Lines.Where((OcrLine line) => line.Confidence >= 0.98 && DrawingFieldText.SameRecognizedText(line.Text, result2.Text)).ToArray();
											if (array2.Length == 1)
											{
												result2 = ocrResult with
												{
													Lines = array2
												};
											}
										}
									}
								}
								else if (!flag)
								{
									fieldWarnings.Add("ocrUnavailable");
								}
							}
							catch (Exception ex) when ((ex is IOException || ex is InvalidDataException || ex is NotSupportedException))
							{
								fieldWarnings.Add("ocrUnavailable");
							}
						}
						Check();
						string text = result2?.Text ?? native;
						string valueText = result2?.Lines.Count == 1 ? result2.Lines[0].DrawingNumberCorrection ?? text : text;
						string value2 = field.SingleLine ? OcrTextQuality.NormalizeField(valueText) : DrawingFieldText.JoinWrappedLines(valueText);
						value2 = DrawingFieldText.NormalizeRecognizedValue(field.Key, value2);
						if (result2 == null && unmappedFields.Contains(field.Key))
						{
							fieldWarnings.Add("nativeTextUnreliable");
						}
						// An OCR "I" can be a valid revision or a digit. Keep the evidence and ask for review.
						if ((result2 != null && field.Key == "revision" && value2 == "I") ||
							(result2?.Lines.Any((OcrLine line) => line.Confidence < 0.95) ?? false))
						{
							fieldWarnings.Add("fieldLowConfidence");
						}
						if (DrawingFieldText.ContainsFieldCaption(field.Key, value2))
						{
							fieldWarnings.Add("fieldRegionMismatch");
						}
						bool needsReview = (field.Required && string.IsNullOrWhiteSpace(value2)) || value2.Length > 1024 || (!string.IsNullOrWhiteSpace(value2) && !((result2 == null) ? OcrTextQuality.Usable(value2) : OcrTextQuality.HasReadableCharacters(value2))) || (result2?.NeedsReview ?? false) || (result2?.Lines.Any((OcrLine l) => l.Confidence < 0.95) ?? false) || fieldWarnings.Count > 0;
						if (field.Required && string.IsNullOrWhiteSpace(value2))
						{
							fieldWarnings.Add("requiredEmpty");
						}
						if (field.Pattern.Length > 0 && !Regex.IsMatch(value2, field.Pattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(50L)))
						{
							needsReview = true;
							fieldWarnings.Add("patternMismatch");
						}
						if (value2.Length > 1024 || text.Length > 1024)
						{
							needsReview = true;
							fieldWarnings.Add("textTruncated");
						}
						text = text.Substring(0, Math.Min(text.Length, 1024));
						value2 = value2.Substring(0, Math.Min(value2.Length, 1024));
						textBudget += Encoding.UTF8.GetByteCount(text) + Encoding.UTF8.GetByteCount(value2);
						if (textBudget > 1048576)
						{
							throw new InvalidDataException("Drawing field evidence exceeds 1 MiB; process fewer pages.");
						}
						values.Add(new DrawingFieldValue(field.Key, field.Name, text, value2, (result2 == null) ? "nativeText" : "ocr", result2?.Lines.Select((OcrLine l) => l.Confidence).DefaultIfEmpty(0.0).Min(), result2?.ModelVersion ?? "", display, needsReview, fieldWarnings.ToArray()));
					}
					string title = "";
					DrawingRevisionCheck drawingRevisionCheck = null;
					DrawingRevisionHistoryTemplate historyDefinition = readPlan.RevisionHistory;
					if ((object)historyDefinition != null)
					{
						PdfRect historyDisplay = shared?.RevisionRegion?.ToDisplay(corner.X, corner.Y, userUnit) ??
							DrawingTemplateRules.AtCorner(historyDefinition.RegionFromCornerMm, corner);
						drawingRevisionCheck = await ReadRevisionHistoryAsync(doc, frame, page, historyDisplay, located, historyDefinition, values.FirstOrDefault((DrawingFieldValue f) => f.Key == historyDefinition.RevisionFieldKey)?.Value ?? "", strategy, ct, nativeSnapshot, version, Current);
					}
					Check();
					textBudget += Encoding.UTF8.GetByteCount(drawingRevisionCheck?.RawText ?? "");
					if (textBudget > 1048576)
					{
						throw new InvalidDataException("Drawing field evidence exceeds 1 MiB; process fewer pages.");
					}
					rows.Add(new DrawingPageInfo(page + 1, frame.CropPage.DisplayWidth, frame.CropPage.DisplayHeight, PageSizePresets.RecognizePoints(frame.CropPage.DisplayWidth, frame.CropPage.DisplayHeight), located, values.AsReadOnly(), title, !located || values.Any((DrawingFieldValue v) => v.NeedsReview) || (drawingRevisionCheck?.NeedsReview ?? false), warnings.AsReadOnly(), new DrawingRegistrationEvidence(expectedCorner, detectedCorner, horizontal, vertical), drawingRevisionCheck));
					progress?.Report((rows.Count, selected.Length));
					frame = null;

					PdfRect ToMedia(PdfRect display)
					{
						PdfRect relative = RegionBookmarkLayout.FromDisplay(display, frame.CropPage);
						return new PdfRect(relative.X + frame.VisibleRegion.X, relative.Y + frame.VisibleRegion.Y, relative.Width, relative.Height);
					}

					PdfRect FieldDisplay(DrawingInfoField field) => shared != null
						? shared.Regions[field.Key].ToDisplay(corner.X, corner.Y, userUnit)
						: DrawingTemplateRules.AtCorner(field.RegionFromCornerMm, corner);
				}
				foreach (IGrouping<string, DrawingPageInfo> item in from r in rows
					where r.Located
					group r by string.Join("\u001f", new string[2] { "drawingNumber", "revision" }.Select((string text2) => r.Fields.FirstOrDefault((DrawingFieldValue f) => f.Key == text2)?.Value ?? "")) into g
					where g.Count() > 1 && !string.IsNullOrWhiteSpace(g.First().Fields.FirstOrDefault((DrawingFieldValue f) => f.Key == "drawingNumber")?.Value)
					select g)
				{
					DrawingPageInfo[] array3 = item.ToArray();
					foreach (DrawingPageInfo drawingPageInfo in array3)
					{
						int index = rows.IndexOf(drawingPageInfo);
						rows[index] = drawingPageInfo with
						{
							NeedsReview = true,
							Warnings = drawingPageInfo.Warnings.Append("duplicateNumberRevision").ToArray()
						};
					}
				}
				Check();
				DrawingInfoReport drawingInfoReport = new DrawingInfoReport(hash, template.Id, template.Revision, fingerprint, DateTimeOffset.UtcNow, rows.AsReadOnly());
				key = cacheIdentity + ":rotation=" + rotationQuarterTurns + ":" + fingerprint + ":" + strategy.ToString() + ":" + string.Join(",", selected) + ":" + (_usedOcr?.ModelVersion ?? "native") + ":fields=" + string.Join(",", readPlan.Fields.Select((DrawingInfoField drawingInfoField2) => drawingInfoField2.Key));
				if (_cache.Count >= 4)
				{
					_cache.Clear();
				}
				if (!rows.Any((DrawingPageInfo r) =>
				{
					if (!r.Fields.Any((DrawingFieldValue f) => f.Warnings.Contains("ocrUnavailable")))
					{
						DrawingRevisionCheck? revisionHistory = r.RevisionHistory;
						if ((object)revisionHistory == null)
						{
							return false;
						}
						return revisionHistory.Warnings.Contains("ocrUnavailable");
					}
					return true;
				}))
				{
					_cache[key] = drawingInfoReport;
				}
				result = drawingInfoReport;
			}
		}
		finally
		{
			try
			{
				if (borrowedDocument == null && doc != null)
				{
					using (await PdfiumGate.EnterAsync())
					{
						doc.Dispose();
					}
				}
			}
			finally
			{
				_requests.Release();
			}
		}
		return result;
		void Check()
		{
			ct.ThrowIfCancellationRequested();
			if (!Current())
			{
				throw new OperationCanceledException(ct);
			}
		}
		bool Current()
		{
			if (!ct.IsCancellationRequested && (doc == null || !doc.IsDisposed) && (doc == null || doc.ContentVersion == version))
			{
				return isCurrent?.Invoke() ?? true;
			}
			return false;
		}
	}

	private static async Task<(OcrResult? Result, bool Conflict)> VerifyDrawingNumberAsync(OcrService ocr, PdfDocument doc,
		int version, int page, OcrPageFrame frame, PdfRect region, string native, OcrResult line, Func<bool> current, CancellationToken ct)
	{
		if (line.Lines.Count != 1 || line.Lines[0].Confidence < 0.98)
			return (null, false);
		string original = DrawingNumber(native);
		string visual = DrawingNumber(line.Lines[0].DrawingNumberCorrection ?? line.Text);
		if (!IsDrawingCode(visual) || DrawingFieldText.SameRecognizedText(original, visual))
			return (null, false);
		// Keep this native code when the line recognizer only saw part of it.
		if (original.Length > visual.Length && (original.StartsWith(visual, StringComparison.Ordinal) ||
			original.EndsWith(visual, StringComparison.Ordinal)))
			return (null, false);

		var detected = OrderFieldLines(await ocr.RecognizeAsync(doc, version, page, region, OcrStrategy.ForceOcr,
			OcrQuality.SmallText, current, ct, mode: OcrRecognitionMode.Automatic, includeAnnotations: false,
			reuseCachedPage: true).ConfigureAwait(false), frame);
		bool agree = detected.Lines.Count > 0 && detected.Lines.All(item => item.Confidence >= 0.92) &&
			DrawingFieldText.SameRecognizedText(visual, DrawingNumber(detected.Text));
		return agree ? (line, false) : (null, true);
	}

	private static string DrawingNumber(string text) =>
		DrawingFieldText.NormalizeRecognizedValue("drawingNumber", OcrTextQuality.NormalizeField(text));

	internal static bool IsDrawingCode(string text) => text.Length is >= 2 and <= 64 &&
		text.Any(char.IsAsciiDigit) && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '/' or '–' or '—' or '−' or '－');

	private static OcrResult OrderFieldLines(OcrResult result, OcrPageFrame frame)
	{
		if (result.Lines.Count < 2 || result.Lines.Any(line => line.Quad.Count != 4))
			return result;
		var boxes = result.Lines.Select(line =>
		{
			double x = line.Quad.Min(point => point.X);
			double y = line.Quad.Min(point => point.Y);
			var bounds = frame.ToDisplay(new PdfRect(x, y, line.Quad.Max(point => point.X) - x,
				line.Quad.Max(point => point.Y) - y));
			return (Line: line, Bounds: bounds);
		}).OrderBy(entry => entry.Bounds.Y).ToArray();
		if (boxes.Any(entry => entry.Bounds.Height <= 0 || entry.Bounds.Width <= 0))
			return result;

		var rows = new List<List<(OcrLine Line, PdfRect Bounds)>>();
		foreach (var entry in boxes)
		{
			var row = rows.LastOrDefault(candidate => SameRow(candidate[0].Bounds, entry.Bounds));
			if (row == null)
				rows.Add([entry]);
			else
				row.Add(entry);
		}
		return result with { Lines = rows.SelectMany(row => row.OrderBy(entry => entry.Bounds.X)).Select(entry => entry.Line).ToArray() };

		static bool SameRow(PdfRect a, PdfRect b) =>
			Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y) >= Math.Min(a.Height, b.Height) * 0.5;
	}

	private static async Task<OcrResult> RetrySplitDrawingNumberAsync(OcrService ocr, PdfDocument doc, int version,
		int page, OcrPageFrame frame, PdfRect region, OcrResult recognized, Func<bool> current, CancellationToken ct)
	{
		if (recognized.Lines.Count is < 2 or > 8 || recognized.Lines.Any(line =>
			line.Quad.Count != 4 || line.Text.Any(c => !char.IsAsciiLetterOrDigit(c) && !char.IsWhiteSpace(c) && c is not ('-' or '_'))))
			return recognized;

		var fragments = recognized.Lines.Select(line =>
		{
			double left = line.Quad.Min(point => point.X);
			double top = line.Quad.Min(point => point.Y);
			var bounds = frame.ToDisplay(new PdfRect(left, top, line.Quad.Max(point => point.X) - left,
				line.Quad.Max(point => point.Y) - top));
			return (Text: line.Text, Bounds: bounds);
		}).OrderBy(fragment => fragment.Bounds.X).ToArray();
		var words = fragments.Where(fragment => fragment.Text.Any(char.IsAsciiLetterOrDigit)).ToArray();
		if (words.Length < 2 || words.Any(word => word.Bounds.Height <= 0))
			return recognized;

		// Separate physical rows keep the original multiline result.
		double commonHeight = words.Min(word => word.Bounds.Y + word.Bounds.Height) - words.Max(word => word.Bounds.Y);
		if (commonHeight < words.Min(word => word.Bounds.Height) * 0.45)
			return recognized;

		OcrResult candidate;
		try
		{
			candidate = await ocr.RecognizeAsync(doc, version, page, region, OcrStrategy.ForceOcr,
				OcrQuality.SmallText, current, ct, null, OcrRecognitionMode.SingleLine, trimLineWhitespace: true,
				includeAnnotations: false, reuseCachedPage: true, correctDrawingNumberPunctuation: true).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException)
		{
			return recognized;
		}
		if (candidate.Lines.Count != 1 || candidate.Lines[0].Confidence < 0.95)
			return recognized;

		string observed = DrawingFieldText.NormalizeRecognizedValue("drawingNumber",
			string.Concat(fragments.Select(fragment => fragment.Text)));
		string recovered = DrawingFieldText.NormalizeRecognizedValue("drawingNumber", candidate.Lines[0].DrawingNumberCorrection ?? candidate.Text);
		if (recovered.Length <= observed.Length)
			return recognized;
		// Only insert missing separators. Keep all characters the detector already read.
		int matched = 0;
		foreach (char c in recovered)
		{
			if (matched < observed.Length && c == observed[matched])
				matched++;
			else if (c is not ('-' or '_'))
				return recognized;
		}
		return matched == observed.Length ? candidate : recognized;
	}

	private async Task<bool> VerifyFieldLinesAsync(PdfDocument doc, int version, int page, PdfRect region, OcrResult candidate, Func<bool> current, CancellationToken ct)
	{
		bool flag = _usedOcr == null;
		if (!flag)
		{
			int count = candidate.Lines.Count;
			bool flag2 = ((count > 8 || count == 0));
			flag = flag2;
		}
		if (flag)
		{
			return false;
		}
		foreach (OcrLine line in candidate.Lines)
		{
			if (line.Quad.Count == 0)
			{
				return false;
			}
			double num = Math.Max(region.X, line.Quad.Min((PdfPoint p) => p.X) - 1.0);
			double num2 = Math.Max(region.Y, line.Quad.Min((PdfPoint p) => p.Y) - 1.0);
			double num3 = Math.Min(region.X + region.Width, line.Quad.Max((PdfPoint p) => p.X) + 1.0);
			double num4 = Math.Min(region.Y + region.Height, line.Quad.Max((PdfPoint p) => p.Y) + 1.0);
			if (num3 <= num || num4 <= num2)
			{
				return false;
			}
			OcrResult ocrResult = await _usedOcr.RecognizeAsync(doc, version, page, new PdfRect(num, num2, num3 - num, num4 - num2), OcrStrategy.ForceOcr, OcrQuality.SmallText, current, ct, null, OcrRecognitionMode.SingleLine, trimLineWhitespace: true, includeAnnotations: false, reuseCachedPage: true).ConfigureAwait(continueOnCapturedContext: false);
			if (ocrResult.Lines.Count != 1 || ocrResult.Lines[0].Confidence < 0.95 || !DrawingFieldText.SameRecognizedText(line.Text, ocrResult.Text))
			{
				return false;
			}
		}
		return true;
	}

	private async Task<DrawingRevisionCheck> ReadRevisionHistoryAsync(PdfDocument doc, OcrPageFrame frame, int page, PdfRect display, bool located, DrawingRevisionHistoryTemplate definition, string drawingRevision, OcrStrategy strategy, CancellationToken ct, PdfTextSnapshot? nativeSnapshot, int version, Func<bool> isCurrent)
	{
		if (!located || !DrawingTemplateRules.Inside(display, new PdfRect(0.0, 0.0, frame.CropPage.DisplayWidth, frame.CropPage.DisplayHeight)))
		{
			return DrawingRevisionHistory.Read(Array.Empty<DrawingRevisionToken>(), definition, drawingRevision, "unavailable", display, new string[1] { "revisionTableOutside" });
		}
		PdfRect pdfRect = RegionBookmarkLayout.FromDisplay(display, frame.CropPage);
		PdfRect pdfRect2 = new PdfRect(pdfRect.X + frame.VisibleRegion.X, pdfRect.Y + frame.VisibleRegion.Y, pdfRect.Width, pdfRect.Height);
		IReadOnlyList<DrawingRevisionToken> tokens = Array.Empty<DrawingRevisionToken>();
		if (strategy != OcrStrategy.ForceOcr)
		{
			tokens = nativeSnapshot?.ExtractRegionWords(pdfRect2, frame) ?? Array.Empty<DrawingRevisionToken>();
		}
		DrawingRevisionCheck result = DrawingRevisionHistory.Read(tokens, definition, drawingRevision, "nativeText", display);
		if (strategy == OcrStrategy.NativeOnly || (strategy == OcrStrategy.PreferNative && result.Entries.Length != 0 && !result.Warnings.Contains("revisionTableAmbiguous")))
		{
			return result;
		}
		try
		{
			_usedOcr = ocrFactory?.Invoke();
			if (_usedOcr == null)
			{
				return result with
				{
					NeedsReview = true,
					Warnings = result.Warnings.Append("ocrUnavailable").Distinct().ToArray()
				};
			}
			tokens = (await _usedOcr.RecognizeAsync(doc, version, page, pdfRect2, OcrStrategy.ForceOcr, OcrQuality.SmallText, isCurrent, ct, null, OcrRecognitionMode.Automatic, trimLineWhitespace: false, includeAnnotations: false, reuseCachedPage: true).ConfigureAwait(continueOnCapturedContext: false)).Lines.Where((OcrLine l) => l.Quad.Count > 0).Select((OcrLine l) =>
			{
				double num10 = l.Quad.Min((PdfPoint p) => p.X);
				double num11 = l.Quad.Min((PdfPoint p) => p.Y);
				return new DrawingRevisionToken(l.Text, frame.ToDisplay(new PdfRect(num10, num11, l.Quad.Max((PdfPoint p) => p.X) - num10, l.Quad.Max((PdfPoint p) => p.Y) - num11)), l.Confidence);
			}).ToArray();
			DrawingRevisionCheck drawingRevisionCheck = DrawingRevisionHistory.Read(tokens, definition, drawingRevision, "ocr", display);
			if (!drawingRevisionCheck.Warnings.Contains("revisionTableLowConfidence") || drawingRevisionCheck.Warnings.Contains("revisionTableAmbiguous"))
			{
				return drawingRevisionCheck;
			}
			DrawingRevisionToken[] array = (from token in DrawingRevisionHistory.ColumnTokens(tokens)
				where token.Confidence < 0.95
				select token).Take(5).ToArray();
			int num = array.Length;
			if ((num > 4 || num == 0))
			{
				return drawingRevisionCheck;
			}
			List<DrawingRevisionToken> evidence = tokens.ToList();
			DrawingRevisionToken[] array2 = array;
			foreach (DrawingRevisionToken drawingRevisionToken in array2)
			{
				double num3 = Math.Clamp(drawingRevisionToken.Bounds.Height * 0.12, 1.0, 3.0);
				double num4 = Math.Max(display.X, drawingRevisionToken.Bounds.X - num3);
				double num5 = Math.Max(display.Y, drawingRevisionToken.Bounds.Y - num3);
				double num6 = Math.Min(display.X + display.Width, drawingRevisionToken.Bounds.X + drawingRevisionToken.Bounds.Width + num3);
				double num7 = Math.Min(display.Y + display.Height, drawingRevisionToken.Bounds.Y + drawingRevisionToken.Bounds.Height + num3);
				PdfRect rect = new PdfRect(num4, num5, num6 - num4, num7 - num5);
				if (rect.Width <= 0.0 || rect.Height <= 0.0 || rect.Width > 120.0 || rect.Height > 80.0)
				{
					continue;
				}
				PdfRect pdfRect3 = RegionBookmarkLayout.FromDisplay(rect, frame.CropPage);
				PdfRect value = new PdfRect(pdfRect3.X + frame.VisibleRegion.X, pdfRect3.Y + frame.VisibleRegion.Y, pdfRect3.Width, pdfRect3.Height);
				try
				{
					foreach (OcrLine item in (await _usedOcr.RecognizeAsync(doc, version, page, value, OcrStrategy.ForceOcr, OcrQuality.SmallText, isCurrent, ct, null, OcrRecognitionMode.SingleLine, trimLineWhitespace: true, includeAnnotations: false, reuseCachedPage: true).ConfigureAwait(continueOnCapturedContext: false)).Lines.Where((OcrLine line) => line.Quad.Count > 0))
					{
						double num8 = item.Quad.Min((PdfPoint point) => point.X);
						double num9 = item.Quad.Min((PdfPoint point) => point.Y);
						evidence.Add(new DrawingRevisionToken(item.Text, frame.ToDisplay(new PdfRect(num8, num9, item.Quad.Max((PdfPoint point) => point.X) - num8, item.Quad.Max((PdfPoint point) => point.Y) - num9)), item.Confidence));
					}
				}
				catch (Exception ex) when ((ex is IOException || ex is InvalidDataException || ex is NotSupportedException))
				{
				}
			}
			return DrawingRevisionHistory.Read(evidence, definition, drawingRevision, "ocr", display);
		}
		catch (Exception ex2) when ((ex2 is IOException || ex2 is InvalidDataException || ex2 is NotSupportedException))
		{
			return result with
			{
				NeedsReview = true,
				Warnings = result.Warnings.Append("ocrUnavailable").Distinct().ToArray()
			};
		}
	}

	private static byte[] Freeze(byte[] source)
	{
		int num = source.Length;
		if ((num < 1 || num > 134217728))
		{
			throw new InvalidDataException("Drawing source exceeds 128 MiB.");
		}
		return (byte[])source.Clone();
	}

	public static byte[] Csv(DrawingInfoReport report, string sourceName)
	{
		IReadOnlyList<DrawingFieldValue> source = report.Pages.FirstOrDefault()?.Fields ?? Array.Empty<DrawingFieldValue>();
		bool history = report.Pages.Any((DrawingPageInfo p) => p.RevisionHistory != null);
		List<string> list = new List<string>();
		list.Add(string.Join(",", new string[4] { "source", "page", "pageSize", "needsReview" }.Concat(source.Select((DrawingFieldValue f) => f.Name)).Concat((!history) ? Array.Empty<string>() : new string[4] { "revisionHistory", "latestRevision", "missingRevisions", "revisionChecks" }).Select(Cell)));
		List<string> list2 = list;
		list2.AddRange(report.Pages.Select((DrawingPageInfo r) => string.Join(",", new string[4]
		{
			sourceName,
			r.Page.ToString(),
			r.PageSize,
			r.NeedsReview ? "true" : "false"
		}.Concat(r.Fields.Select((DrawingFieldValue f) => f.Value)).Concat((!history) ? Array.Empty<string>() : new string[4]
		{
			string.Join(" / ", r.RevisionHistory?.Entries ?? Array.Empty<string>()),
			r.RevisionHistory?.LatestRevision ?? "",
			string.Join(" / ", r.RevisionHistory?.MissingRevisions ?? Array.Empty<string>()),
			string.Join(" / ", r.RevisionHistory?.Warnings ?? Array.Empty<string>())
		}).Select(Cell))));
		return Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(string.Join("\r\n", list2) + "\r\n")).ToArray();
		static string Cell(string value)
		{
			if (value.TrimStart().StartsWith('=') || value.TrimStart().StartsWith('+') || value.TrimStart().StartsWith('-') || value.TrimStart().StartsWith('@') || value.StartsWith('\t') || value.StartsWith('\r'))
			{
				value = "'" + value;
			}
			return "\"" + value.Replace("\"", "\"\"") + "\"";
		}
	}
}
