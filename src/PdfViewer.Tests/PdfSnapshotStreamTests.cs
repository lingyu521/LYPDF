// SPDX-License-Identifier: GPL-3.0-only
using Xunit;

namespace PdfViewer.Tests;

public sealed class PdfSnapshotStreamTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4096)]
    [InlineData(4097)]
    [InlineData(4096 + 65536)]
    [InlineData(65535)]
    [InlineData(65536)]
    [InlineData(65537)]
    [InlineData(4 * 65536 + 19)]
    public void ReassemblesExactlyWhatWasWritten(int size)
    {
        byte[] source = new byte[size];
        new Random(43).NextBytes(source);
        using var output = new PdfSnapshotStream();
        int prefix = Math.Min(173, size);
        output.Write(source, 0, prefix);
        output.Write(source.AsSpan(prefix));
        Assert.Equal(size, output.Length);
        Assert.Equal(size, output.Position);
        byte[] result = output.Finish();
        Assert.True(source.SequenceEqual(result));
        Assert.False(output.CanWrite);
        Assert.Throws<ObjectDisposedException>(() => output.WriteByte(1));
        Assert.Throws<ObjectDisposedException>(() => output.Finish());
    }

    [Fact]
    public void NativeCallbackCopiesBorrowedBytesBeforeReturningAndRestoresOuterStream()
    {
        byte[] block = new byte[65537];
        Array.Fill(block, (byte)1);
        using var output = new PdfSnapshotStream();
        using (PdfiumSave.BindForTest(output))
        {
            Assert.Equal(1, PdfiumSave.WriteCurrentForTest(block));
            Array.Fill(block, (byte)2);
            using (PdfiumSave.BindForTest(new RejectWrites()))
            {
                Assert.Equal(0, PdfiumSave.WriteCurrentForTest(block));
                Assert.Equal(0, PdfiumSave.WriteCurrentForTest(block));
            }
            Assert.Equal(1, PdfiumSave.WriteCurrentForTest(block));
        }
        Assert.Null(PdfiumSave.CurrentStreamForTest());
        byte[] bytes = output.Finish();
        Assert.Equal(2 * block.Length, bytes.Length);
        Assert.True(bytes.AsSpan(0, block.Length).IndexOfAnyExcept((byte)1) < 0);
        Assert.True(bytes.AsSpan(block.Length).IndexOfAnyExcept((byte)2) < 0);
    }

    [Fact]
    public void CallbackDoesNotAllocateAnArrayPerBlock()
    {
        byte[] block = new byte[65536];
        using var stream = new MemoryStream(block.Length * 65);
        using var binding = PdfiumSave.BindForTest(stream);
        Assert.Equal(1, PdfiumSave.WriteCurrentForTest(block));
        long before = GC.GetAllocatedBytesForCurrentThread();
        int written = 0;
        for (int i = 0; i < 64; i++)
            written += PdfiumSave.WriteCurrentForTest(block);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(64, written);
        Assert.True(allocated < block.Length, $"Allocated {allocated} bytes for 4 MiB of callback data.");
    }

    private sealed class RejectWrites : MemoryStream
    {
        public override void Write(ReadOnlySpan<byte> buffer) => throw new IOException("Test write rejected.");
    }
}
