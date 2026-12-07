using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace PdfViewer.WinUI.Dialogs;

internal static class LocalScrollDialog
{
	internal static void Enable(ContentDialog dialog)
	{
		dialog.Opened += (ContentDialog _, ContentDialogOpenedEventArgs _) =>
		{
			Apply();
		};
		dialog.LayoutUpdated += (object? _, object _) =>
		{
			Apply();
		};
		void Apply()
		{
			if (dialog.Content is DependencyObject reference)
			{
				DependencyObject parent = VisualTreeHelper.GetParent(reference);
				while (parent != null && (object)parent != dialog)
				{
					if (parent is ScrollViewer scrollViewer)
					{
						scrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
						scrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
						scrollViewer.VerticalScrollMode = ScrollMode.Disabled;
						scrollViewer.HorizontalScrollMode = ScrollMode.Disabled;
					}
					parent = VisualTreeHelper.GetParent(parent);
				}
			}
		}
	}
}
