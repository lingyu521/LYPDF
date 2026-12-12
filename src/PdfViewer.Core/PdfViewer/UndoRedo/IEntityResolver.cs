using System.Collections.Generic;

namespace PdfViewer.UndoRedo;

public interface IEntityResolver
{
	object? Resolve(EntityId id);

	void UpdateMapping(IReadOnlyDictionary<EntityId, EntityId> map)
	{
	}
}
