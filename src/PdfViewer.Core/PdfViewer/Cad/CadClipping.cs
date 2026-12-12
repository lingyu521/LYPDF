using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Clipper2Lib;

namespace PdfViewer.Cad;

internal static class CadClipping
{
	private const double Epsilon = 1E-06;

	public static bool Inside(CadPoint point, CadClipRegion clip)
	{
		int num = 0;
		foreach (IReadOnlyList<CadPoint> contour in clip.Contours)
		{
			bool flag = false;
			int num2 = 0;
			int index = contour.Count - 1;
			while (num2 < contour.Count)
			{
				CadPoint a = contour[index];
				CadPoint b = contour[num2];
				if (Math.Abs(Cross(a, b, point)) <= 1E-06 * Math.Sqrt(Distance2(a, b)) && point.X >= Math.Min(a.X, b.X) - 1E-06 && point.X <= Math.Max(a.X, b.X) + 1E-06 && point.Y >= Math.Min(a.Y, b.Y) - 1E-06 && point.Y <= Math.Max(a.Y, b.Y) + 1E-06)
				{
					return true;
				}
				if (a.Y > point.Y != b.Y > point.Y && point.X < (b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y) + a.X)
				{
					flag = !flag;
				}
				index = num2++;
			}
			if (flag)
			{
				num += ((Area(contour) >= 0.0) ? 1 : (-1));
			}
		}
		return num != 0;
	}

	public static CadClipRegion? NormalizeClip(IReadOnlyList<List<CadPoint>> contours)
	{
		PathsD subject = ToPaths(contours);
		PathsD subject2 = Clipper.BooleanOp(ClipType.Union, subject, null, FillRule.EvenOdd, 6);
		PathsD pathsD = Clipper.BooleanOp(ClipType.Union, subject, null, FillRule.NonZero, 6);
		if (Math.Abs(Clipper.Area(Clipper.Xor(subject2, pathsD, FillRule.NonZero, 6))) > 1E-08)
		{
			return null;
		}
		return new CadClipRegion(((IEnumerable<PathD>)pathsD).Select((Func<PathD, IReadOnlyList<CadPoint>>)((PathD p) => p.Select((PointD q) => new CadPoint(q.x, q.y)).ToArray())).ToArray());
	}

	public static CadClipRegion NormalizeClip(IReadOnlyList<List<CadPoint>> contours, int fillRule)
	{
		if (fillRule != 1 && fillRule != 2)
		{
			throw new ArgumentOutOfRangeException("fillRule");
		}
		return new CadClipRegion(((IEnumerable<PathD>)Clipper.BooleanOp(ClipType.Union, ToPaths(contours), null, (fillRule != 1) ? FillRule.NonZero : FillRule.EvenOdd, 6)).Select((Func<PathD, IReadOnlyList<CadPoint>>)((PathD p) => p.Select((PointD q) => new CadPoint(q.x, q.y)).ToArray())).ToArray());
	}

	public static IReadOnlyList<CadPathEntity> Clip(CadPathEntity path, CadClipRegion clip, double tolerance)
	{
		if (clip.Contours.Count == 0)
		{
			return Array.Empty<CadPathEntity>();
		}
		if (clip.IsConvex)
		{
			return Clip(path, clip.Contours[0], tolerance);
		}
		List<List<CadPoint>> contours = Flatten(path.Segments, tolerance);
		List<CadPathEntity> list = new List<CadPathEntity>();
		PathsD pathsD = ToPaths(clip.Contours);
		if (path.FillRule != 0)
		{
			List<CadPathSegment> list2 = Segments(Clipper.Intersect(Clipper.BooleanOp(ClipType.Union, ToPaths(contours), null, (path.FillRule != 1) ? FillRule.NonZero : FillRule.EvenOdd, 6), pathsD, FillRule.NonZero, 6), close: true);
			if (list2.Count > 0)
			{
				list.Add(path with
				{
					Segments = list2,
					Stroke = false,
					FillRule = 2
				});
			}
		}
		if (path.Stroke)
		{
			ClipperD clipperD = new ClipperD(6);
			clipperD.AddOpenSubject(ToPaths(contours));
			clipperD.AddClip(pathsD);
			PathsD solutionClosed = new PathsD();
			PathsD pathsD2 = new PathsD();
			if (!clipperD.Execute(ClipType.Intersection, FillRule.NonZero, solutionClosed, pathsD2))
			{
				throw new IOException("CAD stroke clipping failed.");
			}
			List<CadPathSegment> list3 = Segments(pathsD2, close: false);
			if (list3.Count > 0)
			{
				list.Add(path with
				{
					Segments = list3,
					FillRule = 0
				});
			}
		}
		return list;
	}

	public static bool IntersectsRect(CadClipRegion clip, IReadOnlyList<CadPoint> corners)
	{
		if (corners.Count < 3)
		{
			return false;
		}
		return Math.Abs(Clipper.Area(Clipper.Intersect(new PathsD
		{
			new PathD(corners.Select((CadPoint p) => new PointD(p.X, p.Y)))
		}, ToPaths(clip.Contours), FillRule.NonZero, 6))) > 1E-12;
	}

	private static PathsD ToPaths<T>(IEnumerable<T> contours) where T : IEnumerable<CadPoint>
	{
		return new PathsD(contours.Select((T c) => new PathD(c.Select((CadPoint p) => new PointD(p.X, p.Y)))));
	}

	private static List<CadPathSegment> Segments(PathsD paths, bool close)
	{
		List<CadPathSegment> list = new List<CadPathSegment>();
		foreach (PathD path in paths)
		{
			if (path.Count >= (close ? 3 : 2))
			{
				list.Add(new CadPathSegment(CadSegmentKind.Move, new CadPoint(path[0].x, path[0].y)));
				for (int i = 1; i < path.Count; i++)
				{
					CadPoint end = new CadPoint(path[i].x, path[i].y);
					bool close2 = close && i == path.Count - 1;
					list.Add(new CadPathSegment(CadSegmentKind.Line, end, default, default, close2));
				}
			}
		}
		return list;
	}

	public static bool Inside(CadPoint p, IReadOnlyList<CadPoint> polygon)
	{
		if (polygon.Count < 3)
		{
			return false;
		}
		double num = Area(polygon);
		double num2 = ((num >= 0.0) ? 1 : (-1));
		for (int i = 0; i < polygon.Count; i++)
		{
			if (num2 * Cross(polygon[i], polygon[(i + 1) % polygon.Count], p) < -1E-06 * Math.Sqrt(Distance2(polygon[i], polygon[(i + 1) % polygon.Count])))
			{
				return false;
			}
		}
		return Math.Abs(num) > 1E-06;
	}

	public static bool IsConvex(IReadOnlyList<CadPoint> polygon)
	{
		if (polygon.Count < 3 || Math.Abs(Area(polygon)) < 1E-06)
		{
			return false;
		}
		double num = 0.0;
		for (int i = 0; i < polygon.Count; i++)
		{
			double num2 = Cross(polygon[i], polygon[(i + 1) % polygon.Count], polygon[(i + 2) % polygon.Count]);
			if (!(Math.Abs(num2) < 1E-06))
			{
				if (num == 0.0)
				{
					num = Math.Sign(num2);
				}
				else if (num * num2 < -1E-06)
				{
					return false;
				}
			}
		}
		return true;
	}

	public static IReadOnlyList<CadPathEntity> Clip(CadPathEntity path, IReadOnlyList<CadPoint> polygon, double tolerance)
	{
		if (polygon.Count < 3)
		{
			return Array.Empty<CadPathEntity>();
		}
		List<List<CadPoint>> list = Flatten(path.Segments, tolerance);
		List<CadPathEntity> list2 = new List<CadPathEntity>();
		if (path.FillRule != 0)
		{
			List<CadPathSegment> list3 = new List<CadPathSegment>();
			foreach (List<CadPoint> item in list)
			{
				List<CadPoint> list4 = ClipPolygon(item, polygon);
				if (list4.Count >= 3 && !(Math.Abs(Area(list4)) < 1E-06))
				{
					list3.Add(new CadPathSegment(CadSegmentKind.Move, list4[0]));
					for (int i = 1; i < list4.Count; i++)
					{
						CadPoint end = list4[i];
						bool close = i == list4.Count - 1;
						list3.Add(new CadPathSegment(CadSegmentKind.Line, end, default, default, close));
					}
				}
			}
			if (list3.Count > 0)
			{
				list2.Add(path with
				{
					Segments = list3,
					Stroke = false
				});
			}
		}
		if (path.Stroke)
		{
			List<CadPathSegment> list5 = new List<CadPathSegment>();
			foreach (List<CadPoint> item2 in list)
			{
				CadPoint? cadPoint = null;
				for (int j = 1; j < item2.Count; j++)
				{
					if (!ClipLine(item2[j - 1], item2[j], polygon, out var start, out var end2))
					{
						cadPoint = null;
						continue;
					}
					if (!cadPoint.HasValue || Distance2(cadPoint.Value, start) > 1E-12)
					{
						list5.Add(new CadPathSegment(CadSegmentKind.Move, start));
					}
					list5.Add(new CadPathSegment(CadSegmentKind.Line, end2));
					cadPoint = end2;
				}
			}
			if (list5.Count > 0)
			{
				list2.Add(path with
				{
					Segments = list5,
					FillRule = 0
				});
			}
		}
		return list2;
	}

	public static List<List<CadPoint>> Flatten(IReadOnlyList<CadPathSegment> segments, double tolerance)
	{
		List<List<CadPoint>> list = new List<List<CadPoint>>();
		List<CadPoint> list2 = null;
		CadPoint cadPoint = default;
		CadPoint cadPoint2 = default;
		foreach (CadPathSegment segment in segments)
		{
			if (segment.Kind == CadSegmentKind.Move)
			{
				list2 = new List<CadPoint>();
				list.Add(list2);
				list2.Add(segment.End);
				cadPoint = (cadPoint2 = segment.End);
				if (segment.Close)
				{
					list2.Add(cadPoint2);
				}
				continue;
			}
			if (list2 == null)
			{
				throw new IOException("PDF path starts without a move segment.");
			}
			if (segment.Kind == CadSegmentKind.Cubic)
			{
				FlattenCubic(cadPoint, segment.Control1, segment.Control2, segment.End, tolerance, list2, 0);
			}
			else
			{
				list2.Add(segment.End);
			}
			cadPoint = segment.End;
			if (segment.Close)
			{
				if (Distance2(cadPoint, cadPoint2) > 1E-12)
				{
					list2.Add(cadPoint2);
				}
				cadPoint = cadPoint2;
			}
			if (list2.Count <= 500000)
			{
				continue;
			}
			throw new IOException("Clipped PDF curve exceeds the conversion point budget.");
		}
		return list;
	}

	private static void FlattenCubic(CadPoint p0, CadPoint p1, CadPoint p2, CadPoint p3, double tolerance, List<CadPoint> points, int depth)
	{
		double num = p3.X - p0.X;
		double num2 = p3.Y - p0.Y;
		double num3 = Math.Sqrt(num * num + num2 * num2);
		double val = ((num3 < 1E-15) ? Math.Sqrt(Distance2(p0, p1)) : (Math.Abs(num * (p1.Y - p0.Y) - num2 * (p1.X - p0.X)) / num3));
		double val2 = ((num3 < 1E-15) ? Math.Sqrt(Distance2(p0, p2)) : (Math.Abs(num * (p2.Y - p0.Y) - num2 * (p2.X - p0.X)) / num3));
		double num4 = Math.Sqrt(Distance2(p0, p1)) + Math.Sqrt(Distance2(p1, p2)) + Math.Sqrt(Distance2(p2, p3)) - num3;
		if (depth >= 24 || (Math.Max(val, val2) <= tolerance && num4 <= tolerance))
		{
			points.Add(p3);
			return;
		}
		if (points.Count > 500000)
		{
			throw new IOException("Clipped PDF curve exceeds the conversion point budget.");
		}
		CadPoint cadPoint = Mid(p0, p1);
		CadPoint cadPoint2 = Mid(p1, p2);
		CadPoint cadPoint3 = Mid(p2, p3);
		CadPoint cadPoint4 = Mid(cadPoint, cadPoint2);
		CadPoint cadPoint5 = Mid(cadPoint2, cadPoint3);
		CadPoint cadPoint6 = Mid(cadPoint4, cadPoint5);
		FlattenCubic(p0, cadPoint, cadPoint4, cadPoint6, tolerance, points, depth + 1);
		FlattenCubic(cadPoint6, cadPoint5, cadPoint3, p3, tolerance, points, depth + 1);
	}

	private static List<CadPoint> ClipPolygon(IReadOnlyList<CadPoint> input, IReadOnlyList<CadPoint> clip)
	{
		List<CadPoint> list = input.ToList();
		if (list.Count > 1)
		{
			CadPoint a = list[0];
			List<CadPoint> list2 = list;
			if (Distance2(a, list2[list2.Count - 1]) < 1E-12)
			{
				list.RemoveAt(list.Count - 1);
			}
		}
		double num = ((Area(clip) >= 0.0) ? 1 : (-1));
		for (int i = 0; i < clip.Count; i++)
		{
			if (list.Count <= 0)
			{
				break;
			}
			CadPoint a2 = clip[i];
			CadPoint b = clip[(i + 1) % clip.Count];
			List<CadPoint> list3 = list;
			list = new List<CadPoint>();
			CadPoint p = list3[list3.Count - 1];
			bool flag = num * Cross(a2, b, p) >= -1E-06;
			foreach (CadPoint item in list3)
			{
				bool flag2 = num * Cross(a2, b, item) >= -1E-06;
				if (flag2 != flag)
				{
					list.Add(Intersection(p, item, a2, b));
				}
				if (flag2)
				{
					list.Add(item);
				}
				p = item;
				flag = flag2;
			}
		}
		return list;
	}

	private static bool ClipLine(CadPoint a, CadPoint b, IReadOnlyList<CadPoint> clip, out CadPoint start, out CadPoint end)
	{
		double num = 0.0;
		double num2 = 1.0;
		double num3 = ((Area(clip) >= 0.0) ? 1 : (-1));
		for (int i = 0; i < clip.Count; i++)
		{
			CadPoint a2 = clip[i];
			CadPoint b2 = clip[(i + 1) % clip.Count];
			double num4 = num3 * Cross(a2, b2, a);
			double num5 = num3 * Cross(a2, b2, b);
			if (num4 < -1E-06 && num5 < -1E-06)
			{
				start = (end = default);
				return false;
			}
			if (!(num4 >= -1E-06) || !(num5 >= -1E-06))
			{
				double val = num4 / (num4 - num5);
				if (num4 < 0.0)
				{
					num = Math.Max(num, val);
				}
				else
				{
					num2 = Math.Min(num2, val);
				}
				if (num > num2 + 1E-06)
				{
					start = (end = default);
					return false;
				}
			}
		}
		start = new CadPoint(a.X + (b.X - a.X) * num, a.Y + (b.Y - a.Y) * num);
		end = new CadPoint(a.X + (b.X - a.X) * num2, a.Y + (b.Y - a.Y) * num2);
		return Distance2(start, end) > 1E-12;
	}

	private static CadPoint Intersection(CadPoint p, CadPoint q, CadPoint a, CadPoint b)
	{
		double num = Cross(a, b, p);
		double num2 = Cross(a, b, q);
		double num3 = ((Math.Abs(num - num2) < 1E-20) ? 0.0 : (num / (num - num2)));
		return new CadPoint(p.X + num3 * (q.X - p.X), p.Y + num3 * (q.Y - p.Y));
	}

	private static CadPoint Mid(CadPoint a, CadPoint b)
	{
		return new CadPoint((a.X + b.X) / 2.0, (a.Y + b.Y) / 2.0);
	}

	private static double Distance2(CadPoint a, CadPoint b)
	{
		return (a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y);
	}

	private static double Cross(CadPoint a, CadPoint b, CadPoint p)
	{
		return (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
	}

	private static double Area(IReadOnlyList<CadPoint> p)
	{
		double num = 0.0;
		for (int i = 0; i < p.Count; i++)
		{
			CadPoint cadPoint = p[i];
			CadPoint cadPoint2 = p[(i + 1) % p.Count];
			num += cadPoint.X * cadPoint2.Y - cadPoint2.X * cadPoint.Y;
		}
		return num / 2.0;
	}
}
