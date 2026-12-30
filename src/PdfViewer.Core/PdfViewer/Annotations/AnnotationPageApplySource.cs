// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace PdfViewer.Annotations;

// A dialog owns one immutable selection. Geometry and identity can change per
// target, but the binary source data never needs to pass through base64.
public sealed class AnnotationPageApplySource
{
	private readonly (byte[]? Raster, byte[]? Vector)[] _media;
	private readonly byte[] _metadata;
	private readonly long _encodedMediaChars;
	internal long FrozenBytes { get; }
	internal long WritableBytesPerPage { get; }
	public int Count => _media.Length;

	internal AnnotationPageApplySource(IReadOnlyList<AnnotSpec> members)
	{
		var items = members.ToList();
		AnnotationClipboard.Validate(new() { Items = items });
		_media = new (byte[]?, byte[]?)[items.Count];
		var frozen = new Dictionary<byte[], byte[]>(ReferenceEqualityComparer.Instance);
		for (int i = 0; i < items.Count; ++i)
		{
			var item = items[i];
			_media[i] = (Freeze(item.RasterBgra), Freeze(item.VectorPdf));
			WritableBytesPerPage += (item.RasterBgra?.LongLength ?? 0) + (item.VectorPdf?.LongLength ?? 0);
			_encodedMediaChars += ",\"RasterBgra\":".Length + EncodedLength(item.RasterBgra)
				+ ",\"VectorPdf\":".Length + EncodedLength(item.VectorPdf);
		}
		_metadata = WriteTemplate(items);
		FrozenBytes = _metadata.LongLength + frozen.Values.Sum(bytes => bytes.LongLength);

		byte[]? Freeze(byte[]? bytes)
		{
			if (bytes == null) return null;
			if (!frozen.TryGetValue(bytes, out var copy)) frozen.Add(bytes, copy = (byte[])bytes.Clone());
			return copy;
		}

		static long EncodedLength(byte[]? bytes) => bytes == null ? 4 : 2 + (bytes.LongLength + 2) / 3 * 4;
	}

	internal int MetadataLength => _metadata.Length;

	internal static List<AnnotSpec> ReadTemplate(byte[] data) =>
		JsonSerializer.Deserialize<List<AnnotSpec>>(data, AnnotationSaveState.MetadataOptions)
		?? throw new InvalidDataException("Missing annotation page template.");

	private byte[] WriteTemplate(List<AnnotSpec> items)
	{
		byte[] data = JsonSerializer.SerializeToUtf8Bytes(items, AnnotationSaveState.MetadataOptions);
		// The clipboard encoder escapes non-ASCII. Check its v1 size without building the text.
		if (data.LongLength + _encodedMediaChars + "{\"Version\":1,\"Items\":}".Length > AnnotationClipboard.MaxJsonChars)
			throw new AnnotationPageApplyLimitException("Memory", 0);
		return data;
	}

	internal byte[] Place(AnnotationPageFrame? from, AnnotationPageFrame? to, DateTime? created, PdfPoint offset = default)
	{
		var items = AnnotationClipboard.AssignCopyIdentifiers(ReadTemplate(_metadata), created);
		if (from != null && to != null && (created.HasValue || from != to || !offset.Equals(default)))
			foreach (var item in items) AnnotationPagePlacement.Apply(item, from, to, offset);
		// Placements can overflow dimensions or move a point outside the supported range.
		// Media has already been validated and is never transformed by placement.
		AnnotationClipboard.Validate(new() { Items = items });
		return WriteTemplate(items);
	}

	internal long MediaBytes(int index) =>
		(_media[index].Raster?.LongLength ?? 0) + (_media[index].Vector?.LongLength ?? 0);

	internal void AttachMedia(List<AnnotSpec> items, int[]? indices = null)
	{
		// AnnotSpec exposes writable arrays. Keep the history buffer private and
		// give each live instance independent bytes, including every replay.
		for (int i = 0; i < items.Count; ++i)
		{
			var media = _media[indices?[i] ?? i];
			items[i].RasterBgra = (byte[]?)media.Raster?.Clone();
			items[i].VectorPdf = (byte[]?)media.Vector?.Clone();
		}
	}
}
