namespace PdfViewer;

public sealed record PdfSignatureWidget(int Page, int AnnotationIndex, string FieldName, double Left, double Top, double Right, double Bottom, bool Hidden)
{
	public bool Contains(double x, double y)
	{
		if (!Hidden && Right > Left && Bottom > Top && x >= Left && x <= Right && y >= Top)
		{
			return y <= Bottom;
		}
		return false;
	}
}
