using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using ACadSharp;
using ACadSharp.Tables;
using ACadSharp.XData;
using Microsoft.Win32;
using PdfViewer.Cad;

namespace PdfViewer.Services.Cad;

internal sealed class CadFontResolver
{
	private readonly CadDocument _document;

	private readonly Dictionary<string, string> _installed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, TextStyle> _styles = new Dictionary<string, TextStyle>(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, CadFontMapping> _mappings = new Dictionary<string, CadFontMapping>(StringComparer.Ordinal);

	private readonly Dictionary<string, string> _fontPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, double> _heightFactors = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

	public IReadOnlyList<CadFontMapping> Mappings => _mappings.Values.ToArray();

	internal CadFontResolver(CadDocument document)
	{
		_document = document;
		ReadFonts(Registry.LocalMachine);
		ReadFonts(Registry.CurrentUser);
		TextStyle textStyle = AddStyle("LYPDF_Default_CN", "simsun.ttc", bold: false, italic: false);
		AddStyle("LYPDF_Default_EN", "arial.ttf", bold: false, italic: false);
		document.Header.CurrentTextStyleName = textStyle.Name;
	}

	internal TextStyle Resolve(CadTextEntity text)
	{
		bool flag = text.Text.EnumerateRunes().Any((Rune r) => IsCjk(r.Value));
		string text2 = StripSubset(text.FontName);
		string text3 = Normalize(text2);
		bool flag2 = _installed.TryGetValue(text3, out string value);
		if (!flag2)
		{
			string key = Regex.Replace(text3, "(psmt|mt)$", "", RegexOptions.IgnoreCase);
			flag2 = _installed.TryGetValue(key, out value);
		}
		string text4;
		if (flag2)
		{
			text4 = "PDF_" + CadExportService.SafeName(text2, 110);
		}
		else
		{
			text4 = (flag ? "LYPDF_Default_CN" : "LYPDF_Default_EN");
		}
		if (flag2)
		{
			value = Path.GetFileName(value);
		}
		else
		{
			value = (flag ? "simsun.ttc" : "arial.ttf");
		}
		if (text.Bold || text.Italic)
		{
			text4 = text4 + (text.Bold ? "_Bold" : "") + (text.Italic ? "_Italic" : "");
		}
		TextStyle textStyle = AddStyle(text4, value, text.Bold, text.Italic, text2, flag);
		string key2 = text.FontName + "\0" + flag + "\0" + textStyle.Name;
		_mappings.TryAdd(key2, new CadFontMapping(text.FontName, textStyle.Name, value, !flag2, flag, HeightFactor(textStyle)));
		return textStyle;
	}

	internal double HeightFactor(TextStyle style)
	{
		if (_heightFactors.TryGetValue(style.Name, out var value))
		{
			return value;
		}
		double num = 1.0;
		string text = FontPath(style.Filename);
		using PrivateFontCollection privateFontCollection = new PrivateFontCollection();
		if (File.Exists(text))
		{
			privateFontCollection.AddFontFile(text);
			if (privateFontCollection.Families.Length != 0)
			{
				using FontFamily fontFamily = privateFontCollection.Families[0];
				FontStyle style2 = (FontStyle)(0 | (style.TrueType.HasFlag(FontFlags.Bold) ? 1 : 0) | (style.TrueType.HasFlag(FontFlags.Italic) ? 2 : 0));
				if (!fontFamily.IsStyleAvailable(style2))
				{
					style2 = FontStyle.Regular;
				}
				using GraphicsPath graphicsPath = new GraphicsPath();
				graphicsPath.AddString("H", fontFamily, (int)style2, 1000f, PointF.Empty, StringFormat.GenericTypographic);
				num = (double)graphicsPath.GetBounds().Height / 1000.0;
			}
		}
		if (!double.IsFinite(num) || num < 0.1 || num > 2.0)
		{
			num = 1.0;
		}
		_heightFactors.Add(style.Name, num);
		return num;
	}

	private string FontPath(string file) => _fontPaths.GetValueOrDefault(Path.GetFileName(file))
		?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), file);

	private TextStyle AddStyle(string name, string file, bool bold, bool italic, string sourceFace = "", bool cjk = false)
	{
		if (_styles.TryGetValue(name, out TextStyle value))
		{
			return value;
		}
		value = new TextStyle(name)
		{
			Filename = file,
			Height = 0.0,
			Width = 1.0,
			TrueType = (bold ? FontFlags.Bold : FontFlags.Regular) | (italic ? FontFlags.Italic : FontFlags.Regular)
		};
		_document.TextStyles.Add(value);
		if (bold || italic)
			WriteStyledTypeface(value, sourceFace, cjk);
		_styles.Add(name, value);
		return value;
	}

	private void WriteStyledTypeface(TextStyle style, string sourceFace, bool cjk)
	{
		string file = FontPath(style.Filename);
		if (!File.Exists(file))
			return;

		using var fonts = new PrivateFontCollection();
		fonts.AddFontFile(file);
		FontFamily[] families = fonts.Families;
		try
		{
			string requested = Normalize(sourceFace);
			FontFamily? family = families.FirstOrDefault(candidate => Normalize(candidate.GetName(0x0409)) == requested ||
				Normalize(candidate.Name) == requested) ?? families.FirstOrDefault();
			if (family == null)
				return;

			string typeface = family.GetName(0x0409);
			// DWG and DXF both use the ACAD font record. The charset is stored above the pitch/family byte.
			const int boldBit = 1 << 25;
			const int italicBit = 1 << 24;
			int flags = (cjk ? 134 << 8 : 34) |
				(style.TrueType.HasFlag(FontFlags.Bold) ? boldBit : 0) |
				(style.TrueType.HasFlag(FontFlags.Italic) ? italicBit : 0);
			style.ExtendedData.Add("ACAD", new ExtendedData([new ExtendedDataString(typeface), new ExtendedDataInteger32(flags)]));
		}
		finally
		{
			foreach (FontFamily family in families)
				family.Dispose();
		}
	}

	private void ReadFonts(RegistryKey root)
	{
		using RegistryKey registryKey = root.OpenSubKey("SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\Fonts");
		if (registryKey == null)
		{
			return;
		}
		string[] valueNames = registryKey.GetValueNames();
		foreach (string text in valueNames)
		{
			if (!(registryKey.GetValue(text) is string text2) || string.IsNullOrWhiteSpace(text2))
			{
				continue;
			}
			string extension = Path.GetExtension(text2);
			if (!extension.Equals(".ttf", StringComparison.OrdinalIgnoreCase) && !extension.Equals(".ttc", StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			string text3 = (Path.IsPathRooted(text2) ? text2 : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), text2));
			if (File.Exists(text3))
			{
				_fontPaths.TryAdd(Path.GetFileName(text2), text3);
				string[] array = Regex.Replace(text, "\\s*\\([^)]*\\)\\s*$", "").Split('&', StringSplitOptions.TrimEntries);
				foreach (string text4 in array)
				{
					_installed.TryAdd(Normalize(text4), text2);
				}
				_installed.TryAdd(Normalize(Path.GetFileNameWithoutExtension(text2)), text2);
			}
		}
	}

	internal static string StripSubset(string value)
	{
		return Regex.Replace(value ?? "", "^[A-Z]{6}\\+", "");
	}

	private static string Normalize(string text)
	{
		return string.Concat(text.Where(char.IsLetterOrDigit)).ToLowerInvariant();
	}

	internal static bool IsCjk(int c) => c is
		(>= 11904 and <= 40959) or (>= 44032 and <= 55215) or
		(>= 63744 and <= 64255) or (>= 65280 and <= 65519) or
		(>= 131072 and <= 205743);
}
