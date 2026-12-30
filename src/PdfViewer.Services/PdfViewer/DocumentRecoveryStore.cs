using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;

namespace PdfViewer;

public enum RecoveryTargetProblem
{
	SourceFile,
	Occupied,
	InvalidName,
	Unwritable
}

public sealed class RecoveryTargetException(RecoveryTargetProblem problem, Exception? inner = null)
	: IOException($"Recovery destination rejected: {problem}.", inner)
{
	public RecoveryTargetProblem Problem { get; } = problem;
}

public sealed class RecoverySizeException() : IOException("Recovery checkpoint exceeds its size limit.");

public sealed class DocumentRecoveryStore
{
	public const int MaxCheckpointBytes = DocumentCheckpoint.MaxBytes;
	private const long StorageLimit = 128L * 1024 * 1024;
	private const int MaxRecords = 80;
	private static readonly long ProcessStart = GetProcessStart();
	private readonly string _directory;

	public long ProtectionStorageBytes()
	{
		if (!Directory.Exists(_directory)) return 0;
		return new DirectoryInfo(_directory).EnumerateFiles("*", new EnumerationOptions
		{
			RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false
		}).Sum(f => f.Length);
	}
	public SaveTransactionJournal Saves { get; }
	public string RecoveryDirectory => _directory;
	public ProtectedPdfStore Protected { get; }

	public DocumentRecoveryStore(string? directory = null)
	{
		_directory = directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LYPDF", "Recovery");
		Protected = new ProtectedPdfStore(_directory, ReliabilityDiagnostics.IsProcessRunning);
		Saves = new SaveTransactionJournal(Path.Combine(_directory, "Saves"), ReliabilityDiagnostics.IsProcessRunning);
	}

	public void Write(Guid id, PdfDocument original, string? annotations, string? bookmarks, int schema = 1)
	{
		var options = Protected.Options();
		if (!options.Recovery || !options.Includes(original.FilePath)) return;
		var checkpoint = new DocumentCheckpoint(id, Environment.ProcessId, ProcessStart, DateTimeOffset.UtcNow,
			Path.GetFullPath(original.FilePath), original.GetOriginalSha256(), original.PageCount, annotations, bookmarks) { Schema = schema };
		using var bytes = Encode(checkpoint);
		static MemoryStream Encode(DocumentCheckpoint checkpoint)
		{
			try { return checkpoint.Encode(); }
			catch (IOException) { throw new RecoverySizeException(); }
		}
		Directory.CreateDirectory(_directory);
		using var gate = LockStorage();
		try
		{
			string path = PathFor(id);
			PruneExpired(DateTime.UtcNow);
			FileInfo[] retained = new DirectoryInfo(_directory).GetFiles("*.lyrecover").Where(f => f.FullName != path).ToArray();
			if (retained.Length >= MaxRecords || retained.Sum(f => f.Length) + bytes.Length > StorageLimit)
				throw new RecoverySizeException();
			AtomicFile.Write(path, bytes.WriteTo);
		}
		finally { gate.ReleaseMutex(); }
	}

	public DocumentCheckpoint[] FindAvailable() => FindAvailable(includeDismissed: true);

	public DocumentCheckpoint[] FindAvailable(bool includeDismissed)
	{
		if (!Directory.Exists(_directory)) return Array.Empty<DocumentCheckpoint>();
		using var gate = LockStorage();
		try
		{
			var now = DateTime.UtcNow;
			PruneExpired(now);
			return new DirectoryInfo(_directory).EnumerateFiles("*.lyrecover")
				.Where(file => file.LastWriteTimeUtc >= now.AddDays(-14))
				.OrderByDescending(file => file.LastWriteTimeUtc).Take(MaxRecords)
				.Select(Read).OfType<DocumentCheckpoint>()
				.Where(item => (includeDismissed || !item.StartupReminderDismissed)
					&& !ReliabilityDiagnostics.IsProcessRunning(item.Pid, item.ProcessStart)).ToArray();
		}
		finally { gate.ReleaseMutex(); }
	}

	// Called under the same mutex on startup, manual recovery and writes. A failed
	// read is not evidence that another editor has stopped using its checkpoint.
	private void PruneExpired(DateTime now)
	{
		var directory = new DirectoryInfo(_directory);
		foreach (var file in directory.EnumerateFiles("*.lyrecover").Where(f => f.LastWriteTimeUtc < now.AddDays(-14)))
		{
			if ((file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
			var entry = Read(file);
			if (entry != null && !ReliabilityDiagnostics.IsProcessRunning(entry.Pid, entry.ProcessStart))
			{
				TryDelete(file);
				if (!File.Exists(file.FullName)) Protected.EndOriginal(entry.Id);
			}
		}
		foreach (var file in directory.EnumerateFiles("*.lyrecover.*.lypdf-tmp").Where(f => f.LastWriteTimeUtc < now.AddDays(-1)))
			if ((file.Attributes & FileAttributes.ReparsePoint) == 0 && Guid.TryParseExact(file.Name.Split('.')[0], "N", out _))
				TryDelete(file);
	}

	public bool IsAvailable(DocumentCheckpoint preview)
	{
		using var gate = LockStorage();
		try
		{
			return Read(new FileInfo(PathFor(preview.Id))) == preview &&
				!ReliabilityDiagnostics.IsProcessRunning(preview.Pid, preview.ProcessStart);
		}
		finally { gate.ReleaseMutex(); }
	}

	public bool DiscardInactive(DocumentCheckpoint preview)
	{
		using var gate = LockStorage();
		try
		{
			var file = new FileInfo(PathFor(preview.Id));
			if (Read(file) != preview || ReliabilityDiagnostics.IsProcessRunning(preview.Pid, preview.ProcessStart)) return false;
			file.Delete();
			Protected.EndOriginal(preview.Id);
			return true;
		}
		finally { gate.ReleaseMutex(); }
	}

	public void DismissStartupReminders(DocumentCheckpoint[] offered)
	{
		using var gate = LockStorage();
		try
		{
			foreach (DocumentCheckpoint snapshot in offered)
			{
				var file = new FileInfo(PathFor(snapshot.Id));
				DocumentCheckpoint? current = Read(file);
				if (current == null || current != snapshot || current.StartupReminderDismissed)
					continue;

				DateTime previousWriteTime = file.LastWriteTimeUtc;
				using var bytes = (current with { StartupReminderDismissed = true }).Encode();
				AtomicFile.Write(file.FullName, bytes.WriteTo);
				File.SetLastWriteTimeUtc(file.FullName, previousWriteTime);
			}
		}
		finally { gate.ReleaseMutex(); }
	}

	// Only the owner finishing an entire live session may remove both record kinds.
	public void EndSession(Guid id)
	{
		Remove(id);
		Protected.EndRecovery(id);
	}

	public void Remove(Guid id)
	{
		using var gate = LockStorage();
		try { File.Delete(PathFor(id)); Protected.EndOriginal(id); }
		catch (DirectoryNotFoundException) { }
		finally { gate.ReleaseMutex(); }
	}

	private static Mutex LockStorage()
	{
		var gate = new Mutex(false, @"Local\LYPDF.DocumentRecovery");
		try
		{
			try
			{
				if (!gate.WaitOne(TimeSpan.FromSeconds(2))) throw new IOException("Recovery storage is busy.");
			}
			catch (AbandonedMutexException) { }
			return gate;
		}
		catch
		{
			gate.Dispose();
			throw;
		}
	}

	public static bool Matches(DocumentCheckpoint checkpoint, byte[] original) =>
		Convert.ToHexString(SHA256.HashData(original)).Equals(checkpoint.Sha256, StringComparison.OrdinalIgnoreCase);

	public static string NewPdfPath(DocumentCheckpoint checkpoint, string target) => NewPdfPath(checkpoint.Source, target);

	public static string NewPdfPath(string source, string target)
	{
		string path;
		try { path = Path.GetFullPath(target); }
		catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
		{
			throw new RecoveryTargetException(RecoveryTargetProblem.InvalidName, error);
		}

		ReadOnlySpan<char> fileName = Path.GetFileName(path.AsSpan());
		if (fileName.IsEmpty || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
			path.AsSpan(Path.GetPathRoot(path)!.Length).Contains(':'))
			throw new RecoveryTargetException(RecoveryTargetProblem.InvalidName);
		if (!string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
		{
			if (File.Exists(path) || Directory.Exists(path))
				throw new RecoveryTargetException(RecoveryTargetProblem.Occupied);
			path += ".pdf";
		}
		if (source.Length > 0 && string.Equals(path, Path.GetFullPath(source), StringComparison.OrdinalIgnoreCase))
			throw new RecoveryTargetException(RecoveryTargetProblem.SourceFile);
		if (File.Exists(path) || Directory.Exists(path))
			throw new RecoveryTargetException(RecoveryTargetProblem.Occupied);
		if (!Directory.Exists(Path.GetDirectoryName(path)))
			throw new RecoveryTargetException(RecoveryTargetProblem.Unwritable);
		return path;
	}

	public static string SuggestPdfName(string source, string? directory, string suffix)
	{
		string stem = Path.GetFileNameWithoutExtension(source) + suffix;
		string name = stem + ".pdf";
		if (directory is null) return name;
		for (int index = 2; index <= 100; index++)
		{
			string path = Path.Combine(directory, name);
			if (!File.Exists(path) && !Directory.Exists(path)) return name;
			name = $"{stem} ({index}).pdf";
		}
		return $"{stem}-{Guid.NewGuid():N}.pdf";
	}

	private string PathFor(Guid id) => Path.Combine(_directory, id.ToString("N") + ".lyrecover");

	private static DocumentCheckpoint? Read(FileInfo file)
	{
		try
		{
			if (file.Length > MaxCheckpointBytes || !Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name), "N", out Guid id))
				return null;
			DocumentCheckpoint? item = JsonSerializer.Deserialize<DocumentCheckpoint>(File.ReadAllBytes(file.FullName));
			if (item?.Schema is 1 or 2 && item.Id == id && item.Pages > 0 && item.Pid > 0 && item.ProcessStart > 0
				&& item.Sha256 is { Length: 64 } && Path.IsPathFullyQualified(item.Source)
				&& (item.Annotations != null || item.Bookmarks != null))
				return item;
		}
		catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { }
		return null;
	}

	private static void TryDelete(FileInfo file)
	{
		try { file.Delete(); }
		catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
	}

	private static long GetProcessStart()
	{
		using Process process = Process.GetCurrentProcess();
		return process.StartTime.ToUniversalTime().Ticks;
	}
}

