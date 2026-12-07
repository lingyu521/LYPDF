namespace PdfViewer;

public sealed class BookmarkRootPayload
{
	internal byte[] Data { get; }

	internal BookmarkRootPayload(byte[] data)
	{
		Data = (byte[])data.Clone();
	}
}
