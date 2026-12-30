// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;

namespace PdfViewer;

// Borrowed only for the duration of a parser call, under an owning PdfInput lease.
internal readonly unsafe struct PdfBytes
{
	private readonly byte[]? _array;
	private readonly nint _address;
	public int Length { get; }

	private PdfBytes(byte[] array) => (_array, Length) = (array, array.Length);
	internal PdfBytes(nint address, int length) => (_address, Length) = (address, length);
	public static implicit operator PdfBytes(byte[] array) => new(array);
	internal ReadOnlySpan<byte> Span => _array != null ? _array : new ReadOnlySpan<byte>((void*)_address, Length);
	internal byte this[int index] => Span[index];
	internal ReadOnlyMemory<byte> AsMemory(int offset, int length) => _array != null
		? _array.AsMemory(offset, length) : Span.Slice(offset, length).ToArray();

	internal void WriteTo(Stream destination)
	{
		var rest = Span;
		while (!rest.IsEmpty)
		{
			int count = Math.Min(rest.Length, 256 * 1024);
			destination.Write(rest[..count]);
			rest = rest[count..];
		}
	}

	internal Stream Open(int offset, int length)
	{
		_ = Span.Slice(offset, length);
		return _array != null ? new MemoryStream(_array, offset, length, false)
			: new UnmanagedMemoryStream((byte*)_address + offset, length);
	}
}

// One reference per native document, plus temporary leases for background readers.
// The original path is never mapped. Replacing or truncating it cannot affect PDFium.
internal sealed class PdfInput : IDisposable
{
	internal const int MapThreshold = 64 * 1024 * 1024;
	private int _references = 1;
	private readonly MemoryMappedViewAccessor? _view;
	private readonly FileStream? _file;
	private GCHandle _pin;
	internal PdfBytes Bytes { get; }
	private nint Address { get; }
	internal string? Digest { get; }
	internal bool Mapped => _view != null;
	internal bool NeedsTree { get; }

	internal PdfInput(byte[] bytes)
	{
		Bytes = bytes;
		NeedsTree = HasMarker(bytes);
		_pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
		Address = _pin.AddrOfPinnedObject();
	}

	private PdfInput(FileStream file, bool? tree, string? digest)
	{
		file.Flush();
		int length = checked((int)file.Length);
		using var mapping = MemoryMappedFile.CreateFromFile(file, null, 0, MemoryMappedFileAccess.Read,
			HandleInheritability.None, leaveOpen: true);
		_view = mapping.CreateViewAccessor(0, length, MemoryMappedFileAccess.Read);
		_file = file;
		Address = _view.SafeMemoryMappedViewHandle.DangerousGetHandle();
		Bytes = new PdfBytes(Address, length);
		NeedsTree = tree ?? HasMarker(Bytes.Span);
		Digest = digest;
	}

	private static bool HasMarker(ReadOnlySpan<byte> data) =>
		data.IndexOf("/UserUnit"u8) >= 0 || data.IndexOf("/ObjStm"u8) >= 0;

	internal static FileStream Temporary() => new(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()),
		FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);

	internal static PdfInput FromFile(string path)
	{
		using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
		return FromReaderStream(input);
	}

	// Borrowed for the duration of the copy only. Neither mapped nor small
	// snapshots reference the caller's file after this method returns.
	internal static PdfInput FromReaderStream(FileStream input)
	{
		if (!input.CanRead || input.CanWrite || !input.CanSeek || input.Position != 0)
			throw new ArgumentException("Expected a read-only file at offset zero.", nameof(input));
		long length = input.Length;
		if (length > Array.MaxLength) throw new IOException("PDF exceeds the supported source size.");
		if (length >= MapThreshold) return CopyMapped(input, length);
		if (length >= 4L << 20 && OperatingSystem.IsWindows())
		{
			var memory = GC.GetGCMemoryInfo();
			bool pressure = memory.HighMemoryLoadThresholdBytes > 0 &&
				memory.MemoryLoadBytes >= memory.HighMemoryLoadThresholdBytes * 0.85;
			// Hints affect storage only. PDFium remains authoritative for page count,
			// permissions and structure, including compressed page trees.
			Span<byte> sample = stackalloc byte[16384];
			input.ReadExactly(sample);
			bool map = PreferMapping(length, sample, pressure);
			if (!map && length >= 8L << 20)
			{
				input.Seek(-sample.Length, SeekOrigin.End);
				input.ReadExactly(sample);
				map = PreferMapping(length, sample, pressure);
			}
			input.Position = 0;
			if (map)
			{
				try
				{
					CheckEditSpace(Path.GetTempPath(), (ulong)length);
					return CopyMapped(input, length);
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
				{
					// Only the optional (<64 MiB) path can fall back to the old bounded read.
					if (input.Length != length) throw;
					input.Position = 0;
				}
			}
		}
		byte[] bytes = GC.AllocateUninitializedArray<byte>((int)length);
		input.ReadExactly(bytes);
		return new PdfInput(bytes);
	}

	internal static bool PreferMapping(long length, ReadOnlySpan<byte> sample, bool pressure)
	{
		if (length < 4L << 20) return false;
		if (pressure || length >= MapThreshold) return true;
		if (length < 8L << 20 || sample.IndexOf("/Pages"u8) < 0) return false;
		int start;
		while ((start = sample.IndexOf("/Count"u8)) >= 0)
		{
			sample = sample[(start + 6)..];
			int i = 0;
			while (i < sample.Length && sample[i] is 0 or 9 or 10 or 12 or 13 or 32) i++;
			if (i != 0 && System.Buffers.Text.Utf8Parser.TryParse(sample[i..], out int count, out _) && count >= 48)
				return true;
		}
		return false;
	}

	private static PdfInput CopyMapped(FileStream input, long length)
	{
		// Keep one outstanding write to the private file. The in-flight
		// buffer stays immutable while the next block is read and hashed.
		bool pipeline = length >= MapThreshold && OperatingSystem.IsWindows();
		var temp = pipeline
			? new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()),
				FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1,
				FileOptions.DeleteOnClose | FileOptions.Asynchronous)
			: Temporary();
		try
		{
			using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
			const int overlap = 8;
			int blockSize = pipeline ? 1024 * 1024 : 256 * 1024;
			byte[] buffer = new byte[blockSize + overlap];
			byte[] next = pipeline ? new byte[buffer.Length] : buffer;
			bool tree = false;
			int carry = 0;
			System.Threading.Tasks.Task? pending = null;
			for (long remaining = length; remaining > 0;)
			{
				int count = (int)Math.Min(remaining, blockSize);
				var part = buffer.AsSpan(carry, count);
				try
				{
					input.ReadExactly(part);
					hash.AppendData(part);
					if (!tree) tree = HasMarker(buffer.AsSpan(0, carry + count));
				}
				finally
				{
					pending?.GetAwaiter().GetResult();
				}
				int start = carry;
				if (!pipeline) temp.Write(part);
				if (!tree && remaining > count)
				{
					part[^overlap..].CopyTo(next);
					carry = overlap;
				}
				if (pipeline)
					pending = temp.WriteAsync(buffer.AsMemory(start, count)).AsTask();
				(buffer, next) = (next, buffer);
				remaining -= count;
			}
			pending?.GetAwaiter().GetResult();
			if (input.Length != length || temp.Length != length) throw new IOException("PDF changed during read.");
			return new PdfInput(temp, tree, Convert.ToHexString(hash.GetHashAndReset()));
		}
		catch { temp.Dispose(); throw; }
	}

	// Geometry fallback for unprotected readers whose page tree needs normalization.
	internal static PdfInput GeometrySnapshot(nint document)
	{
		var temp = Temporary();
		try
		{
			if (!PdfiumSave.SaveTo(document, temp).ok)
				throw new IOException("CAD page inspection could not create a read-only snapshot.");
			return new PdfInput(temp, false, null);
		}
		catch { temp.Dispose(); throw; }
	}

	// Leave working space for recovery and other writers. Never evict existing
	// undo entries to admit a new operation. The OS still arbitrates racing writes.
	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
	private static extern bool GetDiskFreeSpaceExW(string directory, out ulong available, nint total, nint free);

	internal static bool HasEditSpace(ulong available, ulong incoming) =>
		available >= incoming && available - incoming >= (256UL << 20);

	private static void CheckEditSpace(string directory, ulong incoming)
	{
		if (!OperatingSystem.IsWindows()) return;
		if (!GetDiskFreeSpaceExW(Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar, out ulong available, 0, 0))
			throw new IOException("Cannot verify temporary storage.", new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
		if (!HasEditSpace(available, incoming))
			throw new IOException("Insufficient temporary storage for the edit snapshot.", unchecked((int)0x80070070));
	}

	internal static bool CanSpillEdit(long bytes)
	{
		try { CheckEditSpace(Path.GetTempPath(), (ulong)bytes); return true; }
		catch (IOException) { return false; }
	}

	internal static FileStream TemporaryEdit(ulong expected = 0)
	{
		CheckEditSpace(Path.GetTempPath(), expected);
		// PDFium writes directly to the private file. A second managed buffer
		// regresses large-image page edits and repeated serialization.
		return Temporary();
	}

	internal static PdfInput Edited(Action<Stream> write, System.Collections.Generic.List<PageLabelRule>? labels, int pages, Func<PdfBytes, byte[]?>? inspect = null, ulong expected = 0)
	{
		var temp = TemporaryEdit(expected);
		try
		{
			write(temp);
			return FinishEdit(temp, labels, pages, inspect);
		}
		catch { temp.Dispose(); throw; }
	}

	// Ownership passes to the immutable input only on successful return.
	internal static PdfInput FinishEdit(FileStream temp, System.Collections.Generic.List<PageLabelRule>? labels, int pages, Func<PdfBytes, byte[]?>? inspect = null)
	{
		temp.Flush();
		if (temp.Length <= 0 || temp.Length > Array.MaxLength) throw new IOException("Invalid snapshot size.");
		CheckEditSpace(Path.GetDirectoryName(temp.Name)!, 0);
		if (labels != null || inspect != null)
		{
			byte[]? suffix = null;
			using (var map = MemoryMappedFile.CreateFromFile(temp, null, 0, MemoryMappedFileAccess.Read,
				HandleInheritability.None, true))
			using (var view = map.CreateViewAccessor(0, temp.Length, MemoryMappedFileAccess.Read))
			{
				var bytes = new PdfBytes(view.SafeMemoryMappedViewHandle.DangerousGetHandle(), (int)temp.Length);
				// Only this never-published file may be extended. The inspector owns
				// no pointer after return. Close the read view before changing length.
				suffix = inspect?.Invoke(bytes);
				if (suffix != null && labels != null) throw new InvalidOperationException();
				if (labels != null) suffix = PdfPageLabels.LabelSuffix(bytes.Span, labels, pages)
					?? throw new IOException("PDF page labels could not be written.");
			}
			if (suffix != null)
			{
				if (suffix.Length > Array.MaxLength - temp.Length) throw new IOException("Invalid snapshot size.");
				CheckEditSpace(Path.GetDirectoryName(temp.Name)!, (ulong)suffix.Length);
				temp.Position = temp.Length;
				temp.Write(suffix);
			}
		}
		return new PdfInput(temp, null, null);
	}

	// A separate read-only view survives both the native document and its input lease.
	internal Stream OpenSnapshotStream()
	{
		if (_file == null) throw new InvalidOperationException("A private mapped input is required.");
		using var map = MemoryMappedFile.CreateFromFile(_file, null, 0, MemoryMappedFileAccess.Read,
			HandleInheritability.None, leaveOpen: true);
		return map.CreateViewStream(0, Bytes.Length, MemoryMappedFileAccess.Read);
	}

	internal nint OpenDocument(nint password, out bool nativeStreams)
	{
		nativeStreams = false;
		if (_file != null)
		{
			// Only the private snapshot is passed here. Native streams retain their
			// own read-only view if an imported object outlives this document.
			try
			{
				nint doc = PdfiumNative.FPDF_LYLoadMappedDocument(_file.SafeFileHandle, Bytes.Length, password);
				if (doc != 0)
				{
					nativeStreams = true;
					return doc;
				}
			}
			catch (EntryPointNotFoundException) { }
		}
		return PdfiumNative.FPDF_LoadMemDocument(Address, (uint)Bytes.Length, password);
	}

	internal PdfInput? TryRetain()
	{
		int n;
		do
		{
			n = Volatile.Read(ref _references);
			if (n == 0) return null;
		} while (Interlocked.CompareExchange(ref _references, checked(n + 1), n) != n);
		return this;
	}

	public void Dispose()
	{
		if (Interlocked.Decrement(ref _references) != 0) return;
		if (_pin.IsAllocated) _pin.Free();
		try { _view?.Dispose(); }
		finally { _file?.Dispose(); }
	}
}
