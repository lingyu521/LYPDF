using System;
using System.IO;

namespace PdfViewer;

public sealed class PdfAssemblyLayerException(string reason, string sourceName, Exception? inner = null) : IOException(reason + " " + sourceName, inner)
{
	public string Reason { get; } = reason;

	public string SourceName { get; } = sourceName;
}
