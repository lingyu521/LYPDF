using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfViewer.Annotations;

public static class AnnotationAlignment
{
	private sealed record Unit(string Key, List<AnnotSpec> Members, double Left, double Top, double Right, double Bottom, int Order)
	{
		public double Width => Right - Left;

		public double Height => Bottom - Top;
	}

	public static AnnotationAlignmentPlan BuildPlan(IReadOnlyList<AnnotSpec> page, IEnumerable<string> selectedIds, string? primaryId, double screenRotationDegrees, AnnotationAlignmentCommand command)
	{
		if (!Enum.IsDefined(command) || !double.IsFinite(screenRotationDegrees))
		{
			return new AnnotationAlignmentPlan(Array.Empty<AnnotationAlignmentMove>(), 0, AnnotationAlignmentFailure.InvalidGeometry);
		}
		HashSet<string> ids = selectedIds.ToHashSet(StringComparer.Ordinal);
		List<AnnotSpec> list = page.Where((AnnotSpec a) => a.PageMeasurementScale == null && a.ParentId == null && a.Type != "reply").ToList();
		List<AnnotSpec> source = AnnotationGrouping.Expand(list, list.Where((AnnotSpec a) => ids.Contains(a.Id)));
		List<IGrouping<string, AnnotSpec>> list2 = source.GroupBy((AnnotSpec a) => (!string.IsNullOrWhiteSpace(a.GroupId)) ? ("group:" + a.GroupId) : ("annotation:" + a.Id), StringComparer.Ordinal).ToList();
		bool flag = (uint)(command - 6) <= 1u;
		int num = (flag ? 3 : 2);
		if (list2.Count < num)
		{
			return new AnnotationAlignmentPlan(Array.Empty<AnnotationAlignmentMove>(), list2.Count, AnnotationAlignmentFailure.NotEnoughUnits);
		}
		if (source.Any((AnnotSpec a) => a.Locked))
		{
			return new AnnotationAlignmentPlan(Array.Empty<AnnotationAlignmentMove>(), list2.Count, AnnotationAlignmentFailure.Locked);
		}
		AnnotSpec anchor = source.FirstOrDefault((AnnotSpec a) => a.Id == primaryId);
		if (anchor == null)
		{
			return new AnnotationAlignmentPlan(Array.Empty<AnnotationAlignmentMove>(), list2.Count, AnnotationAlignmentFailure.MissingAnchor);
		}
		double num2 = screenRotationDegrees % 360.0 * Math.PI / 180.0;
		double cos = Math.Cos(num2);
		double sin = Math.Sin(num2);
		if (Math.Abs(cos) < 1E-12)
		{
			cos = 0.0;
		}
		if (Math.Abs(sin) < 1E-12)
		{
			sin = 0.0;
		}
		List<Unit> list3 = new List<Unit>();
		foreach (IGrouping<string, AnnotSpec> item5 in list2)
		{
			List<AnnotSpec> list4 = item5.ToList();
			PdfPoint[] array = list4.SelectMany(VisualPoints).ToArray();
			if (array.Length == 0 || array.Any((PdfPoint p) => !double.IsFinite(p.X) || !double.IsFinite(p.Y)))
			{
				return new AnnotationAlignmentPlan(Array.Empty<AnnotationAlignmentMove>(), list2.Count, AnnotationAlignmentFailure.InvalidGeometry);
			}
			PdfPoint[] source2 = array.Select((PdfPoint p) => new PdfPoint(p.X * cos - p.Y * sin, p.X * sin + p.Y * cos)).ToArray();
			if (source2.Any((PdfPoint p) => !double.IsFinite(p.X) || !double.IsFinite(p.Y)))
			{
				return new AnnotationAlignmentPlan(Array.Empty<AnnotationAlignmentMove>(), list2.Count, AnnotationAlignmentFailure.InvalidGeometry);
			}
			list3.Add(new Unit(item5.Key, list4, source2.Min((PdfPoint p) => p.X), source2.Min((PdfPoint p) => p.Y), source2.Max((PdfPoint p) => p.X), source2.Max((PdfPoint p) => p.Y), list3.Count));
		}
		Unit unit = list3.Single((Unit u) => u.Members.Any((AnnotSpec a) => a.Id == anchor.Id));
		Dictionary<string, (double, double)> dictionary = new Dictionary<string, (double, double)>(StringComparer.Ordinal);
		bool horizontal;
		if ((uint)(command - 6) <= 1u)
		{
			horizontal = command == AnnotationAlignmentCommand.DistributeHorizontal;
			List<Unit> list5 = (from u in list3
				orderby (Start(u) + End(u)) / 2.0, u.Order
				select u).ToList();
			double num3 = (End(list5[list5.Count - 1]) - Start(list5[0]) - ((IEnumerable<Unit>)list5).Sum((Func<Unit, double>)Size)) / (double)(list5.Count - 1);
			double num4 = Start(list5[0]);
			for (int num5 = 0; num5 < list5.Count; num5++)
			{
				Unit unit2 = list5[num5];
				double num6 = ((num5 == 0 || num5 == list5.Count - 1) ? 0.0 : (num4 - Start(unit2)));
				dictionary[unit2.Key] = (horizontal ? (num6, 0.0) : (0.0, num6));
				num4 += Size(unit2) + num3;
			}
		}
		else
		{
			foreach (Unit item6 in list3)
			{
				double item = 0.0;
				double item2 = 0.0;
				switch (command)
				{
				case AnnotationAlignmentCommand.Left:
					item = unit.Left - item6.Left;
					break;
				case AnnotationAlignmentCommand.Right:
					item = unit.Right - item6.Right;
					break;
				case AnnotationAlignmentCommand.Top:
					item2 = unit.Top - item6.Top;
					break;
				case AnnotationAlignmentCommand.Bottom:
					item2 = unit.Bottom - item6.Bottom;
					break;
				case AnnotationAlignmentCommand.HorizontalCenter:
					item = (unit.Left + unit.Right - item6.Left - item6.Right) / 2.0;
					break;
				case AnnotationAlignmentCommand.VerticalCenter:
					item2 = (unit.Top + unit.Bottom - item6.Top - item6.Bottom) / 2.0;
					break;
				}
				dictionary[item6.Key] = (item, item2);
			}
		}
		List<AnnotationAlignmentMove> list6 = new List<AnnotationAlignmentMove>();
		foreach (Unit item7 in list3)
		{
			(double, double) tuple = dictionary[item7.Key];
			double item3 = tuple.Item1;
			double item4 = tuple.Item2;
			double num7 = item3 * cos + item4 * sin;
			double num8 = (0.0 - item3) * sin + item4 * cos;
			if (!double.IsFinite(num7) || !double.IsFinite(num8))
			{
				return new AnnotationAlignmentPlan(Array.Empty<AnnotationAlignmentMove>(), list2.Count, AnnotationAlignmentFailure.InvalidGeometry);
			}
			if (Math.Abs(num7) < 1E-09 && Math.Abs(num8) < 1E-09)
			{
				continue;
			}
			foreach (AnnotSpec member in item7.Members)
			{
				list6.Add(new AnnotationAlignmentMove(member.Id, num7, num8));
			}
		}
		return new AnnotationAlignmentPlan(list6, list2.Count, AnnotationAlignmentFailure.None);
		double End(Unit u)
		{
			if (!horizontal)
			{
				return u.Bottom;
			}
			return u.Right;
		}
		double Size(Unit u)
		{
			if (!horizontal)
			{
				return u.Height;
			}
			return u.Width;
		}
		double Start(Unit u)
		{
			if (!horizontal)
			{
				return u.Top;
			}
			return u.Left;
		}
	}

	public static IEnumerable<PdfPoint> VisualPoints(AnnotSpec annotation)
	{
		if (annotation.Type == "text")
		{
			if (annotation.Pts.Count < 2)
			{
				yield break;
			}
			foreach (PdfPoint item in TextAnnotationGeometry.Frame(annotation))
			{
				yield return item;
			}
			yield break;
		}
		foreach (PdfPoint pt in annotation.Pts)
		{
			yield return pt;
		}
		if (annotation.QuadRects != null)
		{
			foreach (PdfRect quadRect in annotation.QuadRects)
			{
				foreach (PdfPoint item2 in Corners(quadRect))
				{
					yield return item2;
				}
			}
		}
		if (!(annotation.Type == "stamp"))
		{
			yield break;
		}
		if (annotation.StampBox.Width > 0.0 || annotation.StampBox.Height > 0.0)
		{
			foreach (PdfPoint item3 in Corners(annotation.StampBox))
			{
				yield return item3;
			}
		}
		if (annotation.StampOutline == null)
		{
			yield break;
		}
		foreach (List<PdfPoint> item4 in annotation.StampOutline)
		{
			foreach (PdfPoint item5 in item4)
			{
				yield return item5;
			}
		}
	}

	private static IEnumerable<PdfPoint> Corners(PdfRect rect)
	{
		yield return new PdfPoint(rect.X, rect.Y);
		yield return new PdfPoint(rect.X + rect.Width, rect.Y);
		yield return new PdfPoint(rect.X + rect.Width, rect.Y + rect.Height);
		yield return new PdfPoint(rect.X, rect.Y + rect.Height);
	}
}
