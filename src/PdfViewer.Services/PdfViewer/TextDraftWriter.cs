// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Threading;
using System.Threading.Tasks;

namespace PdfViewer;

public enum TextDraftResult { Empty, Pending, Protected, Failed }

// One latest-value slot per editor. A slow disk cannot accumulate a task, text buffer or
// reference to a PDF per keystroke. Only this pump accesses the current disk generation.
public sealed class TextDraftWriter
{
	private enum Stage { Editing, Committed, Released, Discarded }
	private readonly object _sync = new();
	private readonly TextDraftStore _store;
	private TextDraftRecord? _disk;
	private TextDraftState? _value;
	private Stage _stage;
	private long _sequence, _first, _last;
	private Task<TextDraftResult>? _pump;
	private CancellationTokenSource? _pause;
	private TextDraftResult _result;

	internal TextDraftWriter(TextDraftStore store, TextDraftOrigin origin, TextDraftRecord? existing)
	{
		_store = store;
		Origin = origin;
		_disk = existing;
		_value = existing?.State;
		_result = existing == null ? TextDraftResult.Empty : TextDraftResult.Protected;
	}

	public TextDraftOrigin Origin { get; }
	public TextDraftResult Result { get { lock (_sync) return _result; } }
	public bool HasRecord { get { lock (_sync) return _disk != null; } }

	// Pass null when undo reaches the original. A selection-only move on a clean
	// object does not create a local record. Returns the one shared drain task.
	public Task<TextDraftResult> Update(TextDraftState? value)
	{
		lock (_sync)
		{
			if (_stage != Stage.Editing || _value == value && _result != TextDraftResult.Failed)
				return _pump ?? Task.FromResult(_result);
			_value = value;
			return Queue();
		}
	}

	// A commit is still recoverable until its revision is known to be in a checkpoint or on disk.
	public Task<TextDraftResult> CommitAsync() => End(Stage.Committed);
	public Task<TextDraftResult> ReleaseAsync() => End(Stage.Released);
	public Task<TextDraftResult> DiscardAsync() => End(Stage.Discarded);

	private Task<TextDraftResult> End(Stage stage)
	{
		lock (_sync)
		{
			if (_stage is Stage.Released or Stage.Discarded || stage == _stage)
				return _pump ?? Task.FromResult(_result);
			_stage = stage;
			if (stage == Stage.Discarded) _value = null;
			return Queue();
		}
	}

	private Task<TextDraftResult> Queue()
	{
		_sequence++;
		_last = Environment.TickCount64;
		if (_first == 0) _first = _last;
		_result = TextDraftResult.Pending;
		if (_stage != Stage.Editing || _value == null) _pause?.Cancel();
		return _pump ??= Task.Run(DrainAsync);
	}

	private async Task<TextDraftResult> DrainAsync()
	{
		while (true)
		{
			TextDraftState? state;
			long sequence;
			bool release;
			int wait;
			lock (_sync)
			{
				sequence = _sequence;
				state = _value;
				release = _stage == Stage.Released;
				long now = Environment.TickCount64;
				wait = _stage != Stage.Editing || state == null ? 0 :
					(int)Math.Clamp(Math.Min(_last + 300, _first + 1200) - now, 0, 300);
				if (wait > 0) _pause = new CancellationTokenSource();
				else _first = 0;
			}
			if (wait > 0)
			{
				try { await Task.Delay(wait, _pause!.Token).ConfigureAwait(false); }
				catch (OperationCanceledException) { }
				finally
				{
					lock (_sync)
					{
						_pause!.Dispose();
						_pause = null;
					}
				}
				continue;
			}

			TextDraftResult result;
			try
			{
				if (state == null)
				{
					if (_disk != null) _store.RemoveOwned(_disk);
					lock (_sync) _disk = null;
					result = TextDraftResult.Empty;
				}
				else
				{
					if (_disk?.State != state || release)
					{
						var published = _store.Publish(Origin, state, _disk, release);
						lock (_sync) _disk = published;
					}
					result = TextDraftResult.Protected;
				}
			}
			catch (Exception error) when (error is not OutOfMemoryException)
			{
				// Keep the last durable generation. Report failure without logging paths or text.
				result = TextDraftResult.Failed;
			}
			lock (_sync)
			{
				if (sequence != _sequence) continue;
				_pump = null;
				return _result = result;
			}
		}
	}
}
