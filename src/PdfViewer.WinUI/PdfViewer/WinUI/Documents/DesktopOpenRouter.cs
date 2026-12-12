using System;
using System.Collections.Generic;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;

namespace PdfViewer.WinUI;

internal sealed class DesktopOpenRouter : IDisposable
{
	private readonly Channel<IReadOnlyList<string>> _requests = Channel.CreateBounded<IReadOnlyList<string>>(
		new BoundedChannelOptions(64) { SingleReader = true });
	private DispatcherQueueTimer? _standby;
	private bool _hosting;
	private bool _closed;

	internal bool TryHost()
	{
		if (_closed || _hosting)
			return _hosting && !_closed;
		if (!SingleInstanceGate.TryBecomePrimary())
			return false;

		_hosting = true;
		SingleInstanceGate.StartServer(_requests.Writer.TryWrite);
		return true;
	}

	internal void Attach(MainWindow window, Task startup)
	{
		_ = OpenQueuedFilesAsync(window, startup);
		if (_hosting)
			return;

		// Let an explicitly opened window take over after the main receiving window closes.
		_standby = window.DispatcherQueue.CreateTimer();
		_standby.Interval = TimeSpan.FromMilliseconds(250);
		_standby.Tick += (timer, _) =>
		{
			if (TryHost())
				timer.Stop();
		};
		_standby.Start();
	}

	private async Task OpenQueuedFilesAsync(MainWindow window, Task startup)
	{
		await startup;
		await foreach (IReadOnlyList<string> files in _requests.Reader.ReadAllAsync())
		{
			if (_closed)
				break;
			window.BringToFront();
			await window.OpenForwardedFiles(files);
		}
	}

	public void Dispose()
	{
		if (_closed)
			return;
		_closed = true;
		_standby?.Stop();
		_requests.Writer.TryComplete();
		if (_hosting)
			SingleInstanceGate.Shutdown();
	}
}
