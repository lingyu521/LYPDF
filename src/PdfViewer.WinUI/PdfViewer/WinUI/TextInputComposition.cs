using System;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using VirtualKey = Windows.System.VirtualKey;

namespace PdfViewer.WinUI;

internal sealed class TextInputComposition : IDisposable
{
	private const VirtualKey ProcessKey = (VirtualKey)0xE5;
	private readonly DispatcherQueue _dispatcher;
	private Action? _detach;
	private int _generation;

	internal TextInputComposition(TextBox editor)
	{
		_dispatcher = editor.DispatcherQueue;
		editor.TextCompositionStarted += OnCompositionStarted;
		editor.TextCompositionEnded += OnCompositionEnded;
		editor.LostFocus += OnLostFocus;
		_detach = () =>
		{
			editor.TextCompositionStarted -= OnCompositionStarted;
			editor.TextCompositionEnded -= OnCompositionEnded;
			editor.LostFocus -= OnLostFocus;
		};
	}

	internal TextInputComposition(RichEditBox editor)
	{
		_dispatcher = editor.DispatcherQueue;
		editor.TextCompositionStarted += OnCompositionStarted;
		editor.TextCompositionEnded += OnCompositionEnded;
		editor.LostFocus += OnLostFocus;
		_detach = () =>
		{
			editor.TextCompositionStarted -= OnCompositionStarted;
			editor.TextCompositionEnded -= OnCompositionEnded;
			editor.LostFocus -= OnLostFocus;
		};
	}

	internal bool IsActive { get; private set; }

	internal bool OwnsKey(KeyRoutedEventArgs args) => IsActive || IsCompositionKey(args);

	internal static bool IsCompositionKey(KeyRoutedEventArgs args) =>
		args.Handled || args.Key == ProcessKey || args.OriginalKey == ProcessKey;

	private void OnCompositionStarted(object sender, TextCompositionStartedEventArgs args)
	{
		_generation++;
		IsActive = true;
	}

	private void OnCompositionEnded(object sender, TextCompositionEndedEventArgs args)
	{
		// The Enter or Escape that ended composition can still reach the application's key handler.
		IsActive = true;
		int generation = ++_generation;
		if (!_dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
		{
			if (generation == _generation)
				IsActive = false;
		}))
			IsActive = false;
	}

	private void OnLostFocus(object sender, RoutedEventArgs args) => Reset();

	private void Reset()
	{
		_generation++;
		IsActive = false;
	}

	public void Dispose()
	{
		_detach?.Invoke();
		_detach = null;
		Reset();
	}
}
