using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace PdfViewer.WinUI.Dialogs;

internal static class DialogChoiceAlignment
{
	internal static void Apply(DependencyObject root)
	{
		if ((root is CheckBox || root is RadioButton))
		{
			ContentControl contentControl = (ContentControl)root;
			if (contentControl.VerticalContentAlignment != VerticalAlignment.Center)
			{
				contentControl.VerticalContentAlignment = VerticalAlignment.Center;
			}
			Thickness padding = contentControl.Padding;
			double left = ((contentControl.Content == null) ? padding.Left : Math.Max(8.0, padding.Left));
			Thickness thickness = new Thickness(left, 0.0, padding.Right, 0.0);
			if (!padding.Equals(thickness))
			{
				contentControl.Padding = thickness;
			}
			if (contentControl.Content is FrameworkElement { VerticalAlignment: not VerticalAlignment.Center } frameworkElement)
			{
				frameworkElement.VerticalAlignment = VerticalAlignment.Center;
			}
		}
		for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
		{
			Apply(VisualTreeHelper.GetChild(root, i));
		}
	}
}
