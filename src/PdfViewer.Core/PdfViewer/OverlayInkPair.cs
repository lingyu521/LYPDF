namespace PdfViewer;

public sealed record OverlayInkPair(byte[] A, int WidthA, int HeightA, byte[] B, int WidthB, int HeightB)
{
	public long Bytes => A.LongLength + B.LongLength;
}
