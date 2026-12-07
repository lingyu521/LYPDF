using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PdfViewer;

public sealed record HeaderFooterOptions
{
	public string HeaderLeft { get; init; } = "";

	public string HeaderCenter { get; init; } = "";

	public string HeaderRight { get; init; } = "";

	public string FooterLeft { get; init; } = "";

	public string FooterCenter { get; init; } = "{page}";

	public string FooterRight { get; init; } = "";

	public string FontFamily { get; init; } = "Microsoft YaHei";

	public double FontSize { get; init; } = 10.0;

	public uint Color { get; init; } = 4282400832u;

	public double Opacity { get; init; } = 1.0;

	public double HorizontalMargin { get; init; } = 24.0;

	public double VerticalMargin { get; init; } = 24.0;

	public int FirstPage { get; init; } = 1;

	public int StartNumber { get; init; } = 1;

	public HeaderFooterNumberStyle NumberStyle { get; init; }

	public HeaderFooterParity Parity { get; init; }

	public bool ReplaceExisting { get; init; } = true;

	public string? SourceFileName { get; init; }

	public IReadOnlyList<string> Templates => [HeaderLeft,HeaderCenter,HeaderRight,FooterLeft,FooterCenter,FooterRight ];

	public void Validate(int pageCount)
	{
		bool flag = pageCount < 1 || FirstPage < 1 || FirstPage > pageCount || StartNumber < 1 || StartNumber > 1000000 || !double.IsFinite(FontSize);
		if (!flag)
		{
			double fontSize = FontSize;
			bool flag2 = ((fontSize < 1.0 || fontSize > 200.0));
			flag = flag2;
		}
		bool flag3 = flag || !double.IsFinite(Opacity);
		if (!flag3)
		{
			double fontSize = Opacity;
			bool flag2 = ((fontSize < 0.0 || fontSize > 1.0));
			flag3 = flag2;
		}
		bool flag4 = flag3 || !double.IsFinite(HorizontalMargin);
		if (!flag4)
		{
			double fontSize = HorizontalMargin;
			bool flag2 = ((fontSize < 0.0 || fontSize > 2000.0));
			flag4 = flag2;
		}
		bool flag5 = flag4 || !double.IsFinite(VerticalMargin);
		if (!flag5)
		{
			double fontSize = VerticalMargin;
			bool flag2 = ((fontSize < 0.0 || fontSize > 2000.0));
			flag5 = flag2;
		}
		if (flag5 || string.IsNullOrWhiteSpace(FontFamily) || !Enum.IsDefined(NumberStyle) || !Enum.IsDefined(Parity))
		{
			throw new ArgumentException("页眉页脚参数无效，请检查页码、字号、透明度和边距。");
		}
		if (Templates.All(string.IsNullOrWhiteSpace))
		{
			throw new ArgumentException("请填写至少一处页眉、页脚或页码。");
		}
		foreach (string template in Templates)
		{
			if (template.Length > 2000)
			{
				throw new ArgumentException("单处页眉页脚文字不能超过 2000 字符。");
			}
			foreach (Match item in Regex.Matches(template, "\\{([^{}]+)\\}"))
			{
				switch (item.Groups[1].Value)
				{
				case "date":
				case "file":
				case "page":
				case "日期":
				case "页码":
				case "总页数":
				case "文件名":
				case "pages":
					flag5 = true;
					break;
				default:
					flag5 = false;
					break;
				}
				if (!flag5)
				{
					throw new ArgumentException("页眉页脚模板含未知占位符：" + item.Value);
				}
			}
		}
	}

	public int[] FilterPages(IEnumerable<int> pages, int pageCount)
	{
		Validate(pageCount);
		int[] source = pages.Distinct().Order().ToArray();
		if (source.Any((int p) => p < 0 || p >= pageCount))
		{
			throw new ArgumentOutOfRangeException("pages");
		}
		return source.Where((int p) => p + 1 >= FirstPage && (Parity == HeaderFooterParity.All || (p + 1) % 2 == 1 == (Parity == HeaderFooterParity.Odd))).ToArray();
	}

	public string Expand(string template, int pageIndex, int pageCount, string fileName, DateTime? date = null)
	{
		Validate(pageCount);
		int number = checked(StartNumber + pageIndex - FirstPage + 1);
		if (pageIndex < FirstPage - 1 || pageIndex >= pageCount)
		{
			throw new ArgumentOutOfRangeException("pageIndex");
		}
		string newValue = FormatNumber(number, NumberStyle);
		string newValue2 = FormatNumber(checked(StartNumber + pageCount - FirstPage), NumberStyle);
		string newValue3 = (date ?? DateTime.Today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
		return template.Replace("{page}", newValue).Replace("{页码}", newValue).Replace("{pages}", newValue2)
			.Replace("{总页数}", newValue2)
			.Replace("{file}", fileName)
			.Replace("{文件名}", fileName)
			.Replace("{date}", newValue3)
			.Replace("{日期}", newValue3);
	}

	public static string FormatNumber(int number, HeaderFooterNumberStyle style)
	{
		if (number < 1)
		{
			throw new ArgumentOutOfRangeException("number");
		}
		if (style == HeaderFooterNumberStyle.Decimal)
		{
			return number.ToString(CultureInfo.InvariantCulture);
		}
		StringBuilder stringBuilder = new StringBuilder();
		if ((uint)(style - 3) <= 1u)
		{
			while (number > 0)
			{
				number--;
				stringBuilder.Insert(0, (char)(65 + number % 26));
				number /= 26;
			}
		}
		else
		{
			if (number > 3999)
			{
				throw new ArgumentException("罗马页码最多支持 3999，请改用数字或字母格式。");
			}
			(int, string)[] array = new (int, string)[13]
			{
				(1000, "M"),
				(900, "CM"),
				(500, "D"),
				(400, "CD"),
				(100, "C"),
				(90, "XC"),
				(50, "L"),
				(40, "XL"),
				(10, "X"),
				(9, "IX"),
				(5, "V"),
				(4, "IV"),
				(1, "I")
			};
			for (int i = 0; i < array.Length; i++)
			{
				(int, string) tuple = array[i];
				while (number >= tuple.Item1)
				{
					stringBuilder.Append(tuple.Item2);
					number -= tuple.Item1;
				}
			}
		}
		if ((style != HeaderFooterNumberStyle.LowerRoman && style != HeaderFooterNumberStyle.LowerLetters))
		{
			return stringBuilder.ToString();
		}
		return stringBuilder.ToString().ToLowerInvariant();
	}

	public WatermarkOptions Placement(int position)
	{
		WatermarkOptions watermarkOptions = new WatermarkOptions
		{
			FontFamily = FontFamily,
			FontSize = FontSize,
			Color = Color,
			Opacity = Opacity,
			Rotation = 0.0
		};
		watermarkOptions = watermarkOptions with { Anchor = position switch
		{
			0 => WatermarkAnchor.TopLeft, 
			1 => WatermarkAnchor.TopCenter, 
			2 => WatermarkAnchor.TopRight, 
			3 => WatermarkAnchor.BottomLeft, 
			4 => WatermarkAnchor.BottomCenter, 
			5 => WatermarkAnchor.BottomRight, 
			_ => throw new ArgumentOutOfRangeException("position"), 
		} };
		watermarkOptions = watermarkOptions with { Margin = HorizontalMargin };
		watermarkOptions = watermarkOptions with { OffsetY = ((position < 3) ? (VerticalMargin - HorizontalMargin) : (HorizontalMargin - VerticalMargin)) };
		return watermarkOptions;
	}
}
