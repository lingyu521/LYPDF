// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace PdfViewer;

// Own immutable input only. Never keep a native document in undo history.
public sealed class PdfEditSnapshot : IDisposable
{
	private PdfInput? _source;
	internal bool Normalized { get; }
	internal PdfEditSnapshot(PdfInput source, bool normalized = false) =>
		(_source, Normalized) = (source, normalized);
	public bool IsMapped => _source?.Mapped == true;
	public int Length => _source?.Bytes.Length ?? 0;
	internal PdfInput Retain() => Volatile.Read(ref _source)?.TryRetain()
		?? throw new ObjectDisposedException(nameof(PdfEditSnapshot));
	public PdfDocument Open(string path) => PdfDocument.OpenHistory(Retain(), path, Normalized);
	public static PdfEditSnapshot FromBytes(byte[] bytes) => new(bytes.Length < PdfInput.MapThreshold
		? new PdfInput((byte[])bytes.Clone())
		: PdfInput.Edited(stream => stream.Write(bytes), null, 0, expected: (ulong)bytes.Length));
	~PdfEditSnapshot() => Release();
	private void Release() => Interlocked.Exchange(ref _source, null)?.Dispose();
	public void Dispose()
	{
		Release();
		GC.SuppressFinalize(this);
	}
}

public sealed partial class PdfDocument
{
	private bool _historySource, _normalizedHistory;
	internal static PdfDocument OpenOwnedSnapshot(byte[] bytes, string path) =>
		new(bytes, path, IntPtr.Zero, takeOwnership: true);
	internal static PdfDocument OpenHistory(PdfInput input, string path, bool normalized) =>
		new(input, path, IntPtr.Zero) { _historySource = true, _normalizedHistory = normalized };

	public bool CanShareHistoryInput => _historySource && !IsDisposed && AllowsEditRecovery &&
		ContentVersion == 0 && !_sourcePageOrderChanged;
	public bool CanSharePageBaseline => CanReuseOriginalForReading || CanShareHistoryInput;

	// The array is private until verification ends. Opening a public byte[] would
	// defensively clone it while the recovery writer already owns a full copy.
	public byte[] SerializeRecoverySnapshot(int expectedPages)
	{
		var bytes = SerializeSnapshot("Unable to serialize recovery PDF.");
		using var verified = OpenOwnedSnapshot(bytes, "");
		if (!verified.AllowsEditRecovery || verified.PageCount != expectedPages)
			throw new InvalidDataException("Recovery document mismatch.");
		return bytes;
	}

	// A view owns its mapping independently of the document and the temporary snapshot.
	public Stream OpenOriginalRecoveryStream()
	{
		using var input = LeaseInput();
		return input.Mapped ? input.OpenSnapshotStream() : input.Bytes.Open(0, input.Bytes.Length);
	}

	public Stream OpenVerifiedRecoveryStream(int expectedPages)
	{
		if (!UsesMappedInput)
			return new MemoryStream(SerializeRecoverySnapshot(expectedPages), writable: false);
		using var frame = SavePageSnapshot("Unable to serialize recovery PDF.");
		using var verified = frame.Open("");
		if (!verified.AllowsEditRecovery || verified.PageCount != expectedPages)
			throw new InvalidDataException("Recovery document mismatch.");
		return verified.UsesMappedInput ? verified.OpenMappedHistoryStream() : verified.OpenOriginalRecoveryStream();
	}

	public Stream OpenMappedHistoryStream()
	{
		if (!CanShareHistoryInput || !UsesMappedInput) throw new InvalidOperationException();
		using var input = LeaseInput();
		return input.OpenSnapshotStream();
	}

	public PdfEditSnapshot CapturePageBaseline(string failure)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		PdfSignatureProtection.RequireUnsignedForRewrite(_doc);
		if (CanSharePageBaseline)
			return new PdfEditSnapshot(LeaseInput(), _normalizedHistory);
		return SavePageSnapshot(failure);
	}

	public PdfEditSnapshot SavePageSnapshot(string failure, List<PageLabelRule>? labels = null, int pages = 0) =>
		SaveCheckedSnapshot(failure, labels, pages, null);

	internal PdfEditSnapshot SaveCheckedSnapshot(string failure, List<PageLabelRule>? labels, int pages,
		Func<PdfBytes, byte[]?>? inspect, bool preparingMove = false)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (OriginalByteLength >= PdfInput.MapThreshold || UsesMappedInput && PdfInput.CanSpillEdit(OriginalByteLength))
			return new PdfEditSnapshot(PdfInput.Edited(stream =>
			{
				if (!PdfiumSave.SaveTo(_doc, stream).ok) throw new IOException(failure);
			}, labels, pages, inspect, (ulong)OriginalByteLength), labels == null && !preparingMove);
		using var output = new PdfSnapshotStream { AllowSpill = true };
		if (!PdfiumSave.SaveTo(_doc, output).ok) throw new IOException(failure);
		return new PdfEditSnapshot(output.FinishEdit(labels, pages, failure, inspect), labels == null && !preparingMove);
	}
}
