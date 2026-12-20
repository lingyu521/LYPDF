// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using PdfViewer.Annotations;
using Xunit;

namespace PdfViewer.Tests;

public sealed class AnnotationHistoryMemoryTests
{
	[Fact]
	public void SharedAssetsStayFrozenAcrossFramesAndRestoreIndependently()
	{
		var pool = new AnnotationHistoryValues.Pool();
		byte[] pixels = new byte[1024 * 1024];
		new Random(17).NextBytes(pixels);
		byte start = pixels[0];
		var a = new AnnotSpec { Id = "same", RasterBgra = pixels, VectorPdf = [1,2,3], Note = "图纸" };
		var b = new AnnotSpec { Id = "same", RasterBgra = [.. pixels], VectorPdf = [] };
		var pages = new Dictionary<int, List<AnnotSpec>> { [0] = [a], [1] = [b] };
		string original = JsonSerializer.Serialize(pages, AnnotPdfReader.JsonOptions);
		var before = pool.Capture(pages);
		a.Note = "新文字";
		var after = pool.Capture(pages);
		long retained = AnnotationHistoryValues.PayloadBytes(before, after);
		Assert.InRange(retained, pixels.LongLength, pixels.LongLength + 65536);
		Assert.True(retained < original.Length * 4L / 8);
		a.VectorPdf[0] = 99;
		pixels[0] ^= 1;
		var changed = pool.Capture(pages);
		var restored = before.Restore();
		Assert.Equal(original, JsonSerializer.Serialize(restored, AnnotPdfReader.JsonOptions));
		restored[0][0].RasterBgra![0] ^= 1;
		restored[0][0].VectorPdf![0] = 8;
		Assert.Equal(start, restored[1][0].RasterBgra![0]);
		Assert.Equal(original, JsonSerializer.Serialize(before.Restore(), AnnotPdfReader.JsonOptions));
		Assert.Equal("新文字", after.Restore()[0][0].Note);
		Assert.Equal(pixels[0], changed.Restore()[0][0].RasterBgra![0]);
		Assert.Equal(99, changed.Restore()[0][0].VectorPdf![0]);
	}

	[Fact]
	public void BindingPreservesNullEmptyAndPageLocalIdentity()
	{
		var a = new AnnotSpec { Id = "a", VectorPdf = [1,2] };
		var b = new AnnotSpec { Id = "b", RasterBgra = [] };
		var snapshot = new AnnotationHistoryValues.Pool().Capture(new() { [2] = [a,b] });
		var refs = new Dictionary<int, (List<AnnotSpec>, List<AnnotSpec>)> { [2] = ([b,a],[b,a]) };
		var bound = snapshot.Bind(refs, 3);
		Assert.Empty(bound[b].RasterBgra!);
		Assert.Null(bound[b].VectorPdf);
		Assert.Null(bound[a].RasterBgra);
		Assert.Equal(new byte[] {1,2}, bound[a].VectorPdf);
		Assert.Throws<IOException>(() => snapshot.Bind(refs, 2));
		b.Id = a.Id;
		Assert.Throws<IOException>(() => snapshot.Bind(refs, 3));
	}
}
