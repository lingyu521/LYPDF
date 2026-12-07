using System;
using System.IO;

namespace PdfViewer;

public sealed class RecentItemVm
{
	public string Path { get; init; } = "";

	public string FileName { get; init; } = "";

	public string Folder { get; init; } = "";

	public string TimeText { get; init; } = "";

	public string SizeText { get; init; } = "";

	public static RecentItemVm From(RecentFileEntry e, DateTime? nowUtc = null)
	{
		string text;
		string fullPath;
		try
		{
			text = System.IO.Path.GetFileName(e.Path);
			fullPath = System.IO.Path.GetDirectoryName(e.Path) ?? "";
		}
		catch
		{
			text = e.Path;
			fullPath = "";
		}
		return new RecentItemVm
		{
			Path = (e.Path ?? ""),
			FileName = (string.IsNullOrEmpty(text) ? (e.Path ?? "") : text),
			Folder = RecentDisplay.ShortenFolder(fullPath),
			TimeText = RecentDisplay.DescribeTime(e.LastOpenedUtc, nowUtc)
		};
	}
}
