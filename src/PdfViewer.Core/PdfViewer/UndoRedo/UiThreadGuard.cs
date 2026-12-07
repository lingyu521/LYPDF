using System;
using System.Diagnostics;

namespace PdfViewer.UndoRedo;

public static class UiThreadGuard
{
	public static int UIThreadId { get; set; } = -1;

	[Conditional("DEBUG")]
	public static void Check()
	{
		if (UIThreadId != -1 && Environment.CurrentManagedThreadId != UIThreadId)
		{
			throw new InvalidOperationException("UndoRedo 操作必须在 UI 线程执行。");
		}
	}
}
