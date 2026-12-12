using System;
using System.Linq;
using System.IO;
using System.Drawing;
using System.Drawing.Text;
using PdfViewer.Annotations;

namespace PdfViewer.Services.Annotations;

public static class TextLineGlyphProvider
{
	private static readonly Lazy<TextLineGlyph> DefaultGlyph = new(() => Make(TextLinePattern.DefaultLabel));

	public static TextLinePattern Default => new(TextLinePattern.DefaultLabel, TextLinePattern.DefaultSpacingPt,
		false, TextLinePattern.DefaultFontPt, DefaultGlyph.Value);

	public const string BundledFamily = "Sarasa Fixed SC";
	private static readonly Lazy<PrivateFontCollection> BundledFonts = new(() =>
	{
		var fonts = new PrivateFontCollection();
		try
		{
			fonts.AddFontFile(Path.Combine(AppContext.BaseDirectory, "Resources", "Fonts", "SarasaFixedSC.ttc"));
			return fonts;
		}
		catch { fonts.Dispose(); throw; }
	});

	public static TextLineGlyph Make(string label) => Make(label, BundledFamily);

	public static TextLineGlyph Make(string label, string family)
	{
		if (!TextLinePattern.ValidLabel(label)) throw new ArgumentException("Invalid text line label.", nameof(label));
		const float em = 64;
		TextOutline? outline;
		if (family == BundledFamily)
		{
			var fonts = BundledFonts.Value;
			lock (fonts)
			{
				using var face = new FontFamily(BundledFamily, fonts);
				outline = TextOutlineProvider.Get(label, face, em);
			}
		}
		else outline = TextOutlineProvider.Get(label, family, em);
		if (outline == null) throw new ArgumentException("Cannot outline the text line label.", nameof(label));
		double middle = (outline.MinY + outline.MaxY) / 2;
		return new(family, outline.Width / em, outline.Height / em, outline.Polys.Select(contour =>
			contour.Select(p => new PdfPoint((p.X - outline.MinX) / em, (p.Y - middle) / em)).ToList()).ToList());
	}
}
