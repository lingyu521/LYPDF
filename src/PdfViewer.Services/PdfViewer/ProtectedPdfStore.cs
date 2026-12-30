// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using PdfViewer.Services.Diagnostics;

namespace PdfViewer;

public sealed record DocumentProtectionOptions(bool Recovery = true, bool History = true,
	int Versions = 3, int Days = 14, int CapacityMiB = 2048, bool SharedHistory = true, string[]? Excluded = null)
{
	public DocumentProtectionOptions Validate()
	{
		if (Versions is < 1 or > 100 || Days is < 1 or > 3650 || CapacityMiB is < 1 or > 102400 ||
			Excluded is { Length: > 1024 } || Excluded?.Any(p => string.IsNullOrWhiteSpace(p) ||
				!Path.IsPathFullyQualified(p) || Path.GetFullPath(p) != p) == true)
			throw new InvalidDataException("Invalid document protection settings.");
		return this;
	}

	public bool Includes(string? path)
	{
		if (string.IsNullOrEmpty(path) || Excluded == null) return true;
		string full = Path.GetFullPath(path);
		return !Excluded.Any(p => Path.EndsInDirectorySeparator(p)
			? full.StartsWith(p, StringComparison.OrdinalIgnoreCase)
			: string.Equals(full, p, StringComparison.OrdinalIgnoreCase));
	}

	public static bool Shared(string path)
	{
		if (path.StartsWith(@"\\", StringComparison.Ordinal)) return true;
		try { return new DriveInfo(Path.GetPathRoot(path)!).DriveType == DriveType.Network; }
		catch (IOException) { return true; }
	}
}

// Original is paired with a small edit record. Snapshot is independently usable.
// History is a previous disk version and is never cleaned by recovery operations.
public enum LocalPdfKind { Original, Snapshot, History }

public sealed record LocalPdf(Guid Id, LocalPdfKind Kind, string Source, long Length, string Sha256,
	DateTimeOffset Written, int Pid, long Started, Guid Generation);

public sealed class ProtectedPdfStore(string root, Func<int, long, bool> running)
{
	private const int Block = 1024 * 1024;
	private const int MaxHeader = 256 * 1024;
	private const long RescueLimit = 8L * 1024 * 1024 * 1024;
	private const string Format = "LYPDF-local-pdf-v1";
	private const string Preferences = "LYPDF-local-settings-v1";
	private static readonly long Start = ProcessStart();
	private static long ProcessStart()
	{
		using var p = Process.GetCurrentProcess();
		return p.StartTime.ToUniversalTime().Ticks;
	}

	private sealed record Header(string Format, LocalPdf Item, byte[] Key);
	private sealed record Settings(string Format, DocumentProtectionOptions Value);
	private string Rescue => Path.Combine(root, "Snapshots");
	private string History => Path.Combine(root, "Versions");
	private string Policy => Path.Combine(root, "protection.settings");
	private static string Suffix(LocalPdfKind kind) => kind switch
	{
		LocalPdfKind.Original => ".lybase", LocalPdfKind.Snapshot => ".lyfull",
		LocalPdfKind.History => ".lyversion", _ => throw new InvalidDataException()
	};
	private string FileName(Guid id, LocalPdfKind kind) => Path.Combine(
		kind == LocalPdfKind.History ? History : Rescue, id.ToString("N") + Suffix(kind));
	private string Pending(Guid id) => Path.Combine(History, id.ToString("N") + ".lypending");
	private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

	private static void CheckPath(string path)
	{
		if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
			throw new IOException("Unexpected storage link.");
	}

	private void Ensure(string directory)
	{
		Directory.CreateDirectory(root);
		CheckPath(root);
		Directory.CreateDirectory(directory);
		CheckPath(directory);
	}

	// Keep publication and retention changes serialized across reader processes.
	// No PDFium operations or user prompts while this lock is held.
	private static T Locked<T>(Func<T> body)
	{
		using var mutex = new Mutex(false, @"Local\LYPDF.ProtectedPdfStore.v1");
		try
		{
			try { if (!mutex.WaitOne(TimeSpan.FromSeconds(20))) throw new IOException("Version store busy."); }
			catch (AbandonedMutexException) { }
			try { return body(); }
			finally { mutex.ReleaseMutex(); }
		}
		catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or CryptographicException or JsonException)
		{ throw new IOException("Protected PDF storage unavailable.", ex); }
	}

	public DocumentProtectionOptions Options()
	{
		try
		{
			CheckPath(root);
			CheckPath(Policy);
			if (new FileInfo(Policy).Length > MaxHeader) throw new InvalidDataException();
			var settings = JsonSerializer.Deserialize<Settings>(CurrentUserReportProtection.Unprotect(File.ReadAllBytes(Policy)));
			return settings is { Format: Preferences, Value: not null } ? settings.Value.Validate() : throw new InvalidDataException();
		}
		catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return new(); }
		catch (Exception ex) when (ex is not OutOfMemoryException) { throw new IOException("Cannot read protection settings.", ex); }
	}

	public void Configure(DocumentProtectionOptions options) => Locked(() =>
	{
		var blob = CurrentUserReportProtection.Protect(JsonSerializer.SerializeToUtf8Bytes(new Settings(Preferences, options.Validate())));
		if (blob.Length > MaxHeader) throw new IOException("Too many exclusions.");
		Ensure(root);
		AtomicFile.Write(Policy, blob);
		return true;
	});

	// A fresh key per generation, protected together with the source and digest by current-user DPAPI.
	// Fixed-size authenticated blocks bound peak memory during backup of large drawings.
	private sealed class Transfer(long length)
	{
		private readonly int size = checked((int)Math.Min(length, Block));
		private byte[]? plain, cipher;
		public byte[] Plain => plain ??= new byte[size];
		public byte[] Cipher => cipher ??= new byte[size + 16];
	}

	public sealed class HistoryTiming
	{
		public double ReadMs { get; internal set; }
		public double EncryptMs { get; internal set; }
		public double WriteMs { get; internal set; }
		public double EncodeMs { get; internal set; }
		public double FlushMs { get; internal set; }
		public double ReadbackMs { get; internal set; }
	}

	private static void Encode(Stream output, Stream input, LocalPdf item, Transfer buffers, HistoryTiming? timing)
	{
		var key = RandomNumberGenerator.GetBytes(32);
		byte[] plain = buffers.Plain, cipher = buffers.Cipher;
		try
		{
			var clear = JsonSerializer.SerializeToUtf8Bytes(new Header(Format, item, key));
			byte[] data;
			try { data = CurrentUserReportProtection.Protect(clear); }
			finally { CryptographicOperations.ZeroMemory(clear); }
			if (data.Length > MaxHeader) throw new InvalidDataException();
			output.Write(BitConverter.GetBytes(data.Length));
			output.Write(data);
			using var aes = new AesGcm(key, 16);
			Span<byte> nonce = stackalloc byte[12];
			nonce.Clear();
			for (long offset = 0; offset < item.Length; offset += Block)
			{
				int n = (int)Math.Min(Block, item.Length - offset);
				long readStart = timing == null ? 0 : Stopwatch.GetTimestamp();
				input.ReadExactly(plain.AsSpan(0, n));
				long encryptStart = timing == null ? 0 : Stopwatch.GetTimestamp();
				BitConverter.TryWriteBytes(nonce, offset);
				aes.Encrypt(nonce, plain.AsSpan(0, n), cipher.AsSpan(0, n), cipher.AsSpan(n, 16));
				long writeStart = timing == null ? 0 : Stopwatch.GetTimestamp();
				output.Write(cipher, 0, n + 16);
				if (timing != null)
				{
					timing.WriteMs += Stopwatch.GetElapsedTime(writeStart).TotalMilliseconds;
					timing.ReadMs += Stopwatch.GetElapsedTime(readStart, encryptStart).TotalMilliseconds;
					timing.EncryptMs += Stopwatch.GetElapsedTime(encryptStart, writeStart).TotalMilliseconds;
				}
			}
			if (input.ReadByte() != -1) throw new IOException("Source length changed.");
		}
		finally { CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(plain); }
	}

	private static LocalPdf Decode(string path, Guid id, LocalPdfKind kind, Stream? destination, LocalPdf? expected = null, Transfer? buffers = null)
	{
		CheckPath(path);
		using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
		Span<byte> size = stackalloc byte[4];
		file.ReadExactly(size);
		int length = BitConverter.ToInt32(size);
		if (length is <= 0 or > MaxHeader) throw new InvalidDataException();
		var blob = new byte[length];
		file.ReadExactly(blob);
		byte[] clear = CurrentUserReportProtection.Unprotect(blob);
		Header? header;
		try { header = JsonSerializer.Deserialize<Header>(clear); }
		finally { CryptographicOperations.ZeroMemory(clear); }
		if (header is not { Format: Format, Key.Length: 32, Item: not null }) throw new InvalidDataException();
		try
		{
			var item = header.Item;
			if (item.Id != id || item.Kind != kind || item.Generation == Guid.Empty || item.Pid <= 0 || item.Started <= 0 ||
				item.Source == null || (item.Source.Length == 0 ? kind != LocalPdfKind.Snapshot : !Path.IsPathFullyQualified(item.Source)) ||
				item.Length is <= 0 or > int.MaxValue || item.Sha256 is not { Length: 64 } ||
				file.Length - file.Position != item.Length + ((item.Length + Block - 1) / Block) * 16 ||
				(expected != null && item != expected)) throw new InvalidDataException("Invalid local PDF record.");
			if (destination == null) return item;
			buffers ??= new Transfer(item.Length);
			using var aes = new AesGcm(header.Key, 16);
			using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
			byte[] plain = buffers.Plain, cipher = buffers.Cipher;
			Span<byte> nonce = stackalloc byte[12];
			nonce.Clear();
			try
			{
				for (long offset = 0; offset < item.Length; offset += Block)
				{
					int n = (int)Math.Min(Block, item.Length - offset);
					file.ReadExactly(cipher.AsSpan(0, n + 16));
					BitConverter.TryWriteBytes(nonce, offset);
					aes.Decrypt(nonce, cipher.AsSpan(0, n), cipher.AsSpan(n, 16), plain.AsSpan(0, n));
					hash.AppendData(plain, 0, n);
					destination.Write(plain, 0, n);
				}
				if (!Same(Convert.ToHexString(hash.GetHashAndReset()), item.Sha256))
					throw new InvalidDataException("PDF digest mismatch.");
			}
			finally { CryptographicOperations.ZeroMemory(plain); }
			return item;
		}
		finally { CryptographicOperations.ZeroMemory(header.Key); }
	}

	private static LocalPdf Create(Guid id, LocalPdfKind kind, string source, Stream bytes, string sha256) =>
		new(id, kind, source, bytes.Length, sha256, DateTimeOffset.UtcNow, Environment.ProcessId, Start, Guid.NewGuid());

	private static void Store(string path, LocalPdf item, Stream input, bool replace, Transfer? buffers = null, HistoryTiming? timing = null)
	{
		string temporary = path + "." + item.Generation.ToString("N") + ".writing";
		try
		{
			input.Position = 0;
			buffers ??= new Transfer(item.Length);
			using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
			{
				long start = Stopwatch.GetTimestamp();
				Encode(output, input, item, buffers, timing);
				if (timing != null) timing.EncodeMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
				start = Stopwatch.GetTimestamp();
				output.Flush(true);
				if (timing != null) timing.FlushMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
			}
			long check = Stopwatch.GetTimestamp();
			Decode(temporary, item.Id, item.Kind, Stream.Null, item, buffers);
			if (timing != null) timing.ReadbackMs = Stopwatch.GetElapsedTime(check).TotalMilliseconds;
			File.Move(temporary, path, replace);
		}
		finally { if (File.Exists(temporary)) File.Delete(temporary); }
	}

	public LocalPdf SaveRecovery(Guid id, string source, byte[] payload, bool original = false)
	{
		using var stream = new MemoryStream(payload, false);
		return SaveRecoveryStream(id, source, stream, original);
	}

	// The caller owns this immutable stream through encrypted write and verified readback.
	public LocalPdf SaveRecoveryStream(Guid id, string source, Stream stream, bool original = false) =>
		SaveRecoveryStream(id, source, stream, original, null);

	// Only the active session may supply its last successfully published generation.
	// Always hash the current stream, recheck policy and authenticate the entire file.
	public LocalPdf SaveRecoveryStream(Guid id, string source, Stream stream, bool original, LocalPdf? expected) => Locked(() =>
	{
		var options = Options();
		if (!options.Recovery || !options.Includes(source)) throw new IOException("Recovery disabled.");
		Ensure(Rescue);
		var kind = original ? LocalPdfKind.Original : LocalPdfKind.Snapshot;
		string path = FileName(id, kind);
		stream.Position = 0;
		var buffers = new Transfer(stream.Length);
		var item = Create(id, kind, source, stream, SourceDigest(stream, buffers));
		if (new DirectoryInfo(Rescue).EnumerateFiles().Where(f => !Same(f.FullName, path)).Sum(f => f.Length)
			+ item.Length + MaxHeader + 32768 > RescueLimit) throw new IOException("Local recovery capacity exceeded.");
		if (!original && expected is { Kind: LocalPdfKind.Snapshot } && expected.Id == id &&
			expected.Pid == item.Pid && expected.Started == item.Started && expected.Source == source &&
			expected.Length == item.Length && expected.Sha256 == item.Sha256 && File.Exists(path))
		{
			try { CheckPath(path); }
			catch (FileNotFoundException) { /* The record disappeared after File.Exists. */ }
			try
			{
				if (!Dismissed(expected))
					return Decode(path, id, kind, Stream.Null, expected, buffers);
			}
			catch (Exception error) when (error is InvalidDataException or IOException or
				CryptographicException or System.ComponentModel.Win32Exception or JsonException)
			{
				// Missing, stale or damaged. Publish a fresh verified generation below.
			}
		}
		Store(path, item, stream, true, buffers);
		return item;
	});

	// Read mapped payloads in full blocks, then reuse the same bounded
	// workspace for authentication, encoding and independent readback.
	private static string SourceDigest(Stream input, Transfer buffers)
	{
		if (input.Length < Block) return Convert.ToHexString(SHA256.HashData(input));
		using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
		var block = buffers.Plain;
		try
		{
			int read;
			while ((read = input.Read(block, 0, block.Length)) != 0)
				hash.AppendData(block, 0, read);
			return Convert.ToHexString(hash.GetHashAndReset());
		}
		finally { CryptographicOperations.ZeroMemory(block); }
	}

	public void EndOriginal(Guid id) => Locked(() =>
	{
		if (!Directory.Exists(Rescue)) return false;
		CheckPath(root);
		CheckPath(Rescue);
		File.Delete(FileName(id, LocalPdfKind.Original));
		return true;
	});

	public void EndRecovery(Guid id) => Locked(() =>
	{
		if (!Directory.Exists(Rescue)) return false;
		CheckPath(root);
		CheckPath(Rescue);
		foreach (var kind in new[] { LocalPdfKind.Snapshot, LocalPdfKind.Original })
			File.Delete(FileName(id, kind));
		return true;
	});

	public void Dismiss(LocalPdf item) => Locked(() =>
	{
		if (item.Kind != LocalPdfKind.Snapshot) throw new InvalidDataException();
		var path = Check(item);
		Decode(path, item.Id, item.Kind, null, item);
		AtomicFile.Write(path + ".seen", item.Generation.ToByteArray());
		return true;
	});

	public bool Dismissed(LocalPdf item)
	{
		string path = FileName(item.Id, item.Kind) + ".seen";
		if (!File.Exists(path) || new FileInfo(path).Length != 16) return false;
		CheckPath(path);
		return File.ReadAllBytes(path).SequenceEqual(item.Generation.ToByteArray());
	}

	public LocalPdf? Original(Guid id) => Locked(() =>
	{
		string path = FileName(id, LocalPdfKind.Original);
		if (!File.Exists(path)) return (LocalPdf?)null;
		CheckPath(root);
		CheckPath(Rescue);
		var item = Decode(path, id, LocalPdfKind.Original, null);
		return running(item.Pid, item.Started) ? null : item;
	});

	private List<LocalPdf> ListCore(LocalPdfKind kind, out int unreadable)
	{
		var list = new List<LocalPdf>();
		unreadable = 0;
		string dir = kind == LocalPdfKind.History ? History : Rescue;
		if (!Directory.Exists(dir)) return list;
		CheckPath(root);
		CheckPath(dir);
		foreach (string path in Directory.EnumerateFiles(dir, "*" + Suffix(kind)))
		{
			try
			{
				if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id)) throw new InvalidDataException();
				var item = Decode(path, id, kind, null);
				if (kind == LocalPdfKind.History || !running(item.Pid, item.Started)) list.Add(item);
			}
			catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
				CryptographicException or System.ComponentModel.Win32Exception or JsonException) { unreadable++; }
		}
		return list.OrderByDescending(i => i.Written).ToList();
	}

	public (LocalPdf[] Files, int Unreadable) List(LocalPdfKind kind) => Locked(() =>
	{
		var files = ListCore(kind, out int unreadable);
		return (files.ToArray(), unreadable);
	});

	private string Check(LocalPdf item)
	{
		if (item.Kind != LocalPdfKind.History && running(item.Pid, item.Started)) throw new IOException("Session active.");
		CheckPath(root);
		CheckPath(item.Kind == LocalPdfKind.History ? History : Rescue);
		return FileName(item.Id, item.Kind);
	}

	public byte[] Read(LocalPdf item) => Locked(() =>
	{
		string path = Check(item);
		// Authenticate the length before allocating, then fill the final buffer directly.
		Decode(path, item.Id, item.Kind, null, item);
		byte[] bytes = new byte[checked((int)item.Length)];
		using var output = new MemoryStream(bytes, writable: true);
		Decode(path, item.Id, item.Kind, output, item);
		return bytes;
	});

	public void Delete(LocalPdf item) => Locked(() =>
	{
		string file = Check(item);
		Decode(file, item.Id, item.Kind, null, item);
		File.Delete(file);
		if (item.Kind == LocalPdfKind.Snapshot) File.Delete(file + ".seen");
		return true;
	});

	public bool PrepareHistory(Guid id, string path, Stream original, string sha256) =>
		PrepareHistory(id, path, original, sha256, null);

	public bool PrepareHistory(Guid id, string path, Stream original, string sha256, HistoryTiming? timing) => Locked(() =>
	{
		var options = Options();
		if (!options.History || !options.Includes(path) || (!options.SharedHistory && DocumentProtectionOptions.Shared(path))) return false;
		if (original.Length > options.CapacityMiB * 1048576L) throw new IOException("Version exceeds history capacity.");
		Ensure(History);
		Store(Pending(id), Create(id, LocalPdfKind.History, path, original, sha256), original, false, timing: timing);
		return true;
	});

	// A provisional original survives an interrupted save, but is never part
	// of retention or history until the replacement has been confirmed.
	private LocalPdf? PendingForReview(InterruptedSave entry)
	{
		if (!File.Exists(Pending(entry.Id))) return null;
		CheckPath(root);
		CheckPath(History);
		var item = Decode(Pending(entry.Id), entry.Id, LocalPdfKind.History, null);
		if (item.Pid != entry.ProcessId || item.Started != entry.ProcessStart || running(item.Pid, item.Started) ||
			!Same(item.Source, entry.Target) || !Same(item.Sha256, entry.Original.Sha256) || item.Length != entry.Original.Length)
			throw new InvalidDataException("Pending history does not match the interrupted save.");
		return item;
	}

	public bool HasPendingOriginal(InterruptedSave entry) => Locked(() => PendingForReview(entry) != null);

	public void CopyPendingOriginal(InterruptedSave entry, string destination) => Locked(() =>
	{
		var item = PendingForReview(entry) ?? throw new IOException("Original unavailable.");
		if (!Path.IsPathFullyQualified(destination) || !Same(Path.GetExtension(destination), ".pdf") ||
			Same(Path.GetFileName(destination), Path.GetFileName(entry.Target)) ||
			Same(Path.GetFileName(destination), Path.GetFileName(entry.Backup)) ||
			destination.AsSpan(Path.GetPathRoot(destination)!.Length).Contains(':')) throw new IOException("Choose a new PDF name.");
		AtomicFile.WriteNew(destination, output => Decode(Pending(entry.Id), entry.Id, LocalPdfKind.History, output, item));
		return true;
	});

	public void AbortHistory(Guid id) => Locked(() =>
	{
		if (File.Exists(Pending(id))) { CheckPath(root); CheckPath(History); File.Delete(Pending(id)); }
		return true;
	});

	public void CommitHistory(Guid id, string source, string digest) => Locked(() =>
	{
		if (!File.Exists(Pending(id))) return false;
		CheckPath(root);
		CheckPath(History);
		var item = Decode(Pending(id), id, LocalPdfKind.History, null);
		if (!Same(item.Source, source) || !Same(item.Sha256, digest)) throw new InvalidDataException();
		// This process checked every block just before the rename. After a restart
		// check again before a pending generation can displace an existing version.
		if (item.Pid != Environment.ProcessId || item.Started != Start)
			Decode(Pending(id), id, LocalPdfKind.History, Stream.Null, item);
		File.Move(Pending(id), FileName(id, LocalPdfKind.History));
		TrimCore(Options(), DateTimeOffset.UtcNow);
		return true;
	});

	// Age is also enforced when the reader starts after a long period without saves.
	public void ExpireHistory() => Locked(() =>
	{
		if (!Directory.Exists(History)) return false;
		var options = Options();
		if (!options.History) return false;
		var cutoff = DateTimeOffset.UtcNow.AddDays(-options.Days);
		foreach (var item in ListCore(LocalPdfKind.History, out _))
			if (item.Written < cutoff) File.Delete(FileName(item.Id, item.Kind));
		return true;
	});

	public int Trim(DateTimeOffset now) => Locked(() => TrimCore(Options(), now));

	private int TrimCore(DocumentProtectionOptions options, DateTimeOffset now)
	{
		var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
		long remaining = options.CapacityMiB * 1048576L;
		int removed = 0;
		foreach (var item in ListCore(LocalPdfKind.History, out _))
		{
			int count = seen.GetValueOrDefault(item.Source);
			if (now - item.Written > TimeSpan.FromDays(options.Days) || count >= options.Versions || item.Length > remaining)
			{
				File.Delete(FileName(item.Id, item.Kind));
				removed++;
				continue;
			}
			seen[item.Source] = count + 1;
			remaining -= item.Length;
		}
		return removed;
	}
}
