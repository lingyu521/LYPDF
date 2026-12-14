using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using PdfViewer.Ocr;

namespace PdfViewer.Services.Ocr;

public sealed class OcrService : IDisposable
{
	private sealed class Identity
	{
		public Guid Id = Guid.NewGuid();
	}

	private readonly IOcrEngine _engine;

	private readonly Func<string> _modelVersion;

	private readonly SemaphoreSlim _queue = new SemaphoreSlim(1, 1);

	private readonly ConditionalWeakTable<PdfDocument, Identity> _ids = new ConditionalWeakTable<PdfDocument, Identity>();

	public OcrCache Cache { get; } = new OcrCache();

	public bool CacheEnabled { get; set; } = true;

	public string ModelVersion => _modelVersion();

	public OcrService(IOcrEngine engine, Func<string> modelVersion)
	{
		_engine = engine;
		_modelVersion = modelVersion;
	}

	public async Task<OcrResult> RecognizeAsync(PdfDocument doc, int version, int page, PdfRect? mediaRegion, OcrStrategy strategy, OcrQuality quality, Func<bool> isCurrent, CancellationToken cancellation, IProgress<string>? progress = null, OcrRecognitionMode mode = OcrRecognitionMode.Automatic, bool trimLineWhitespace = false, bool includeAnnotations = true, bool reuseCachedPage = false, bool correctDrawingNumberPunctuation = false,
		IProgress<(int Completed, int Total)>? tileProgress = null, Action<OcrCacheKey>? cacheIdentity = null)
	{
		await _queue.WaitAsync(cancellation);
		try
		{
			string activeModel = null;
			string native = "";
			OcrPageFrame frame;
			PdfRect pdfRect;
			using (await PdfiumGate.EnterAsync())
			{
				Check();
				frame = OcrPdfRenderer.Frame(doc, page);
				pdfRect = mediaRegion ?? frame.VisibleRegion;
				OcrPdfRenderer.ValidateRegion(pdfRect);
				PdfRect visibleRegion = frame.VisibleRegion;
				if (pdfRect.X < visibleRegion.X - 0.1 || pdfRect.Y < visibleRegion.Y - 0.1 || pdfRect.X + pdfRect.Width > visibleRegion.X + visibleRegion.Width + 0.1 || pdfRect.Y + pdfRect.Height > visibleRegion.Y + visibleRegion.Height + 0.1)
				{
					throw new IOException("OCR 区域超出页面裁剪边界。");
				}
				if (strategy != OcrStrategy.ForceOcr)
				{
					native = (doc.AcquireTextLayer(page)?.Snapshot)?.ExtractRegionText(pdfRect, frame) ?? "";
				}
			}
			if (mode == OcrRecognitionMode.SingleLine)
			{
				native = OcrTextQuality.NormalizeField(native);
			}
			if (strategy == OcrStrategy.NativeOnly || (strategy == OcrStrategy.PreferNative && OcrTextQuality.Usable(native)))
			{
				IReadOnlyList<OcrLine> lines;
				if (!string.IsNullOrWhiteSpace(native))
				{
					IReadOnlyList<OcrLine> readOnlyList = [new OcrLine(native, OcrTextQuality.Usable(native) ? 1.0 : 0.5, [						new PdfPoint(pdfRect.X, pdfRect.Y),						new PdfPoint(pdfRect.X + pdfRect.Width, pdfRect.Y),						new PdfPoint(pdfRect.X + pdfRect.Width, pdfRect.Y + pdfRect.Height),						new PdfPoint(pdfRect.X, pdfRect.Y + pdfRect.Height)
])];
					lines = readOnlyList;
				}
				else
				{
					IReadOnlyList<OcrLine> readOnlyList = Array.Empty<OcrLine>();
					lines = readOnlyList;
				}
				return new OcrResult(lines, "原生文字", "");
			}
			string model = (activeModel = _modelVersion());
			bool adaptDrawingNumber = correctDrawingNumberPunctuation && mode == OcrRecognitionMode.SingleLine &&
				model == OcrModelManager.RecommendedModelIdentity;
			string? drawingNumberField = correctDrawingNumberPunctuation ? "drawingNumber" : null;
			bool padDrawingNumber = TinyDrawingNumberPadding.IsEnabled(model, drawingNumberField, mode, trimLineWhitespace);
			OcrCacheKey key = new(_ids.GetValue(doc, _ => new Identity()).Id, version, page, pdfRect, model, quality,
				(int)(2 + mode + (trimLineWhitespace ? 16 : 0) + (!includeAnnotations ? 32 : 0) +
				(adaptDrawingNumber ? 64 : 0) + (padDrawingNumber ? 128 : 0)));
			if (CacheEnabled)
			{
				cacheIdentity?.Invoke(key);
				OcrResult ocrResult = Cache.Get(key);
				if ((object)ocrResult != null)
				{
					Check();
					return ocrResult;
				}
			}
			PdfRect display = frame.ToDisplay(pdfRect);
			if (mode == OcrRecognitionMode.SingleLine)
			{
				IOcrEngine engine = _engine;
				if (!(engine is IOcrLineEngine lineEngine))
				{
					throw new NotSupportedException("当前 OCR 引擎不支持单行字段识别。");
				}
				if (display.Width > 600.0 || display.Height > 120.0)
				{
					throw new IOException("单行字段区域过大，请缩小区域或取消单行识别。");
				}
				OcrBitmap image;
				using (await PdfiumGate.EnterAsync())
				{
					Check();
					PdfDocument doc2 = doc;
					OcrPageFrame frame2 = frame;
					PdfRect displayRegion = display;
					bool includeAnnotations2 = includeAnnotations;
					bool reuseCachedPage2 = reuseCachedPage;
					image = OcrPdfRenderer.Render(doc2, page, frame2, displayRegion, OcrQuality.SmallText, null, includeAnnotations2, reuseCachedPage2);
				}
				(OcrBitmap, int, int) crop = (trimLineWhitespace ? OcrLineCrop.Trim(image) : (image, 0, 0));
				OcrResult ocrResult2;
				if (padDrawingNumber)
				{
					var prepared = TinyDrawingNumberPadding.Prepare(crop.Item1, model, drawingNumberField, mode, trimLineWhitespace);
					ocrResult2 = prepared.ToSource(await lineEngine.RecognizeLineAsync(prepared.Bitmap, cancellation));
				}
				else
				{
					ocrResult2 = await lineEngine.RecognizeLineAsync(crop.Item1, cancellation);
				}
				Check();
				if (adaptDrawingNumber && ocrResult2.Lines.Count == 1)
				{
					OcrLine line = ocrResult2.Lines[0];
					var decision = DrawingNumberPunctuation.Apply("drawingNumber", true, crop.Item1, line.Text);
					if (decision.Applied)
					{
						ocrResult2 = ocrResult2 with { Lines = [line with { DrawingNumberCorrection = decision.CorrectedText }] };
						Logger.Info("[DRAWING OCR] " + DrawingNumberPunctuation.Version + " " + decision.Reason);
					}
				}
				OcrResult result = ocrResult2 with
				{
					Lines = ocrResult2.Lines.Select((OcrLine l) => l with
					{
						Quad = l.Quad.Select((PdfPoint p) => frame.ImageToPage(display, image.Width, image.Height, p.X + (double)crop.Item2, p.Y + (double)crop.Item3)).ToArray()
					}).ToArray()
				};
				if (CacheEnabled)
				{
					Cache.Put(key, result);
				}
				return result;
			}
			IReadOnlyList<PdfRect> tiles = OcrPdfRenderer.Tiles(display, (quality == OcrQuality.SmallText) ? 320 : 480);
			List<OcrLine> lines2 = new List<OcrLine>();
			double time = 0.0;
			for (int i = 0; i < tiles.Count; i++)
			{
				Check();
				tileProgress?.Report((i, tiles.Count));
				progress?.Report($"OCR 区块 {i + 1}/{tiles.Count}…");
				OcrBitmap image2;
				using (await PdfiumGate.EnterAsync())
				{
					Check();
					PdfDocument doc3 = doc;
					OcrPageFrame frame3 = frame;
					PdfRect displayRegion2 = tiles[i];
					bool reuseCachedPage2 = includeAnnotations;
					bool includeAnnotations2 = reuseCachedPage;
					image2 = OcrPdfRenderer.Render(doc3, page, frame3, displayRegion2, quality, null, reuseCachedPage2, includeAnnotations2);
				}
				OcrResult ocrResult3 = await _engine.RecognizeAsync(image2, quality, cancellation);
				Check();
				time += ocrResult3.Milliseconds;
				foreach (OcrLine line in ocrResult3.Lines)
				{
					OcrLine mapped = line with
					{
						Quad = line.Quad.Select((PdfPoint p) => frame.ImageToPage(tiles[i], image2.Width, image2.Height, p.X, p.Y)).ToArray()
					};
					if (mapped.Quad.Count != 0)
					{
						double cx = mapped.Quad.Average((PdfPoint p) => p.X);
						double cy = mapped.Quad.Average((PdfPoint p) => p.Y);
						if (!lines2.Any((OcrLine l) => l.Text == mapped.Text && Math.Abs(l.Quad.Average((PdfPoint p) => p.X) - cx) < 8.0 && Math.Abs(l.Quad.Average((PdfPoint p) => p.Y) - cy) < 8.0))
						{
							lines2.Add(mapped);
						}
					}
				}
			}
			Check();
			tileProgress?.Report((tiles.Count, tiles.Count));
			OcrResult result2 = new OcrResult(lines2, "OCR", model, time);
			if (CacheEnabled)
			{
				Cache.Put(key, result2);
			}
			return result2;
			void Check()
			{
				cancellation.ThrowIfCancellationRequested();
				if (doc.IsDisposed || doc.ContentVersion != version || !isCurrent() || (activeModel != null && _modelVersion() != activeModel))
				{
					throw new OperationCanceledException("文档已改变，OCR 结果已丢弃。");
				}
			}
		}
		finally
		{
			_queue.Release();
		}
	}

	public void Dispose()
	{
		_engine.Dispose();
		Cache.Clear();
	}
}
