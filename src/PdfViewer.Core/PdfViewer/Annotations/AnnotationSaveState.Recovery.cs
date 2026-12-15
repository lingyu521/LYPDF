using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace PdfViewer.Annotations;

public sealed partial class AnnotationSaveState
{
	// A checkpoint is only restored against the matching, hash-verified original.
	// Avoid copying decoded pixels from that file into every recovery checkpoint.
	public (string Json, int Schema) SerializeRecovery(Dictionary<int, List<AnnotSpec>> pages)
	{
		var known = _pages.Values.SelectMany(entries => entries).Where(entry => entry.Raster != null)
			.Select(entry => Convert.ToHexString(entry.Raster!)).ToHashSet(StringComparer.Ordinal);
		if (known.Count == 0) return (JsonSerializer.Serialize(pages, AnnotPdfReader.JsonOptions), 1);
		var codec = new RecoveryPixels(known, null);
		string json = JsonSerializer.Serialize(pages, RecoveryOptions(codec));
		return (json, codec.UsedReference ? 2 : 1);
	}

	public static Dictionary<int, List<AnnotSpec>> DeserializeRecovery(string json, int schema,
		IReadOnlyDictionary<int, List<AnnotSpec>> original)
	{
		var options = AnnotPdfReader.JsonOptions;
		if (schema == 2)
		{
			var images = new Dictionary<string, byte[]>(StringComparer.Ordinal);
			foreach (var item in original.Values.SelectMany(page => page))
				if (item.RasterBgra is { } pixels)
					images.TryAdd(Convert.ToHexString(SHA256.HashData(pixels)), pixels);
			options = RecoveryOptions(new RecoveryPixels(null, images));
		}
		else if (schema != 1) throw new InvalidDataException("Unsupported recovery schema.");
		return JsonSerializer.Deserialize<Dictionary<int, List<AnnotSpec>>>(json, options)
			?? throw new InvalidDataException("Missing annotations in recovery record.");
	}

	private static JsonSerializerOptions RecoveryOptions(RecoveryPixels codec) => new(AnnotPdfReader.JsonOptions)
	{
		TypeInfoResolver = new DefaultJsonTypeInfoResolver
		{
			Modifiers =
			{
				info =>
				{
					if (info.Type == typeof(AnnotSpec))
						info.Properties.Single(p => p.Name == nameof(AnnotSpec.RasterBgra)).CustomConverter = codec;
				}
			}
		}
	};

	private sealed class RecoveryPixels(HashSet<string>? known, Dictionary<string, byte[]>? images) : JsonConverter<byte[]>
	{
		public bool UsedReference { get; private set; }

		public override void Write(Utf8JsonWriter writer, byte[] pixels, JsonSerializerOptions options)
		{
			string digest = Convert.ToHexString(SHA256.HashData(pixels));
			if (known?.Contains(digest) == true)
			{
				UsedReference = true;
				writer.WriteStringValue("@" + digest);
			}
			else writer.WriteBase64StringValue(pixels);
		}

		public override byte[] Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
		{
			if (reader.TokenType != JsonTokenType.String) throw new JsonException();
			if (reader.TryGetBytesFromBase64(out var pixels)) return pixels;
			if (reader.GetString() is { Length: 65 } key && key[0] == '@' &&
				images != null && images.TryGetValue(key[1..], out var source)) return source;
			throw new InvalidDataException("The original PDF is missing an image required for recovery.");
		}
	}
}
