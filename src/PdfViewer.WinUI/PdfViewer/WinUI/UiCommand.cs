using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace PdfViewer.WinUI;

/// <summary>
/// Boundary for synchronous UI callbacks (accelerators, context menus and toolbar actions).
/// Start on the calling thread so that the command captures the current selection and document.
/// Callers that depend on a result should instead await the underlying operation directly.
/// </summary>
internal static class UiCommand
{
	internal static void Start(Func<Task> execute, Action<Exception>? notify = null,
		[CallerMemberName] string source = "", bool cancellationIsFailure = false)
	{
		_ = RunAsync(execute, notify, source, cancellationIsFailure);
	}

	internal static async Task RunAsync(Func<Task> execute, Action<Exception>? notify, string source,
		bool cancellationIsFailure = false)
	{
		Task? work = null;
		try
		{
			work = execute();
			await work;
		}
		catch (OperationCanceledException) when (!cancellationIsFailure && work?.IsCanceled == true)
		{
			// A canceled command has no result to publish.
		}
		catch (Exception error)
		{
			// Keep document names, clipboard content and exception messages out of the log.
			Logger.Warn($"[UI-COMMAND] {source} {error.GetType().Name} 0x{error.HResult:X8}");
			try
			{
				notify?.Invoke(error);
			}
			catch (Exception notificationError)
			{
				Logger.Warn($"[UI-COMMAND] {source} notification {notificationError.GetType().Name}");
			}
		}
	}
}
