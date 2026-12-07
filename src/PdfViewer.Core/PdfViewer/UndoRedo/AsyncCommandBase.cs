using System;
using System.Threading.Tasks;

namespace PdfViewer.UndoRedo;

public abstract class AsyncCommandBase : CommandBase, IAsyncDocumentCommand, IDocumentCommand
{
	public async Task ApplyAsync(IEntityResolver resolver)
	{
		if (State != ExecState.Applied)
		{
			await DoApplyAsync(resolver);
			SetExecutionState(ExecState.Applied);
		}
	}

	public async Task UndoAsync(IEntityResolver resolver)
	{
		if (State != ExecState.Undone)
		{
			await DoUndoAsync(resolver);
			SetExecutionState(ExecState.Undone);
		}
	}

	protected override void DoApply(IEntityResolver resolver)
	{
		throw new InvalidOperationException("This command requires ApplyAsync.");
	}

	protected override void DoUndo(IEntityResolver resolver)
	{
		throw new InvalidOperationException("This command requires UndoAsync.");
	}

	protected abstract Task DoApplyAsync(IEntityResolver resolver);

	protected abstract Task DoUndoAsync(IEntityResolver resolver);
}
