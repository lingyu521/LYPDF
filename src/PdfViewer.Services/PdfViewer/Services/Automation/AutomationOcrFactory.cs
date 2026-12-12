using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PdfViewer.Ocr;
using PdfViewer.Services.Ocr;

namespace PdfViewer.Services.Automation;

public static class AutomationOcrFactory
{
	private sealed class BundledEngine(OcrModelManager manager, string package, int? intraOpThreads) : IOcrEngine, IDisposable, IOcrLineEngine
	{
		private readonly SemaphoreSlim _initialization = new SemaphoreSlim(1, 1);

		private PaddleOcrEngine? _engine;

		private bool _disposed;

		private async Task<PaddleOcrEngine> EnsureAsync(CancellationToken ct)
		{
			await _initialization.WaitAsync(ct).ConfigureAwait(continueOnCapturedContext: false);
			try
			{
				ObjectDisposedException.ThrowIf(_disposed, this);
				if (_engine != null)
				{
					return _engine;
				}
				OcrInstalledModel model = await manager.EnsureRecommendedAsync(package, SelfTestAsync, ct).ConfigureAwait(false);
				return _engine = new PaddleOcrEngine(() => model, intraOpThreads: intraOpThreads);
			}
			finally
			{
				_initialization.Release();
			}
		}

		public async Task<OcrResult> RecognizeAsync(OcrBitmap bitmap, OcrQuality quality, CancellationToken cancellation)
		{
			return await (await EnsureAsync(cancellation).ConfigureAwait(continueOnCapturedContext: false)).RecognizeAsync(bitmap, quality, cancellation).ConfigureAwait(continueOnCapturedContext: false);
		}

		public async Task<OcrResult> RecognizeLineAsync(OcrBitmap bitmap, CancellationToken cancellation)
		{
			return await (await EnsureAsync(cancellation).ConfigureAwait(continueOnCapturedContext: false)).RecognizeLineAsync(bitmap, cancellation).ConfigureAwait(continueOnCapturedContext: false);
		}

		public void Dispose()
		{
			_initialization.Wait();
			try
			{
				_disposed = true;
				_engine?.Dispose();
				_engine = null;
			}
			finally
			{
				_initialization.Release();
			}
		}
	}

	public static OcrService CreateDefault(string? assetsDirectory = null, string? modelDirectory = null) =>
		CreateWorkerFactory(assetsDirectory, modelDirectory)(1);

	// Each worker loads its own inference session on first use. Model installation is shared.
	public static Func<int, OcrService> CreateWorkerFactory(string? assetsDirectory = null, string? modelDirectory = null)
	{
		string? path = assetsDirectory == null ? FindAssetsDirectory(AppContext.BaseDirectory) : Path.GetFullPath(assetsDirectory);
		if (path == null || !File.Exists(TrustFile(path)))
		{
			throw new IOException("缺少随包 OCR 信任清单，请使用完整版本或先在 LYPDF 中安装模型。");
		}
		OcrModelManager models = new(modelDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LYPDF", "Ocr"), TrustFile(path));
		string package = BundleFile(path);
		return workers => new OcrService(
			new BundledEngine(models, package, workers > 1 ? 1 : null),
			() => OcrModelManager.RecommendedModelIdentity);
	}

	private static async Task SelfTestAsync(OcrInstalledModel model, CancellationToken cancellation)
	{
		using PaddleOcrEngine test = new(() => model);
		await test.RecognizeLineAsync(new OcrBitmap(Enumerable.Repeat(byte.MaxValue, 51200).ToArray(), 160, 80), cancellation)
			.ConfigureAwait(false);
	}

	private static string TrustFile(string directory) => Path.Combine(directory, "Resources", "Ocr", "trusted-models.json");

	private static string BundleFile(string directory) => Path.Combine(directory, "OcrPacks", OcrModelManager.RecommendedModelId + ".lyocr");

	internal static string? FindAssetsDirectory(string hostDirectory)
	{
		DirectoryInfo host = new(hostDirectory);
		DirectoryInfo? automation = host.Parent;
		if (host.Name.Equals("worker", StringComparison.OrdinalIgnoreCase) &&
			automation?.Name.Equals("Automation", StringComparison.OrdinalIgnoreCase) == true &&
			automation.Parent is { FullName: var desktop } &&
			File.Exists(Path.Combine(desktop, "LYPDF.WinUI.exe")) && File.Exists(TrustFile(desktop)) && File.Exists(BundleFile(desktop)))
		{
			// Prefer the shared desktop bundle even if a previous installer left a worker-local copy.
			return desktop;
		}

		// Standalone workers keep their own trust data and model. An extracted, verified model
		// is still usable when the original archive is no longer present.
		DirectoryInfo? candidate = host;
		for (int level = 0; candidate != null && level < 3; level++, candidate = candidate.Parent)
		{
			if (File.Exists(TrustFile(candidate.FullName)))
			{
				return candidate.FullName;
			}
		}
		return null;
	}
}
