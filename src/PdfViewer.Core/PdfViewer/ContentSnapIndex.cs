using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PdfViewer;

public sealed class ContentSnapIndex
{
	public sealed record Segment(PdfPoint A, PdfPoint B, int CurveId = 0);

	private sealed class Node
	{
		public double L;

		public double T;

		public double R;

		public double B;

		public Node? Left;

		public Node? Right;

		public Segment[]? Items;
	}

	[Flags]
	public enum Targets
	{
		Endpoint = 1,
		Midpoint = 2,
		Edge = 4,
		Intersection = 8,
		All = Endpoint | Midpoint | Edge | Intersection
	}

	private readonly Node _root;

	public int SegmentCount { get; }

	public ContentSnapIndex(IEnumerable<Segment> segments)
	{
		Segment[] array = segments.ToArray();
		SegmentCount = array.Length;
		_root = Build(array);
	}

	private static Node Build(Segment[] items)
	{
		Node node = new Node();
		if (items.Length == 0)
		{
			node.Items = items;
			return node;
		}
		node.L = items.Min((Segment s) => Math.Min(s.A.X, s.B.X));
		node.R = items.Max((Segment s) => Math.Max(s.A.X, s.B.X));
		node.T = items.Min((Segment s) => Math.Min(s.A.Y, s.B.Y));
		node.B = items.Max((Segment s) => Math.Max(s.A.Y, s.B.Y));
		if (items.Length <= 16)
		{
			node.Items = items;
			return node;
		}
		bool horizontal = node.R - node.L > node.B - node.T;
		Array.Sort(items, (Segment a, Segment b) => (horizontal ? (a.A.X + a.B.X) : (a.A.Y + a.B.Y)).CompareTo(horizontal ? (b.A.X + b.B.X) : (b.A.Y + b.B.Y)));
		int num = items.Length / 2;
		node.Left = Build(items[..num]);
		node.Right = Build(items[num..]);
		return node;
	}

	public bool TrySnap(PdfPoint point, double tolerance, out PdfPoint snapped, out string kind, Targets targets = Targets.All)
	{
		snapped = point;
		kind = "";
		if (!double.IsFinite(tolerance) || tolerance <= 0.0 || !double.IsFinite(point.X) || !double.IsFinite(point.Y))
		{
			return false;
		}
		List<Segment> nearby = new List<Segment>();
		Search(_root);
		nearby.RemoveAll((Segment s) => SquaredDistance(Project(s, point), point) > tolerance * tolerance);
		if ((targets & Targets.Intersection) != 0)
		{
			double num = tolerance * tolerance;
			bool flag = false;
			Segment[] array = nearby.OrderBy((Segment s) => Math.Min(s.A.X, s.B.X)).ToArray();
			for (int num2 = 0; num2 < array.Length; num2++)
			{
				Segment segment = array[num2];
				double num3 = Math.Max(segment.A.X, segment.B.X);
				if (SquaredDistance(Project(segment, point), point) > num)
				{
					continue;
				}
				for (int num4 = num2 + 1; num4 < array.Length && Math.Min(array[num4].A.X, array[num4].B.X) <= num3; num4++)
				{
					Segment segment2 = array[num4];
					if (!(SquaredDistance(Project(segment2, point), point) > num) && !(Math.Max(segment.A.Y, segment.B.Y) < Math.Min(segment2.A.Y, segment2.B.Y)) && !(Math.Max(segment2.A.Y, segment2.B.Y) < Math.Min(segment.A.Y, segment.B.Y)) && TryIntersection(segment, segment2, out var point2))
					{
						double num5 = SquaredDistance(point2, point);
						if (num5 <= num)
						{
							num = num5;
							snapped = point2;
							flag = true;
						}
					}
				}
			}
			if (flag)
			{
				kind = "交点";
				return true;
			}
		}
		string[] array2 = new string[3] { "端点", "中点", "线段" };
		foreach (string text in array2)
		{
			Targets targets2 = ((text == "端点") ? Targets.Endpoint : ((text == "中点") ? Targets.Midpoint : Targets.Edge));
			if ((targets & targets2) == 0)
			{
				continue;
			}
			double num7 = tolerance * tolerance;
			bool flag2 = false;
			foreach (Segment item in nearby)
			{
				PdfPoint[] enumerable;
				if (text == "端点")
				{
					enumerable = new PdfPoint[2] { item.A, item.B };
				}
				else
				{
					enumerable = ((!(text == "中点")) ? new PdfPoint[1] { Project(item, point) } : new PdfPoint[1]
					{
						new PdfPoint((item.A.X + item.B.X) / 2.0, (item.A.Y + item.B.Y) / 2.0)
					});
				}
				foreach (PdfPoint item2 in (IEnumerable<PdfPoint>)enumerable)
				{
					double num8 = Math.Pow(point.X - item2.X, 2.0) + Math.Pow(point.Y - item2.Y, 2.0);
					if (num8 <= num7)
					{
						num7 = num8;
						snapped = item2;
						flag2 = true;
					}
				}
			}
			if (flag2)
			{
				kind = text;
				return true;
			}
		}
		return false;
		void Search(Node node)
		{
			if (!(point.X + tolerance < node.L) && !(point.X - tolerance > node.R) && !(point.Y + tolerance < node.T) && !(point.Y - tolerance > node.B))
			{
				if (node.Items != null)
				{
					nearby.AddRange(node.Items);
				}
				else
				{
					Search(node.Left);
					Search(node.Right);
				}
			}
		}
	}

	private static PdfPoint Project(Segment s, PdfPoint p)
	{
		double num = s.B.X - s.A.X;
		double num2 = s.B.Y - s.A.Y;
		double num3 = num * num + num2 * num2;
		double num4 = ((num3 == 0.0) ? 0.0 : Math.Clamp(((p.X - s.A.X) * num + (p.Y - s.A.Y) * num2) / num3, 0.0, 1.0));
		return new PdfPoint(s.A.X + num4 * num, s.A.Y + num4 * num2);
	}

	private static double SquaredDistance(PdfPoint a, PdfPoint b)
	{
		return (a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y);
	}

	private static bool TryIntersection(Segment a, Segment b, out PdfPoint point)
	{
		point = default;
		if (a.CurveId != 0 && a.CurveId == b.CurveId)
		{
			return false;
		}
		double num = a.B.X - a.A.X;
		double num2 = a.B.Y - a.A.Y;
		double num3 = b.B.X - b.A.X;
		double num4 = b.B.Y - b.A.Y;
		double num5 = num * num4 - num2 * num3;
		if (Math.Abs(num5) <= 1E-12 * Math.Sqrt((num * num + num2 * num2) * (num3 * num3 + num4 * num4)))
		{
			return false;
		}
		double num6 = b.A.X - a.A.X;
		double num7 = b.A.Y - a.A.Y;
		double num8 = (num6 * num4 - num7 * num3) / num5;
		double num9 = (num6 * num2 - num7 * num) / num5;
		if (num8 < 0.0 || num8 > 1.0 || num9 < 0.0 || num9 > 1.0)
		{
			return false;
		}
		point = new PdfPoint(a.A.X + num8 * num, a.A.Y + num8 * num2);
		if (double.IsFinite(point.X))
		{
			return double.IsFinite(point.Y);
		}
		return false;
	}

	public static ContentSnapIndex FromPage(PdfDocument doc, int pageIndex) => FromPage(doc, pageIndex, [], default);

	public static ContentSnapIndex FromPage(PdfDocument doc, int pageIndex, int[] hiddenLayers,
		System.Threading.CancellationToken cancellationToken, bool displayOrientation = false)
	{
		List<Segment> result = new List<Segment>();
		int curveSequence = 0;
		nint num = doc.OpenPage(pageIndex);
		if (num == IntPtr.Zero)
		{
			throw new IOException("吸附页面加载失败。");
		}
		PdfPageBox bounds;
		int rotation = displayOrientation ? doc.GetPageRotation(pageIndex) : 0;
		try
		{
			bounds = PdfPageBox.ReadVisible(num);
			PdfiumNative.FS_MATRIX parent = new PdfiumNative.FS_MATRIX
			{
				a = 1f,
				d = 1f
			};
			for (int i = 0; i < PdfiumNative.FPDFPage_CountObjects(num); i++)
			{
				Visit(PdfiumNative.FPDFPage_GetObject(num, i), parent, 0);
			}
		}
		finally
		{
			PdfiumNative.FPDF_ClosePage(num);
		}
		return new ContentSnapIndex(result);
		PdfPoint Display(PdfPoint raw)
		{
			var p = bounds.FromPdf(raw);
			return rotation switch
			{
				1 => new(bounds.Height-p.Y,p.X),
				2 => new(bounds.Width-p.X,bounds.Height-p.Y),
				3 => new(p.Y,bounds.Width-p.X),
				_ => p
			};
		}
		void Add(PdfPoint a, PdfPoint b, int curveId = 0)
		{
			if (!a.Equals(b))
			{
				if (result.Count >= 2000000)
				{
					throw new IOException("页面矢量超过两百万线段，请分区处理。");
				}
				result.Add(new Segment(Display(a), Display(b), curveId));
			}
		}
		static PdfiumNative.FS_MATRIX Compose(PdfiumNative.FS_MATRIX child, PdfiumNative.FS_MATRIX fS_MATRIX)
		{
			return new PdfiumNative.FS_MATRIX
			{
				a = fS_MATRIX.a * child.a + fS_MATRIX.c * child.b,
				b = fS_MATRIX.b * child.a + fS_MATRIX.d * child.b,
				c = fS_MATRIX.a * child.c + fS_MATRIX.c * child.d,
				d = fS_MATRIX.b * child.c + fS_MATRIX.d * child.d,
				e = fS_MATRIX.a * child.e + fS_MATRIX.c * child.f + fS_MATRIX.e,
				f = fS_MATRIX.b * child.e + fS_MATRIX.d * child.f + fS_MATRIX.f
			};
		}
		static PdfPoint Map(PdfPoint p, PdfiumNative.FS_MATRIX m)
		{
			return new PdfPoint((double)m.a * p.X + (double)m.c * p.Y + (double)m.e, (double)m.b * p.X + (double)m.d * p.Y + (double)m.f);
		}
		void Visit(nint obj, PdfiumNative.FS_MATRIX parent2, int depth)
		{
			cancellationToken.ThrowIfCancellationRequested();
			if (obj == 0 || (hiddenLayers.Length != 0 && PdfLayers.Matches(doc,obj,hiddenLayers))) return;
			if (depth <= 32)
			{
				PdfiumNative.FPDFPageObj_GetMatrix(obj, out var matrix);
				PdfiumNative.FS_MATRIX fS_MATRIX = Compose(matrix, parent2);
				switch (PdfiumNative.FPDFPageObj_GetType(obj))
				{
				case 5:
				{
					for (ulong num6 = 0uL; num6 < (ulong)PdfiumNative.FPDFFormObj_CountObjects(obj); num6++)
					{
						Visit(PdfiumNative.FPDFFormObj_GetObject(obj, num6), fS_MATRIX, depth + 1);
					}
					break;
				}
				case 2:
				{
					PdfPoint? pdfPoint = null;
					PdfPoint? pdfPoint2 = null;
					int num2 = PdfiumNative.FPDFPath_CountSegments(obj);
					for (int j = 0; j < num2; j++)
					{
						nint segment = PdfiumNative.FPDFPath_GetPathSegment(obj, j);
						PdfiumNative.FPDFPathSegment_GetPoint(segment, out var x, out var y);
						PdfPoint pdfPoint3 = Map(new PdfPoint(x, y), fS_MATRIX);
						int num3 = PdfiumNative.FPDFPathSegment_GetType(segment);
						if (num3 == 2)
						{
							pdfPoint2 = pdfPoint3;
							pdfPoint = pdfPoint2;
						}
						else if (pdfPoint.HasValue)
						{
							if (num3 == 1 && j + 2 < num2)
							{
								PdfPoint pdfPoint4 = pdfPoint3;
								PdfiumNative.FPDFPathSegment_GetPoint(PdfiumNative.FPDFPath_GetPathSegment(obj, ++j), out x, out y);
								PdfPoint pdfPoint5 = Map(new PdfPoint(x, y), fS_MATRIX);
								segment = PdfiumNative.FPDFPath_GetPathSegment(obj, ++j);
								PdfiumNative.FPDFPathSegment_GetPoint(segment, out x, out y);
								PdfPoint pdfPoint6 = Map(new PdfPoint(x, y), fS_MATRIX);
								PdfPoint value = pdfPoint.Value;
								int curveId = ++curveSequence;
								for (int k = 1; k <= 24; k++)
								{
									double num4 = (double)k / 24.0;
									double num5 = 1.0 - num4;
									PdfPoint pdfPoint7 = new PdfPoint(num5 * num5 * num5 * value.X + 3.0 * num5 * num5 * num4 * pdfPoint4.X + 3.0 * num5 * num4 * num4 * pdfPoint5.X + num4 * num4 * num4 * pdfPoint6.X, num5 * num5 * num5 * value.Y + 3.0 * num5 * num5 * num4 * pdfPoint4.Y + 3.0 * num5 * num4 * num4 * pdfPoint5.Y + num4 * num4 * num4 * pdfPoint6.Y);
									Add(pdfPoint.Value, pdfPoint7, curveId);
									pdfPoint = pdfPoint7;
								}
								pdfPoint3 = pdfPoint6;
							}
							else
							{
								Add(pdfPoint.Value, pdfPoint3);
								pdfPoint = pdfPoint3;
							}
							if (PdfiumNative.FPDFPathSegment_GetClose(segment) != 0 && pdfPoint2.HasValue)
							{
								Add(pdfPoint.Value, pdfPoint2.Value);
								pdfPoint = pdfPoint2;
							}
						}
					}
					break;
				}
				}
			}
		}
	}
}
