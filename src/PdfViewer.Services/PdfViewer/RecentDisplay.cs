using System;

namespace PdfViewer;

public static class RecentDisplay
{
	public static string DescribeTime(DateTime lastOpenedUtc, DateTime? nowUtc = null)
	{
		TimeSpan timeSpan = (nowUtc ?? DateTime.UtcNow) - lastOpenedUtc;
		if (timeSpan < TimeSpan.Zero)
		{
			return "刚刚";
		}
		if (timeSpan.TotalMinutes < 1.0)
		{
			return "刚刚";
		}
		if (timeSpan.TotalMinutes < 60.0)
		{
			return $"{(int)timeSpan.TotalMinutes} 分钟前";
		}
		if (timeSpan.TotalHours < 24.0)
		{
			return $"{(int)timeSpan.TotalHours} 小时前";
		}
		if (timeSpan.TotalDays < 7.0)
		{
			return $"{(int)timeSpan.TotalDays} 天前";
		}
		return lastOpenedUtc.ToLocalTime().ToString("yyyy-MM-dd");
	}

	private static readonly string[] SizeUnits = ["B", "KiB", "MiB", "GiB", "TiB", "PiB", "EiB"];

	public static string DescribeSize(long bytes)
	{
		double value = bytes;
		int unit = 0;
		while (value >= 1024 && unit < SizeUnits.Length - 1)
		{
			value /= 1024;
			unit++;
		}
		return $"{value:0.##} {SizeUnits[unit]}";
	}

	public static string ShortenFolder(string? fullPath)
	{
		if (string.IsNullOrWhiteSpace(fullPath))
		{
			return "";
		}
		string[] array = fullPath.Split(new char[2] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
		if (array.Length == 0)
		{
			return fullPath;
		}
		if (array.Length <= 3)
		{
			return string.Join("\\", array);
		}
		return array[0] + "\\…\\" + array[^2] + "\\" + array[^1];
	}
}
