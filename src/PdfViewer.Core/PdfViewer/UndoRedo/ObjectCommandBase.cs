using System.Collections.Generic;

namespace PdfViewer.UndoRedo;

public abstract class ObjectCommandBase : CommandBase
{
	protected EntityId Id { get; }

	public override IEnumerable<EntityId> EntityIds
	{
		get
		{
			yield return Id;
		}
	}

	protected ObjectCommandBase(EntityId id)
	{
		Id = id;
	}

	protected override void DoApply(IEntityResolver resolver)
	{
		object obj = resolver.Resolve(Id);
		if (obj != null)
		{
			DoApplyOn(obj);
		}
	}

	protected override void DoUndo(IEntityResolver resolver)
	{
		object obj = resolver.Resolve(Id);
		if (obj != null)
		{
			DoUndoOn(obj);
		}
	}

	protected abstract void DoApplyOn(object live);

	protected abstract void DoUndoOn(object live);
}
