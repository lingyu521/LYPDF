using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PdfViewer.Annotations;

internal static class BluebeamCurveInterop
{
	private const int FieldsPerVertex = 5;

	internal static bool Read(nint annotation, AnnotSpec spec, double pageHeight)
	{
		if (PdfiumNative.FPDFAnnot_HasKey(annotation, "Curves") == 0)
		{
			spec.CurveSegments = null;
			return true;
		}
		var vertices = AnnotationCurveGeometry.Vertices(spec);
		if (!AnnotationCurveGeometry.Supports(spec) || vertices.Count > AnnotationCurveGeometry.MaxSegments)
			return false;
		nuint count = PdfiumNative.FPDFAnnot_GetLypdfCurveHandles(annotation, null, 0);
		if (count == 0 || count % FieldsPerVertex != 0 || count > (nuint)(vertices.Count * FieldsPerVertex))
			return false;
		var values = new float[(int)count];
		if (PdfiumNative.FPDFAnnot_GetLypdfCurveHandles(annotation, values, count) != count)
			return false;

		var incoming = vertices.ToArray();
		var outgoing = vertices.ToArray();
		var present = new HashSet<int>();
		for (int offset = 0; offset < values.Length; offset += FieldsPerVertex)
		{
			int vertex = (int)values[offset];
			if (vertex >= vertices.Count || !present.Add(vertex))
				return false;
			incoming[vertex] = new(values[offset + 1], pageHeight - values[offset + 2]);
			outgoing[vertex] = new(values[offset + 3], pageHeight - values[offset + 4]);
		}
		int edges = vertices.Count - (AnnotationCurveGeometry.Closed(spec) ? 0 : 1);
		var segments = new List<AnnotationCurveSegment>();
		for (int edge = 0; edge < edges; edge++)
		{
			int next = (edge + 1) % vertices.Count;
			if (!outgoing[edge].Equals(vertices[edge]) || !incoming[next].Equals(vertices[next]))
				segments.Add(new(edge, outgoing[edge], incoming[next]));
		}
		spec.CurveSegments = segments.Count == 0 ? null : segments;
		return AnnotationCurveGeometry.IsValid(spec);
	}

	internal static void Write(nint annotation, AnnotSpec spec, IReadOnlyList<PdfPoint> vertices,
		Func<PdfPoint, PdfPoint> toPdf)
	{
		if (spec.CurveSegments is not { Count: > 0 } segments)
			return;
		if (!AnnotationCurveGeometry.IsValid(spec))
			throw new IOException("Cannot write invalid PDF Bézier handles.");
		var incoming = new Dictionary<int, PdfPoint>();
		var outgoing = new Dictionary<int, PdfPoint>();
		foreach (var segment in segments)
		{
			outgoing.Add(segment.Edge, toPdf(segment.Control1));
			incoming.Add((segment.Edge + 1) % vertices.Count, toPdf(segment.Control2));
		}
		var nodes = incoming.Keys.Concat(outgoing.Keys).Distinct().Order().ToArray();
		var values = new float[nodes.Length * FieldsPerVertex];
		for (int i = 0; i < nodes.Length; i++)
		{
			int node = nodes[i];
			PdfPoint before = incoming.GetValueOrDefault(node, vertices[node]);
			PdfPoint after = outgoing.GetValueOrDefault(node, vertices[node]);
			int offset = i * FieldsPerVertex;
			values[offset] = node;
			values[offset + 1] = (float)before.X;
			values[offset + 2] = (float)before.Y;
			values[offset + 3] = (float)after.X;
			values[offset + 4] = (float)after.Y;
		}
		if (PdfiumNative.FPDFAnnot_SetLypdfCurveHandles(annotation, values, (nuint)values.Length) == 0)
			throw new IOException("Cannot store the editable PDF Bézier handles.");
	}
}
