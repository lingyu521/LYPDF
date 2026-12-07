using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ML.OnnxRuntime;
using PdfViewer.Ocr;
using RapidOcrNet;
using SkiaSharp;

namespace PdfViewer.Services.Ocr;

public sealed class PaddleOcrEngine : IOcrEngine, IDisposable, IOcrLineEngine
{
	private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

	private RapidOcr? _engine;

	private string _key = "";

	private bool _disposed;

	private readonly Func<OcrInstalledModel> _model;

	private readonly bool _classifyOrientation;

	private readonly int _intraOpThreads;

	private TextRecognizer? _lineRecognizer;

	private string _lineKey = "";

	public PaddleOcrEngine(Func<OcrInstalledModel> model, bool classifyOrientation = true, int? intraOpThreads = null)
	{
		_model = model;
		_classifyOrientation = classifyOrientation;
		_intraOpThreads = intraOpThreads ?? Math.Clamp(Environment.ProcessorCount / 4, 1, 2);
	}

	public async Task<PdfViewer.Ocr.OcrResult> RecognizeAsync(OcrBitmap bitmap, OcrQuality quality, CancellationToken cancellation)
	{
		await _gate.WaitAsync(cancellation);
		try
		{
			return await Task.Run(() =>
			{
				ObjectDisposedException.ThrowIf(_disposed, this);
				cancellation.ThrowIfCancellationRequested();
				if (bitmap.Width < 1 || bitmap.Height < 1 || bitmap.Width > 4096 || bitmap.Height > 4096 || (long)bitmap.Width * (long)bitmap.Height > 4100000 || bitmap.Bgra.LongLength != (long)bitmap.Width * (long)bitmap.Height * 4)
				{
					throw new ArgumentException("OCR 图像格式无效。");
				}
				OcrInstalledModel ocrInstalledModel = _model();
				Stopwatch stopwatch = Stopwatch.StartNew();
				if (_engine == null || _key != ocrInstalledModel.Directory)
				{
					_engine?.Dispose();
					_engine = null;
					ocrInstalledModel.VerifyFiles();
					RapidOcr rapidOcr = new RapidOcr();
					try
					{
						OrtEnv.Instance().DisableTelemetryEvents();
						using SessionOptions sessionOptions = RapidOcr.GetDefaultSessionOptions(_intraOpThreads);
						sessionOptions.InterOpNumThreads = 1;
						sessionOptions.EnableCpuMemArena = false;
						sessionOptions.EnableMemoryPattern = false;
						rapidOcr.InitModels(RapidOcrModelSet.PPOCRv6Small with
						{
							DetModelPath = ocrInstalledModel.File("det.onnx"),
							RecModelPath = ocrInstalledModel.File("rec.onnx"),
							ClsModelPath = ocrInstalledModel.File("cls.onnx"),
							KeysPath = ocrInstalledModel.File("dict.txt"),
							DetMean = new float[3] { 123.675f, 116.28f, 103.53f },
							DetStd = new float[3] { 58.395f, 57.120003f, 57.375f }
						}, sessionOptions);
						_engine = rapidOcr;
						_key = ocrInstalledModel.Directory;
					}
					catch
					{
						rapidOcr.Dispose();
						throw;
					}
				}
				cancellation.ThrowIfCancellationRequested();
				using SKBitmap sKBitmap = new SKBitmap(new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
				if (sKBitmap.GetPixels() == IntPtr.Zero)
				{
					throw new OutOfMemoryException("无法分配 OCR 图像。");
				}
				Marshal.Copy(bitmap.Bgra, 0, sKBitmap.GetPixels(), bitmap.Bgra.Length);
				return new PdfViewer.Ocr.OcrResult(_engine.Detect(sKBitmap, RapidOcrOptions.PPOCRv6 with
				{
					RecMaxDegreeOfParallelism = 1,
					TextScore = 0.25f,
					MaxSideLen = 4000,
					BoxThresh = 0.2f,
					BoxScoreThresh = 0.45f,
					UnClipRatio = 1.4f,
					DoAngle = _classifyOrientation
				}, cancellation).TextBlocks.Select((TextBlock b) =>
				{
					string text = b.Text;
					float[] charScores = b.CharScores;
					return new OcrLine(text, (charScores != null && charScores.Length > 0) ? b.CharScores.Average() : b.BoxScore, b.BoxPoints.Select((SKPointI p) => new PdfPoint(p.X, p.Y)).ToArray());
				}).ToArray(), "OCR", ocrInstalledModel.Manifest.Id + "@" + ocrInstalledModel.Manifest.Version, stopwatch.Elapsed.TotalMilliseconds);
			}, cancellation);
		}
		finally
		{
			_gate.Release();
		}
	}

	public async Task<PdfViewer.Ocr.OcrResult> RecognizeLineAsync(OcrBitmap bitmap, CancellationToken cancellation)
	{
		await _gate.WaitAsync(cancellation);
		try
		{
			return await Task.Run(() =>
			{
				ObjectDisposedException.ThrowIf(_disposed, this);
				cancellation.ThrowIfCancellationRequested();
				if (bitmap.Width < 1 || bitmap.Height < 1 || bitmap.Width > 4096 || bitmap.Height > 4096 || (long)bitmap.Width * (long)bitmap.Height > 4100000 || bitmap.Bgra.LongLength != (long)bitmap.Width * (long)bitmap.Height * 4)
				{
					throw new ArgumentException("OCR 图像格式无效。");
				}
				OcrInstalledModel ocrInstalledModel = _model();
				Stopwatch stopwatch = Stopwatch.StartNew();
				if (_lineRecognizer == null || _lineKey != ocrInstalledModel.Directory)
				{
					_lineRecognizer?.Dispose();
					_lineRecognizer = null;
					ocrInstalledModel.VerifyFiles();
					TextRecognizer textRecognizer = new TextRecognizer();
					try
					{
						OrtEnv.Instance().DisableTelemetryEvents();
						using SessionOptions sessionOptions = RapidOcr.GetDefaultSessionOptions(_intraOpThreads);
						sessionOptions.InterOpNumThreads = 1;
						sessionOptions.EnableCpuMemArena = false;
						sessionOptions.EnableMemoryPattern = false;
						textRecognizer.InitModel(ocrInstalledModel.File("rec.onnx"), ocrInstalledModel.File("dict.txt"), sessionOptions);
						_lineRecognizer = textRecognizer;
						_lineKey = ocrInstalledModel.Directory;
					}
					catch
					{
						textRecognizer.Dispose();
						throw;
					}
				}
				using SKBitmap sKBitmap = new SKBitmap(new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
				if (sKBitmap.GetPixels() == IntPtr.Zero)
				{
					throw new OutOfMemoryException("无法分配 OCR 图像。");
				}
				Marshal.Copy(bitmap.Bgra, 0, sKBitmap.GetPixels(), bitmap.Bgra.Length);
				TextLine textLine = _lineRecognizer.GetTextLine(sKBitmap, cancellation);
				cancellation.ThrowIfCancellationRequested();
				string text = string.Concat(textLine.Chars ?? Array.Empty<string>()).Trim();
				float[] charScores = textLine.CharScores;
				double confidence = ((charScores != null && charScores.Length > 0) ? textLine.CharScores.Average() : 0f);
				IReadOnlyList<OcrLine> lines;
				if (text.Length != 0)
				{
					IReadOnlyList<OcrLine> readOnlyList = [new OcrLine(text, confidence, [						new PdfPoint(0.0, 0.0),						new PdfPoint(bitmap.Width, 0.0),						new PdfPoint(bitmap.Width, bitmap.Height),						new PdfPoint(0.0, bitmap.Height)
])];
					lines = readOnlyList;
				}
				else
				{
					IReadOnlyList<OcrLine> readOnlyList = Array.Empty<OcrLine>();
					lines = readOnlyList;
				}
				return new PdfViewer.Ocr.OcrResult(lines, "OCR 单行", ocrInstalledModel.Manifest.Id + "@" + ocrInstalledModel.Manifest.Version, stopwatch.Elapsed.TotalMilliseconds);
			}, cancellation);
		}
		finally
		{
			_gate.Release();
		}
	}

	public void Unload()
	{
		_gate.Wait();
		try
		{
			_engine?.Dispose();
			_engine = null;
			_key = "";
			_lineRecognizer?.Dispose();
			_lineRecognizer = null;
			_lineKey = "";
		}
		finally
		{
			_gate.Release();
		}
	}

	public void Dispose()
	{
		_gate.Wait();
		try
		{
			_disposed = true;
			_engine?.Dispose();
			_engine = null;
			_key = "";
			_lineRecognizer?.Dispose();
			_lineRecognizer = null;
			_lineKey = "";
		}
		finally
		{
			_gate.Release();
		}
	}
}
