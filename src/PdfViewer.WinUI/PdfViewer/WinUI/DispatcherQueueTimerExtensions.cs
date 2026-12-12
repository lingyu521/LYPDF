using System;
using Microsoft.UI.Dispatching;

namespace PdfViewer.WinUI;

internal static class DispatcherQueueTimerExtensions
{
	public static void Debounce(this DispatcherQueueTimer timer, Action action, TimeSpan delay)
	{
		timer.Stop();
		timer.Interval = delay;
		timer.IsRepeating = false;
		timer.Tick += Handler;
		timer.Start();
		void Handler(DispatcherQueueTimer s, object? e)
		{
			s.Tick -= Handler;
			action();
		}
	}
}
