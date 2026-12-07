using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace PdfViewer.WinUI.Dialogs;

internal sealed class DrawingTableCheckBox : CheckBox
{
	protected override void OnPointerPressed(PointerRoutedEventArgs e)
	{
		base.OnPointerPressed(e);
		e.Handled = true;
	}

	protected override void OnPointerReleased(PointerRoutedEventArgs e)
	{
		base.OnPointerReleased(e);
		e.Handled = true;
	}

	protected override void OnTapped(TappedRoutedEventArgs e)
	{
		base.OnTapped(e);
		e.Handled = true;
	}

	protected override void OnDoubleTapped(DoubleTappedRoutedEventArgs e)
	{
		base.OnDoubleTapped(e);
		e.Handled = true;
	}
}
