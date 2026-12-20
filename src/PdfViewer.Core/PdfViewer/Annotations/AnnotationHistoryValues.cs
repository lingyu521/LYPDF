// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Security.Cryptography;
using System.Linq;

namespace PdfViewer.Annotations;

public sealed class AnnotationHistoryValues
{
	// History is private to a tab. Weak entries cannot keep discarded commands alive.
	public sealed class Pool
	{
		private readonly Dictionary<string, WeakReference<byte[]>> _lookup = new();

		private byte[] Freeze(byte[] bytes)
		{
			if (bytes.Length == 0) return Array.Empty<byte>();
			string key = Convert.ToHexString(SHA256.HashData(bytes));
			lock (_lookup)
			{
				if (_lookup.TryGetValue(key, out var weak) && weak.TryGetTarget(out var existing)
					&& bytes.AsSpan().SequenceEqual(existing)) return existing;
				var frozen = (byte[])bytes.Clone();
				if (_lookup.Count >= 1024) _lookup.Clear();
				_lookup[key] = new(frozen);
				return frozen;
			}
		}

		public AnnotationHistoryValues Capture(Dictionary<int, List<AnnotSpec>> pages)
		{
			var assets = new List<Asset>();
			var byReference = new Dictionary<byte[], byte[]>(ReferenceEqualityComparer.Instance);
			byte[]? GetAsset(byte[]? bytes)
			{
				if (bytes == null) return null;
				if (!byReference.TryGetValue(bytes, out var frozen))
					byReference.Add(bytes, frozen = Freeze(bytes));
				return frozen;
			}
			foreach (var (page, members) in pages)
				for (int i = 0; i < members.Count; i++)
				{
					var item = members[i];
					if (item.RasterBgra != null || item.VectorPdf != null)
						assets.Add(new(page, i, GetAsset(item.RasterBgra), GetAsset(item.VectorPdf)));
				}
			return new(JsonSerializer.SerializeToUtf8Bytes(pages, Metadata), assets.ToArray());
		}
	}

	private readonly record struct Asset(int Page, int Index, byte[]? Raster, byte[]? Vector);
	private readonly byte[] _metadata;
	private readonly Asset[] _assets;

	private AnnotationHistoryValues(byte[] metadata, Asset[] assets) => (_metadata, _assets) = (metadata, assets);

	// Use the same asset exclusions as the save fingerprint without changing any PDF or recovery options.
	private static JsonSerializerOptions Metadata => AnnotationSaveState.MetadataOptions;

	public Dictionary<int, List<AnnotSpec>> Restore()
	{
		var pages = JsonSerializer.Deserialize<Dictionary<int, List<AnnotSpec>>>(_metadata, Metadata)
			?? throw new InvalidDataException("Missing annotation history.");
		foreach (var asset in _assets)
		{
			var item = pages[asset.Page][asset.Index];
			item.RasterBgra = (byte[]?)asset.Raster?.Clone();
			item.VectorPdf = (byte[]?)asset.Vector?.Clone();
		}
		return pages;
	}

	// Count owned buffers once, excluding CLR overhead, live annotations and PDF data.
	internal static long PayloadBytes(params AnnotationHistoryValues[] frames)
	{
		var unique = new HashSet<byte[]>(ReferenceEqualityComparer.Instance);
		foreach (var frame in frames)
		{
			unique.Add(frame._metadata);
			foreach (var asset in frame._assets)
			{
				if (asset.Raster != null) unique.Add(asset.Raster);
				if (asset.Vector != null) unique.Add(asset.Vector);
			}
		}
		return unique.Sum(b => b.LongLength);
	}

	public Dictionary<AnnotSpec, AnnotSpec> Bind(
		IReadOnlyDictionary<int, (List<AnnotSpec> List, List<AnnotSpec> Members)> pages, int pageCount)
		=> Bind(Restore(), pages, pageCount);

	// A PDF name identifies an annotation on a page. Bind the saved values to the
	// frame's references (including remapped pages), before changing any live list.
	public static Dictionary<AnnotSpec, AnnotSpec> Bind(string json,
		IReadOnlyDictionary<int, (List<AnnotSpec> List, List<AnnotSpec> Members)> pages, int pageCount)
		=> Bind(JsonSerializer.Deserialize<Dictionary<int, List<AnnotSpec>>>(json, AnnotPdfReader.JsonOptions), pages, pageCount);

	private static Dictionary<AnnotSpec, AnnotSpec> Bind(Dictionary<int, List<AnnotSpec>>? saved,
		IReadOnlyDictionary<int, (List<AnnotSpec> List, List<AnnotSpec> Members)> pages, int pageCount)
	{
		if (saved == null || saved.Count != pages.Count) throw Invalid();
		var bindings = new Dictionary<AnnotSpec, AnnotSpec>(ReferenceEqualityComparer.Instance);
		foreach (var (page, entries) in pages)
		{
			if ((uint)page >= (uint)pageCount || !saved.TryGetValue(page, out var values) ||
				values == null || values.Count != entries.Members.Count) throw Invalid();
			var byId = new Dictionary<string, AnnotSpec>(values.Count, StringComparer.Ordinal);
			foreach (var value in values)
				if (string.IsNullOrWhiteSpace(value?.Id) || !byId.TryAdd(value.Id, value)) throw Invalid();
			foreach (var member in entries.Members)
				if (string.IsNullOrWhiteSpace(member?.Id) || !byId.Remove(member.Id, out var value) ||
					!bindings.TryAdd(member, value)) throw Invalid();
		}
		return bindings;

		static IOException Invalid() => new("批注快照的页码或成员标识不一致，已停止恢复。");
	}
}
