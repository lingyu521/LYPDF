using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PdfViewer;

public sealed record DocumentCheckpoint(Guid Id, int Pid, long ProcessStart, DateTimeOffset Updated, string Source,
	string Sha256, int Pages, string? Annotations, string? Bookmarks)
{
	public int Schema { get; init; } = 1;

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool StartupReminderDismissed { get; init; }

	internal const int MaxBytes = 32 * 1024 * 1024;
	private static readonly JsonSerializerOptions WriteOptions = new() { Converters = { new SegmentedStringConverter() } };

	// The annotation JSON can contain multi-megabyte base64 images. Escaping it as
	// one string rents buffers several times larger than the entire checkpoint.
	// Keep the schema and escaping identical, and do this work outside the store lock.
	internal MemoryStream Encode()
	{
		var bytes = new MemoryStream();
		try
		{
			using var writer = new Utf8JsonWriter(bytes);
			JsonSerializer.Serialize(writer, this, WriteOptions);
			writer.Flush();
			CheckLength(bytes.Length);
			return bytes;
		}
		catch
		{
			bytes.Dispose();
			throw;
		}
	}

	private static void CheckLength(long size)
	{
		if (size > MaxBytes) throw new IOException("Recovery checkpoint exceeds its size limit.");
	}

	private sealed class SegmentedStringConverter : JsonConverter<string>
	{
		public override string? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => reader.GetString();

		public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
		{
			const int block = 16 * 1024;
			if (value.Length <= block)
			{
				writer.WriteStringValue(value);
				return;
			}
			CheckLength(value.Length);
			for (int offset = 0; offset < value.Length; offset += block)
			{
				int count = Math.Min(block, value.Length - offset);
				writer.WriteStringValueSegment(value.AsSpan(offset, count), offset + count == value.Length);
				CheckLength(writer.BytesCommitted + writer.BytesPending);
				writer.Flush();
			}
		}
	}
}
