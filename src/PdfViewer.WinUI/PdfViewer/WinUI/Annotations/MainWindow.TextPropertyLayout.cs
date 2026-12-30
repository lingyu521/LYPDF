// SPDX-License-Identifier: GPL-3.0-only
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
    private void SetTextPropertyLayout(bool text)
    {
        PropTypefaceGroup.Visibility = PropTextGroup.Visibility = PropTextFillGroup.Visibility =
            PropTextSize.Visibility = text ? Visibility.Visible : Visibility.Collapsed;
        ArrangeTextInk(TextInkRow.ActualWidth);
    }

    private void TextInkRow_SizeChanged(object sender, SizeChangedEventArgs args) =>
        ArrangeTextInk(args.NewSize.Width);

    private void ArrangeTextInk(double width)
    {
        // Keep the same palette, focus and event handlers for all annotation kinds.
        bool text = PropTextGroup.Visibility == Visibility.Visible;
        bool paired = text && width >= 250;
        TextInkRow.RowSpacing = text && !paired ? 3 : 0;
        Grid.SetColumnSpan(PropTextSize, paired ? 1 : 2);
        Grid.SetRow(PropLineColor, text && !paired ? 1 : 0);
        Grid.SetColumn(PropLineColor, paired ? 1 : 0);
        Grid.SetColumnSpan(PropLineColor, paired ? 1 : 2);
    }
}
