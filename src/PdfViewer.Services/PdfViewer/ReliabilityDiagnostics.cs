using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace PdfViewer;

public enum DiagnosticKind { Start, Ready, Exit, OpenPdf, Render, Ocr, Save, CadWorker, UiException, ProcessException, TaskException }
public enum DiagnosticResult { Start, Complete, Failed, Cancelled }
public enum DiagnosticDetail { None, WorkerExit, Protocol, StartupTimeout, IdleTimeout, TotalTimeout, ExitTimeout, CallerCancellation }

public sealed class ReliabilityDiagnostics : IDisposable
{
	public sealed record SessionMarker(Guid Id, int Pid, long ProcessStart, DateTimeOffset Started, bool Ready);
	public sealed record DiagnosticEvent(DateTimeOffset Time, Guid Session, Guid Operation, DiagnosticKind Kind, DiagnosticResult Result, long Milliseconds, int Code, DiagnosticDetail Detail = DiagnosticDetail.None);
	private sealed record Report(string AppVersion, string Engine, int WindowsBuild, SessionMarker[] UncleanSessions, DiagnosticEvent[] Events);

	private readonly string _directory;
	private readonly Channel<DiagnosticEvent> _events = Channel.CreateBounded<DiagnosticEvent>(new BoundedChannelOptions(256)
	{
		SingleReader = true,
		FullMode = BoundedChannelFullMode.DropOldest
	});
	private readonly Task _writer;
	private bool _fatal;
	private readonly SessionMarker[] _previous;
	private readonly long _lastReadyTicks;
	private SessionMarker _marker;
	private string _engine = "unavailable";

	public static ReliabilityDiagnostics? Current { get; private set; }
	public string DirectoryPath => _directory;
	public bool FoundUncleanExit { get; }
	public int RecentStartupFailures => _previous.Count(item => !item.Ready && item.Started.UtcTicks > _lastReadyTicks && item.Started > DateTimeOffset.UtcNow.AddMinutes(-15));
	private string MarkerPath => Path.Combine(_directory, _marker.Id.ToString("N") + ".running");
	private string EventsPath => Path.Combine(_directory, _marker.Id.ToString("N") + ".jsonl");

	private ReliabilityDiagnostics(string directory)
	{
		_directory = directory;
		Directory.CreateDirectory(directory);
		using Process process = Process.GetCurrentProcess();
		_marker = new SessionMarker(Guid.NewGuid(), process.Id, process.StartTime.ToUniversalTime().Ticks, DateTimeOffset.UtcNow, false);
		WriteMarker();
		FoundUncleanExit = ClaimEndedSessions();
		_previous = ReadPrevious();
		long lastReady = 0;
		TryIo(() => { if (File.Exists(Path.Combine(_directory, "last-ready"))) long.TryParse(File.ReadAllText(Path.Combine(_directory, "last-ready")), out lastReady); });
		_lastReadyTicks = lastReady;
		_writer = Task.Run(WriteEventsAsync);
		Write(DiagnosticKind.Start, DiagnosticResult.Start);
	}

	public static ReliabilityDiagnostics? Start(string? directory = null)
	{
		try
		{
			return Current = new ReliabilityDiagnostics(directory ?? Path.Combine(
				Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LYPDF", "Diagnostics"));
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}

	public void SetEngine(string engine)
	{
		if (engine.Length <= 80 && engine.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '.' or '-' or '_'))
		{
			_engine = engine;
		}
	}

	public void MarkReady()
	{
		_marker = _marker with { Ready = true };
		TryIo(WriteMarker);
		TryIo(() => AtomicFile.Write(Path.Combine(_directory, "last-ready"), System.Text.Encoding.ASCII.GetBytes(DateTimeOffset.UtcNow.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture))));
		Write(DiagnosticKind.Ready, DiagnosticResult.Complete);
	}

	public void Write(DiagnosticKind kind, DiagnosticResult result, int code = 0)
	{
		_events.Writer.TryWrite(new DiagnosticEvent(DateTimeOffset.UtcNow, _marker.Id, Guid.Empty, kind, result, 0, code));
	}

	public void WriteFatal(DiagnosticKind kind, int code)
	{
		_fatal = true;
		// Avoid waiting on the background log writer during a fatal error.
		TryIo(() => File.WriteAllText(Path.Combine(_directory, _marker.Id.ToString("N") + ".fault"),
			JsonSerializer.Serialize(new DiagnosticEvent(DateTimeOffset.UtcNow, _marker.Id, Guid.Empty, kind, DiagnosticResult.Failed, 0, code))));
	}

	public static Operation? Begin(DiagnosticKind kind) => Current == null ? null : new Operation(Current, kind);

	public sealed class Operation : IDisposable
	{
		private readonly ReliabilityDiagnostics _owner;
		private readonly DiagnosticKind _kind;
		private readonly Guid _id = Guid.NewGuid();
		private readonly long _started = Stopwatch.GetTimestamp();
		private DiagnosticResult _result = DiagnosticResult.Failed;
		private int _code;
		private DiagnosticDetail _detail;

		internal Operation(ReliabilityDiagnostics owner, DiagnosticKind kind)
		{
			_owner = owner;
			_kind = kind;
			Record(DiagnosticResult.Start, 0);
		}

		public void Complete() => _result = DiagnosticResult.Complete;
		public void Cancel(DiagnosticDetail detail = DiagnosticDetail.None)
		{
			_result = DiagnosticResult.Cancelled;
			_detail = detail;
		}

		public void Fail(int code, DiagnosticDetail detail = DiagnosticDetail.None)
		{
			_code = code;
			_detail = detail;
		}
		public void Dispose() => Record(_result, (long)Stopwatch.GetElapsedTime(_started).TotalMilliseconds);
		private void Record(DiagnosticResult result, long elapsed) => _owner._events.Writer.TryWrite(
			new DiagnosticEvent(DateTimeOffset.UtcNow, _owner._marker.Id, _id, _kind, result, elapsed, _code, _detail));
	}

	public string Preview() => $"LYPDF {ProductInfo.Version}\nPDF engine: {_engine}\nWindows build: {Environment.OSVersion.Version.Build}\n"
		+ $"Structured events: {ReadEvents().Length}\nUnclean sessions: {_previous.Length}";

	public void Export(string path)
	{
		var report = new Report(ProductInfo.Version, _engine, Environment.OSVersion.Version.Build, ReadPrevious(), ReadEvents());
		AtomicFile.WriteNew(path, stream =>
		{
			using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
			using Stream entry = zip.CreateEntry("diagnostics.json").Open();
			JsonSerializer.Serialize(entry, report, new JsonSerializerOptions
			{
				WriteIndented = true,
				Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
			});
		});
	}

	private void WriteMarker() => AtomicFile.Write(MarkerPath, stream => JsonSerializer.Serialize(stream, _marker));

	private bool ClaimEndedSessions()
	{
		bool found = false;
		foreach (FileInfo file in DirectoryInfo().EnumerateFiles("*.running"))
		{
			if (file.FullName == MarkerPath) continue;
			SessionMarker? marker = ReadMarker(file);
			if (marker == null)
			{
				if (file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-7)) TryIo(file.Delete);
				continue;
			}
			if (IsProcessRunning(marker.Pid, marker.ProcessStart)) continue;
			try
			{
				File.Move(file.FullName, Path.ChangeExtension(file.FullName, ".unclean"));
				found = true;
			}
			catch (IOException) { }
		}
		return found;
	}

	public static bool IsProcessRunning(int pid, long started)
	{
		try
		{
			using Process process = Process.GetProcessById(pid);
			return !process.HasExited && process.StartTime.ToUniversalTime().Ticks == started;
		}
		catch (ArgumentException) { return false; }
		catch (InvalidOperationException) { return false; }
		catch (System.ComponentModel.Win32Exception) { return true; }
	}

	private DirectoryInfo DirectoryInfo() => new DirectoryInfo(_directory);

	private SessionMarker[] ReadPrevious() => DirectoryInfo().EnumerateFiles("*.unclean")
		.OrderByDescending(file => file.LastWriteTimeUtc).Take(12)
		.Select(ReadMarker).OfType<SessionMarker>().ToArray();

	private static SessionMarker? ReadMarker(FileInfo file)
	{
		try
		{
			if (file.Length <= 4096) return JsonSerializer.Deserialize<SessionMarker>(File.ReadAllText(file.FullName));
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
		return null;
	}

	private DiagnosticEvent[] ReadEvents()
	{
		var records = new System.Collections.Generic.List<DiagnosticEvent>();
		foreach (FileInfo file in DirectoryInfo().EnumerateFiles()
			.Where(f => f.Extension is ".jsonl" or ".fault").OrderByDescending(f => f.LastWriteTimeUtc).Take(14))
		{
			TryIo(() =>
			{
				if (file.Length > 600_000) return;
				foreach (string line in File.ReadLines(file.FullName))
				{
					try
					{
						var entry = JsonSerializer.Deserialize<DiagnosticEvent>(line);
						if (entry != null && Enum.IsDefined(entry.Kind) && Enum.IsDefined(entry.Result)) records.Add(entry);
					}
					catch (JsonException) { }
				}
			});
		}
		return records.OrderBy(record => record.Time).TakeLast(500).ToArray();
	}

	private async Task WriteEventsAsync()
	{
		TryIo(() =>
		{
			foreach (var group in DirectoryInfo().EnumerateFiles()
				.Where(f => f.Extension is ".jsonl" or ".fault" or ".unclean")
				.GroupBy(f => f.Extension))
			{
				foreach (FileInfo file in group.OrderByDescending(f => f.LastWriteTimeUtc).Skip(12))
					TryIo(file.Delete);
			}
		});
		await foreach (DiagnosticEvent item in _events.Reader.ReadAllAsync())
		{
			TryIo(() =>
			{
				if (File.Exists(EventsPath) && new FileInfo(EventsPath).Length >= 512_000)
					File.Move(EventsPath, Path.ChangeExtension(EventsPath, ".previous.jsonl"), overwrite: true);
				File.AppendAllText(EventsPath, JsonSerializer.Serialize(item) + "\n");
			});
		}
	}

	private static void TryIo(Action action)
	{
		try { action(); }
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
	}

	public void Dispose()
	{
		Write(DiagnosticKind.Exit, DiagnosticResult.Complete);
		_events.Writer.TryComplete();
		try { _writer.Wait(350); }
		catch (AggregateException) { }
		if (!_fatal) TryIo(() => File.Delete(MarkerPath));
		if (Current == this) Current = null;
	}
}

