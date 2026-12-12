using PdfViewer.Annotations;
using Xunit;

namespace PdfViewer.Tests;

public sealed class BluebeamArcInteropTests
{
    [Theory]
    [InlineData(315.0, 333.434948822922)]
    [InlineData(45.0, 26.565051177078)]
    public void EllipseArcMetadataStoresEndpointDirectionsAcrossZero(double parameter, double direction)
    {
        Assert.Equal(direction, BluebeamArcInterop.ToPolarAngle(parameter, 80, 40), 9);
    }
}
