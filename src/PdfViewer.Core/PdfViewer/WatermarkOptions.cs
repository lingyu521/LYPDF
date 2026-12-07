using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PdfViewer;

public sealed record WatermarkOptions
{
	public string Text { get; init; } = "内部测试";

	public string FontFamily { get; init; } = "Microsoft YaHei";

	public double FontSize { get; init; } = 48.0;

	public uint Color { get; init; } = 4286611584u;

	public double Opacity { get; init; } = 0.25;

	public double Rotation { get; init; } = -30.0;

	public WatermarkAnchor Anchor { get; init; } = WatermarkAnchor.Center;

	public double Margin { get; init; } = 24.0;

	public double OffsetX { get; init; }

	public double OffsetY { get; init; }

	public bool Tile { get; init; }

	public double Gap { get; init; } = 72.0;

	public bool BehindContent { get; init; }

	public double ImageWidth { get; init; } = 180.0;

	public bool RelativeSize { get; init; }

	public double PageWidthPercent { get; init; } = 35.0;

	public string? SourceFileName { get; init; }

	public string Expand(int page, int total, string fileName)
	{
		return Text.Replace("{页码}", (page + 1).ToString()).Replace("{总页数}", total.ToString()).Replace("{文件名}", (SourceFileName == null) ? fileName : Path.GetFileNameWithoutExtension(SourceFileName))
			.Replace("{日期}", DateTime.Today.ToString("yyyy-MM-dd"));
	}

	public void Validate()
	{
		if (new double[9] { FontSize, Opacity, Rotation, Margin, OffsetX, OffsetY, Gap, ImageWidth, PageWidthPercent }.Any((double n) => !double.IsFinite(n)) || FontSize < 1.0 || FontSize > 500.0 || Opacity < 0.0 || Opacity > 1.0 || Margin < 0.0 || Gap < 8.0 || ImageWidth <= 0.0 || PageWidthPercent < 1.0 || PageWidthPercent > 100.0)
		{
			throw new ArgumentException("水印参数无效，请检查字号、透明度、间距和尺寸。");
		}
	}

	public static List<(double X, double Y)> Centers(double pageW, double pageH, double width, double height, WatermarkOptions options)
	{
		options.Validate();
		double num = options.Rotation * Math.PI / 180.0;
		double num2 = Math.Abs(width * Math.Cos(num)) + Math.Abs(height * Math.Sin(num));
		double num3 = Math.Abs(width * Math.Sin(num)) + Math.Abs(height * Math.Cos(num));
		List<(double, double)> list = new List<(double, double)>();
		if (options.Tile)
		{
			double num4 = num2 + options.Gap;
			double num5 = num3 + options.Gap;
			if (Math.Ceiling(pageW / num4) * Math.Ceiling(pageH / num5) > 2500.0)
			{
				throw new ArgumentException("水印平铺数量过多，请增加尺寸或间距。");
			}
			for (double num6 = num3 / 2.0 + options.Margin; num6 < pageH; num6 += num5)
			{
				for (double num7 = num2 / 2.0 + options.Margin; num7 < pageW; num7 += num4)
				{
					list.Add((num7 + options.OffsetX, num6 + options.OffsetY));
				}
			}
		}
		else
		{
			int num8 = (int)options.Anchor % 3;
			int num9 = (int)options.Anchor / 3;
			double num10 = num8 switch
			{
				0 => options.Margin + num2 / 2.0, 
				2 => pageW - options.Margin - num2 / 2.0, 
				_ => pageW / 2.0, 
			};
			double num11 = num9 switch
			{
				0 => options.Margin + num3 / 2.0, 
				2 => pageH - options.Margin - num3 / 2.0, 
				_ => pageH / 2.0, 
			};
			list.Add((num10 + options.OffsetX, num11 + options.OffsetY));
		}
		return list;
	}
}
