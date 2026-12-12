using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfViewer;

public static class TreeListEditing
{
	public static bool Group<T>(List<T> roots, IEnumerable<T> selected, T parent, Func<T, List<T>> children) where T : class
	{
		List<T> moving = SelectionRoots(roots, selected, children);
		if (moving.Count == 0 || children(parent).Count != 0)
		{
			return false;
		}
		Dictionary<T, List<T>> paths = new Dictionary<T, List<T>>();
		Visit(roots, new List<T>());
		if (paths.ContainsKey(parent))
		{
			return false;
		}
		int depth;
		for (depth = 0; moving.All((T node) => paths[node].Count > depth + 1) && moving.All((T node) => paths[node][depth] == paths[moving[0]][depth]); depth++)
		{
		}
		List<T> list = ((depth == 0) ? roots : children(paths[moving[0]][depth - 1]));
		int val = list.IndexOf(paths[moving[0]][depth]);
		Delete(roots, moving, children);
		children(parent).AddRange(moving);
		list.Insert(Math.Min(val, list.Count), parent);
		return true;
		void Visit(List<T> list2, List<T> ancestors)
		{
			foreach (T item in list2)
			{
				paths[item] = new List<T>(ancestors) { item };
				Visit(children(item), paths[item]);
			}
		}
	}

	public static List<T> SelectionRoots<T>(List<T> roots, IEnumerable<T> selected, Func<T, List<T>> children) where T : class
	{
		HashSet<T> set = selected.ToHashSet();
		List<T> result = new List<T>();
		Visit(roots);
		return result;
		void Visit(List<T> list)
		{
			foreach (T item in list)
			{
				if (set.Contains(item))
				{
					result.Add(item);
				}
				else
				{
					Visit(children(item));
				}
			}
		}
	}

	public static bool Move<T>(List<T> roots, IEnumerable<T> selected, Func<T, List<T>> children, bool down) where T : class
	{
		HashSet<T> set = SelectionRoots(roots, selected, children).ToHashSet();
		bool changed = false;
		Visit(roots);
		return changed;
		void Visit(List<T> list)
		{
			if (down)
			{
				for (int num = list.Count - 2; num >= 0; num--)
				{
					if (set.Contains(list[num]) && !set.Contains(list[num + 1]))
					{
						List<T> list2 = list;
						int index = num;
						int index2 = num + 1;
						T value = list[num + 1];
						T value2 = list[num];
						list2[index] = value;
						list[index2] = value2;
						changed = true;
					}
				}
			}
			else
			{
				for (int i = 1; i < list.Count; i++)
				{
					if (set.Contains(list[i]) && !set.Contains(list[i - 1]))
					{
						List<T> list2 = list;
						int index2 = i;
						int index = i - 1;
						T value2 = list[i - 1];
						T value = list[i];
						list2[index2] = value2;
						list[index] = value;
						changed = true;
					}
				}
			}
			foreach (T item in list)
			{
				if (!set.Contains(item))
				{
					Visit(children(item));
				}
			}
		}
	}

	public static int Delete<T>(List<T> roots, IEnumerable<T> selected, Func<T, List<T>> children) where T : class
	{
		HashSet<T> set = SelectionRoots(roots, selected, children).ToHashSet();
		int count = 0;
		Visit(roots);
		return count;
		void Visit(List<T> list)
		{
			count += list.RemoveAll(set.Contains);
			foreach (T item in list)
			{
				Visit(children(item));
			}
		}
	}

	public static bool Drop<T>(List<T> roots, IEnumerable<T> selected, T? target, bool after, Func<T, List<T>> children) where T : class
	{
		return Drop(roots, selected, target, after ? TreeDropPlacement.After : TreeDropPlacement.Before, children);
	}

	public static bool Drop<T>(List<T> roots, IEnumerable<T> selected, T? target, TreeDropPlacement placement, Func<T, List<T>> children) where T : class
	{
		List<T> list = SelectionRoots(roots, selected, children);
		if (list.Count == 0)
		{
			return false;
		}
		if (target != null && list.Any((T n) => Contains(n, target)))
		{
			return false;
		}
		if (target == null && placement == TreeDropPlacement.Child)
		{
			return false;
		}
		List<T> list2 = ((target == null) ? roots : Find(roots, target));
		if (list2 == null)
		{
			return false;
		}
		List<T> list3 = ((placement == TreeDropPlacement.Child) ? children(target) : list2);
		List<(T Node, T? Parent)> first = Snapshot();
		Delete(roots, list, children);
		int index = ((target == null || placement == TreeDropPlacement.Child) ? list3.Count : (list3.IndexOf(target) + ((placement == TreeDropPlacement.After) ? 1 : 0)));
		list3.InsertRange(index, list);
		return !first.SequenceEqual(Snapshot());
		bool Contains(T node, T value)
		{
			if (node != value)
			{
				return children(node).Any((T c) => Contains(c, value));
			}
			return true;
		}
		List<T>? Find(List<T> list4, T node)
		{
			if (list4.Contains(node))
			{
				return list4;
			}
			foreach (T item in list4)
			{
				List<T> list5 = Find(children(item), node);
				if (list5 != null)
				{
					return list5;
				}
			}
			return null;
		}
		List<(T Node, T? Parent)> Snapshot()
		{
			List<(T, T?)> result = new List<(T, T)>();
			Visit(roots, null, result);
			return result;
		}
		void Visit(List<T> list4, T? parent, List<(T, T?)> result)
		{
			foreach (T item2 in list4)
			{
				result.Add((item2, parent));
				Visit(children(item2), item2, result);
			}
		}
	}
}
