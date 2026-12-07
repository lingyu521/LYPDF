using System;

namespace PdfViewer;

public sealed record PdfEmbeddedImage(int[] ObjectPath, PdfPoint[] Corners, int PixelWidth, int PixelHeight)
{
	public bool Contains(PdfPoint point)
	{
		double num = 0.0;
		for (int i = 0; i < 4; i++)
		{
			PdfPoint pdfPoint = Corners[i];
			PdfPoint pdfPoint2 = Corners[(i + 1) % 4];
			double num2 = (pdfPoint2.X - pdfPoint.X) * (point.Y - pdfPoint.Y) - (pdfPoint2.Y - pdfPoint.Y) * (point.X - pdfPoint.X);
			if (!(Math.Abs(num2) < 1E-07))
			{
				if (num != 0.0 && Math.Sign(num) != Math.Sign(num2))
				{
					return false;
				}
				num = num2;
			}
		}
		return num != 0.0;
	}
}
