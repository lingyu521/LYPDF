using System.Collections.Generic;

namespace PdfViewer.UndoRedo;

public sealed class DictionaryEntityResolver : IEntityResolver
{
	private readonly Dictionary<string, object> _index = new Dictionary<string, object>();

	public int Count => _index.Count;

	public void IndexAdd(string key, object value)
	{
		_index[key] = value;
	}

	public void IndexRemove(string key)
	{
		_index.Remove(key);
	}

	public void IndexClear()
	{
		_index.Clear();
	}

	public bool Contains(string key)
	{
		return _index.ContainsKey(key);
	}

	public object? Resolve(EntityId id)
	{
		if (id.Kind == EntityKind.Annotation && id.Nm != null && _index.TryGetValue(id.Nm, out object value))
		{
			return value;
		}
		return null;
	}
}
