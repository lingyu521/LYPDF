using System.Collections.Generic;

namespace PdfViewer.UndoRedo;

public interface IDocumentCommand
{
	string Description { get; }

	bool IsViewCommand { get; }

	IEnumerable<EntityId> EntityIds { get; }

	void Apply(IEntityResolver resolver);

	void Undo(IEntityResolver resolver);

	bool TryMerge(IDocumentCommand other);
}
