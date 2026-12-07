using System;

namespace PdfViewer;

public sealed class RecentFileEntry
{
	public string Path { get; set; } = "";

	public DateTime LastOpenedUtc { get; set; }
}
