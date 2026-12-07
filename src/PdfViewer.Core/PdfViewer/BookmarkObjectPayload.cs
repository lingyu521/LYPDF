using System;

namespace PdfViewer;

public sealed class BookmarkObjectPayload
{
	public byte[] Data { get; init; } = Array.Empty<byte>();

	public BookmarkObjectPayload Clone()
	{
		return new BookmarkObjectPayload
		{
			Data = (byte[])Data.Clone()
		};
	}
}
