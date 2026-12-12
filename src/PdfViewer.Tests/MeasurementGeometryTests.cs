using PdfViewer;
using PdfViewer.Annotations;
using Xunit;

namespace PdfViewer.Tests;

public sealed class MeasurementGeometryTests
{
	private static readonly PdfPoint[] Triangle = [new(0, 0), new(30, 0), new(30, 40)];

	[Theory]
	[InlineData("m", "L=2.13m", "C=3.66m", "S=0.56m²")]
	[InlineData("mm", "L=2133.60mm", "C=3657.60mm", "S=557418.24mm²")]
	[InlineData("in", "L=84.00in", "C=144.00in", "S=864.00in²")]
	[InlineData("ft", "L=7.00ft", "C=12.00ft", "S=6.00ft²")]
	[InlineData("cm", "L=213.36cm", "C=365.76cm", "S=5574.18cm²")]
	public void LabelsUseTheSelectedLengthAndItsSquare(string unit, string length, string perimeter, string area)
	{
		var measurement = new MeasurementSpec { Scale = new MeasurementScale(30.48), Unit = unit };
		measurement.Kind = MeasurementKind.Polylength;
		Assert.Equal(length, MeasurementGeometry.Label(Triangle, measurement));
		measurement.Kind = MeasurementKind.Perimeter;
		Assert.Equal(perimeter, MeasurementGeometry.Label(Triangle, measurement));
		measurement.Kind = MeasurementKind.Area;
		Assert.Equal(area, MeasurementGeometry.Label(Triangle, measurement));
		measurement.Kind = MeasurementKind.Angle;
		Assert.Equal("90.00°", MeasurementGeometry.Label(Triangle, measurement));
	}

	[Fact]
	public void PerimeterTextStaysUprightAndFollowsAnExteriorEdge()
	{
		var perimeter = Spec(MeasurementKind.Perimeter, [new(0, 0), new(100, 0), new(100, 60), new(0, 60)]);
		double rotation = MeasurementGeometry.LabelRotation(perimeter, 180);
		Assert.Equal(180.0, rotation);
		Assert.All(MeasurementGeometry.LabelFrame(perimeter, rotation), point => Assert.True(point.Y < 0));
		perimeter.Pts.Reverse();
		Assert.All(MeasurementGeometry.LabelFrame(perimeter), point => Assert.True(point.Y > 60));
	}

	[Fact]
	public void AreaTextFitsInsideAConcavePolygon()
	{
		var area = Spec(MeasurementKind.Area,
			[new(0, 0), new(140, 0), new(140, 40), new(40, 40), new(40, 110), new(0, 110)]);
		Assert.All(MeasurementGeometry.LabelFrame(area), point =>
			Assert.True(point.X > 0 && point.X < 40 && point.Y > 40 && point.Y < 110));
	}

	[Fact]
	public void AngleArcAndArrowsShareTheMeasuredVertex()
	{
		var angle = Spec(MeasurementKind.Angle, Triangle);
		var segments = MeasurementGeometry.DimensionSegments(angle).ToArray();
		Assert.Equal(22, segments.Length);
		Assert.Equal(16.5, MeasurementGeometry.Distance(Triangle[1], segments[0].Start), 8);
		Assert.Equal(16.5, MeasurementGeometry.Distance(Triangle[1], segments[^5].End), 8);
		var textOrigin = MeasurementGeometry.LabelOrigin(angle);
		Assert.True(textOrigin.Y > 0 && textOrigin.X < Triangle[1].X);
	}

	[Theory]
	[InlineData(MeasurementKind.Length, 150, -135)]
	[InlineData(MeasurementKind.Horizontal, 150, 0)]
	[InlineData(MeasurementKind.Vertical, 0, -135)]
	public void LinearDimensionsAreParallelAndOffsetOnTheReadableSide(MeasurementKind kind, double dx, double dy)
	{
		PdfPoint[] picked = [new(60, 175), new(210, 40)];
		double length = Math.Sqrt(dx * dx + dy * dy);
		PdfPoint along = new(dx / length, dy / length);
		PdfPoint away = new(along.Y, -along.X);
		foreach (int rotation in new[] { 0, 90, 180, 270 })
		{
			foreach (bool reverse in new[] { false, true })
			{
				var order = reverse ? picked.Reverse().ToArray() : picked;
				var mark = Spec(kind, order.Select(point => AnnotationPlacement.Rotate(point, default, -rotation)));
				mark.Measurement!.ProjectionRotation = rotation;
				PdfPoint ToScreen(PdfPoint point) => AnnotationPlacement.Rotate(point, default, rotation);
				var segments = MeasurementGeometry.DimensionSegments(mark)
					.Select(segment => (Start: ToScreen(segment.Start), End: ToScreen(segment.End))).ToArray();
				Assert.Equal(5, segments.Length);
				var dimension = segments[0];
				Assert.Equal(length, MeasurementGeometry.Distance(dimension.Start, dimension.End), 7);
				Assert.Equal(0.0, Dot(dimension.Start, dimension.End, away), 7);
				Assert.True(order.All(point => Dot(point, dimension.Start, away) >= 11.99));

				for (int index = 0; index < 2; index++)
				{
					var extension = segments[index + 1];
					PdfPoint end = index == 0 ? dimension.Start : dimension.End;
					Assert.Equal(0.0, Dot(order[index], extension.Start, along), 7);
					Assert.InRange(Dot(order[index], extension.Start, away), 1.49, 4.01);
					Assert.InRange(Dot(end, extension.End, away), 2.49, 5.01);
					var slash = segments[index + 3];
					Assert.Equal(end.X, (slash.Start.X + slash.End.X) / 2, 7);
					Assert.Equal(end.Y, (slash.Start.Y + slash.End.Y) / 2, 7);
				}

				double angle = MeasurementGeometry.LabelRotation(mark, rotation);
				var frame = MeasurementGeometry.LabelFrame(mark, angle).Select(ToScreen).ToArray();
				Assert.Equal(0.0, Dot(frame[0], frame[1], away), 7);
				Assert.True(Dot(frame[0], frame[1], along) > 0);
				Assert.All(frame, point => Assert.True(Dot(dimension.Start, point, away) >= 3.99));
				PdfPoint midpoint = new((frame[0].X + frame[2].X) / 2, (frame[0].Y + frame[2].Y) / 2);
				Assert.Equal(Dot(dimension.Start, dimension.End, along) / 2, Dot(dimension.Start, midpoint, along), 7);
			}
		}
	}

	[Fact]
	public void ZeroProjectionKeepsTheValueWithOneWitnessLineAndTick()
	{
		var mark = Spec(MeasurementKind.Horizontal, [new(40, 60), new(40, 180)]);

		Assert.Equal(0.0, MeasurementGeometry.Value(mark.Pts, mark.Measurement!));
		Assert.Equal(2, MeasurementGeometry.DimensionSegments(mark).Count());
	}

	[Theory]
	[InlineData(1249.49, "1249 mm")]
	[InlineData(1249.50, "1250 mm")]
	[InlineData(1250.50, "1251 mm")]
	public void LengthRoundsToTheNearestMillimetreAtHalfUp(double length, string label)
	{
		PdfPoint[] points = [new(0, 0), new(length, 0)];
		var spec = RoundedSpec(MeasurementKind.Length, "mm");

		Assert.Equal(label, MeasurementGeometry.Label(points, spec));
		Assert.Equal(length, MeasurementGeometry.Value(points, spec), 8);
	}

	[Fact]
	public void RoundedLengthKeepsTheSameMillimetresWhenChangingTheDisplayUnit()
	{
		PdfPoint[] points = [new(0, 0), new(1499.50, 0)];
		var spec = RoundedSpec(MeasurementKind.Length, "m");

		Assert.Equal("2 m", MeasurementGeometry.Label(points, spec));
		spec.Precision = 3;
		Assert.Equal("1.500 m", MeasurementGeometry.Label(points, spec));
		spec.Version = MeasurementSpec.AlignedDimensionVersion;
		spec.Precision = 6;
		Assert.Equal("1.499500 m", MeasurementGeometry.Label(points, spec));
	}

	[Fact]
	public void PolylineRoundsTheTotalAndAreaRoundsInItsOwnUnit()
	{
		PdfPoint[] segments = [new(0, 0), new(0.4, 0), new(0.4, 0.4)];
		PdfPoint[] rectangle = [new(0, 0), new(1.5, 0), new(1.5, 3), new(0, 3)];

		Assert.Equal("L=1mm", MeasurementGeometry.Label(segments, RoundedSpec(MeasurementKind.Polylength, "mm")));
		Assert.Equal("S=5mm²", MeasurementGeometry.Label(rectangle, RoundedSpec(MeasurementKind.Area, "mm")));
		Assert.Equal("90°", MeasurementGeometry.Label(Triangle, RoundedSpec(MeasurementKind.Angle, "ft")));
	}

	[Theory]
	[InlineData(0, "1250 mm")]
	[InlineData(1, "1249.6 mm")]
	[InlineData(2, "1249.57 mm")]
	[InlineData(3, "1249.568 mm")]
	public void ConfiguredPrecisionRecoversActualDecimals(int precision, string label)
	{
		var length = RoundedSpec(MeasurementKind.Length, "mm");
		length.Version = MeasurementSpec.ConfiguredPrecisionVersion;
		length.Precision = precision;
		PdfPoint[] points = [new(0, 0), new(1249.5678, 0)];

		Assert.Equal(label, MeasurementGeometry.Label(points, length));
	}

	[Theory]
	[InlineData(8701.53557574, 1, "8702 mm")]
	[InlineData(8698.04909639, 1, "8698 mm")]
	[InlineData(8701.53557574, 5, "8700 mm")]
	[InlineData(8698.04909639, 10, "8700 mm")]
	[InlineData(1247.49, 5, "1245 mm")]
	[InlineData(1247.50, 5, "1250 mm")]
	[InlineData(1245.00, 10, "1250 mm")]
	public void LengthLabelUsesTheNearestSelectedIncrement(double rawLength, int step, string label)
	{
		var spec = RoundedSpec(MeasurementKind.Length, "mm");
		PdfPoint[] points = [new(0, 0), new(rawLength, 0)];
		string tableValue = MeasurementGeometry.FormatValue(points, spec);
		spec.LengthRoundingMm = step;

		Assert.Equal(label, MeasurementGeometry.Label(points, spec));
		Assert.Equal(rawLength, MeasurementGeometry.Value(points, spec), 8);
		Assert.Equal(tableValue, MeasurementGeometry.FormatValue(points, spec));
	}

	[Fact]
	public void CustomLengthStepRoundsBeforeDisplayUnitConversionAndLeavesAreaAndAnglesAlone()
	{
		PdfPoint[] segments = [new(0, 0), new(2.6, 0), new(2.6, 2.6)];
		var spec = RoundedSpec(MeasurementKind.Polylength, "m");
		spec.Version = MeasurementSpec.ConfiguredPrecisionVersion;
		spec.Precision = 3;
		spec.LengthRoundingMm = 5;
		Assert.Equal("L=0.005m", MeasurementGeometry.Label(segments, spec));
		Assert.Equal(0.0052, MeasurementGeometry.Value(segments, spec), 10);

		spec.Kind = MeasurementKind.Perimeter;
		Assert.Equal("C=0.010m", MeasurementGeometry.Label(segments, spec));
		spec.Kind = MeasurementKind.Area;
		spec.Unit = "mm";
		Assert.Equal("S=3.380mm²", MeasurementGeometry.Label(segments, spec));
		spec.Kind = MeasurementKind.Angle;
		Assert.Equal("90.000°", MeasurementGeometry.Label(segments, spec));
	}

	[Fact]
	public void CalibratedScaleCanBeStoredAsAUniformRatio()
	{
		var calibrated = MeasurementScale.Calibrate(new(0, 0), new(160, 0), 10.0, "ft");
		var global = MeasurementScale.FromRatio(calibrated.RatioDenominator());

		Assert.Equal(calibrated.MillimetresPerPoint, global.MillimetresPerPoint, 10);
	}

	private static MeasurementSpec RoundedSpec(MeasurementKind kind, string unit) => new()
	{
		Version = MeasurementSpec.RoundedDisplayVersion,
		Kind = kind,
		Scale = new MeasurementScale(1),
		Unit = unit,
		Precision = 0
	};

	private static double Dot(PdfPoint start, PdfPoint end, PdfPoint axis) =>
		(end.X - start.X) * axis.X + (end.Y - start.Y) * axis.Y;

	private static AnnotSpec Spec(MeasurementKind kind, IEnumerable<PdfPoint> points) => new()
	{
		Pts = points.ToList(),
		Measurement = new MeasurementSpec { Kind = kind, LabelWidth = 24, LabelHeight = 8 }
	};
}
