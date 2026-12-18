using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfViewer;

public sealed class ToolbarLayout
{
	public static readonly string[] Ids = ["Navigation", "View", "Measurement", "Annotations", "AdvancedEdit", "Drawing", "Alignment", "Drafting", "Layers"];

	public int Version { get; set; } = 1;

	public bool Locked { get; set; }

	public List<ToolbarPlacement> Bars { get; set; } = new List<ToolbarPlacement>();

	public static ToolbarLayout Defaults()
	{
		return new ToolbarLayout
		{
			Version = 3,
			Bars = Ids.Select((string id, int index) =>
			{
				bool right = id is "Annotations" or "Drafting";
				ToolbarPlacement toolbarPlacement = new ToolbarPlacement
				{
					Id = id,
					Dock = right ? ToolbarDock.Right : ToolbarDock.Top,
					LastDock = right ? ToolbarDock.Right : ToolbarDock.Top
				};
				ToolbarPlacement toolbarPlacement2 = toolbarPlacement;
				bool row;
				switch (id)
				{
				case "Measurement":
				case "Drawing":
				case "Layers":
				case "Alignment":
				case "Drafting":
					row = true;
					break;
				default:
					row = false;
					break;
				}
				toolbarPlacement2.Row = (row ? 1 : 0);
				toolbarPlacement.Order = id switch
				{
					"Layers" => 5,
					"Alignment" => 4, 
					"Drawing" => 3, 
					"AdvancedEdit" => 2, 
					_ => index, 
				};
				toolbarPlacement.FloatVertical = right;
				toolbarPlacement.X = 60 + index * 30;
				toolbarPlacement.Y = 60 + index * 45;
				return toolbarPlacement;
			}).ToList()
		};
	}

	public static ToolbarLayout Normalize(ToolbarLayout? value)
	{
		ToolbarLayout toolbarLayout = Defaults();
		bool flag = value == null;
		if (!flag)
		{
			int version = value.Version;
			bool flag2 = (uint)(version - 1) <= 2u;
			flag = !flag2;
		}
		if (flag)
		{
			return toolbarLayout;
		}
		toolbarLayout.Locked = value.Locked;
		foreach (ToolbarPlacement fallback in toolbarLayout.Bars)
		{
			ToolbarPlacement toolbarPlacement = value.Bars?.FirstOrDefault((ToolbarPlacement b) => b != null && b.Id == fallback.Id);
			if (toolbarPlacement != null)
			{
				fallback.Visible = toolbarPlacement.Visible;
				fallback.Dock = (Enum.IsDefined(toolbarPlacement.Dock) ? toolbarPlacement.Dock : fallback.Dock);
				fallback.LastDock = ((Enum.IsDefined(toolbarPlacement.LastDock) && toolbarPlacement.LastDock != ToolbarDock.Floating) ? toolbarPlacement.LastDock : fallback.LastDock);
				fallback.Order = Math.Clamp(toolbarPlacement.Order, 0, 100);
				fallback.Row = Math.Clamp((value.Version == 1) ? toolbarPlacement.Order : toolbarPlacement.Row, 0, 100);
				flag = value.Version < 3;
				if (flag)
				{
					ToolbarDock dock = fallback.Dock;
					bool flag2 = (uint)(dock - 2) <= 1u;
					flag = flag2;
				}
				if (flag)
				{
					fallback.Row = 0;
				}
				fallback.X = (double.IsFinite(toolbarPlacement.X) ? Math.Clamp(toolbarPlacement.X, 0.0, 100000.0) : 60.0);
				fallback.Y = (double.IsFinite(toolbarPlacement.Y) ? Math.Clamp(toolbarPlacement.Y, 0.0, 100000.0) : 60.0);
				fallback.FloatVertical = toolbarPlacement.FloatVertical;
				ToolbarPlacement toolbarPlacement2 = fallback;
				ToolbarDockPosition lastPosition = toolbarPlacement.LastPosition;
				toolbarPlacement2.LastPosition = (((object)lastPosition != null && Enum.IsDefined(lastPosition.Dock) && lastPosition.Dock != ToolbarDock.Floating) ? lastPosition with
				{
					Row = Math.Clamp(lastPosition.Row, 0, 100),
					Order = Math.Clamp(lastPosition.Order, 0, 100)
				} : null);
			}
		}
		return toolbarLayout;
	}

	public void RememberDockedPosition(string id)
	{
		ToolbarPlacement state = Bars.Single((ToolbarPlacement b) => b.Id == id);
		if (state.Dock != ToolbarDock.Floating)
		{
			List<ToolbarPlacement> source = (from b in Bars
				where b.Dock == state.Dock
				orderby b.Row, b.Order
				select b).ToList();
			List<ToolbarPlacement> list = source.Where((ToolbarPlacement b) => b.Row == state.Row).ToList();
			int num = list.IndexOf(state);
			state.LastDock = state.Dock;
			state.LastPosition = new ToolbarDockPosition(state.Dock, state.Row, state.Order, (num > 0) ? list[num - 1].Id : null, (num + 1 < list.Count) ? list[num + 1].Id : null, source.LastOrDefault((ToolbarPlacement b) => b.Row < state.Row)?.Id, source.FirstOrDefault((ToolbarPlacement b) => b.Row > state.Row)?.Id);
		}
	}

	public void RestoreDockedPosition(string id)
	{
		if (Locked)
		{
			return;
		}
		ToolbarPlacement toolbarPlacement = Bars.Single((ToolbarPlacement b) => b.Id == id);
		if (toolbarPlacement.Dock != ToolbarDock.Floating)
		{
			return;
		}
		ToolbarDockPosition saved = toolbarPlacement.LastPosition ?? new ToolbarDockPosition(toolbarPlacement.LastDock, toolbarPlacement.Row, toolbarPlacement.Order);
		ToolbarPlacement toolbarPlacement2 = Find(saved.PreviousId);
		if (toolbarPlacement2 != null)
		{
			PlaceDocked(id, saved.Dock, toolbarPlacement2.Id, newRow: false);
			return;
		}
		ToolbarPlacement toolbarPlacement3 = Find(saved.NextId);
		if (toolbarPlacement3 != null)
		{
			PlaceDocked(id, saved.Dock, toolbarPlacement3.Id, newRow: false, after: false);
			return;
		}
		ToolbarPlacement toolbarPlacement4 = Find(saved.PreviousBandId);
		if (toolbarPlacement4 != null)
		{
			PlaceDocked(id, saved.Dock, toolbarPlacement4.Id);
			return;
		}
		ToolbarPlacement toolbarPlacement5 = Find(saved.NextBandId);
		if (toolbarPlacement5 != null)
		{
			PlaceDocked(id, saved.Dock, toolbarPlacement5.Id, newRow: true, after: false);
			return;
		}
		List<ToolbarPlacement> source = (from b in Bars
			where b.Id != id && b.Dock == saved.Dock
			orderby b.Row, b.Order
			select b).ToList();
		List<ToolbarPlacement> list = source.Where((ToolbarPlacement b) => b.Row == saved.Row).ToList();
		if (toolbarPlacement.LastPosition == null && list.Count > 0)
		{
			ToolbarPlacement toolbarPlacement6 = list[Math.Min(saved.Order, list.Count - 1)];
			PlaceDocked(id, saved.Dock, toolbarPlacement6.Id, newRow: false, saved.Order >= list.Count);
			return;
		}
		ToolbarPlacement toolbarPlacement7 = source.FirstOrDefault((ToolbarPlacement b) => b.Row >= saved.Row);
		PlaceDocked(id, saved.Dock, toolbarPlacement7?.Id ?? source.LastOrDefault()?.Id, newRow: true, toolbarPlacement7 == null);
		ToolbarPlacement? Find(string? anchor)
		{
			return Bars.FirstOrDefault((ToolbarPlacement b) => b.Id == anchor && b.Id != id && b.Dock == saved.Dock);
		}
	}

	public void PlaceDocked(string id, ToolbarDock dock, string? anchorId = null, bool newRow = true, bool after = true)
	{
		if (Locked || dock == ToolbarDock.Floating)
		{
			return;
		}
		ToolbarPlacement toolbarPlacement = Bars.Single((ToolbarPlacement b) => b.Id == id);
		List<ToolbarPlacement> list = (from b in Bars
			where b.Id != id && b.Dock == dock
			orderby b.Row, b.Order
			select b).ToList();
		ToolbarPlacement anchor = list.FirstOrDefault((ToolbarPlacement b) => b.Id == anchorId);
		int row = ((anchor != null) ? anchor.Row : ((list.Count != 0) ? (list.Max((ToolbarPlacement b) => b.Row) + 1) : 0));
		if ((anchor != null) & newRow)
		{
			row += (after ? 1 : 0);
			foreach (ToolbarPlacement item in list.Where((ToolbarPlacement b) => b.Row >= row))
			{
				item.Row++;
			}
		}
		toolbarPlacement.Row = row;
		list = (from b in list
			where b.Row == row
			orderby b.Order
			select b).ToList();
		int value = ((anchor != null && !newRow) ? (list.FindIndex((ToolbarPlacement b) => b.Id == anchor.Id) + (after ? 1 : 0)) : list.Count);
		list.Insert(Math.Clamp(value, 0, list.Count), toolbarPlacement);
		toolbarPlacement.Dock = dock;
		toolbarPlacement.LastDock = dock;
		for (int num = 0; num < list.Count; num++)
		{
			list[num].Order = num;
		}
		int num2 = 0;
		foreach (IGrouping<int, ToolbarPlacement> item2 in from b in Bars
			where b.Dock == dock
			group b by b.Row into g
			orderby g.Key
			select g)
		{
			foreach (ToolbarPlacement item3 in item2)
			{
				item3.Row = num2;
			}
			num2++;
		}
	}

	public static (double X, double Y) ClampFloating(double x, double y, double width, double height, double viewportWidth, double viewportHeight)
	{
		return (X: Clamp(x, width, viewportWidth), Y: Clamp(y, height, viewportHeight));
		static double Clamp(double v, double size, double viewport)
		{
			return Math.Clamp(double.IsFinite(v) ? v : 0.0, 0.0, Math.Max(0.0, viewport - Math.Max(0.0, size)));
		}
	}

	public static ToolbarDock EdgeTarget(PdfPoint pointer, double width, double height, bool preventDock, double threshold = 28.0)
	{
		if (preventDock || !double.IsFinite(pointer.X) || !double.IsFinite(pointer.Y) || width <= 0.0 || height <= 0.0)
		{
			return ToolbarDock.Floating;
		}
		(double, ToolbarDock) tuple = new (double, ToolbarDock)[4]
		{
			(pointer.Y, ToolbarDock.Top),
			(height - pointer.Y, ToolbarDock.Bottom),
			(pointer.X, ToolbarDock.Left),
			(width - pointer.X, ToolbarDock.Right)
		}.OrderBy(((double Distance, ToolbarDock Dock) v) => v.Distance).First();
		if (!(tuple.Item1 <= threshold))
		{
			return ToolbarDock.Floating;
		}
		return tuple.Item2;
	}

	public static ToolbarDock PrimaryEdgeTarget(PdfPoint pointer, double width, double height, bool preventDock, double threshold = 28.0)
	{
		if (preventDock || !double.IsFinite(pointer.X) || !double.IsFinite(pointer.Y) || width <= 0.0 || height <= 0.0)
		{
			return ToolbarDock.Floating;
		}
		double y = pointer.Y;
		double num = width - pointer.X;
		if (Math.Min(y, num) > threshold)
		{
			return ToolbarDock.Floating;
		}
		if (!(y <= num))
		{
			return ToolbarDock.Right;
		}
		return ToolbarDock.Top;
	}
}
