using System.Text.Json;
using Xunit;

namespace PdfViewer.Tests;

public sealed class DocumentCheckpointTests
{
	private static DocumentCheckpoint Create(string? annotations, string? bookmarks) =>
		new(Guid.NewGuid(), 17, 42, DateTimeOffset.UtcNow, @"C:\文件夹\a+b.pdf", new string('0', 64), 6, annotations, bookmarks);

	[Theory]
	[InlineData(1, false, 0)]
	[InlineData(1, false, 16384)]
	[InlineData(1, true, 16385)]
	[InlineData(2, false, 32768)]
	[InlineData(2, true, 1000000)]
	public void CheckpointsRemainByteCompatible(int schema, bool dismissed, int length)
	{
		string marks = new string('+', length);
		string bookmarks = new string('A', 16383) + "🧭中文\"\\\r\n&<>+" + new string('B', 17000);
		var item = Create(length == 0 ? null : marks, dismissed ? null : bookmarks) with
			{ Schema = schema, StartupReminderDismissed = dismissed };
		using var bytes = item.Encode();
		Assert.True(bytes.TryGetBuffer(out var buffer));
		Assert.True(buffer.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(item)));
		Assert.Equal(item, JsonSerializer.Deserialize<DocumentCheckpoint>(buffer.AsSpan()));
	}

	[Fact]
	public void LimitCountsEscapedUtf8BytesAndIncludesBothFields()
	{
		string half = new string('+', DocumentCheckpoint.MaxBytes / 12 + 1);
		using var single = Create(half, null).Encode();
		Assert.True(single.Length < DocumentCheckpoint.MaxBytes);
		Assert.Throws<IOException>(() => Create(half, half).Encode());
	}
}
