using System;
using System.Collections.Generic;

namespace PdfViewer.UndoRedo;

public abstract class CommandBase : IDocumentCommand
{
	private ExecState _state;

	public abstract string Description { get; }

	public virtual bool IsViewCommand => false;

	public virtual IEnumerable<EntityId> EntityIds => Array.Empty<EntityId>();

	public ExecState State => _state;

	protected void SetExecutionState(ExecState state)
	{
		_state = state;
	}

	internal void MarkApplied()
	{
		_state = ExecState.Applied;
	}

	public void Apply(IEntityResolver resolver)
	{
		if (_state != ExecState.Applied)
		{
			DoApply(resolver);
			_state = ExecState.Applied;
		}
	}

	public void Undo(IEntityResolver resolver)
	{
		if (_state != ExecState.Undone)
		{
			DoUndo(resolver);
			_state = ExecState.Undone;
		}
	}

	protected abstract void DoApply(IEntityResolver resolver);

	protected abstract void DoUndo(IEntityResolver resolver);

	public virtual bool TryMerge(IDocumentCommand other)
	{
		return false;
	}
}
