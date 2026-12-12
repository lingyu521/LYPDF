using System;
using System.Collections.Generic;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace PdfViewer.WinUI.Dialogs;

internal static class DrawingColumnSizing
{
	internal static double Fit(Control table, string header, IEnumerable<string> values, double minimum, double maximum)
	{
		TextBlock textBlock = new TextBlock
		{
			FontFamily = table.FontFamily,
			FontSize = table.FontSize,
			FontWeight = FontWeights.SemiBold,
			Text = header
		};
		textBlock.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
		double num = textBlock.DesiredSize.Width + 24.0;
		textBlock.FontWeight = FontWeights.Normal;
		foreach (string value in values)
		{
			textBlock.Text = ((value.Length > 1024) ? value.Substring(0, 1024) : value);
			textBlock.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
			num = Math.Max(num, textBlock.DesiredSize.Width + 22.0);
			if (num >= maximum)
			{
				break;
			}
		}
		return Math.Clamp(Math.Ceiling(num), minimum, maximum);
	}
}
