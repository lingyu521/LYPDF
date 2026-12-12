using System;
using System.Globalization;
using System.Linq;
using System.Text;

namespace PdfViewer.Annotations;

public static class PdfContentOps
{
	private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

	public const uint PackBlack = 4278190080u;

	public const uint PackRed = 4294901760u;

	public const uint PackYellow = 4294967040u;

	public const uint PackNone = 0u;

	public static uint Pack(byte r, byte g, byte b, byte a = byte.MaxValue)
	{
		return (uint)((a << 24) | (r << 16) | (g << 8) | b);
	}

	public static byte A(uint argb)
	{
		return (byte)(argb >> 24);
	}

	public static byte R(uint argb)
	{
		return (byte)(argb >> 16);
	}

	public static byte G(uint argb)
	{
		return (byte)(argb >> 8);
	}

	public static byte B(uint argb)
	{
		return (byte)argb;
	}

	public static uint WithAlpha(uint argb, double op)
	{
		return (uint)((byte)Math.Round(Math.Max(0.0, Math.Min(1.0, op)) * 255.0) << 24) | (argb & 0xFFFFFF);
	}

	public static string F(double v)
	{
		return v.ToString("F2", Inv);
	}

	public static string Rgb(uint argb)
	{
		return FormattableString.Invariant($"{(float)(int)R(argb) / 255f:F3} {(float)(int)G(argb) / 255f:F3} {(float)(int)B(argb) / 255f:F3}");
	}

	public static string DashOp(LineStyles ls)
	{
		return ls switch
		{
			LineStyles.Dash => "[6 4] 0 d", 
			LineStyles.DashDot => "[8 3 2 3] 0 d", 
			LineStyles.LongDashDot => "[12 4 2 4] 0 d", 
			LineStyles.LongDashDotDot => "[14 4 2 4 2 4] 0 d", 
			_ => "", 
		};
	}

	internal static string DashOp(AnnotSpec spec) =>
		spec.ImportedPolylineStroke?.ActiveDashes(spec.LineStyle) is { Length: > 0 } dashes
			? "[" + string.Join(" ", dashes.Select(FormatDashLength)) + "] 0 d"
			: DashOp(spec.LineStyle);

	private static string FormatDashLength(float value)
	{
		string text = value.ToString("G9", Inv);
		int exponent = text.IndexOf('E');
		if (exponent < 0)
			return text;
		// The validated dash lengths are nonnegative and at most 10000.
		// Expand very small values because PDF numbers do not allow exponents.
		int decimalPlaces = -int.Parse(text.AsSpan(exponent + 1), Inv);
		return "0." + new string('0', decimalPlaces - 1) + text[..exponent].Replace(".", "");
	}

	public static ReadOnlySpan<float> DashLengths(LineStyles style) => style switch
	{
		LineStyles.Dash => [6f, 4f],
		LineStyles.DashDot => [8f, 3f, 2f, 3f],
		LineStyles.LongDashDot => [12f, 4f, 2f, 4f],
		LineStyles.LongDashDotDot => [14f, 4f, 2f, 4f, 2f, 4f],
		_ => []
	};

	public static (float x, float y) PtsToPdfPt(PdfPoint p, double pw, double ph, int rotation)
	{
		float num = (float)p.X;
		float num2 = (float)p.Y;
		return ((rotation % 4 + 4) % 4) switch
		{
			1 => (x: num2, y: num), 
			2 => (x: (float)pw - num, y: num2), 
			3 => (x: (float)pw - num2, y: (float)ph - num), 
			_ => (x: num, y: (float)ph - num2), 
		};
	}

	public static (float x, float y) PdfPtToPts(float xPdf, float yPdf, double pw, double ph, int rotation)
	{
		return ((rotation % 4 + 4) % 4) switch
		{
			1 => (x: yPdf, y: xPdf), 
			2 => (x: (float)pw - xPdf, y: yPdf), 
			3 => (x: (float)ph - yPdf, y: (float)pw - xPdf), 
			_ => (x: xPdf, y: (float)ph - yPdf), 
		};
	}

	public static PdfiumNative.FS_RECTF PtsToPdfRect(PdfPoint p1, PdfPoint p2, double pw, double ph, int rotation)
	{
		float num = (float)p1.X;
		float num2 = (float)p1.Y;
		float num3 = (float)p2.X;
		float num4 = (float)p2.Y;
		float val;
		float val2;
		float val3;
		float val4;
		switch ((rotation % 4 + 4) % 4)
		{
		case 1:
			val = num2;
			val2 = num;
			val3 = num4;
			val4 = num3;
			break;
		case 2:
			val = (float)pw - num;
			val2 = num2;
			val3 = (float)pw - num3;
			val4 = num4;
			break;
		case 3:
			val = (float)pw - num2;
			val2 = (float)ph - num;
			val3 = (float)pw - num4;
			val4 = (float)ph - num3;
			break;
		default:
			val = num;
			val2 = (float)ph - num2;
			val3 = num3;
			val4 = (float)ph - num4;
			break;
		}
		return new PdfiumNative.FS_RECTF
		{
			left = Math.Min(val, val3),
			bottom = Math.Min(val2, val4),
			right = Math.Max(val, val3),
			top = Math.Max(val2, val4)
		};
	}

	public static PdfiumNative.FS_RECTF BBox(float ax, float ay, float bx, float by)
	{
		float num = Math.Min(ax, bx);
		float num2 = Math.Max(ax, bx);
		float num3 = Math.Min(ay, by);
		float num4 = Math.Max(ay, by);
		if (num2 - num < 1f)
		{
			num2 = num + 1f;
		}
		if (num4 - num3 < 1f)
		{
			num4 = num3 + 1f;
		}
		return new PdfiumNative.FS_RECTF
		{
			left = num,
			bottom = num3,
			right = num2,
			top = num4
		};
	}

	public static string EllipsePath(float l, float b, float r, float t)
	{
		float num = (l + r) / 2f;
		float num2 = (b + t) / 2f;
		float num3 = (r - l) / 2f;
		float num4 = (t - b) / 2f;
		return $"{F(num + num3)} {F(num2)} m {F(num + num3)} {F(num2 + num4 * 0.5522848f)} {F(num + num3 * 0.5522848f)} {F(num2 + num4)} {F(num)} {F(num2 + num4)} c {F(num - num3 * 0.5522848f)} {F(num2 + num4)} {F(num - num3)} {F(num2 + num4 * 0.5522848f)} {F(num - num3)} {F(num2)} c {F(num - num3)} {F(num2 - num4 * 0.5522848f)} {F(num - num3 * 0.5522848f)} {F(num2 - num4)} {F(num)} {F(num2 - num4)} c {F(num + num3 * 0.5522848f)} {F(num2 - num4)} {F(num + num3)} {F(num2 - num4 * 0.5522848f)} {F(num + num3)} {F(num2)} c ";
	}

	public static string EllipseBezier(float cx, float cy, float rx, float ry)
	{
		return $"{F(cx + rx)} {F(cy)} m {F(cx + rx)} {F(cy + ry * 0.5522848f)} {F(cx + rx * 0.5522848f)} {F(cy + ry)} {F(cx)} {F(cy + ry)} c {F(cx - rx * 0.5522848f)} {F(cy + ry)} {F(cx - rx)} {F(cy + ry * 0.5522848f)} {F(cx - rx)} {F(cy)} c {F(cx - rx)} {F(cy - ry * 0.5522848f)} {F(cx - rx * 0.5522848f)} {F(cy - ry)} {F(cx)} {F(cy - ry)} c {F(cx + rx * 0.5522848f)} {F(cy - ry)} {F(cx + rx)} {F(cy - ry * 0.5522848f)} {F(cx + rx)} {F(cy)} c ";
	}

	public static string CirclePath(float cx, float cy, float rad)
	{
		return EllipseBezier(cx, cy, rad, rad);
	}

	public static string WavyPath(float x0, float y0, float x1, float y1, float amp)
	{
		double num = Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0));
		int num2 = Math.Max(8, (int)(num / 4.0));
		double num3 = Math.Atan2(y1 - y0, x1 - x0);
		double num4 = 0.0 - Math.Sin(num3);
		double num5 = Math.Cos(num3);
		StringBuilder stringBuilder = new StringBuilder();
		stringBuilder.Append(FormattableString.Invariant($"{F(x0)} {F(y0)} m "));
		for (int i = 1; i <= num2; i++)
		{
			double num6 = (double)i / (double)num2;
			double num7 = (double)x0 + (double)(x1 - x0) * num6;
			double num8 = (double)y0 + (double)(y1 - y0) * num6;
			double num9 = Math.Sin(num6 * Math.PI * (double)num2) * (double)amp;
			stringBuilder.Append(FormattableString.Invariant($"{F((float)(num7 + num4 * num9))} {F((float)(num8 + num5 * num9))} l "));
		}
		return stringBuilder.ToString();
	}

	public static string ArrowOps(float ex, float ey, float sx, float sy, float size, uint color, float width)
	{
		double num = Math.Atan2(ey - sy, ex - sx);
		double num2 = num + Math.PI * 5.0 / 6.0;
		double num3 = num - Math.PI * 5.0 / 6.0;
		StringBuilder stringBuilder = new StringBuilder();
		stringBuilder.Append(FormattableString.Invariant($"q {Rgb(color)} RG {width:F2} w 1 J 1 j "));
		stringBuilder.Append(FormattableString.Invariant($"{F(ex)} {F(ey)} m {F((float)((double)ex + Math.Cos(num2) * (double)size))} {F((float)((double)ey + Math.Sin(num2) * (double)size))} l "));
		stringBuilder.Append(FormattableString.Invariant($"{F(ex)} {F(ey)} m {F((float)((double)ex + Math.Cos(num3) * (double)size))} {F((float)((double)ey + Math.Sin(num3) * (double)size))} l S Q "));
		return stringBuilder.ToString();
	}

	public static (double a, double b, double c, double d, double e, double f) ImageCtm(double W, double H, double l, double bl, int rotation)
	{
		return ((rotation % 4 + 4) % 4) switch
		{
			1 => (a: 0.0, b: W, c: 0.0 - H, d: 0.0, e: l + H, f: bl), 
			2 => (a: 0.0 - W, b: 0.0, c: 0.0, d: 0.0 - H, e: l + W, f: bl + H), 
			3 => (a: 0.0, b: 0.0 - W, c: H, d: 0.0, e: l, f: bl + H), 
			_ => (a: W, b: 0.0, c: 0.0, d: H, e: l, f: bl), 
		};
	}
}
