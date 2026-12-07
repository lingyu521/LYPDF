namespace PdfViewer;

public readonly record struct RegionBookmarkPage(double Width, double Height, int Rotation = 0)
{
	public int Turns => (Rotation % 4 + 4) % 4;

	public double DisplayWidth
	{
		get
		{
			if (Turns % 2 != 0)
			{
				return Height;
			}
			return Width;
		}
	}

	public double DisplayHeight
	{
		get
		{
			if (Turns % 2 != 0)
			{
				return Width;
			}
			return Height;
		}
	}

	public bool IsValid
	{
		get
		{
			if (double.IsFinite(Width) && double.IsFinite(Height) && Width > 0.0)
			{
				return Height > 0.0;
			}
			return false;
		}
	}
}
