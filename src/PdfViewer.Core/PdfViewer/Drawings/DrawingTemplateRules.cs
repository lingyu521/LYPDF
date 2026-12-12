using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PdfViewer.Drawings;

public static class DrawingTemplateRules
{
	public const double PointsPerMm = 2.834645669291339;

	public static DrawingInfoTemplate CreateFieldTemplate(RegionBookmarkPage referencePage, DrawingTemplatePaper definitionPaper, IReadOnlyList<(string Key, string Name, PdfRect Region, bool Required, bool SingleLine, string Pattern)> fields, string name, PdfRect? revisionHistoryDisplay = null, bool newestFirst = true, string firstRevision = "", string revisionFieldKey = "revision")
	{
		ArgumentNullException.ThrowIfNull(definitionPaper, "definitionPaper");
		ArgumentNullException.ThrowIfNull(fields, "fields");
		if (!referencePage.IsValid)
		{
			throw new InvalidDataException("Invalid drawing template reference paper.");
		}
		PdfRect page = new PdfRect(0.0, 0.0, referencePage.DisplayWidth, referencePage.DisplayHeight);
		if (fields.Any(((string Key, string Name, PdfRect Region, bool Required, bool SingleLine, string Pattern) f) => !Inside(f.Region, page)))
		{
			throw new InvalidDataException("Every selected drawing field must lie inside the reference page.");
		}
		if (revisionHistoryDisplay.HasValue)
		{
			PdfRect valueOrDefault = revisionHistoryDisplay.GetValueOrDefault();
			if (!Inside(valueOrDefault, page))
			{
				throw new InvalidDataException("Revision history region lies outside the page.");
			}
		}
		DrawingInfoTemplate drawingInfoTemplate = new DrawingInfoTemplate
		{
			Name = name,
			DefinitionPaper = definitionPaper,
			Fields = fields.Select(((string Key, string Name, PdfRect Region, bool Required, bool SingleLine, string Pattern) f) => new DrawingInfoField(f.Key, f.Name, Local(f.Region), f.Required, f.SingleLine, f.Pattern)).ToArray()
		};
		object revisionHistory;
		if (revisionHistoryDisplay.HasValue)
		{
			PdfRect valueOrDefault2 = revisionHistoryDisplay.GetValueOrDefault();
			revisionHistory = new DrawingRevisionHistoryTemplate(Local(valueOrDefault2), revisionFieldKey, newestFirst, firstRevision);
		}
		else
		{
			revisionHistory = null;
		}
		drawingInfoTemplate = drawingInfoTemplate with { RevisionHistory = (DrawingRevisionHistoryTemplate?)revisionHistory };
		Validate(drawingInfoTemplate);
		return drawingInfoTemplate;
		PdfRect Local(PdfRect region)
		{
			return ToMm(new PdfRect(region.X - page.Width, region.Y - page.Height, region.Width, region.Height));
		}
	}

	public static PdfRect ToMm(PdfRect r)
	{
		return new PdfRect(r.X / 2.834645669291339, r.Y / 2.834645669291339, r.Width / 2.834645669291339, r.Height / 2.834645669291339);
	}

	public static PdfRect ToPoints(PdfRect r)
	{
		return new PdfRect(r.X * 2.834645669291339, r.Y * 2.834645669291339, r.Width * 2.834645669291339, r.Height * 2.834645669291339);
	}

	public static PdfRect AtCorner(PdfRect mm, PdfPoint corner)
	{
		PdfRect pdfRect = ToPoints(mm);
		return new PdfRect(corner.X + pdfRect.X, corner.Y + pdfRect.Y, pdfRect.Width, pdfRect.Height);
	}

	public static bool Inside(PdfRect r, PdfRect container)
	{
		if (r.Width > 0.0 && r.Height > 0.0 && r.X >= container.X - 0.2 && r.Y >= container.Y - 0.2 && r.X + r.Width <= container.X + container.Width + 0.2)
		{
			return r.Y + r.Height <= container.Y + container.Height + 0.2;
		}
		return false;
	}

	private static bool Finite(PdfRect r)
	{
		return new double[4] { r.X, r.Y, r.Width, r.Height }.All(double.IsFinite);
	}

	public static void Validate(DrawingInfoTemplate t)
	{
		bool flag = t == null || t.SchemaVersion != 4 || !Guid.TryParseExact(t.Id, "N", out var _) || t.Revision < 1 || string.IsNullOrWhiteSpace(t.Name) || t.Name.Length > 120 || t.Fields == null;
		int num;
		if (!flag)
		{
			num = t.Fields.Length;
			bool flag2 = ((num < 1 || num > 32));
			flag = flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Unsupported drawing template. Redefine the template using schema 4.");
		}
		DrawingTemplatePaper definitionPaper = t.DefinitionPaper;
		flag = (object)definitionPaper != null;
		if (flag)
		{
			bool flag2 = string.IsNullOrWhiteSpace(definitionPaper.PaperId) || definitionPaper.PaperId.Length > 120 || new double[5] { definitionPaper.WidthMm, definitionPaper.HeightMm, definitionPaper.VisibleWidthMm, definitionPaper.VisibleHeightMm, definitionPaper.UserUnit }.Any((double v) => !double.IsFinite(v) || v <= 0.0);
			if (!flag2)
			{
				bool flag3;
				switch (definitionPaper.Rotation)
				{
				case 0:
				case 90:
				case 180:
				case 270:
					flag3 = true;
					break;
				default:
					flag3 = false;
					break;
				}
				flag2 = !flag3;
			}
			flag = flag2 || definitionPaper.UserUnit > 75000.0;
		}
		if (flag)
		{
			throw new InvalidDataException("Invalid drawing template reference paper.");
		}
		HashSet<string> hashSet = new HashSet<string>(StringComparer.Ordinal);
		double num2 = 0.0;
		DrawingInfoField[] fields = t.Fields;
		for (num = 0; num < fields.Length; num++)
		{
			DrawingInfoField drawingInfoField = fields[num];
			if (drawingInfoField == null || drawingInfoField.Key == null || !Regex.IsMatch(drawingInfoField.Key, "^[A-Za-z][A-Za-z0-9_]{0,39}$", RegexOptions.CultureInvariant) || drawingInfoField.Key == "page" || !hashSet.Add(drawingInfoField.Key) || string.IsNullOrWhiteSpace(drawingInfoField.Name) || drawingInfoField.Name.Length > 80 || !IsValidFieldRegion(drawingInfoField.RegionFromCornerMm) || drawingInfoField.Pattern == null || drawingInfoField.Pattern.Length > 256)
			{
				throw new InvalidDataException("Invalid, duplicate or out-of-range drawing field.");
			}
			num2 += drawingInfoField.RegionFromCornerMm.Width * drawingInfoField.RegionFromCornerMm.Height;
			if (drawingInfoField.Pattern.Length > 0)
			{
				new Regex(drawingInfoField.Pattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(50L));
			}
		}
		DrawingRevisionHistoryTemplate revisionHistory = t.RevisionHistory;
		if ((object)revisionHistory != null)
		{
			PdfRect regionFromCornerMm = revisionHistory.RegionFromCornerMm;
			flag = !IsValidFieldRegion(regionFromCornerMm);
			if (!flag)
			{
				double width = regionFromCornerMm.Width;
				bool flag3 = ((width <= 0.0 || width > 400.0));
				flag = flag3;
			}
			bool flag2 = flag;
			if (!flag2)
			{
				double width = regionFromCornerMm.Height;
				bool flag3 = ((width <= 0.0 || width > 1000.0));
				flag2 = flag3;
			}
			if (flag2 || !hashSet.Contains(revisionHistory.RevisionFieldKey) || revisionHistory.FirstRevision == null || revisionHistory.FirstRevision.Length > 16 || (revisionHistory.FirstRevision.Length > 0 && !DrawingRevisionHistory.TryOrdinal(revisionHistory.FirstRevision, out string _, out num, out int _)))
			{
				throw new InvalidDataException("Invalid revision history region, revision field or first revision.");
			}
			num2 += regionFromCornerMm.Width * regionFromCornerMm.Height;
		}
		if (num2 > 4000000.0)
		{
			throw new InvalidDataException("Drawing field regions exceed their physical-area budget.");
		}
	}

	public static bool IsValidFieldRegion(PdfRect r)
	{
		if (Finite(r) && Math.Abs(r.X) <= 6000.0 && Math.Abs(r.Y) <= 6000.0)
		{
			double width = r.Width;
			if (width > 0.0 && width <= 1000.0)
			{
				width = r.Height;
				if (width > 0.0 && width <= 1000.0)
				{
					return r.Width * r.Height <= 400000.0;
				}
			}
		}
		return false;
	}

	public static void ValidateFormat(string format, IEnumerable<string> keys)
	{
		bool flag = format == null;
		if (!flag)
		{
			int length = format.Length;
			bool flag2 = ((length < 1 || length > 512));
			flag = flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Invalid drawing title format.");
		}
		HashSet<string> known = keys.Append("page").ToHashSet(StringComparer.Ordinal);
		string text = Regex.Replace(format, "\\{([A-Za-z][A-Za-z0-9_]*)\\}", (Match match) =>
		{
			if (!known.Contains(match.Groups[1].Value))
			{
				throw new InvalidDataException("Unknown drawing format field: " + match.Value);
			}
			return "";
		});
		if (text.Contains('{') || text.Contains('}'))
		{
			throw new InvalidDataException("Unbalanced drawing format tokens.");
		}
	}

	public static string Format(string format, IReadOnlyDictionary<string, string> fields, int page)
	{
		ValidateFormat(format, fields.Keys);
		string text = Regex.Replace(format, "\\{([A-Za-z][A-Za-z0-9_]*)\\}", (Match m) => (!(m.Groups[1].Value == "page")) ? fields[m.Groups[1].Value] : page.ToString(CultureInfo.InvariantCulture)).Trim();
		if (text.Length > 1024)
		{
			throw new InvalidDataException("Drawing bookmark title exceeds 1024 characters.");
		}
		return text;
	}

	public static string Fingerprint(DrawingInfoTemplate t)
	{
		return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(t, new JsonSerializerOptions
		{
			IncludeFields = true
		})));
	}
}
