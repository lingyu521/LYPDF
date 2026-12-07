using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace PdfViewer.Services.Ocr;

public sealed class OcrModelManager
{
	public const string RecommendedModelId = "ppocrv6-shx-small";
	public const string RecommendedModelVersion = "0.4.0";
	public const string RecommendedModelIdentity = RecommendedModelId + "@" + RecommendedModelVersion;
	public const string RecommendedModelName = "PaddleOCR LY Fine-Tuned Edition";

	private const string RecommendedModelKey = RecommendedModelId + "-" + RecommendedModelVersion;

	private sealed record State(string Current, string? Previous);

	private readonly string _root;

	private readonly OcrTrustedModel[] _trusted;

	private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

	private State? _state;

	private OcrInstalledModel? _cached;

	public string Root => _root;

	public OcrInstalledModel? Current
	{
		get
		{
			return _state?.Current == RecommendedModelKey
				? _cached ??= Load(RecommendedModelKey)
				: null;
		}
	}

	public OcrModelManager(string root, string trustFile)
	{
		_root = Path.GetFullPath(root);
		Directory.CreateDirectory(_root);
		_trusted = JsonSerializer.Deserialize<OcrTrustedModel[]>(File.ReadAllText(trustFile)) ?? Array.Empty<OcrTrustedModel>();
		ReloadState();
	}

	private void ReloadState()
	{
		try
		{
			_state = JsonSerializer.Deserialize<State>(File.ReadAllText(Path.Combine(_root, "state.json")));
		}
		catch (IOException)
		{
			_state = null;
		}
		catch (JsonException)
		{
			_state = null;
		}
	}

	private static bool SafeName(string value)
	{
		if (Regex.IsMatch(value, "^[a-zA-Z0-9][a-zA-Z0-9.-]{0,100}$"))
		{
			return !value.Contains("..");
		}
		return false;
	}

	private OcrModelManifest ReadManifest(byte[] bytes)
	{
		if (bytes.Length > 131072)
		{
			throw new IOException("模型清单过大。");
		}
		string hash = Convert.ToHexString(SHA256.HashData(bytes));
		OcrTrustedModel ocrTrustedModel = _trusted.SingleOrDefault((OcrTrustedModel t) => t.ManifestSha256.Equals(hash, StringComparison.OrdinalIgnoreCase)) ?? throw new IOException("此模型包未经当前 LYPDF 版本验证，请使用随软件提供的兼容包。");
		OcrModelManifest ocrModelManifest = JsonSerializer.Deserialize<OcrModelManifest>(bytes) ?? throw new IOException("模型清单无效。");
		if (ocrModelManifest.Id != RecommendedModelId || ocrModelManifest.Version != RecommendedModelVersion ||
			ocrModelManifest.Id != ocrTrustedModel.Id || ocrModelManifest.Version != ocrTrustedModel.Version ||
			ocrModelManifest.Adapter != "1.0" || ocrModelManifest.Platform != "win-x64" ||
			ocrModelManifest.Runtime != "1.29.0" || ocrModelManifest.Parameters != "official-hf-v6-imagenet-1")
		{
			throw new IOException("模型与当前 OCR 适配器不兼容。");
		}
		int num = ocrModelManifest.Files.Length;
		bool flag = ((num < 4 || num > 20));
		if (flag || ocrModelManifest.Files.Sum((OcrModelFile f) => f.Size) > 134217728 || ocrModelManifest.Files.Any((OcrModelFile f) => f.Size < 1 || f.Size > 67108864) || ocrModelManifest.Files.Select((OcrModelFile f) => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != ocrModelManifest.Files.Length)
		{
			throw new IOException("模型文件清单无效。");
		}
		string[] array = new string[4] { "det.onnx", "rec.onnx", "cls.onnx", "dict.txt" };
		foreach (string required in array)
		{
			if (!ocrModelManifest.Files.Any((OcrModelFile f) => f.Name == required))
			{
				throw new IOException("模型包不完整。");
			}
		}
		// Historical trusted manifests and newly bundled manifests share the public display name.
		return ocrModelManifest with { ModelName = RecommendedModelName };
	}

	private OcrInstalledModel Load(string key)
	{
		if (!SafeName(key))
		{
			throw new IOException("模型版本路径无效。");
		}
		string text = Path.Combine(_root, key);
		OcrInstalledModel ocrInstalledModel = new OcrInstalledModel(text, ReadManifest(File.ReadAllBytes(Path.Combine(text, "manifest.json"))));
		ocrInstalledModel.VerifyFiles();
		return ocrInstalledModel;
	}

	private OcrInstalledModel? TryLoadRecommended(bool includeInactive)
	{
		try
		{
			return Current ?? (includeInactive ? Load(RecommendedModelKey) : null);
		}
		catch (IOException)
		{
			return null;
		}
		catch (JsonException)
		{
			return null;
		}
	}

	public IReadOnlyList<OcrInstalledModel> Installed()
	{
		// Validate on enumeration so settings never reports a damaged package as available.
		try
		{
			return [Load(RecommendedModelKey)];
		}
		catch (IOException)
		{
			return [];
		}
		catch (JsonException)
		{
			return [];
		}
	}

	public async Task<OcrInstalledModel> EnsureRecommendedAsync(string package,
		Func<OcrInstalledModel, CancellationToken, Task> selfTest, CancellationToken cancellation = default)
	{
		cancellation.ThrowIfCancellationRequested();
		if (TryLoadRecommended(includeInactive: false) is { } current)
		{
			return current;
		}

		string rootKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_root.ToUpperInvariant())))[..24];
		using Semaphore install = new(1, 1, "Local\\LYPDF.OcrInstall." + rootKey);
		int waitResult = await Task.Run(() => WaitHandle.WaitAny([install, cancellation.WaitHandle], TimeSpan.FromMinutes(1)), cancellation)
			.ConfigureAwait(false);
		if (waitResult == 1)
		{
			throw new OperationCanceledException(cancellation);
		}
		if (waitResult == WaitHandle.WaitTimeout)
		{
			throw new IOException("其他实例正在安装 OCR 模型，请稍后重试。");
		}

		try
		{
			cancellation.ThrowIfCancellationRequested();
			ReloadState();
			if (TryLoadRecommended(includeInactive: true) is { } installed)
			{
				if (_state?.Current != RecommendedModelKey)
				{
					Commit(new State(RecommendedModelKey, null));
				}
				return _cached = installed;
			}
			if (!File.Exists(package))
			{
				throw new IOException("缺少随包 OCR 模型，请使用完整版本。");
			}
			return await InstallAsync(package, selfTest, cancellation).ConfigureAwait(false);
		}
		finally
		{
			install.Release();
		}
	}

	private void Commit(State state)
	{
		AtomicFile.Write(Path.Combine(_root, "state.json"), JsonSerializer.SerializeToUtf8Bytes(state));
		_state = state;
		_cached = null;
	}

	public async Task SelectAsync(OcrInstalledModel model, CancellationToken cancellation = default(CancellationToken))
	{
		await _gate.WaitAsync(cancellation);
		try
		{
			if (Path.GetFileName(model.Directory) != RecommendedModelKey)
			{
				throw new IOException("只能启用当前版本受信任的 OCR 模型。");
			}
			Load(RecommendedModelKey);
			if (_state?.Current != RecommendedModelKey)
			{
				Commit(new State(RecommendedModelKey, null));
			}
		}
		finally
		{
			_gate.Release();
		}
	}

	public async Task<bool> RollbackAsync()
	{
		await _gate.WaitAsync();
		try
		{
			string text = _state?.Previous;
			if (text != RecommendedModelKey || _state?.Current == RecommendedModelKey)
			{
				return false;
			}
			Load(RecommendedModelKey);
			Commit(new State(RecommendedModelKey, null));
			return true;
		}
		finally
		{
			_gate.Release();
		}
	}

	public async Task<OcrInstalledModel> InstallAsync(string package, Func<OcrInstalledModel, CancellationToken, Task> selfTest, CancellationToken cancellation = default(CancellationToken))
	{
		await _gate.WaitAsync(cancellation);
		string stage = Path.Combine(_root, "stage-" + Guid.NewGuid().ToString("N"));
		try
		{
			using ZipArchive archive = ZipFile.OpenRead(package);
			if (archive.Entries.Count > 21 || archive.Entries.Count < 5)
			{
				throw new IOException("模型压缩包文件数量无效。");
			}
			ZipArchiveEntry zipArchiveEntry = archive.GetEntry("manifest.json") ?? throw new IOException("缺少模型清单。");
			if (zipArchiveEntry.Length > 131072)
			{
				throw new IOException("模型清单过大。");
			}
			byte[] bytes;
			using (Stream input = zipArchiveEntry.Open())
			{
				using MemoryStream output = new MemoryStream();
				byte[] buffer = new byte[8192];
				int num;
				while ((num = await input.ReadAsync(buffer, cancellation)) > 0)
				{
					if (output.Length + num > 131072)
					{
						throw new IOException("模型清单过大。");
					}
					await output.WriteAsync(buffer.AsMemory(0, num), cancellation);
				}
				bytes = output.ToArray();
			}
			OcrModelManifest manifest = ReadManifest(bytes);
			HashSet<string> expected = manifest.Files.Select((OcrModelFile f) => f.Name).Append("manifest.json").ToHashSet(StringComparer.Ordinal);
			if (archive.Entries.Any((ZipArchiveEntry e) => !expected.Contains(e.FullName)) || archive.Entries.Select((ZipArchiveEntry e) => e.FullName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != expected.Count || archive.Entries.Count != expected.Count)
			{
				throw new IOException("模型包含未声明文件、重复文件或越界路径。");
			}
			Directory.CreateDirectory(stage);
			File.WriteAllBytes(Path.Combine(stage, "manifest.json"), bytes);
			OcrModelFile[] files = manifest.Files;
			foreach (OcrModelFile file in files)
			{
				cancellation.ThrowIfCancellationRequested();
				if (!Regex.IsMatch(file.Name, "^[A-Za-z0-9][A-Za-z0-9_.-]{0,100}$") || file.Name.Contains(".."))
				{
					throw new IOException("模型文件路径无效。");
				}
				ZipArchiveEntry entry = archive.GetEntry(file.Name);
				if (entry.Length != file.Size)
				{
					throw new IOException("模型文件大小不符。");
				}
				using Stream input = entry.Open();
				using FileStream output2 = File.Create(Path.Combine(stage, file.Name));
				byte[] buffer = new byte[81920];
				long total = 0L;
				int num3;
				while ((num3 = await input.ReadAsync(buffer, cancellation)) > 0)
				{
					total += num3;
					if (total > file.Size)
					{
						throw new IOException("模型文件超出大小限制。");
					}
					await output2.WriteAsync(buffer.AsMemory(0, num3), cancellation);
				}
			}
			OcrInstalledModel ocrInstalledModel = new OcrInstalledModel(stage, manifest);
			ocrInstalledModel.VerifyFiles();
			await selfTest(ocrInstalledModel, cancellation);
			cancellation.ThrowIfCancellationRequested();
			string text = manifest.Id + "-" + manifest.Version;
			string text2 = Path.Combine(_root, text);
			if (Directory.Exists(text2))
			{
				bool flag = true;
				try
				{
					Load(text);
				}
				catch (IOException)
				{
					flag = false;
				}
				catch (JsonException)
				{
					flag = false;
				}
				if (flag)
				{
					RemoveStage(stage);
				}
				else
				{
					string text3 = Path.Combine(_root, "quarantine-" + Guid.NewGuid().ToString("N"));
					AssertChild(text2);
					AssertChild(text3);
					AssertChild(stage);
					Directory.Move(text2, text3);
					try
					{
						Directory.Move(stage, text2);
					}
					catch
					{
						Directory.Move(text3, text2);
						throw;
					}
				}
			}
			else
			{
				AssertChild(stage);
				AssertChild(text2);
				Directory.Move(stage, text2);
			}
			Commit(new State(text, null));
			return Load(text);
		}
		finally
		{
			if (Directory.Exists(stage))
			{
				RemoveStage(stage);
			}
			_gate.Release();
		}
	}

	private void AssertChild(string path)
	{
		if (!Path.GetFullPath(path).StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
		{
			throw new IOException("模型目录越界。");
		}
	}

	private void RemoveStage(string path)
	{
		string fullPath = Path.GetFullPath(path);
		if (!fullPath.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(fullPath).StartsWith("stage-"))
		{
			throw new IOException("无效临时目录。");
		}
		Directory.Delete(fullPath, recursive: true);
	}
}
