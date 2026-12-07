using System;

namespace PdfViewer;

public sealed class PdfTextFontException(string reason, string characters) : InvalidOperationException(reason)
{
	public string Characters { get; } = characters;
}
