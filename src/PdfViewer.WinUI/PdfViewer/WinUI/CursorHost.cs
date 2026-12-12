using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;

namespace PdfViewer.WinUI;

public sealed class CursorHost : Grid
{
	public void SetCursor(InputCursor? cursor)
	{
		ProtectedCursor = cursor;
	}
}
