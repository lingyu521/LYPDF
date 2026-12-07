namespace PdfViewer.Cad;

public readonly record struct CadPageTransform(CadRect CropBox, int Rotation, double UserUnit = 1.0)
{
	public double WidthMm => (((Rotation & 1) == 0) ? CropBox.Width : CropBox.Height) * UserUnit * 0.35277777777777775;

	public double HeightMm => (((Rotation & 1) == 0) ? CropBox.Height : CropBox.Width) * UserUnit * 0.35277777777777775;

	public const double MillimetresPerPoint = 0.35277777777777775;

	public CadPoint Map(CadPoint point)
	{
		double num = point.X - CropBox.Left;
		double num2 = point.Y - CropBox.Bottom;
		CadPoint cadPoint = ((Rotation % 4 + 4) % 4) switch
		{
			1 => new CadPoint(num2, CropBox.Width - num), 
			2 => new CadPoint(CropBox.Width - num, CropBox.Height - num2), 
			3 => new CadPoint(CropBox.Height - num2, num), 
			_ => new CadPoint(num, num2), 
		};
		double num3 = UserUnit * 0.35277777777777775;
		return new CadPoint(cadPoint.X * num3, cadPoint.Y * num3);
	}
}
