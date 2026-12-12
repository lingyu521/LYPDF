using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PdfViewer.Services.Cad;

public sealed record CadWorkerLimits(TimeSpan Startup, TimeSpan Inactivity, TimeSpan Overall, TimeSpan Exit)
{
	internal static CadWorkerLimits Default { get; } = new(
		TimeSpan.FromSeconds(90), TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(30), TimeSpan.FromSeconds(12));

	internal void Validate()
	{
		foreach (TimeSpan value in new[] { Startup, Inactivity, Overall, Exit })
		{
			if (value <= TimeSpan.Zero || value > TimeSpan.FromHours(1))
				throw new ArgumentOutOfRangeException(nameof(CadWorkerLimits));
		}
	}
}

internal sealed class CadWorkerDeadline(TimeSpan overall)
{
	private readonly long _started = Stopwatch.GetTimestamp();

	public async Task<T> WaitAsync<T>(Func<CancellationToken, Task<T>> action, TimeSpan phase, string timeoutCode, CancellationToken cancellation)
	{
		cancellation.ThrowIfCancellationRequested();
		TimeSpan remaining = overall - Stopwatch.GetElapsedTime(_started);
		bool overallExpiresFirst = remaining <= phase;
		if (remaining <= TimeSpan.Zero) throw new CadConversionException("worker_total_timeout");
		if (phase <= TimeSpan.Zero) throw new CadConversionException(timeoutCode);

		using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
		deadline.CancelAfter(overallExpiresFirst ? remaining : phase);
		Task<T> pending = action(deadline.Token);
		try { return await pending.WaitAsync(deadline.Token).ConfigureAwait(false); }
		catch (OperationCanceledException) when (deadline.IsCancellationRequested)
		{
			// If the pipe operation outlives this wait, still observe any later error.
			_ = pending.ContinueWith(fault => { _ = fault.Exception; }, CancellationToken.None,
				TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
			cancellation.ThrowIfCancellationRequested();
			throw new CadConversionException(overallExpiresFirst ? "worker_total_timeout" : timeoutCode);
		}
	}
}

internal sealed class CadWorkerReplyReader(StreamReader source)
{
	private readonly char[] _buffer = new char[8192];
	private int _position;
	private int _count;
	private int _total;

	public async Task<string?> ReadAsync(CancellationToken cancellation)
	{
		var line = new StringBuilder();
		while (true)
		{
			if (_position == _count)
			{
				_count = await source.ReadAsync(_buffer.AsMemory(), cancellation).ConfigureAwait(false);
				_position = 0;
				if (_count == 0)
				{
					if (line.Length != 0) throw new InvalidDataException("Truncated CAD worker message.");
					return null;
				}
			}
			int newline = Array.IndexOf(_buffer, '\n', _position, _count - _position);
			int end = newline >= 0 ? newline : _count;
			int length = end - _position;
			_total += length + (newline >= 0 ? 1 : 0);
			if (line.Length + length > CadConversionWorkerClient.MaxResponseCharacters || _total > 32 * 1024 * 1024)
				throw new InvalidDataException("CAD worker response exceeds its budget.");
			line.Append(_buffer, _position, length);
			_position = newline >= 0 ? newline + 1 : end;
			if (newline >= 0)
			{
				if (line.Length > 0 && line[^1] == '\r') line.Length--;
				return line.ToString();
			}
		}
	}
}
