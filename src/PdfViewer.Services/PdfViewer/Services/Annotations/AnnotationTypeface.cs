using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using PdfViewer.Annotations;

namespace PdfViewer.Services.Annotations;

// Make font substitution explicit before measuring, outlining or entering
// RichEdit. GDI+ and DirectWrite otherwise select different Chinese faces.
public static class AnnotationTypeface
{
	public static TextFormatRun Primary(AnnotSpec spec)
	{
		var first = AnnotationTextRuns.Primary(spec);
		string family = Family(first.FontFamily);
		if (!string.IsNullOrEmpty(spec.Text) && AnnotationTextRuns.IsCjk(spec.Text[0]) &&
			family != ChineseFallback.Value && EditableFontProvider.GlyphIndices(family, spec.Text[..1]) is [ushort.MaxValue])
			family = ChineseFallback.Value;
		return first with { FontFamily = family };
	}

	public static string Family(string requested)
	{
		if (Available(requested)) return requested;
		if (Available(TextOutlineProvider.DefaultFontFamily)) return TextOutlineProvider.DefaultFontFamily;
		return ChineseFallback.Value;
	}

	private static readonly Lazy<string> ChineseFallback = new(() =>
		new[] { "Microsoft YaHei", "SimSun", "SimHei", "Microsoft JhengHei" }.FirstOrDefault(Available)
			?? FontFamily.GenericSansSerif.Name);

	private static bool Available(string name)
	{
		if (string.IsNullOrWhiteSpace(name)) return false;
		try
		{
			using var family = new FontFamily(name);
			return family.IsStyleAvailable(FontStyle.Regular);
		}
		catch (ArgumentException) { return false; }
	}

	public static List<TextFormatRun> Resolve(AnnotSpec spec) => Resolve(spec, out _);

	internal static List<TextFormatRun> Resolve(AnnotSpec spec, out bool substituted)
	{
		substituted = false;
		var result = new List<TextFormatRun>();
		var families = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (var run in AnnotationTextRuns.Expand(spec))
		{
			string original = run.FontFamily ?? "";
			if (!families.TryGetValue(original, out var family))
				families[original] = family = Family(original);
			var effective = run with { FontFamily = family };
			substituted |= family != original;
			string value = spec.Text!.Substring(run.Start, run.Length);
			if (value.Any(AnnotationTextRuns.IsCjk) && family != ChineseFallback.Value &&
				EditableFontProvider.GlyphIndices(family, value) is { } glyphs && Array.IndexOf(glyphs, ushort.MaxValue) >= 0)
			{
				foreach (var span in AnnotationTextRuns.SubstituteMissing(spec.Text, effective, glyphs, ChineseFallback.Value))
				{
					substituted |= span.FontFamily != family;
					result.Add(span);
				}
			}
			else result.Add(effective);
		}
		return result;
	}
}
