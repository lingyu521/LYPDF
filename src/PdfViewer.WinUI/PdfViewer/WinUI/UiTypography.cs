using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace PdfViewer.WinUI;

internal static class UiTypography
{
	internal static double Body => (double)Application.Current.Resources["UiBodyFontSize"];

	internal static double Compact => (double)Application.Current.Resources["UiCompactFontSize"];

	internal static double Caption => (double)Application.Current.Resources["UiCaptionFontSize"];

	internal static double DialogTitle => (double)Application.Current.Resources["UiDialogTitleFontSize"];

	internal static void ApplyDialogCommands(DependencyObject root)
	{
		if (root is Button { Name: "PrimaryButton" or "SecondaryButton" or "CloseButton" } button)
		{
			if (Math.Abs(button.FontSize - Compact) > 0.01)
			{
				button.FontSize = Compact;
			}
			FontFamily fontFamily = (FontFamily)Application.Current.Resources["UiFontFamily"];
			if (button.FontFamily.Source != fontFamily.Source)
			{
				button.FontFamily = fontFamily;
			}
		}
		for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
		{
			ApplyDialogCommands(VisualTreeHelper.GetChild(root, i));
		}
	}
}
