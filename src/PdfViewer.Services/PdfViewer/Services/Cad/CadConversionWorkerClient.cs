using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using PdfViewer.Cad;

namespace PdfViewer.Services.Cad;

public sealed class CadConversionWorkerClient(string? workerExecutablePath = null, CadWorkerLimits? limits = null)
{
	public const int ProtocolVersion = 1;

	public const int MaxRequestBytes = 1048576;

	public const int MaxResponseCharacters = 8388608;

	public static JsonSerializerOptions JsonOptions { get; } = new JsonSerializerOptions(JsonSerializerDefaults.Web)
	{
		MaxDepth = 32,
		UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
		Converters = { (JsonConverter)new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
	};

	public async Task<CadExportResult> ExportAsync(string inputPdfPath, string outputPath, CadExportOptions options,
		IProgress<CadProgress>? progress = null, CancellationToken cancellationToken = default,
		Action<int, DateTimeOffset>? onUnexpectedExit = null)
	{
		ArgumentNullException.ThrowIfNull(options, "options");
		inputPdfPath = Path.GetFullPath(inputPdfPath);
		outputPath = Path.GetFullPath(outputPath);
		if (!File.Exists(inputPdfPath))
		{
			throw new CadConversionException("input_missing");
		}
		string parent = Path.GetDirectoryName(outputPath);
		if (!Directory.Exists(parent))
		{
			throw new CadConversionException("output_directory_missing");
		}
		string value = ((options.Format == CadExportFormat.Dwg) ? ".dwg" : ".dxf");
		if (!Path.GetExtension(outputPath).Equals(value, StringComparison.OrdinalIgnoreCase))
		{
			throw new CadConversionException("invalid_options");
		}
		string reportPath = Path.ChangeExtension(outputPath, ".cad-report.json");
		string assetDirectory = Path.Combine(parent, Path.GetFileNameWithoutExtension(outputPath) + "_assets");
		string[] array = new string[3] { outputPath, reportPath, assetDirectory };
		for (int i = 0; i < array.Length; i++)
		{
			RequireAbsent(array[i]);
		}
		string text = ResolveWorkerExecutable();
		cancellationToken.ThrowIfCancellationRequested();
		string privateDirectory = Path.Combine(parent, ".lypdf-cad-client-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(privateDirectory);
		string stagedOutput = Path.Combine(privateDirectory, Path.GetFileName(outputPath));
		bool movedAssets = false;
		bool movedReport = false;
		bool committed = false;
		try
		{
			using Process parentProcess = Process.GetCurrentProcess();
			string text2 = JsonSerializer.Serialize(new CadWorkerRequest(1, inputPdfPath, stagedOutput, options, Environment.ProcessId, parentProcess.StartTime.ToUniversalTime().Ticks), JsonOptions);
			if (Encoding.UTF8.GetByteCount(text2) > 1048576)
			{
				throw new CadConversionException("invalid_job");
			}
			ProcessStartInfo processStartInfo = new ProcessStartInfo(text)
			{
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardInput = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
				StandardOutputEncoding = Encoding.UTF8,
				StandardErrorEncoding = Encoding.UTF8,
				WorkingDirectory = Path.GetDirectoryName(text)
			};
			processStartInfo.ArgumentList.Add("--job-stdin");
			(string key, string? value)[] array2 = (from text4 in new string[12]
				{
					"SystemRoot", "WINDIR", "PATH", "TEMP", "TMP", "USERPROFILE", "LOCALAPPDATA", "APPDATA", "ProgramFiles", "ProgramFiles(x86)",
					"DOTNET_ROOT", "DOTNET_ROOT_X64"
				}
				select (key: text4, value: Environment.GetEnvironmentVariable(text4)) into x
				where x.value != null
				select x).ToArray();
			processStartInfo.Environment.Clear();
			(string, string)[] array3 = array2;
			for (int i = 0; i < array3.Length; i++)
			{
				var (key, value2) = array3[i];
				processStartInfo.Environment[key] = value2;
			}
			CadExportResult result = await RunWorkerAsync(processStartInfo, text2, progress, cancellationToken, onUnexpectedExit).ConfigureAwait(false);
			try { ValidateWorkerResult(result, stagedOutput, privateDirectory); }
			catch (InvalidDataException) { throw new CadConversionException("worker_protocol"); }

			cancellationToken.ThrowIfCancellationRequested();
			foreach (string destination in array) RequireAbsent(destination);
			if (result.AssetDirectory != null)
			{
				Directory.Move(result.AssetDirectory, assetDirectory);
				movedAssets = true;
			}
			cancellationToken.ThrowIfCancellationRequested();
			File.Move(result.ReportPath, reportPath, overwrite: false);
			movedReport = true;
			cancellationToken.ThrowIfCancellationRequested();
			File.Move(stagedOutput, outputPath, overwrite: false);
			committed = true;
			return result with
			{
				OutputPath = outputPath,
				ReportPath = reportPath,
				AssetDirectory = movedAssets ? assetDirectory : null,
				Files = result.Files.Select(Relocate).ToArray()
			};
		}
		finally
		{
			if (!committed)
			{
				if (movedReport)
				{
					try
					{
						File.Delete(reportPath);
					}
					catch (IOException)
					{
					}
				}
				if (movedAssets)
				{
					DeleteOwnedTree(assetDirectory, parent);
				}
			}
			DeleteOwnedTree(privateDirectory, parent);
		}
		string Relocate(string path)
		{
			return Path.Combine(parent, Path.GetRelativePath(privateDirectory, path));
		}
	}

	private async Task<CadExportResult> RunWorkerAsync(ProcessStartInfo start, string request,
		IProgress<CadProgress>? progress, CancellationToken cancellation, Action<int, DateTimeOffset>? onUnexpectedExit)
	{
		CadWorkerLimits policy = limits ?? CadWorkerLimits.Default;
		policy.Validate();
		var clock = new CadWorkerDeadline(policy.Overall);
		using var trace = ReliabilityDiagnostics.Begin(DiagnosticKind.CadWorker);
		using Process process = StartOwnedProcess(start);
		using var drainCancellation = new CancellationTokenSource();
		Task stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null, drainCancellation.Token);
		var reader = new CadWorkerReplyReader(process.StandardOutput);
		CadExportResult? result = null;
		string? workerError = null;
		bool received = false;
		long startup = Stopwatch.GetTimestamp();
		try
		{
			await clock.WaitAsync(async token =>
			{
				await process.StandardInput.WriteLineAsync(request.AsMemory(), token).ConfigureAwait(false);
				await process.StandardInput.FlushAsync(token).ConfigureAwait(false);
				return true;
			}, policy.Startup, "worker_start_timeout", cancellation).ConfigureAwait(false);

			while (result == null && workerError == null)
			{
				string? line = await clock.WaitAsync(reader.ReadAsync, received ? policy.Inactivity : policy.Startup - Stopwatch.GetElapsedTime(startup),
					received ? "worker_idle_timeout" : "worker_start_timeout", cancellation).ConfigureAwait(false);
				if (line == null) break;
				CadWorkerMessage reply = JsonSerializer.Deserialize<CadWorkerMessage>(line, JsonOptions)
					?? throw new InvalidDataException("Missing CAD worker reply.");
				if (reply.ProtocolVersion != ProtocolVersion) throw new InvalidDataException("Mismatched CAD worker protocol.");
				received = true;
				switch (reply.Type)
				{
					case "progress" when reply.Progress != null:
						progress?.Report(reply.Progress);
						break;
					case "result" when reply.Result != null:
						result = reply.Result;
						break;
					case "error" when !string.IsNullOrWhiteSpace(reply.ErrorCode):
						workerError = reply.ErrorCode;
						break;
					default:
						throw new InvalidDataException("Unexpected CAD worker reply.");
				}
			}

			await clock.WaitAsync(async token =>
			{
				if (await reader.ReadAsync(token).ConfigureAwait(false) != null)
					throw new InvalidDataException("Unexpected response after the CAD terminal message.");
				await process.WaitForExitAsync(token).ConfigureAwait(false);
				await stderr.WaitAsync(token).ConfigureAwait(false);
				return true;
			}, policy.Exit, "worker_exit_timeout", cancellation).ConfigureAwait(false);

			int exit = process.ExitCode;
			// A clean protocol EOF with no terminal reply distinguishes an unexpected exit from a reported error.
			cancellation.ThrowIfCancellationRequested();
			if (exit != 0 && result == null && workerError == null)
				onUnexpectedExit?.Invoke(exit, DateTimeOffset.UtcNow);
			if (exit != 0 || result == null || workerError != null)
				throw new CadConversionException(workerError ?? (exit != 0 ? "native_failure" : "worker_protocol"));
			trace?.Complete();
			return result;
		}
		catch (Exception error)
		{
			int? naturalExit = process.HasExited ? process.ExitCode : null;
			await StopWorkerAsync(process, drainCancellation, stderr).ConfigureAwait(false);
			if (cancellation.IsCancellationRequested)
			{
				trace?.Cancel(DiagnosticDetail.CallerCancellation);
				cancellation.ThrowIfCancellationRequested();
			}
			if (error is CadConversionException failure)
			{
				trace?.Fail(naturalExit ?? 0, CadWorkerDiagnosticReason(failure.Code));
				throw;
			}
			if (error is InvalidDataException or JsonException or IOException)
			{
				bool crashed = naturalExit is int code && code != 0 && error is not JsonException;
				trace?.Fail(naturalExit ?? 0, crashed ? DiagnosticDetail.WorkerExit : DiagnosticDetail.Protocol);
				throw new CadConversionException(crashed ? "native_failure" : "worker_protocol");
			}
			trace?.Fail(error.HResult, DiagnosticDetail.WorkerExit);
			throw;
		}
	}

	private static DiagnosticDetail CadWorkerDiagnosticReason(string code) => code switch
	{
		"worker_start_timeout" => DiagnosticDetail.StartupTimeout,
		"worker_idle_timeout" => DiagnosticDetail.IdleTimeout,
		"worker_total_timeout" => DiagnosticDetail.TotalTimeout,
		"worker_exit_timeout" => DiagnosticDetail.ExitTimeout,
		"worker_protocol" => DiagnosticDetail.Protocol,
		_ => DiagnosticDetail.WorkerExit
	};

	private static async Task StopWorkerAsync(Process process, CancellationTokenSource drainCancellation, Task stderr)
	{
		// Never perform process-tree termination in the caller's cancellation callback.
		try { await Task.Run(() => KillOwnedProcess(process)).WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
		catch (TimeoutException) { }
		try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
		catch (Exception error) when (error is TimeoutException or InvalidOperationException or Win32Exception) { }
		drainCancellation.Cancel();
		try { await stderr.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); }
		catch (Exception error) when (error is TimeoutException or OperationCanceledException or IOException) { }
	}

	public string ResolveWorkerExecutable()
	{
		if (workerExecutablePath != null)
		{
			string fullPath = Path.GetFullPath(workerExecutablePath);
			if (!File.Exists(fullPath))
			{
				throw new CadConversionException("component_missing");
			}
			return fullPath;
		}
		string baseDirectory = AppContext.BaseDirectory;
		return new string[4]
		{
			Path.Combine(baseDirectory, "Automation", "cad-worker", "LYPDF.Cad.Worker.exe"),
			Path.Combine(baseDirectory, "cad-worker", "LYPDF.Cad.Worker.exe"),
			Path.GetFullPath(Path.Combine(baseDirectory, "..", "cad-worker", "LYPDF.Cad.Worker.exe")),
			Path.Combine(baseDirectory, "LYPDF.Cad.Worker.exe")
		}.FirstOrDefault(File.Exists) ?? throw new CadConversionException("component_missing");
	}

	private static void ValidateWorkerResult(CadExportResult result, string output, string directory)
	{
		if (!Same(result.OutputPath, output) || !Same(result.ReportPath, Path.ChangeExtension(output, ".cad-report.json")))
		{
			throw new InvalidDataException("The CAD worker returned an unexpected destination.");
		}
		string b = Path.Combine(directory, Path.GetFileNameWithoutExtension(output) + "_assets");
		if (result.AssetDirectory != null && !Same(result.AssetDirectory, b))
		{
			throw new InvalidDataException("Unexpected CAD asset directory.");
		}
		if (result.Files == null) throw new InvalidDataException("Missing CAD worker artifacts.");
		int num = result.Files.Length;
		bool flag = ((num < 2 || num > 100002));
		if (flag || !result.Files.Any((string p) => Same(p, output)) || !result.Files.Any((string p) => Same(p, result.ReportPath)))
		{
			throw new InvalidDataException("Incomplete CAD worker artifacts.");
		}
		string[] files = result.Files;
		for (num = 0; num < files.Length; num++)
		{
			string fullPath = Path.GetFullPath(files[num]);
			if (!fullPath.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
			{
				throw new InvalidDataException("A CAD artifact is outside this job or does not exist.");
			}
			RejectReparsePath(fullPath, directory);
		}
		if (!File.Exists(output) || !File.Exists(result.ReportPath))
		{
			throw new InvalidDataException("The CAD worker did not produce its output and report.");
		}
		static bool Same(string a, string path)
		{
			return Path.GetFullPath(a).Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);
		}
	}

	private static void RequireAbsent(string path)
	{
		if (File.Exists(path) || Directory.Exists(path))
		{
			throw new CadConversionException("output_exists");
		}
	}

	private static void KillOwnedProcess(Process process)
	{
		try
		{
			if (!process.HasExited)
			{
				process.Kill(entireProcessTree: true);
			}
		}
		catch (InvalidOperationException)
		{
		}
		catch (Win32Exception)
		{
		}
	}

	private static Process StartOwnedProcess(ProcessStartInfo start)
	{
		try
		{
			return Process.Start(start) ?? throw new CadConversionException("component_start_failed");
		}
		catch (Win32Exception)
		{
			throw new CadConversionException("component_start_failed");
		}
		catch (InvalidOperationException)
		{
			throw new CadConversionException("component_start_failed");
		}
	}

	private static void RejectReparsePath(string path, string directory)
	{
		string text = path;
		while (text != null)
		{
			if ((File.GetAttributes(text) & FileAttributes.ReparsePoint) != 0)
			{
				throw new InvalidDataException("CAD artifacts cannot contain links.");
			}
			if (!text.Equals(directory, StringComparison.OrdinalIgnoreCase))
			{
				text = Path.GetDirectoryName(text);
				continue;
			}
			break;
		}
	}

	private static void DeleteOwnedTree(string directory, string parent)
	{
		directory = Path.GetFullPath(directory);
		parent = Path.GetFullPath(parent);
		if (!Path.GetDirectoryName(directory).Equals(parent, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(directory))
		{
			return;
		}
		try
		{
			if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
			{
				Directory.Delete(directory, recursive: false);
			}
			else
			{
				Remove(directory);
			}
		}
		catch (IOException)
		{
		}
		catch (UnauthorizedAccessException)
		{
		}
		static void Remove(string current)
		{
			foreach (string item in Directory.EnumerateFileSystemEntries(current))
			{
				FileAttributes attributes = File.GetAttributes(item);
				if ((attributes & FileAttributes.Directory) == 0)
				{
					File.Delete(item);
				}
				else if ((attributes & FileAttributes.ReparsePoint) != 0)
				{
					Directory.Delete(item, recursive: false);
				}
				else
				{
					Remove(item);
				}
			}
			Directory.Delete(current, recursive: false);
		}
	}
}
