using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace PdfViewer.Annotations;

public enum AnnotationStorageMode
{
	PackEditedAssets,
	RepackAllAssets,
	LegacyEditableCopy
}

internal static class AnnotationAssetStorage
{
	internal const string PackedMetadata = "PV_SpecV2";
	internal const int RasterSlot = 1;
	internal const int VectorSlot = 2;
	private const int MaxRasterBytes = 64 * 1024 * 1024;
	private const int MaxVectorBytes = 48 * 1024 * 1024;

	internal sealed record Metadata(AnnotSpec Spec, string? RasterHash, string? VectorHash,
		double? FormWidth = null, double? FormHeight = null);
	private static readonly ConditionalWeakTable<PdfDocument, ReadCache> Caches = new();
	internal static ReadCache For(PdfDocument document) => Caches.GetValue(document, _ => new ReadCache());

	internal static bool HasAssets(AnnotSpec spec) => spec.Type is "stamp" or "snapshot" &&
		(spec.RasterBgra != null || spec.VectorPdf != null);

	internal static Metadata? ReadMetadata(nint annot)
	{
		string json = AnnotPdfReader.StringValue(annot, PackedMetadata);
		return json.Length == 0 ? null : JsonSerializer.Deserialize<Metadata>(json, AnnotPdfReader.JsonOptions);
	}

	internal static void WriteMetadata(nint annot, Metadata value)
	{
		if (PdfiumNative.FPDFAnnot_SetStringValue(annot, PackedMetadata,
			JsonSerializer.Serialize(value, AnnotationSaveState.MetadataOptions)) == 0)
			throw new IOException("Unable to write packed annotation metadata.");
	}

	internal static AnnotSpec? Read(nint annot, ReadCache reader)
	{
		var metadata = ReadMetadata(annot);
		if (metadata?.Spec is not { } spec || spec.Type is not ("stamp" or "snapshot") ||
			(metadata.RasterHash == null && metadata.VectorHash == null))
			return null;
		if (metadata.RasterHash != null)
		{
			long bytes = (long)spec.RasterW * spec.RasterH;
			if (spec.RasterW <= 0 || spec.RasterH <= 0 || bytes > MaxRasterBytes / 4)
				return null;
			spec.RasterBgra = reader.ReadAsset(annot, RasterSlot, metadata.RasterHash, (int)(bytes * 4), out _);
		}
		else
			spec.RasterBgra = null;
		spec.VectorPdf = metadata.VectorHash == null ? null :
			reader.ReadAsset(annot, VectorSlot, metadata.VectorHash, null, out _);
		return spec;
	}

	internal sealed class ReadCache
	{
		private readonly Dictionary<(int Slot, uint Number, string Hash), WeakReference<byte[]>> _assets = new();

		internal byte[] ReadAsset(nint annot, int slot, string hash, int? expectedLength, out uint number)
		{
			if (hash.Length != 64 || PdfiumNative.FPDFAnnot_GetPackedAssetInfo(annot, slot, out number,
				out uint decoded, out uint encoded) == 0 || decoded == 0 ||
				decoded > (slot == RasterSlot ? MaxRasterBytes : MaxVectorBytes) ||
				(expectedLength is int length && decoded != length) || encoded == 0 ||
				encoded > MaxRasterBytes + 128 * 1024)
				throw new InvalidDataException("Invalid packed annotation resource.");

			var key = (slot, number, hash);
			if (_assets.TryGetValue(key, out var weak) && weak.TryGetTarget(out var data))
				return data;
			byte[] compressed = GC.AllocateUninitializedArray<byte>((int)encoded);
			if (PdfiumNative.FPDFAnnot_ReadPackedAsset(annot, slot, compressed, encoded) == 0)
				throw new InvalidDataException("Unable to read packed annotation resource.");
			data = GC.AllocateUninitializedArray<byte>((int)decoded);
			using var input = new MemoryStream(compressed, writable: false);
			using var zlib = new ZLibStream(input, CompressionMode.Decompress);
			zlib.ReadExactly(data);
			if (zlib.ReadByte() != -1 ||
				Convert.ToHexString(SHA256.HashData(data)) != hash)
				throw new InvalidDataException("Packed annotation resource does not match its declared content.");
			_assets[key] = new(data);
			return data;
		}
	}

	internal sealed class WriteSession
	{
		internal readonly record struct FormKey(int Slot, string Digest, int Width, int Height, bool TransparencyGroup);
		internal readonly record struct Form(uint Number, double Width, double Height);

		private readonly PdfDocument _document;
		private readonly HashSet<(int Slot, string Hash)> _needed = new();
		private readonly Dictionary<(int Slot, string Hash), uint> _streams = new();
		private readonly Dictionary<FormKey, Form> _forms = new();
		private readonly Dictionary<byte[], string> _hashes = new(ReferenceEqualityComparer.Instance);
		private bool _indexed;

		internal WriteSession(PdfDocument document, IEnumerable<AnnotSpec> pending)
		{
			_document = document;
			foreach (var spec in pending)
			{
				if (!HasAssets(spec))
					continue;
				if (spec.RasterBgra is { } raster)
					_needed.Add((RasterSlot, Digest(raster)));
				if (spec.VectorPdf is { } vector)
					_needed.Add((VectorSlot, Digest(vector)));
			}
		}

		internal bool TryGetForm(FormKey key, out Form form) => _forms.TryGetValue(key, out form);
		internal void RememberForm(FormKey key, Form form) => _forms.Add(key, form);

		internal Metadata? Write(nint annot, AnnotSpec spec)
		{
			if (!HasAssets(spec))
				return null;
			string? raster = spec.RasterBgra == null ? null : Attach(annot, RasterSlot, spec.RasterBgra);
			string? vector = spec.VectorPdf == null ? null : Attach(annot, VectorSlot, spec.VectorPdf);
			return new Metadata(spec, raster, vector);
		}

		internal void Complete(nint annot, Metadata metadata)
		{
			FormKey? key = ResourceKey(metadata);
			if (key is { } appearance && _forms.TryGetValue(appearance, out var form) &&
				PdfiumNative.FPDFAnnot_SetAssociatedPackedForm(annot, form.Number) != 0)
				metadata = metadata with { FormWidth = form.Width, FormHeight = form.Height };
			WriteMetadata(annot, metadata);
		}

		private static FormKey? ResourceKey(Metadata meta)
		{
			bool grouped = meta.Spec.FillOpacity < 1;
			if (meta.VectorHash is { } vector)
				return new(VectorSlot, vector, 0, 0, grouped);
			if (meta.RasterHash is { } raster)
				return new(RasterSlot, raster, meta.Spec.RasterW, meta.Spec.RasterH, grouped);
			return null;
		}

		private void RememberAppearance(nint annot, Metadata metadata, ReadCache reader)
		{
			if (metadata.FormWidth is not double width || metadata.FormHeight is not double height ||
				!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0 ||
				ResourceKey(metadata) is not { } key || !_needed.Contains((key.Slot, key.Digest)) || _forms.ContainsKey(key))
				return;
			uint number = PdfiumNative.FPDFAnnot_GetAssociatedPackedForm(annot);
			if (number != 0)
			{
				_ = reader.ReadAsset(annot, key.Slot, key.Digest, null, out _);
				_forms.TryAdd(key, new(number, width, height));
			}
		}

		private string Attach(nint annot, int slot, byte[] data)
		{
			int limit = slot == RasterSlot ? MaxRasterBytes : MaxVectorBytes;
			if (data.Length == 0 || data.Length > limit)
				throw new IOException("Annotation media exceeds the supported size.");
			string hash = Digest(data);
			IndexExistingResources();
			byte[]? compressed = null;
			if (!_streams.TryGetValue((slot, hash), out var number))
			{
				using var output = new MemoryStream();
				using (var zlib = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
					zlib.Write(data);
				compressed = output.ToArray();
			}
			uint written = PdfiumNative.FPDFAnnot_WritePackedAsset(annot, slot, number, compressed,
				(uint)(compressed?.Length ?? 0), (uint)data.Length);
			if (written == 0)
				throw new IOException("Unable to write an annotation resource to the PDF.");
			_streams[(slot, hash)] = written;
			return hash;
		}

		private string Digest(byte[] data)
		{
			if (!_hashes.TryGetValue(data, out var hash))
			{
				hash = Convert.ToHexString(SHA256.HashData(data));
				_hashes.Add(data, hash);
			}
			return hash;
		}

		private void IndexExistingResources()
		{
			if (_indexed)
				return;
			_indexed = true;
			var reader = For(_document);
			for (int index = 0; index < _document.PageCount; index++)
			{
				nint page = PdfiumNative.FPDF_LoadPageMetadata(_document.DocPtr, index);
				if (page == IntPtr.Zero)
					continue;
				try
				{
					int count = PdfiumNative.FPDFPage_GetAnnotCount(page);
					for (int i = 0; i < count; i++)
					{
						nint handle = PdfiumNative.FPDFPage_GetAnnot(page, i);
						if (handle == IntPtr.Zero)
							continue;
						try
						{
							if (PdfiumNative.FPDFAnnot_HasKey(handle, PackedMetadata) == 0)
								continue;
							if (ReadMetadata(handle) is not { Spec: not null } meta)
								continue;
							Remember(handle, RasterSlot, meta.RasterHash);
							Remember(handle, VectorSlot, meta.VectorHash);
							RememberAppearance(handle, meta, reader);
						}
						catch (Exception error) when (error is JsonException or InvalidDataException or IOException)
						{
							// An invalid private resource is never a candidate for reuse.
						}
						finally { PdfiumNative.FPDFPage_CloseAnnot(handle); }
					}
				}
				finally { PdfiumNative.FPDF_ClosePage(page); }
			}

			void Remember(nint handle, int slot, string? hash)
			{
				if (hash == null || !_needed.Contains((slot, hash)) || _streams.ContainsKey((slot, hash)))
					return;
				_ = reader.ReadAsset(handle, slot, hash, null, out uint number);
				_streams.Add((slot, hash), number);
			}
		}
	}
}
