using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfViewer.Annotations;

public sealed class AnnotationControlPointIndex
{
	private sealed record Item(string AnnotationId, PdfPoint Point);

	private sealed class Node
	{
		public double L;

		public double T;

		public double R;

		public double B;

		public Node? Left;

		public Node? Right;

		public Item[]? Items;
	}

	private readonly Node _root;

	public int PointCount { get; }

	public AnnotationControlPointIndex(IEnumerable<AnnotSpec> annotations)
	{
		Item[] array = annotations.SelectMany((AnnotSpec a) => from p in ControlPoints(a).Distinct()
			select new Item(a.Id, p)).ToArray();
		PointCount = array.Length;
		_root = Build(array);
	}

	private static Node Build(Item[] items)
	{
		Node node = new Node();
		if (items.Length == 0)
		{
			node.Items = items;
			return node;
		}
		node.L = items.Min((Item i) => i.Point.X);
		node.R = items.Max((Item i) => i.Point.X);
		node.T = items.Min((Item i) => i.Point.Y);
		node.B = items.Max((Item i) => i.Point.Y);
		if (items.Length <= 16)
		{
			node.Items = items;
			return node;
		}
		bool horizontal = node.R - node.L > node.B - node.T;
		Array.Sort(items, (Item a, Item b) => (horizontal ? a.Point.X : a.Point.Y).CompareTo(horizontal ? b.Point.X : b.Point.Y));
		int num = items.Length / 2;
		node.Left = Build(items[..num]);
		node.Right = Build(items[num..]);
		return node;
	}

	public bool TrySnap(PdfPoint point, double tolerance, out PdfPoint snapped, IReadOnlySet<string>? excludedIds = null, Func<PdfPoint, bool>? allowed = null)
	{
		snapped = point;
		if (!Finite(point) || !double.IsFinite(tolerance) || tolerance <= 0.0)
		{
			return false;
		}
		double best = tolerance * tolerance;
		bool found = false;
		PdfPoint result = point;
		Search(_root);
		snapped = result;
		return found;
		void Search(Node node)
		{
			if (!(point.X + tolerance < node.L) && !(point.X - tolerance > node.R) && !(point.Y + tolerance < node.T) && !(point.Y - tolerance > node.B))
			{
				if (node.Items == null)
				{
					Search(node.Left);
					Search(node.Right);
				}
				else
				{
					Item[] items = node.Items;
					foreach (Item item in items)
					{
						IReadOnlySet<string>? readOnlySet = excludedIds;
						if ((readOnlySet == null || !readOnlySet.Contains(item.AnnotationId)) && (allowed == null || allowed(item.Point)))
						{
							double num = item.Point.X - point.X;
							double num2 = item.Point.Y - point.Y;
							double num3 = num * num + num2 * num2;
							if (num3 <= best)
							{
								best = num3;
								result = item.Point;
								found = true;
							}
						}
					}
				}
			}
		}
	}

	private static bool Finite(PdfPoint point)
	{
		if (double.IsFinite(point.X))
		{
			return double.IsFinite(point.Y);
		}
		return false;
	}

	public static IReadOnlyList<PdfPoint> ControlPoints(AnnotSpec annotation)
	{
		List<PdfPoint> pts = annotation.Pts;
		if (annotation.PageMeasurementScale != null || pts.Count == 0 || pts.Any((PdfPoint v) => !Finite(v)))
		{
			return Array.Empty<PdfPoint>();
		}
		if (annotation.Measurement != null)
		{
			return pts.ToArray();
		}
		if (annotation.HasCallout)
			return [.. TextAnnotationGeometry.Frame(annotation), .. AnnotationCalloutGeometry.Controls(annotation).Where((_, i) => AnnotationCalloutGeometry.VisibleControl(annotation, i))];
		bool flag;
		switch (annotation.Type)
		{
		case "line":
		case "polyline":
		case "polygon":
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (flag)
		{
			if (!ShapeVisible(annotation))
			{
				return Array.Empty<PdfPoint>();
			}
			if (!(annotation.Type == "line"))
			{
				return pts.ToArray();
			}
			return pts.Take(2).ToArray();
		}
		if (annotation.Type == "pen")
		{
			if (!ShapeVisible(annotation))
			{
				return Array.Empty<PdfPoint>();
			}
			PdfPoint[] array = new PdfPoint[2]
			{
				pts[0],
				default
			};
			array[1] = pts[pts.Count - 1];
			return array.Distinct().ToArray();
		}
		if (pts.Count < 2)
		{
			return Array.Empty<PdfPoint>();
		}
		if (annotation.Type == "text")
		{
			if (string.IsNullOrEmpty(annotation.Text) || PdfContentOps.A(annotation.Color) == 0)
			{
				return Array.Empty<PdfPoint>();
			}
			return FramePoints(TextAnnotationGeometry.Frame(annotation));
		}
		switch (annotation.Type)
		{
		case "rect":
		case "ellipse":
		case "stamp":
		case "snapshot":
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (!flag)
		{
			return Array.Empty<PdfPoint>();
		}
		string type = annotation.Type;
		if ((type == "stamp" || type == "snapshot"))
		{
			if (!double.IsFinite(annotation.FillOpacity) || annotation.FillOpacity <= 0.0)
			{
				return Array.Empty<PdfPoint>();
			}
		}
		else if (!ShapeVisible(annotation))
		{
			return Array.Empty<PdfPoint>();
		}
		double num = pts.Min((PdfPoint v) => v.X);
		double num2 = pts.Max((PdfPoint v) => v.X);
		double num3 = pts.Min((PdfPoint v) => v.Y);
		double num4 = pts.Max((PdfPoint v) => v.Y);
		if (num2 - num < 1E-08 || num4 - num3 < 1E-08)
		{
			return Array.Empty<PdfPoint>();
		}
		if (annotation.Type == "ellipse")
		{
			return [				new PdfPoint((num + num2) / 2.0, num3),				new PdfPoint(num2, (num3 + num4) / 2.0),				new PdfPoint((num + num2) / 2.0, num4),				new PdfPoint(num, (num3 + num4) / 2.0)
];
		}
		return FramePoints([			new PdfPoint(num, num3),			new PdfPoint(num2, num3),			new PdfPoint(num2, num4),			new PdfPoint(num, num4)
]);
	}

	private static bool ShapeVisible(AnnotSpec annotation)
	{
		if (PdfContentOps.A(annotation.Color) <= 0 || !(annotation.Thickness > 0.0))
		{
			if (annotation.FillOpacity > 0.0)
			{
				return annotation.HasFillContent;
			}
			return false;
		}
		return true;
	}

	private static IReadOnlyList<PdfPoint> FramePoints(IReadOnlyList<PdfPoint> corners)
	{
		if (corners.Count != 4 || corners.Any((PdfPoint p) => !Finite(p)))
		{
			return Array.Empty<PdfPoint>();
		}
		PdfPoint[] array = new PdfPoint[8];
		for (int num = 0; num < 4; num++)
		{
			PdfPoint pdfPoint = corners[num];
			PdfPoint pdfPoint2 = corners[(num + 1) % 4];
			array[num * 2] = pdfPoint;
			array[num * 2 + 1] = new PdfPoint((pdfPoint.X + pdfPoint2.X) / 2.0, (pdfPoint.Y + pdfPoint2.Y) / 2.0);
		}
		return array;
	}
}
