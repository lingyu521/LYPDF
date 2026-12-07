using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace PdfViewer.Cad;

internal static partial class VectorPlotDpi
{
	private const int PrefixBytes = 4096;
	private const double PointsPerInch = 72.0;
	private const int MaxAutoCadPlotDpi = 4800;
	private const string PdfNumber = @"[+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)";

	internal readonly record struct Page(int Offset, int Length, bool Deflated, PdfRect MediaBox, double UserUnit)
	{
		internal int? ReadDpi(byte[] source)
		{
			if (!Deflated)
				return Detect(Encoding.ASCII.GetString(source, Offset, Math.Min(Length, PrefixBytes)), MediaBox, UserUnit);
			try
			{
				using var compressed = new MemoryStream(source, Offset, Length, writable: false);
				using var decoded = new ZLibStream(compressed, CompressionMode.Decompress);
				byte[] prefix = new byte[PrefixBytes];
				int length = decoded.ReadAtLeast(prefix, prefix.Length, false);
				return Detect(Encoding.ASCII.GetString(prefix, 0, length), MediaBox, UserUnit);
			}
			catch (InvalidDataException)
			{
				return null;
			}
		}
	}

	private static int? Detect(string prefix, PdfRect paper, double userUnit)
	{
		// AutoCAD's plotter establishes a page-wide device grid before the plot clip.
		// A transform inside a form, an image, or an individual drawing object is insufficient.
		Match header = PlotHeader().Match(prefix);
		if (!header.Success || !ReadNumber(header, "sx", out double sx) || !ReadNumber(header, "sy", out double sy) ||
			sx <= 0 || sx != sy || !ReadNumber(header, "w", out double width) || !ReadNumber(header, "h", out double height) ||
			!ReadNumber(header, "repeatW", out double repeatWidth) || !ReadNumber(header, "repeatH", out double repeatHeight) ||
			width <= 0 || height <= 0 || width != repeatWidth || height != repeatHeight ||
			!NearPageEdge(paper.X, 0) || !NearPageEdge(paper.Y, 0) ||
			!NearPageEdge(width * sx, paper.Width) || !NearPageEdge(height * sy, paper.Height))
			return null;

		double inferred = PointsPerInch / (sx * userUnit);
		double rounded = Math.Round(inferred);
		// Permit the decimal precision of emitted PDF operands without rounding an arbitrary scale to a DPI.
		return rounded is >= 1 and <= MaxAutoCadPlotDpi && Math.Abs(rounded - inferred) < 0.01 ? (int)rounded : null;
	}

	private static bool NearPageEdge(double actual, double expected) => Math.Abs(actual - expected) <= 1;

	private static bool ReadNumber(Match match, string group, out double value) =>
		double.TryParse(match.Groups[group].ValueSpan, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

	[GeneratedRegex("""
		\A \s* (?: q \s+ )?
		(?<sx>[0-9.]+) \s+ 0 \s+ 0 \s+ (?<sy>[0-9.]+) \s+ 0 \s+ 0 \s+ cm \s+ q \s+
		0 \s+ 0 \s+ m \s+ (?<w>[0-9]+) \s+ 0 \s+ l \s+ (?<repeatW>[0-9]+) \s+ (?<h>[0-9]+) \s+ l \s+
		0 \s+ (?<repeatH>[0-9]+) \s+ l \s+ 0 \s+ 0 \s+ l \s+ W \s+ n \s+
		0 \s+ 0 \s+ 0 \s+ RG \s+ 0 \s+ 0 \s+ 0 \s+ rg \s+ /DeviceGray \s+ CS \s+ /GT255 \s+ gs \s+
		(?: [0-9.]+ \s+ (?:w|j|J) \s+ | /OC \s+ /oc[0-9]+ \s+ BDC \s+ | q \s+ )*
		""" + "(?: (?:" + PdfNumber + @"\s+){6}cm\s+)? (?:" + PdfNumber + @"\s+){2}m\s+
		(?: (?:" + PdfNumber + @"\s+){2}l\s+ | (?:" + PdfNumber + @"\s+){6}c\s+ )+
		(?:h\s+)? (?:S|s|f\*?|B\*?|b\*?) (?:\s|\z)", RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
	private static partial Regex PlotHeader();
}
