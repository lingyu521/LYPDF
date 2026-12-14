using System;
using System.Globalization;

namespace PdfViewer.Annotations;

public sealed record MeasurementScale(double MillimetresPerPoint, string Source = "手动设置")
{
	private const double PaperMillimetresPerPoint = 25.4 / 72.0;

	public static MeasurementScale FromRatio(double denominator, double userUnit = 1.0)
	{
		Positive(denominator);
		Positive(userUnit);
		MeasurementScale measurementScale = new MeasurementScale(PaperMillimetresPerPoint * userUnit * denominator, "1:" + denominator.ToString("G", CultureInfo.InvariantCulture));
		measurementScale.Validate();
		return measurementScale;
	}

	public double RatioDenominator(double userUnit = 1.0)
	{
		Positive(userUnit);
		return MillimetresPerPoint / (PaperMillimetresPerPoint * userUnit);
	}

	public static MeasurementScale Calibrate(PdfPoint a, PdfPoint b, double actualLength, string unit)
	{
		Positive(actualLength);
		double num = MeasurementGeometry.Distance(a, b);
		Positive(num);
		MeasurementScale measurementScale = new MeasurementScale(actualLength * MeasurementGeometry.UnitMillimetres(unit) / num, "两点校准");
		measurementScale.Validate();
		return measurementScale;
	}

	public void Validate()
	{
		Positive(MillimetresPerPoint);
	}

	private static void Positive(double value)
	{
		if (!double.IsFinite(value) || value <= 0.0)
		{
			throw new ArgumentOutOfRangeException("value", "长度和比例必须是有限正数。");
		}
	}
}
