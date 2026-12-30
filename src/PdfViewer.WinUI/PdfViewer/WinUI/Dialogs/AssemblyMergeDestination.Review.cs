// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace PdfViewer.WinUI.Dialogs;

internal static partial class AssemblyMergeDestination
{
	internal sealed class SaveIntent(SaveTransactionJournal journal, Guid? checkpoint, ProtectedPdfStore? vault = null)
	{
		internal InterruptedSave? Entry { get; private set; }
		internal Action<RenameStep>? AcknowledgementProbe { get; init; }

		internal void Begin(Guid id, string path, SaveFileVersion original, SaveFileVersion candidate)
		{
			try { Entry = journal.Begin(id, path, original, candidate, checkpoint); }
			catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception
				or JsonException or CryptographicException or InvalidDataException)
			{
				throw new JournalWriteException(error);
			}
		}

		private bool _pending;
		internal bool HistoryWarning { get; private set; }

		internal void Backup(Stream verified, ProtectedPdfStore.HistoryTiming? timing = null)
		{
			if (vault == null || Entry == null) return;
			try { _pending = vault.PrepareHistory(Entry.Id, Entry.Target, verified, Entry.Original.Sha256, timing); }
			catch (Exception ex) { throw new HistoryWriteException(ex); }
		}

		internal void Published()
		{
			if (!_pending || Entry == null) return;
			// Never treat retention failure as a failed PDF write.
			try { vault!.CommitHistory(Entry.Id, Entry.Target, Entry.Original.Sha256); _pending = false; }
			catch (Exception) { HistoryWarning = true; Logger.Warn("Saved PDF. History finalization deferred."); }
		}

		internal void Retire()
		{
			if (Entry == null || HistoryWarning) return;
			try
			{
				if (_pending) vault!.AbortHistory(Entry.Id);
				if (journal.Complete(Entry)) Entry = null;
			}
			catch (Exception error) when (error is IOException or UnauthorizedAccessException)
			{
				// A committed PDF must never be retried because a local receipt is busy.
				Logger.Warn("Save receipt cleanup deferred.");
			}
		}
	}

	internal sealed class HistoryWriteException(Exception inner) : IOException("History unavailable.", inner);

	internal sealed class JournalWriteException(Exception inner) : IOException("Save journal unavailable.", inner);

	internal enum Evidence { Missing, Original, Candidate, Changed, Unreadable }
	internal enum Outcome { Published, NotPublished, Unconfirmed, Conflict }
	internal sealed record SaveReview(InterruptedSave Entry, Evidence Target, Evidence Staging, Evidence Backup)
	{
		internal Outcome Result =>
			Target == Evidence.Changed || Staging is Evidence.Changed or Evidence.Original ||
			Backup is Evidence.Changed or Evidence.Candidate ? Outcome.Conflict :
			Target == Evidence.Candidate ? Outcome.Published :
			Target == Evidence.Original || (Target == Evidence.Missing && Backup == Evidence.Original)
				? Outcome.NotPublished : Outcome.Unconfirmed;

		internal IEnumerable<(string Path, Evidence Version)> Versions()
		{
			if (Target == Evidence.Candidate) yield return (Entry.Target, Target);
			if (Staging == Evidence.Candidate) yield return (Entry.Staging, Staging);
			if (Backup == Evidence.Original) yield return (Entry.Backup, Backup);
			if (Target == Evidence.Original) yield return (Entry.Target, Target);
		}
	}

	// No filename, timestamp, or marker alone is evidence of a successful save.
	// Do not demand delete access, and keep a read lease through the entire copy.
	private static FileStream? OpenEvidence(string path, out string identity)
	{
		identity = "";
		var handle = CreateFile(path, 0x80000000u, 1, IntPtr.Zero, 3, 0x08200000u, IntPtr.Zero);
		if (handle.IsInvalid)
		{
			int code = Marshal.GetLastWin32Error();
			handle.Dispose();
			if (code == 2) return null;
			throw new IOException("Cannot inspect save file.", new Win32Exception(code));
		}
		try
		{
			if (!GetFileInformationByHandle(handle, out var file))
				throw new IOException("Cannot read file identity.", new Win32Exception(Marshal.GetLastWin32Error()));
			if (file.NumberOfLinks != 1 || (file.Attributes & 0x410) != 0)
				throw new InvalidDataException("Not an ordinary file.");
			identity = $"{file.VolumeSerialNumber:x8}:{file.FileIndexHigh:x8}{file.FileIndexLow:x8}";
			return new FileStream(handle, FileAccess.Read, 65536);
		}
		catch { handle.Dispose(); throw; }
	}

	private static bool Matches(FileStream stream, string identity, SaveFileVersion expected) =>
		identity == expected.Identity && stream.Length == expected.Length &&
		string.Equals(Convert.ToHexString(SHA256.HashData(stream)), expected.Sha256, StringComparison.OrdinalIgnoreCase);

	private static Evidence Check(InterruptedSave entry, string path)
	{
		try
		{
			using var stream = OpenEvidence(path, out var identity);
			if (stream == null) return Evidence.Missing;
			if (Matches(stream, identity, entry.Candidate)) return Evidence.Candidate;
			if (Matches(stream, identity, entry.Original)) return Evidence.Original;
			return Evidence.Changed;
		}
		catch (InvalidDataException) { return Evidence.Changed; }
		catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return Evidence.Unreadable; }
	}

	internal static SaveReview Review(SaveTransactionJournal journal, InterruptedSave entry)
	{
		if (!journal.IsAvailable(entry)) throw new IOException("The save record is no longer available.");
		return new(entry, Check(entry, entry.Target), Check(entry, entry.Staging), Check(entry, entry.Backup));
	}

	internal static void CopyVerified(SaveTransactionJournal journal, SaveReview review,
		(string Path, Evidence Version) selected, string destination)
	{
		var entry = review.Entry;
		if (!Path.IsPathFullyQualified(destination) || !Path.GetExtension(destination).Equals(".pdf", StringComparison.OrdinalIgnoreCase)
			|| Path.GetFileName(destination).Equals(Path.GetFileName(entry.Target), StringComparison.OrdinalIgnoreCase)
			|| Path.GetFileName(destination).Equals(Path.GetFileName(entry.Backup), StringComparison.OrdinalIgnoreCase)
			|| destination.AsSpan(Path.GetPathRoot(destination)!.Length).Contains(':'))
			throw new IOException("Choose a new PDF name.");
		if (!System.Linq.Enumerable.Contains(review.Versions(), selected) || Review(journal, entry) != review)
			throw new IOException("The save evidence changed.");
		using var input = OpenEvidence(selected.Path, out var identity);
		var expected = selected.Version == Evidence.Candidate ? entry.Candidate : entry.Original;
		if (input == null || identity != expected.Identity || input.Length != expected.Length)
			throw new IOException("The selected version changed.");
		// Verify the actual bytes read during the copy. A truncated remote read
		// must not produce a seemingly successful PDF even after a good preview.
		AtomicFile.WriteNew(destination, output =>
		{
			using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
			byte[] buffer = new byte[65536];
			int count;
			while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
			{
				digest.AppendData(buffer, 0, count);
				output.Write(buffer, 0, count);
			}
			if (output.Position != expected.Length ||
				!string.Equals(Convert.ToHexString(digest.GetHashAndReset()), expected.Sha256, StringComparison.OrdinalIgnoreCase))
				throw new IOException("The selected version could not be verified.");
		});
	}
}
