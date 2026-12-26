using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace PdfViewer.UndoRedo;

public interface IHistoryResource { void ReleaseHistory(); }

public sealed class UndoRedoManager
{
	private sealed class ManagerResolver : IEntityResolver
	{
		private readonly UndoRedoManager _m;

		public ManagerResolver(UndoRedoManager m)
		{
			_m = m;
		}

		public object? Resolve(EntityId id)
		{
			return _m.Resolve(id);
		}
	}

	private readonly List<IDocumentCommand> _undo = new List<IDocumentCommand>();

	private readonly List<IDocumentCommand> _redo = new List<IDocumentCommand>();

	private IEntityResolver? _annoResolver;

	private IEntityResolver? _pdfResolver;

	private readonly IEntityResolver _resolver;

	private long _revision;

	private long _savedRevision;

	private long _nextRevision;

	private readonly Dictionary<IDocumentCommand, (long Before, long After)> _revisions = new Dictionary<IDocumentCommand, (long, long)>(ReferenceEqualityComparer.Instance);

	private int _maxDepth = 80;

	private int _maxHeavy = 5;

	private readonly HashSet<Type> _heavyTypes = new HashSet<Type>();

	private CompositeCommand? _tx;

	private bool _executingAsync;

	public IEntityResolver? AnnotationResolver
	{
		get
		{
			return _annoResolver;
		}
		set
		{
			_annoResolver = value;
		}
	}

	public IEntityResolver? PdfObjectResolver
	{
		get
		{
			return _pdfResolver;
		}
		set
		{
			_pdfResolver = value;
		}
	}

	public int MaxDepth
	{
		get
		{
			return _maxDepth;
		}
		set
		{
			_maxDepth = Math.Max(1, value);
			EnforceLimits();
		}
	}

	public int MaxHeavy
	{
		get
		{
			return _maxHeavy;
		}
		set
		{
			_maxHeavy = Math.Max(0, value);
			EnforceLimits();
		}
	}

	public bool CanUndo => _undo.Count > 0;

	public bool CanRedo => _redo.Count > 0;

	public bool IsDirty => _revision != _savedRevision;

	public int UndoCount => _undo.Count;

	public int RedoCount => _redo.Count;

	public string? NextUndoDescription
	{
		get
		{
			if (_undo.Count <= 0)
			{
				return null;
			}
			List<IDocumentCommand> undo = _undo;
			return undo[undo.Count - 1].Description;
		}
	}

	public string? NextRedoDescription
	{
		get
		{
			if (_redo.Count <= 0)
			{
				return null;
			}
			List<IDocumentCommand> redo = _redo;
			return redo[redo.Count - 1].Description;
		}
	}

	public event EventHandler? StateChanged;

	// Desktop consumers can surface a presentation failure separately from the
	// already committed operation. Other hosts retain their existing behaviour.
	public event Action<Exception>? StateNotificationFailed;

	public UndoRedoManager(IEntityResolver? annoResolver = null, IEntityResolver? pdfResolver = null)
	{
		_annoResolver = annoResolver;
		_pdfResolver = pdfResolver;
		_resolver = new ManagerResolver(this);
	}

	public void RegisterHeavyType(Type t)
	{
		_heavyTypes.Add(t);
	}

	private object? Resolve(EntityId id)
	{
		if (id.Kind != EntityKind.Annotation)
		{
			return _pdfResolver?.Resolve(id);
		}
		return _annoResolver?.Resolve(id);
	}

	public void Push(IDocumentCommand cmd)
	{
		if (cmd == null)
		{
			throw new ArgumentNullException("cmd");
		}
		if (_tx != null)
		{
			AddToTx(cmd);
			return;
		}
		if (_undo.Count > 0 && _revision != _savedRevision)
		{
			List<IDocumentCommand> undo = _undo;
			if (undo[undo.Count - 1].TryMerge(cmd))
			{
				if (!cmd.IsViewCommand)
				{
					List<IDocumentCommand> undo2 = _undo;
					IDocumentCommand key = undo2[undo2.Count - 1];
					_revisions[key] = (_revisions[key].Before, _revision = ++_nextRevision);
				}
				RaiseStateChanged();
				return;
			}
		}
		if (cmd is CommandBase commandBase)
		{
			commandBase.MarkApplied();
		}
		foreach (IDocumentCommand item in _redo)
		{
			Discard(item);
		}
		_redo.Clear();
		_undo.Add(cmd);
		if (!cmd.IsViewCommand)
		{
			_revisions[cmd] = (_revision, _revision = ++_nextRevision);
		}
		EnforceLimits();
		RaiseStateChanged();
	}

	public void Undo()
	{
		if (_undo.Count != 0)
		{
			List<IDocumentCommand> undo = _undo;
			IDocumentCommand documentCommand = undo[undo.Count - 1];
			try
			{
				documentCommand.Undo(_resolver);
			}
			catch (Exception inner)
			{
				RaiseStateChanged();
				throw new UndoFailedException(documentCommand, inner);
			}
			_undo.RemoveAt(_undo.Count - 1);
			_redo.Add(documentCommand);
			if (!documentCommand.IsViewCommand)
			{
				_revision = _revisions[documentCommand].Before;
			}
			EnforceLimits();
			RaiseStateChanged();
		}
	}

	public void Redo()
	{
		if (_redo.Count != 0)
		{
			List<IDocumentCommand> redo = _redo;
			IDocumentCommand documentCommand = redo[redo.Count - 1];
			try
			{
				documentCommand.Apply(_resolver);
			}
			catch (Exception inner)
			{
				RaiseStateChanged();
				throw new UndoFailedException(documentCommand, inner);
			}
			_redo.RemoveAt(_redo.Count - 1);
			_undo.Add(documentCommand);
			if (!documentCommand.IsViewCommand)
			{
				_revision = _revisions[documentCommand].After;
			}
			EnforceLimits();
			RaiseStateChanged();
		}
	}

	public async Task UndoAsync()
	{
		if (_executingAsync || _undo.Count == 0)
		{
			return;
		}
		List<IDocumentCommand> undo = _undo;
		IDocumentCommand documentCommand = undo[undo.Count - 1];
		if (!(documentCommand is IAsyncDocumentCommand command))
		{
			Undo();
			return;
		}
		_executingAsync = true;
		try
		{
			await command.UndoAsync(_resolver);
			_undo.RemoveAt(_undo.Count - 1);
			_redo.Add(command);
			_revision = _revisions[command].Before;
			EnforceLimits();
			RaiseStateChanged();
		}
		catch (Exception inner)
		{
			RaiseStateChanged();
			throw new UndoFailedException(command, inner);
		}
		finally
		{
			_executingAsync = false;
		}
	}

	public async Task RedoAsync()
	{
		if (_executingAsync || _redo.Count == 0)
		{
			return;
		}
		List<IDocumentCommand> redo = _redo;
		IDocumentCommand documentCommand = redo[redo.Count - 1];
		if (!(documentCommand is IAsyncDocumentCommand command))
		{
			Redo();
			return;
		}
		_executingAsync = true;
		try
		{
			await command.ApplyAsync(_resolver);
			_redo.RemoveAt(_redo.Count - 1);
			_undo.Add(command);
			_revision = _revisions[command].After;
			EnforceLimits();
			RaiseStateChanged();
		}
		catch (Exception inner)
		{
			RaiseStateChanged();
			throw new UndoFailedException(command, inner);
		}
		finally
		{
			_executingAsync = false;
		}
	}

	public void BeginTx(string description)
	{
		_tx = new CompositeCommand(description, Array.Empty<IDocumentCommand>());
	}

	public void AddToTx(IDocumentCommand cmd)
	{
		if (_tx == null)
		{
			Push(cmd);
			return;
		}
		if (cmd is CommandBase commandBase)
		{
			commandBase.MarkApplied();
		}
		_tx.Add(cmd);
	}

	public void CommitTx()
	{
		CompositeCommand tx = _tx;
		_tx = null;
		if (tx != null && tx.Children.Count != 0)
		{
			if (tx.Children.Count == 1)
			{
				Push(tx.Children[0]);
			}
			else
			{
				Push(tx);
			}
		}
	}

	public void MarkSavePoint()
	{
		_savedRevision = _revision;
		foreach (IDocumentCommand item in _redo)
		{
			Discard(item);
		}
		_redo.Clear();
		RaiseStateChanged();
	}

	private void Discard(IDocumentCommand command)
	{
		_revisions.Remove(command);
		if (command is CompositeCommand group)
			foreach (var child in group.Children) Discard(child);
		(command as IHistoryResource)?.ReleaseHistory();
	}

	public void Clear()
	{
		foreach (var command in _undo) Discard(command);
		foreach (var command in _redo) Discard(command);
		if (_tx != null) foreach (var command in _tx.Children) Discard(command);
		_undo.Clear();
		_redo.Clear();
		_revision = (_savedRevision = (_nextRevision = 0L));
		_revisions.Clear();
		_tx = null;
		RaiseStateChanged();
	}

	public bool ContainsCommand<T>() where T : IDocumentCommand
	{
		if (!_undo.Exists((IDocumentCommand c) => c is T))
		{
			return _redo.Exists((IDocumentCommand c) => c is T);
		}
		return true;
	}

	public void DiscardHistoryThrough<T>() where T : IDocumentCommand
	{
		int num = _undo.FindLastIndex((IDocumentCommand c) => c is T);
		if (num >= 0)
		{
			foreach (IDocumentCommand item in _undo.Take(num + 1))
			{
				Discard(item);
			}
			_undo.RemoveRange(0, num + 1);
		}
		foreach (IDocumentCommand item2 in _redo)
		{
			Discard(item2);
		}
		_redo.Clear();
		RaiseStateChanged();
	}

	private void EnforceLimits()
	{
		while (_undo.Count > _maxDepth)
		{
			IDocumentCommand key = _undo[0];
			_undo.RemoveAt(0);
			Discard(key);
			DropOneHeavyIfOverLimit();
		}
		DropOneHeavyIfOverLimit();
	}

	private void DropOneHeavyIfOverLimit()
	{
		int num = 0;
		foreach (IDocumentCommand item in _undo)
		{
			if (_heavyTypes.Contains(item.GetType()))
			{
				num++;
			}
		}
		if (num <= _maxHeavy)
		{
			return;
		}
		for (int i = 0; i < _undo.Count; i++)
		{
			if (!_heavyTypes.Contains(_undo[i].GetType()))
			{
				continue;
			}
			foreach (IDocumentCommand item2 in _undo.Take(i + 1))
			{
				Discard(item2);
			}
			_undo.RemoveRange(0, i + 1);
			break;
		}
	}

	private void RaiseStateChanged()
	{
		var changed = StateChanged;
		var report = StateNotificationFailed;
		if (changed == null) return;
		if (report == null)
		{
			changed(this, EventArgs.Empty);
			return;
		}
		Exception? first = null;
		foreach (var handler in Delegate.EnumerateInvocationList(changed))
		{
			try { handler(this, EventArgs.Empty); }
			catch (Exception error) { first ??= error; }
		}
		if (first != null) report(first);
	}
}
