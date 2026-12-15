using System;
using System.Collections.Generic;
using System.IO;
using PdfViewer.Annotations;
using Xunit;

namespace PdfViewer.Tests;

public sealed class ImageRecoveryTests
{
    private static AnnotSpec Image(byte[] data) => new()
    {
        Type = "stamp", IsImageAnnotation = true, RasterW = 1, RasterH = data.Length / 4,
        RasterBgra = data, Pts = [new(10, 20), new(40, 60)]
    };

    [Fact]
    public void Source_pixels_are_referenced_and_new_pixels_are_embedded()
    {
        var first = Image(new byte[256 * 1024]);
        var original = new Dictionary<int, List<AnnotSpec>> { [0] = [first] };
        var state = AnnotationSaveState.Capture(original);
        var moved = Image((byte[])first.RasterBgra!.Clone());
        moved.Id = first.Id;
        moved.Pts[0] = new(15, 25);
        moved.FillOpacity = .61;
        var added = Image([9, 8, 7, 6]);
        var edited = new Dictionary<int, List<AnnotSpec>> { [0] = [moved, added] };
        var (json, schema) = state.SerializeRecovery(edited);
        Assert.Equal(2, schema);
        Assert.True(json.Length < 40_000);
        var result = AnnotationSaveState.DeserializeRecovery(json, schema, original);
        Assert.True(AnnotationSaveState.Capture(edited).Matches(result));
        first.RasterBgra[0] = 5;
        Assert.Throws<InvalidDataException>(() => AnnotationSaveState.DeserializeRecovery(json, schema, original));
    }

    [Fact]
    public void Changed_raster_and_legacy_checkpoints_do_not_require_the_original_pixels()
    {
        var image = Image([1, 2, 3, 4]);
        var original = new Dictionary<int, List<AnnotSpec>> { [2] = [image] };
        var state = AnnotationSaveState.Capture(original);
        image.RasterBgra![2] = 57;
        var (json, schema) = state.SerializeRecovery(original);
        Assert.Equal(1, schema);
        var result = AnnotationSaveState.DeserializeRecovery(json, schema, new Dictionary<int, List<AnnotSpec>>());
        Assert.Equal(image.RasterBgra, result[2][0].RasterBgra);
        Assert.Throws<InvalidDataException>(() => AnnotationSaveState.DeserializeRecovery(json, 3, original));
    }
}
