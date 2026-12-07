using System;
using System.Threading;
using System.Threading.Tasks;

namespace PdfViewer;

public static class PdfiumGate
{
	private sealed class Releaser : IDisposable
	{
		private readonly SemaphoreSlim _gate;

		private int _released;

		public Releaser(SemaphoreSlim gate)
		{
			_gate = gate;
		}

		public void Dispose()
		{
			if (Interlocked.Exchange(ref _released, 1) == 0)
			{
				_gate.Release();
			}
		}
	}

	private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);

	public static SemaphoreSlim Instance => Gate;

	public static IDisposable Enter()
	{
		Gate.Wait();
		return new Releaser(Gate);
	}

	public static async Task<IDisposable> EnterAsync()
	{
		await Gate.WaitAsync().ConfigureAwait(continueOnCapturedContext: false);
		return new Releaser(Gate);
	}

	public static async Task<IDisposable> EnterAsync(CancellationToken cancellationToken)
	{
		await Gate.WaitAsync(cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
		return new Releaser(Gate);
	}
}
