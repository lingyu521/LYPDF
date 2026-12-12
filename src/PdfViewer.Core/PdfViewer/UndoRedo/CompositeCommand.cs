using System.Collections.Generic;

namespace PdfViewer.UndoRedo;

public sealed class CompositeCommand : CommandBase
{
	private readonly List<IDocumentCommand> _children;

	private readonly bool _isView;

	public override string Description { get; }

	public override bool IsViewCommand => _isView;

	public override IEnumerable<EntityId> EntityIds
	{
		get
		{
			foreach (IDocumentCommand child in _children)
			{
				foreach (EntityId entityId in child.EntityIds)
				{
					yield return entityId;
				}
			}
		}
	}

	public IReadOnlyList<IDocumentCommand> Children => _children;

	public CompositeCommand(string description, IEnumerable<IDocumentCommand> children, bool isView = false)
	{
		Description = description;
		_children = new List<IDocumentCommand>(children);
		_isView = isView;
	}

	public void Add(IDocumentCommand c)
	{
		_children.Add(c);
	}

	protected override void DoApply(IEntityResolver resolver)
	{
		for (int i = 0; i < _children.Count; i++)
		{
			try
			{
				_children[i].Apply(resolver);
			}
			catch
			{
				for (int num = i - 1; num >= 0; num--)
				{
					try
					{
						_children[num].Undo(resolver);
					}
					catch
					{
					}
				}
				throw;
			}
		}
	}

	protected override void DoUndo(IEntityResolver resolver)
	{
		for (int num = _children.Count - 1; num >= 0; num--)
		{
			_children[num].Undo(resolver);
		}
	}
}
