// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;

namespace PdfViewer;

/// <summary>Append-only PDFium output. Consolidate once when pinning the completed document.</summary>
internal sealed class PdfSnapshotStream : Stream
{
	// Small, private chunks avoid repeated growth of a whole-document buffer.
	// No document bytes are returned to a shared array pool.
	private const int ChunkSize = 64 * 1024;
	private readonly List<byte[]> _chunks = [];
	private int _length;
	private int _used;
	private bool _closed;
	private FileStream? _spill;
	internal bool AllowSpill { get; init; }

	public override bool CanRead => false;
	public override bool CanSeek => false;
	public override bool CanWrite => !_closed;
	public override long Length => _length;
	public override long Position { get => _length; set => throw new NotSupportedException(); }
	public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
	public override void SetLength(long value) => throw new NotSupportedException();
	public override void Flush() => ObjectDisposedException.ThrowIf(_closed, this);
	public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

	public override void Write(ReadOnlySpan<byte> bytes)
	{
		ObjectDisposedException.ThrowIf(_closed, this);
		if (bytes.Length > Array.MaxLength - _length)
			throw new IOException("PDF snapshot exceeds the maximum in-memory document size.");
		if (AllowSpill && _length + bytes.Length >= PdfInput.MapThreshold)
		{
			if (_spill == null)
			{
				_spill = PdfInput.TemporaryEdit((ulong)_length + (ulong)bytes.Length);
				int remaining = _length;
				foreach (var chunk in _chunks)
				{
					int count = Math.Min(chunk.Length, remaining);
					_spill.Write(chunk.AsSpan(0, count));
					remaining -= count;
				}
				_chunks.Clear();
			}
			_spill.Write(bytes);
			_length += bytes.Length;
			return;
		}
		while (!bytes.IsEmpty)
		{
			if (_chunks.Count == 0 || _used == _chunks[^1].Length)
			{
				// Typical one-page snapshots can fit in the first small block.
				int chunkSize = _chunks.Count == 0 && bytes.Length <= 4096 ? 4096 : ChunkSize;
				_chunks.Add(GC.AllocateUninitializedArray<byte>(chunkSize));
				_used = 0;
			}
			int count = Math.Min(_chunks[^1].Length - _used, bytes.Length);
			bytes[..count].CopyTo(_chunks[^1].AsSpan(_used));
			_used += count;
			_length += count;
			bytes = bytes[count..];
		}
	}

	internal PdfInput FinishEdit(List<PageLabelRule>? labels, int pages, string failure, Func<PdfBytes, byte[]?>? inspect = null)
	{
		if (_spill == null)
		{
			byte[] data = Finish();
			if (inspect?.Invoke(data) is { } suffix)
			{
				if (labels != null) throw new InvalidOperationException();
				int offset = data.Length;
				Array.Resize(ref data, checked(offset + suffix.Length));
				suffix.CopyTo(data, offset);
			}
			if (labels != null) data = PdfPageLabels.WithPageLabels(data, labels, pages) ?? throw new IOException(failure);
			return data.Length < PdfInput.MapThreshold ? new PdfInput(data)
				: PdfInput.Edited(output => output.Write(data), null, 0);
		}
		var input = PdfInput.FinishEdit(_spill, labels, pages, inspect);
		_spill = null;
		Dispose();
		return input;
	}

	internal byte[] Finish()
	{
		ObjectDisposedException.ThrowIf(_closed, this);
		if (_spill != null) throw new InvalidOperationException();
		byte[] result = GC.AllocateUninitializedArray<byte>(_length);
		int offset = 0;
		foreach (byte[] chunk in _chunks)
		{
			int count = Math.Min(chunk.Length, _length - offset);
			chunk.AsSpan(0, count).CopyTo(result.AsSpan(offset));
			offset += count;
		}
		Dispose();
		return result;
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing)
		{
			_closed = true;
			_spill?.Dispose();
			_chunks.Clear();
		}
		base.Dispose(disposing);
	}
}
