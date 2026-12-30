// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using PdfViewer.Services.Diagnostics;

namespace PdfViewer;

// Only a clean, named source has a digest suitable for resuming in a new session.
// The text can still be retrieved if the source has changed or no longer exists.
public sealed record TextDraftOrigin(Guid Session, string? Source, string? Sha256, int Page, int Pages,
	int Index, PdfContentTextScope Scope, string Target)
{
	// Optional for v1 records written before the recovery center. This is for display
	// only. Never accept the excerpt as a substitute for the full target fingerprint.
	public string? Excerpt { get; init; }

	public TextDraftOrigin WithExcerpt(string original)
	{
		int length = Math.Min(160, original.Length);
		if (length < original.Length && char.IsHighSurrogate(original[length - 1])) length--;
		return this with { Excerpt = original[..length] };
	}

	// Compute once when the editor opens. A grouped selection must still contain the
	// very same objects, in the same order, even if its leading object did not change.
	public static string Fingerprint(PdfContentObject item)
	{
		byte[] identity = JsonSerializer.SerializeToUtf8Bytes(new
		{
			item.Index, item.Kind, item.Text, item.Bounds, item.TextPlacement, item.TextClipBounds,
			item.FontFamily, item.FontSize, item.TextAngle, item.InPlaceOnly, item.PreserveStream,
			item.TextBlockWidth, item.TextLineHeight,
			Parts = item.TextParts.Select(p => p.Index), Lines = item.TextLines.Select(l => l.Index)
		});
		try { return Convert.ToHexString(SHA256.HashData(identity)); }
		finally { CryptographicOperations.ZeroMemory(identity); }
	}

	public bool Matches(TextDraftOrigin other) =>
		Source != null && Sha256 != null && string.Equals(Source, other.Source, StringComparison.OrdinalIgnoreCase)
		&& string.Equals(Sha256, other.Sha256, StringComparison.OrdinalIgnoreCase)
		&& Page == other.Page && Pages == other.Pages && Index == other.Index && Scope == other.Scope && Target == other.Target;

	internal static bool Digest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

	internal bool Valid => Session != Guid.Empty && Pages > 0 && Page >= 0 && Page < Pages && Index >= 0 &&
		Excerpt is not { Length: > 160 } && Enum.IsDefined(Scope) && Digest(Target) && (Sha256 == null || Source != null && Digest(Sha256)) &&
		(Source == null || Source.Length <= 32767 && Path.IsPathFullyQualified(Source) && Path.GetFullPath(Source) == Source);
}

public sealed record TextDraftState(string Text, int Start, int Length, PdfTextWidthMode Mode,
	double Width, double PointSize, string? Family, bool Backwards = false)
{
	private static readonly Encoding Strict = new UnicodeEncoding(false, false, true);
	internal bool Valid => Text is { Length: <= 8192 } && Start >= 0 && Length >= 0 && Start <= Text.Length - Length &&
		Enum.IsDefined(Mode) && double.IsFinite(Width) && Width >= 0 && (Mode != PdfTextWidthMode.Fixed || Width > 0)
		&& double.IsFinite(PointSize) && PointSize > 0 && Family is null or { Length: > 0 and <= 256 } &&
		Strict.GetByteCount(Text) == Text.Length * 2;
}

public sealed record TextDraftRecord(string Format, Guid Id, Guid Generation, int Pid, long Started,
	DateTimeOffset Updated, bool Released, TextDraftOrigin Origin, TextDraftState State);

public sealed record TextDraftList(TextDraftRecord[] Items, int Unreadable);

public sealed class TextDraftStore(string root, ProtectedPdfStore protection)
{
	private const string Format = "LYPDF-text-draft-v1";
	private const string Suffix = ".lydraft";
	private const int MaxFiles = 80, MaxBytes = 128 * 1024;
	private const long Limit = 8L * 1024 * 1024;
	private static readonly long ProcessStart = Start();
	private static long Start()
	{
		using var process = Process.GetCurrentProcess();
		return process.StartTime.ToUniversalTime().Ticks;
	}

	private string Folder => Path.Combine(root, "TextDrafts");
	private string PathFor(Guid id) => Path.Combine(Folder, id.ToString("N") + Suffix);

	private static void CheckPath(string path)
	{
		if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("Invalid draft storage link.");
	}

	// Share the policy lock with ProtectedPdfStore.Configure. Never call PDFium, hash a
	// document, wait on the UI or keep a lock across a task boundary inside this method.
	private static T Locked<T>(Func<T> action)
	{
		using var mutex = new Mutex(false, @"Local\LYPDF.ProtectedPdfStore.v1");
		try { if (!mutex.WaitOne(TimeSpan.FromSeconds(3))) throw new IOException("Draft storage busy."); }
		catch (AbandonedMutexException) { }
		try { return action(); }
		finally { mutex.ReleaseMutex(); }
	}

	private static bool Inactive(TextDraftRecord record) =>
		record.Released || !ReliabilityDiagnostics.IsProcessRunning(record.Pid, record.Started);

	private static void Validate(TextDraftRecord item)
	{
		if (item is not { Format: Format, Pid: > 0, Started: > 0, Origin.Valid: true, State.Valid: true } ||
			item.Id == Guid.Empty || item.Generation == Guid.Empty || item.Updated == default)
			throw new InvalidDataException("Invalid draft record.");
	}

	private static TextDraftRecord Read(string path)
	{
		CheckPath(path);
		using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
		if (input.Length is <= 0 or > MaxBytes) throw new InvalidDataException();
		var bytes = new byte[(int)input.Length];
		input.ReadExactly(bytes);
		byte[] clear = CurrentUserReportProtection.Unprotect(bytes);
		try
		{
			if (clear.Length > MaxBytes) throw new InvalidDataException();
			var item = JsonSerializer.Deserialize<TextDraftRecord>(clear) ?? throw new InvalidDataException();
			Validate(item);
			if (Path.GetFileName(path) != item.Id.ToString("N") + Suffix) throw new InvalidDataException();
			return item;
		}
		finally { CryptographicOperations.ZeroMemory(clear); }
	}

	// Unknown or damaged files are never rewritten or removed as a side effect of listing.
	// Follow the existing recovery window, but never expire a live editor.
	public TextDraftList FindAvailable() => Locked(() =>
	{
		if (!Directory.Exists(Folder)) return new TextDraftList([], 0);
		CheckPath(root);
		CheckPath(Folder);
		var items = new List<TextDraftRecord>();
		int unreadable = 0;
		foreach (string path in Directory.EnumerateFiles(Folder, "*" + Suffix).Take(MaxFiles + 1))
		{
			try
			{
				var record = Read(path);
				if (!Inactive(record)) continue;
				if (record.Updated < DateTimeOffset.UtcNow.AddDays(-14)) File.Delete(path);
				else items.Add(record);
			}
			catch (Exception error) when (error is not OutOfMemoryException) { unreadable++; }
		}
		return new TextDraftList(items.OrderByDescending(d => d.Updated).ToArray(), unreadable);
	});

	private bool Remove(TextDraftRecord expected, bool inactiveOnly) => Locked(() =>
	{
		CheckPath(root);
		CheckPath(Folder);
		string path = PathFor(expected.Id);
		if (Read(path) != expected || (inactiveOnly && !Inactive(expected))) return false;
		File.Delete(path);
		return true;
	});

	public bool DiscardInactive(TextDraftRecord preview) => Remove(preview, true);

	internal void RemoveOwned(TextDraftRecord expected)
	{
		if (expected.Pid != Environment.ProcessId || expected.Started != ProcessStart || expected.Released ||
			!Remove(expected, false)) throw new IOException("Draft ownership changed.");
	}

	internal TextDraftRecord Publish(TextDraftOrigin origin, TextDraftState state, TextDraftRecord? previous,
		bool release, bool reclaim = false) => Locked(() =>
	{
		var record = new TextDraftRecord(Format, previous?.Id ?? Guid.NewGuid(), Guid.NewGuid(), Environment.ProcessId,
			ProcessStart, DateTimeOffset.UtcNow, release, origin, state);
		Validate(record);
		var options = protection.Options();
		if (!options.Recovery || !options.Includes(origin.Source)) throw new UnauthorizedAccessException("Draft protection disabled.");
		Directory.CreateDirectory(root);
		CheckPath(root);
		Directory.CreateDirectory(Folder);
		CheckPath(Folder);
		string path = PathFor(record.Id);
		if (previous != null)
		{
			if (Read(path) != previous || (reclaim
				? !Inactive(previous) || !origin.Matches(previous.Origin) || state != previous.State
				: previous.Released || previous.Origin != origin || previous.Pid != Environment.ProcessId || previous.Started != ProcessStart))
				throw new IOException("Draft ownership changed.");
		}
		byte[] clear = JsonSerializer.SerializeToUtf8Bytes(record);
		byte[] blob;
		try { blob = CurrentUserReportProtection.Protect(clear); }
		finally { CryptographicOperations.ZeroMemory(clear); }
		if (blob.Length > MaxBytes) throw new IOException("Draft too large.");
		var files = new DirectoryInfo(Folder).EnumerateFiles("*" + Suffix)
			.Where(f => !string.Equals(f.FullName, path, StringComparison.OrdinalIgnoreCase)).Take(MaxFiles).ToArray();
		if (files.Length >= MaxFiles || files.Sum(f => f.Length) + blob.Length > Limit)
			throw new IOException("Draft storage full.");
		if (previous == null) AtomicFile.WriteNew(path, blob);
		else AtomicFile.Write(path, blob);
		return record;
	});

	public TextDraftWriter Begin(TextDraftOrigin origin) => new(this, origin, null);

	public enum LocationCheck { Verified, Unavailable, Disabled, Stale, Changed }

	// Checking a location does not take ownership or change any draft. A second
	// process may claim it while the user is deciding, so Resume checks it again.
	public LocationCheck CheckForLocation(TextDraftRecord preview)
	{
		var origin = preview.Origin;
		if (origin.Source == null || origin.Sha256 == null) return LocationCheck.Unavailable;
		var status = Locked(() =>
		{
			CheckPath(root);
			CheckPath(Folder);
			if (Read(PathFor(preview.Id)) != preview || !Inactive(preview)) return LocationCheck.Stale;
			var policy = protection.Options();
			return policy.Recovery && policy.Includes(origin.Source) ? LocationCheck.Verified : LocationCheck.Disabled;
		});
		if (status != LocationCheck.Verified) return status;
		using var file = OpenSource(origin);
		return DigestMatches(file, origin) ? LocationCheck.Verified : LocationCheck.Changed;
	}

	private static FileStream OpenSource(TextDraftOrigin origin) =>
		new(origin.Source!, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);

	private static bool DigestMatches(FileStream file, TextDraftOrigin origin) =>
		string.Equals(Convert.ToHexString(SHA256.HashData(file)), origin.Sha256, StringComparison.OrdinalIgnoreCase);

	// Caller has explicitly chosen Resume and checked the active, unchanged target.
	// The same encrypted file changes owners atomically. A second window cannot adopt a stale preview.
	public TextDraftWriter Resume(TextDraftOrigin origin, TextDraftRecord preview)
	{
		if (!origin.Matches(preview.Origin)) throw new InvalidDataException("Draft source changed.");
		using var file = OpenSource(origin);
		if (!DigestMatches(file, origin))
			throw new InvalidDataException("Draft source changed.");
		return new TextDraftWriter(this, origin, Publish(origin, preview.State, preview, false, reclaim: true));
	}
}
