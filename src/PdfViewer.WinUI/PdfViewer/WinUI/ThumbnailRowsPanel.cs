// SPDX-License-Identifier: GPL-3.0-only
using System;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace PdfViewer.WinUI;

// Only used for multiple columns with different aspect ratios. GridView still
// owns the containers, selection, keyboard focus and drag operations.
public sealed partial class ThumbnailRowsPanel : Panel
{
    private double _cellWidth = 164;
    private double[] _tops = [0];
    internal int Columns { get; private set; } = 1;

    internal void Configure(double width)
    {
        if (_cellWidth == width) return;
        _cellWidth = width;
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        int count = Children.Count;
        Columns = ThumbnailColumns.Count(availableSize.Width, _cellWidth);
        int rows = (count + Columns - 1) / Columns;
        if (_tops.Length != rows + 1) _tops = new double[rows + 1];
        var constraint = new Size(_cellWidth, double.PositiveInfinity);
        for (int row = 0; row < rows; ++row)
        {
            double height = 0;
            int end = Math.Min(count, (row + 1) * Columns);
            for (int i = row * Columns; i < end; ++i)
            {
                var child = Children[i];
                child.Measure(constraint);
                height = Math.Max(height, child.DesiredSize.Height);
            }
            _tops[row + 1] = _tops[row] + Math.Ceiling(height);
        }
        return new Size(Math.Min(Columns, count) * _cellWidth, _tops[^1]);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        for (int i = 0; i < Children.Count; ++i)
        {
            int row = i / Columns;
            Children[i].Arrange(new Rect(i % Columns * _cellWidth, _tops[row],
                _cellWidth, _tops[row + 1] - _tops[row]));
        }
        return finalSize;
    }

    internal (int First, int Last, int Columns) Visible(double offset, double height)
        => ThumbnailColumns.Visible(_tops, Columns, Children.Count, offset, height);
}
