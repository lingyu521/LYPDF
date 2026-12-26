// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using PdfViewer.Services.Diagnostics;

namespace PdfViewer;

public sealed record SaveFileVersion(string Identity, string Sha256, long Length);

public sealed record InterruptedSave(Guid Id, int ProcessId, long ProcessStart, DateTimeOffset Started,
	string Target, SaveFileVersion Original, SaveFileVersion Candidate, Guid? CheckpointId)
{
	[JsonIgnore] public string Staging => StagingPath(Target, Id);
	[JsonIgnore] public string Backup => BackupPath(Target, Id);

	// Only one absolute path is stored. Siblings are derived, never taken from a log.
	public static string StagingPath(string target, Guid id) =>
		Path.Combine(Path.GetDirectoryName(target)!, $".lypdf-{id:N}.tmp");
	public static string BackupPath(string target, Guid id) =>
		Path.Combine(Path.GetDirectoryName(target)!, $".lypdf-replaced-{id:N}.pdf");
}

// Write once before the first destructive rename. A phase counter cannot tell us
// whether a server completed a rename whose acknowledgement never arrived.
public sealed class SaveTransactionJournal(string directory, Func<int, long, bool> running)
{
	private const int MaxBytes = 256 * 1024;
	private static ReadOnlySpan<byte> Prefix => "LYPDF/save-intent/1\n"u8;
	private string PathFor(Guid id) => Path.Combine(directory, $"{id:N}.lysave");

	public InterruptedSave Begin(Guid id, string target, SaveFileVersion original, SaveFileVersion candidate, Guid? checkpoint)
	{
		using var process = Process.GetCurrentProcess();
		var entry = new InterruptedSave(id, process.Id, process.StartTime.ToUniversalTime().Ticks,
			DateTimeOffset.UtcNow, target, original, candidate, checkpoint);
		if (!Valid(entry, id)) throw new InvalidDataException("Invalid save intent.");
		Directory.CreateDirectory(directory);
		if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
			throw new IOException("Unexpected journal directory.");
		using var data = new MemoryStream();
		data.Write(Prefix);
		JsonSerializer.Serialize(data, entry);
		byte[] blob = CurrentUserReportProtection.Protect(data.ToArray());
		if (blob.Length > MaxBytes) throw new IOException("Save intent exceeds the storage limit.");
		AtomicFile.WriteNew(PathFor(id), blob);
		return entry;
	}

	public InterruptedSave[] Inactive()
	{
		if (!Directory.Exists(directory)) return [];
		if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) return [];
		return Directory.EnumerateFiles(directory, "*.lysave")
			.Select(path => Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id) ? Read(id) : null)
			.OfType<InterruptedSave>().Where(e => !running(e.ProcessId, e.ProcessStart))
			.OrderByDescending(e => e.Started).ToArray();
	}

	public bool IsAvailable(InterruptedSave entry) =>
		!running(entry.ProcessId, entry.ProcessStart) && Read(entry.Id) == entry;

	public bool Forget(InterruptedSave entry)
	{
		if (!IsAvailable(entry)) return false;
		File.Delete(PathFor(entry.Id));
		return true;
	}

	// Only the writer may retire its own receipt after a confirmed commit/rollback.
	public bool Complete(InterruptedSave entry)
	{
		if (entry.ProcessId != Environment.ProcessId || Read(entry.Id) != entry) return false;
		File.Delete(PathFor(entry.Id));
		return true;
	}

	private InterruptedSave? Read(Guid id)
	{
		try
		{
			string path = PathFor(id);
			if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return null;
			using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
			if (file.Length is <= 0 or > MaxBytes) return null;
			byte[] bytes = new byte[(int)file.Length];
			file.ReadExactly(bytes);
			byte[] data = CurrentUserReportProtection.Unprotect(bytes);
			try
			{
				if (!data.AsSpan().StartsWith(Prefix)) return null;
				var entry = JsonSerializer.Deserialize<InterruptedSave>(data.AsSpan(Prefix.Length));
				return entry != null && Valid(entry, id) ? entry : null;
			}
			finally { CryptographicOperations.ZeroMemory(data); }
		}
		catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
			or Win32Exception or JsonException or NotSupportedException or CryptographicException) { return null; }
	}

	private static bool Valid(InterruptedSave e, Guid id) =>
		e.Id == id && id != Guid.Empty && e.ProcessId > 0 && e.ProcessStart > 0 &&
		e.Target != null && Path.IsPathFullyQualified(e.Target) &&
		string.Equals(Path.GetFullPath(e.Target), e.Target, StringComparison.Ordinal) &&
		Path.GetFileName(e.Target).Length > 0 && e.Target.AsSpan(Path.GetPathRoot(e.Target)!.Length).IndexOf(':') < 0 &&
		VersionValid(e.Original) && VersionValid(e.Candidate) && e.Original.Identity != e.Candidate.Identity;

	private static bool VersionValid(SaveFileVersion? file) =>
		file is { Length: > 0, Sha256.Length: 64, Identity.Length: 25 } &&
		file.Sha256.All(Uri.IsHexDigit) && file.Identity[8] == ':' && file.Identity.Replace(":", "").All(Uri.IsHexDigit);
}
