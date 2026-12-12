using System;

namespace PdfViewer;

public static class ColorMath
{
	public static byte Luma(byte r, byte g, byte b)
	{
		int num = (int)(0.299 * (double)(int)r + 0.587 * (double)(int)g + 0.114 * (double)(int)b + 0.5);
		if (num < 0)
		{
			num = 0;
		}
		if (num > 255)
		{
			num = 255;
		}
		return (byte)num;
	}

	public static double Distance(byte r1, byte g1, byte b1, byte r2, byte g2, byte b2)
	{
		int num = r1 - r2;
		int num2 = g1 - g2;
		int num3 = b1 - b2;
		return Math.Sqrt(num * num + num2 * num2 + num3 * num3);
	}

	public static bool TryMapColor(byte r, byte g, byte b, byte a, ColorProcessingOptions o, out byte or, out byte og, out byte ob, out byte oa)
	{
		or = r;
		og = g;
		ob = b;
		oa = a;
		if (a == 0 || (o.Mode == ColorProcessMode.UnifiedColor && o.PreserveWhite && r == byte.MaxValue && g == byte.MaxValue && b == byte.MaxValue))
		{
			return false;
		}
		switch (o.Mode)
		{
		case ColorProcessMode.Grayscale:
		{
			if (r == g && g == b)
			{
				return false;
			}
			byte b4 = Luma(r, g, b);
			or = (og = (ob = b4));
			return true;
		}
		case ColorProcessMode.BlackAndWhite:
		{
			byte b3 = (byte)((Luma(r, g, b) >= o.BlackWhiteThreshold) ? byte.MaxValue : 0);
			if (r == b3 && g == b3 && b == b3)
			{
				return false;
			}
			or = (og = (ob = b3));
			return true;
		}
		case ColorProcessMode.ModifyColors:
		case ColorProcessMode.UnifiedColor:
		{
			if (o.Rules == null || o.Rules.Count == 0)
			{
				return false;
			}
			if (a == 0)
			{
				return false;
			}
			bool flag = o.Mode == ColorProcessMode.UnifiedColor;
			foreach (ColorReplaceRule rule in o.Rules)
			{
				if (!flag && Distance(r, g, b, rule.SourceR, rule.SourceG, rule.SourceB) > rule.Tolerance)
				{
					continue;
				}
				if (rule.NoColor)
				{
					if (a == 0)
					{
						return false;
					}
					oa = 0;
					return true;
				}
				byte b2 = (o.PreserveAlpha ? Math.Min(a, rule.TargetAlpha) : rule.TargetAlpha);
				if (r == rule.TargetR && g == rule.TargetG && b == rule.TargetB && a == b2)
				{
					return false;
				}
				or = rule.TargetR;
				og = rule.TargetG;
				ob = rule.TargetB;
				oa = b2;
				return true;
			}
			return false;
		}
		default:
			return false;
		}
	}

	public static void MapPixels(byte[] px, ColorProcessingOptions o)
	{
		for (int i = 0; i + 3 < px.Length; i += 4)
		{
			byte b = px[i];
			byte g = px[i + 1];
			byte r = px[i + 2];
			byte b2 = px[i + 3];
			if (b2 != 0 && TryMapColor(r, g, b, b2, o, out var or, out var og, out var ob, out var oa))
			{
				px[i] = ob;
				px[i + 1] = og;
				px[i + 2] = or;
				px[i + 3] = oa;
			}
		}
	}
}
