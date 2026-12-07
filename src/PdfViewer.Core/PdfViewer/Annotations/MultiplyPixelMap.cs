namespace PdfViewer.Annotations;

public readonly record struct MultiplyPixelMap(double OriginX, double OriginY, double StepXX, double StepXY, double StepYX, double StepYY)
{
	public PdfPoint At(double x, double y)
	{
		return new PdfPoint(OriginX + x * StepXX + y * StepYX, OriginY + x * StepXY + y * StepYY);
	}

	internal PdfPoint ToPixel(PdfPoint point)
	{
		double num = StepXX * StepYY - StepXY * StepYX;
		double num2 = point.X - OriginX;
		double num3 = point.Y - OriginY;
		return new PdfPoint((num2 * StepYY - num3 * StepYX) / num + 0.5, (num3 * StepXX - num2 * StepXY) / num + 0.5);
	}
}
