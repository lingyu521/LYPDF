using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace PdfViewer.Annotations;

public static class AnnotationPagePlacement
{
	public static PdfPoint Map(PdfPoint point, AnnotationPageFrame source, AnnotationPageFrame target)
	{
		PdfRect pdfRect = source.Frame.ToDisplay(new PdfRect(point.X, point.Y, 0.0, 0.0));
		double x = target.Frame.CropPage.DisplayWidth + (pdfRect.X - source.Frame.CropPage.DisplayWidth) * source.UserUnit / target.UserUnit;
		double y = target.Frame.CropPage.DisplayHeight + (pdfRect.Y - source.Frame.CropPage.DisplayHeight) * source.UserUnit / target.UserUnit;
		return target.Frame.FromDisplay(x, y);
	}

	private static PdfRect Bounds(IEnumerable<PdfPoint> points)
	{
		PdfPoint[] source = points.ToArray();
		double num = source.Min((PdfPoint p) => p.X);
		double num2 = source.Min((PdfPoint p) => p.Y);
		return new PdfRect(num, num2, source.Max((PdfPoint p) => p.X) - num, source.Max((PdfPoint p) => p.Y) - num2);
	}

	private static double Normalize(double angle)
	{
		return (angle % 360.0 + 360.0) % 360.0;
	}

	public static void Apply(AnnotSpec spec, AnnotationPageFrame source, AnnotationPageFrame target)
	{
		if (!source.IsValid || !target.IsValid)
		{
			throw new InvalidDataException("Invalid annotation page geometry.");
		}
		double scale = source.UserUnit / target.UserUnit;
		double angle = (source.Frame.CropPage.Turns - target.Frame.CropPage.Turns) * 90;
		List<PdfPoint> pts = spec.Pts;
		List<PdfPoint> list = pts.Select(M).ToList();
		RevisionCloudGeometry.Outline? calloutCloud = spec.HasCallout && spec.Callout == AnnotationCallout.Cloud &&
			spec.ImportedCloudOutline is { } template ? template.At(AnnotationCalloutGeometry.CloudShape(spec)) : null;
		AnnotationCurveGeometry.Transform(spec, M);
		if (spec.Type == "text" && pts.Count >= 2)
		{
			double num = spec.TextBoxWidth ?? Math.Abs(pts[1].X - pts[0].X);
			double num2 = ((spec.TextBoxHeight > 0.0) ? spec.TextBoxHeight : Math.Abs(pts[1].Y - pts[0].Y));
			PdfPoint pdfPoint = M(pts[0]);
			List<PdfPoint> list2 =
			[
				pdfPoint,
				AnnotationPlacement.Rotate(new PdfPoint(pdfPoint.X + num * scale, pdfPoint.Y + num2 * scale), pdfPoint, spec.Rotation + angle),
			];
			if (spec.HasCallout)
			{
				list2.AddRange(list.Skip(AnnotationCalloutGeometry.KneeIndex));
				if (spec.CalloutCloudContact is { } contact)
					spec.CalloutCloudContact = AnnotationPlacement.Rotate(contact, new PdfPoint(0.5, 0.5), angle);
				spec.CalloutArrowScale *= scale;
				spec.CalloutCloudStrokeWidth *= scale;
			}
			spec.Pts = list2;
			if (calloutCloud != null)
			{
				var shape = AnnotationCalloutGeometry.CloudShape(spec);
				spec.ImportedCloudOutline = new(shape.Pts.ToArray(), calloutCloud.Curves.Select(curve =>
					new WaveBezier(M(curve.Start), M(curve.Control1), M(curve.Control2), M(curve.End))).ToArray(),
					RevisionCloudGeometry.Intensity(spec.CloudIntensity), spec.CalloutCloudStrokeWidth ?? spec.Thickness * scale,
					calloutCloud.Protrusion * scale);
			}
			if (spec.TextBoxWidth.HasValue)
			{
				spec.TextBoxWidth = num * scale;
			}
			spec.TextBoxHeight *= scale;
			spec.TextBoxMinHeight *= scale;
			spec.TextBoxMinWidth *= scale;
			spec.TextContentWidth *= scale;
			spec.TextContentHeight *= scale;
			if (spec.TextOutline != null)
			{
				spec.TextOutline = spec.TextOutline.Select((List<PdfPoint> poly) => poly.Select((PdfPoint p) => AnnotationPlacement.Rotate(p, new PdfPoint(0.0, 0.0), angle)).ToList()).ToList();
			}
		}
		else
		{
			bool flag;
			switch (spec.Type)
			{
			case "snapshot":
			case "squiggly":
			case "highlight":
			case "strikeout":
			case "underline":
			case "rect":
			case "ellipse":
			case "stamp":
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (flag)
			{
				PdfRect pdfRect = Bounds(list);
				List<PdfPoint> list3 =
				[
					new PdfPoint(pdfRect.X, pdfRect.Y),
					new PdfPoint(pdfRect.X + pdfRect.Width, pdfRect.Y + pdfRect.Height),
				];
				spec.Pts = list3;
			}
			else
			{
				spec.Pts = list;
			}
		}
		spec.Rotation = Normalize(spec.Rotation + angle);
		string type = spec.Type;
		if ((type == "stamp" || type == "snapshot"))
		{
			spec.VectorRotation = Normalize(spec.VectorRotation + angle);
			spec.StampBox = R(spec.StampBox);
			if (spec.StampOutline != null)
			{
				spec.StampOutline = spec.StampOutline.Select((List<PdfPoint> poly) => poly.Select(M).ToList()).ToList();
			}
		}
		if (spec.QuadRects != null)
		{
			spec.QuadRects = spec.QuadRects.Select(R).ToList();
		}
		if (spec.QuadRotations != null)
		{
			spec.QuadRotations = spec.QuadRotations.Select((double rotation) => Normalize(rotation + angle)).ToList();
		}
		if (spec.QuadShapes is { } shapes)
		{
			int turns = ((int)angle / 90 + 4) % 4;
			spec.QuadShapes = shapes.Select(shape => shape?.Transform(point => turns switch
			{
				1 => new PdfPoint(1 - point.Y, point.X),
				2 => new PdfPoint(1 - point.X, 1 - point.Y),
				3 => new PdfPoint(point.Y, 1 - point.X),
				_ => point
			})).ToList();
		}
		if (spec.ImportedPolylineStroke is { Start.HalfWidthPoints: not null } stroke && scale != 1)
			spec.ImportedPolylineStroke = stroke with { Start = stroke.Start with
				{ Scale = stroke.Start.Scale * scale, HalfWidthPoints = stroke.Start.HalfWidthPoints * scale } };
		spec.Thickness *= scale;
		spec.FillLineWidth *= scale;
		spec.FillDotSize *= scale;
		spec.FontSize *= scale;
		spec.StampFrameWidth *= scale;
		spec.FillScaleAt100Percent *= scale;
		double? fillScaleOverride = spec.FillScaleOverride;
		if (fillScaleOverride.HasValue)
		{
			double valueOrDefault = fillScaleOverride.GetValueOrDefault();
			spec.FillScaleOverride = valueOrDefault * scale;
		}
		if (spec.TextRuns != null)
		{
			spec.TextRuns = spec.TextRuns.Select((TextFormatRun run) => run with
			{
				FontSize = run.FontSize * scale
			}).ToList();
		}
		MeasurementSpec measurement = spec.Measurement;
		if (measurement != null)
		{
			PdfPoint pdfPoint2 = AnnotationPlacement.Rotate(measurement.LabelOffset, new PdfPoint(0.0, 0.0), angle);
			measurement.LabelOffset = new PdfPoint(pdfPoint2.X * scale, pdfPoint2.Y * scale);
			measurement.Scale = measurement.Scale with
			{
				MillimetresPerPoint = measurement.Scale.MillimetresPerPoint / scale
			};
			if (MeasurementGeometry.IsLinearDimension(measurement.Kind))
			{
				measurement.ProjectionRotation = MeasurementGeometry.NormalizeRotation(measurement.ProjectionRotation - angle);
			}
			measurement.LabelCacheKey = "";
		}
		PdfPoint M(PdfPoint p)
		{
			return Map(p, source, target);
		}
		PdfRect R(PdfRect r)
		{
			return Bounds(new PdfPoint[4]
			{
				M(new PdfPoint(r.X, r.Y)),
				M(new PdfPoint(r.X + r.Width, r.Y)),
				M(new PdfPoint(r.X + r.Width, r.Y + r.Height)),
				M(new PdfPoint(r.X, r.Y + r.Height))
			});
		}
	}
}
