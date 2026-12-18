using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;

namespace PdfViewer.WinUI;

public sealed class CursorHost : Grid
{
	internal InputCursor? CurrentCursor => ProtectedCursor;

	public void SetCursor(InputCursor? cursor)
	{
		ProtectedCursor = cursor;
	}
}
