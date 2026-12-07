using System;

namespace PdfViewer.UndoRedo;

public sealed class PdfObjectResolver : IEntityResolver
{
	private readonly Func<EntityId, object?>? _resolve;

	public PdfObjectResolver(Func<EntityId, object?>? resolve = null)
	{
		_resolve = resolve;
	}

	public object? Resolve(EntityId id)
	{
		if (id.Kind != EntityKind.PdfObject)
		{
			return null;
		}
		return _resolve?.Invoke(id);
	}
}
