// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using Xunit;

namespace PdfViewer.Tests;

public sealed class AdaptiveReaderTests
{
	[Theory]
	[InlineData(3, true, 200, false)]
	[InlineData(4, true, 1, true)]
	[InlineData(7, false, 200, false)]
	[InlineData(8, false, 47, false)]
	[InlineData(8, false, 48, true)]
	[InlineData(19, false, 200, true)]
	[InlineData(63, false, 1, false)]
	public void StoragePolicy(int size, bool pressure, int pages, bool mapped)
	{
		var sample = System.Text.Encoding.ASCII.GetBytes($"/Type/Pages/Kids [] /Count\r\n{pages}>>");
		Assert.Equal(mapped, PdfInput.PreferMapping(size << 20, sample, pressure));
		Assert.False(PdfInput.PreferMapping(18 << 20, "/Count 200"u8, false));
		Assert.False(PdfInput.HasEditSpace(260UL << 20, 8UL << 20));
	}

	[Fact]
	public void LargeSnapshotKeepsSplitMarkerAndPartialFinalBlock()
	{
		if (!OperatingSystem.IsWindows()) return;
		string path = Path.GetTempFileName();
		try
		{
			using (var output = File.Create(path))
			{
				output.Position = (2 << 20) - 4;
				output.Write("/UserUnit"u8);
				output.Position = PdfInput.MapThreshold + 19;
				output.Write("%%EOF"u8);
			}
			using var input = PdfInput.FromFile(path);
			Assert.True(input.Mapped);
			Assert.True(input.NeedsTree);
			using var source = File.OpenRead(path);
			using var snapshot = input.OpenSnapshotStream();
			Assert.Equal(source.Length, snapshot.Length);
			var expected = System.Security.Cryptography.SHA256.HashData(source);
			Assert.Equal(Convert.ToHexString(expected), input.Digest);
			Assert.Equal(expected, System.Security.Cryptography.SHA256.HashData(snapshot));
		}
		finally { File.Delete(path); }
	}

	[Fact]
	public void ReaderLeaseBindsInputAndSurvivesSourceReplacement()
	{
		string path = Path.GetTempFileName();
		try
		{
			File.WriteAllText(path, "approved");
			using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
			stream.Position = 1;
			Assert.Throws<ArgumentException>(() => PdfInput.FromReaderStream(stream));
			stream.Position = 0;
			using var input = PdfInput.FromReaderStream(stream);
			Assert.True(stream.CanRead);
			if (OperatingSystem.IsWindows()) Assert.Throws<IOException>(() => File.WriteAllText(path, "blocked"));
			stream.Dispose();
			File.WriteAllText(path, "replaced");
			Assert.True(input.Bytes.Span.SequenceEqual("approved"u8));
			using var writable = File.Open(path, FileMode.Open, FileAccess.ReadWrite);
			Assert.Throws<ArgumentException>(() => PdfInput.FromReaderStream(writable));
		}
		finally { File.Delete(path); }
	}

	[Fact]
	public void TailHintAndIndependentStream()
	{
		if (!OperatingSystem.IsWindows()) return;
		string path = Path.GetTempFileName();
		try
		{
			using (var output = File.Create(path))
			{
				output.Position = 8 << 20;
				output.Write("/Type /Pages /Count 200"u8);
			}
			var input = PdfInput.FromFile(path);
			Assert.True(input.Mapped);
			using var stream = input.OpenSnapshotStream();
			File.WriteAllText(path, "replacement");
			input.Dispose();
			stream.Position = 8 << 20;
			Assert.Equal((int)'/', stream.ReadByte());
			Assert.False(stream.CanWrite);
		}
		finally { File.Delete(path); }
	}
}
