using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace PdfViewer.WinUI;

public sealed class ToolbarFlowPanel : Panel
{
	private ToolbarFlowLayout.Result? _measuredLayout;

	internal bool BalancePair { get; init; }

	public static readonly DependencyProperty OrientationProperty = DependencyProperty.Register("Orientation", typeof(Orientation), typeof(ToolbarFlowPanel), new PropertyMetadata(Orientation.Horizontal, Changed));

	public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register("Spacing", typeof(double), typeof(ToolbarFlowPanel), new PropertyMetadata(6.0, Changed));

	public static readonly DependencyProperty PaddingProperty = DependencyProperty.Register("Padding", typeof(Thickness), typeof(ToolbarFlowPanel), new PropertyMetadata(new Thickness(0.0), Changed));

	public Orientation Orientation
	{
		get
		{
			return (Orientation)GetValue(OrientationProperty);
		}
		set
		{
			SetValue(OrientationProperty, value);
		}
	}

	public double Spacing
	{
		get
		{
			return (double)GetValue(SpacingProperty);
		}
		set
		{
			SetValue(SpacingProperty, value);
		}
	}

	public Thickness Padding
	{
		get
		{
			return (Thickness)GetValue(PaddingProperty);
		}
		set
		{
			SetValue(PaddingProperty, value);
		}
	}

	private static void Changed(DependencyObject sender, DependencyPropertyChangedEventArgs e)
	{
		((ToolbarFlowPanel)sender).InvalidateMeasure();
	}

	private List<UIElement> VisibleChildren()
	{
		return Children.Where((UIElement c) => c.Visibility == Visibility.Visible).ToList();
	}

	private double Extent(Size size)
	{
		if (Orientation != Orientation.Vertical)
		{
			return Math.Max(0.0, size.Width - Padding.Left - Padding.Right);
		}
		return Math.Max(0.0, size.Height - Padding.Top - Padding.Bottom);
	}

	protected override Size MeasureOverride(Size availableSize)
	{
		bool flag = Orientation == Orientation.Vertical;
		List<UIElement> list = VisibleChildren();
		double width = Math.Max(0.0, availableSize.Width - Padding.Left - Padding.Right);
		double height = Math.Max(0.0, availableSize.Height - Padding.Top - Padding.Bottom);
		foreach (UIElement item in list)
		{
			item.Measure(flag ? new Size(double.PositiveInfinity, height) : new Size(width, double.PositiveInfinity));
		}
		ToolbarFlowLayout.Result result = (_measuredLayout = ToolbarFlowLayout.Pack(list.Select((UIElement c) => (Width: c.DesiredSize.Width, Height: c.DesiredSize.Height)).ToList(), Extent(availableSize), Spacing, flag, BalancePair));
		return new Size(result.Width + Padding.Left + Padding.Right, result.Height + Padding.Top + Padding.Bottom);
	}

	protected override Size ArrangeOverride(Size finalSize)
	{
		List<UIElement> list = VisibleChildren();
		ToolbarFlowLayout.Result result = _measuredLayout;
		if (result == null || result.Slots.Count != list.Count)
		{
			result = ToolbarFlowLayout.Pack(list.Select((UIElement c) => (Width: c.DesiredSize.Width, Height: c.DesiredSize.Height)).ToList(), Extent(finalSize), Spacing, Orientation == Orientation.Vertical, BalancePair);
		}
		bool vertical = Orientation == Orientation.Vertical;
		Dictionary<double, double> dictionary = (from r in result.Slots
			group r by (!vertical) ? r.Y : r.X).ToDictionary((IGrouping<double, PdfRect> g) => g.Key, (IGrouping<double, PdfRect> g) => g.Max((PdfRect r) => (!vertical) ? r.Height : r.Width));
		for (int num = 0; num < list.Count; num++)
		{
			PdfRect pdfRect = result.Slots[num];
			double num2 = dictionary[vertical ? pdfRect.X : pdfRect.Y];
			list[num].Arrange(new Rect(pdfRect.X + Padding.Left, pdfRect.Y + Padding.Top, vertical ? num2 : pdfRect.Width, vertical ? pdfRect.Height : num2));
		}
		return finalSize;
	}
}
