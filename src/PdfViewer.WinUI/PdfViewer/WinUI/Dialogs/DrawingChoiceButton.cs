using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace PdfViewer.WinUI.Dialogs;

internal sealed class DrawingChoiceButton : Button
{
	private IReadOnlyList<object>? _pointerItems;

	private int _pointerGeneration;

	internal Func<IReadOnlyList<object>>? CaptureItems { get; init; }

	internal IReadOnlyList<object>? TakePointerItems()
	{
		IReadOnlyList<object>? pointerItems = _pointerItems;
		_pointerItems = null;
		return pointerItems;
	}

	protected override void OnPointerPressed(PointerRoutedEventArgs e)
	{
		_pointerGeneration++;
		_pointerItems = ((!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) ? null : CaptureItems?.Invoke());
		base.OnPointerPressed(e);
	}

	protected override void OnPointerReleased(PointerRoutedEventArgs e)
	{
		try
		{
			base.OnPointerReleased(e);
		}
		finally
		{
			ClearAfterPointerDispatch();
		}
	}

	protected override void OnPointerCaptureLost(PointerRoutedEventArgs e)
	{
		try
		{
			base.OnPointerCaptureLost(e);
		}
		finally
		{
			ClearAfterPointerDispatch();
		}
	}

	protected override void OnPointerCanceled(PointerRoutedEventArgs e)
	{
		_pointerItems = null;
		_pointerGeneration++;
		base.OnPointerCanceled(e);
	}

	protected override void OnKeyDown(KeyRoutedEventArgs e)
	{
		_pointerItems = null;
		_pointerGeneration++;
		base.OnKeyDown(e);
	}

	private void ClearAfterPointerDispatch()
	{
		int generation = _pointerGeneration;
		DispatcherQueue.TryEnqueue(() =>
		{
			if (generation == _pointerGeneration)
			{
				_pointerItems = null;
			}
		});
	}
}
