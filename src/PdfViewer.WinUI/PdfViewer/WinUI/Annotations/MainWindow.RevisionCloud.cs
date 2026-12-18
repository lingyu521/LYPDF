using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using Windows.Foundation;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private const string RectCloudTool = "rectcloud";

	private static bool UsesCustomClosedStroke(AnnotSpec annotation) =>
		annotation.LineStyle == LineStyles.Wavy ||
		(RevisionCloudGeometry.IsCloud(annotation) && RevisionCloudGeometry.Intensity(annotation.CloudIntensity) > 0.0);

	private void DrawCloudStroke(AnnotSpec annotation, RevisionCloudGeometry.Outline cloud, double opacity)
	{
		var figure = new PathFigure
		{
			StartPoint = ToPoint(cloud.Curves[0].Start),
			IsClosed = true,
			IsFilled = false
		};
		foreach (var curve in cloud.Curves)
			figure.Segments.Add(new BezierSegment
			{
				Point1 = ToPoint(curve.Control1),
				Point2 = ToPoint(curve.Control2),
				Point3 = ToPoint(curve.End)
			});
		var geometry = new PathGeometry();
		geometry.Figures.Add(figure);
		AnnotLayer.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
		{
			Data = geometry,
			Stroke = new SolidColorBrush(ToColor(annotation.Color)),
			StrokeThickness = Math.Max(0.5, ViewportZoomMath.PtToDip(annotation.Thickness)),
			StrokeLineJoin = PenLineJoin.Round,
			Opacity = opacity,
			IsHitTestVisible = false
		});

		static Point ToPoint(PdfPoint p) => new(ViewportZoomMath.PtToDip(p.X), ViewportZoomMath.PtToDip(p.Y));
	}

	private static bool HitCloudStroke(AnnotSpec annotation, double x, double y)
	{
		if (!RevisionCloudGeometry.IsCloud(annotation) || RevisionCloudGeometry.Intensity(annotation.CloudIntensity) <= 0.0)
			return false;

		var (left, top, right, bottom) = AnnotBoundsPt(annotation);
		double tolerance = 4.0 + Math.Max(0, annotation.Thickness);
		// The normal lobe pitch is under 40 points. Allow larger curves where
		// outlines with very long perimeters reach the geometry budget.
		double margin = 22.0 + tolerance + (right - left + bottom - top) * Math.Max(2, annotation.Pts.Count) / 4096;
		if (x < left - margin || x > right + margin || y < top - margin || y > bottom + margin ||
			RevisionCloudGeometry.Create(annotation) is not { } cloud)
			return false;

		PdfPoint previous = cloud.Curves[^1].End;
		foreach (PdfPoint point in cloud.Sample())
		{
			if (DistToSeg(x, y, previous, point) <= tolerance)
				return true;
			previous = point;
		}
		return false;
	}

	private void RefreshCloudProperties(AnnotSpec annotation, bool containsLockedAnnotations)
	{
		if (PropLineStyle.Items[(int)LineStyles.TextLine] is ComboBoxItem textOption)
		{
			textOption.IsEnabled = TextLinePattern.Supports(annotation);
			textOption.Visibility = textOption.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
		}
		bool supported = RevisionCloudGeometry.Supports(annotation);
		if (PropLineStyle.Items[(int)LineStyles.RevisionCloud] is ComboBoxItem option)
		{
			option.IsEnabled = supported;
			option.Visibility = supported ? Visibility.Visible : Visibility.Collapsed;
		}
		bool cloudy = CanEditCloudIntensity(annotation);
		PropCloudIntensityGroup.Visibility = cloudy ? Visibility.Visible : Visibility.Collapsed;
		if (cloudy)
		{
			PropCloudIntensity.IsEnabled = !containsLockedAnnotations;
			PropCloudIntensity.Value = RevisionCloudGeometry.Intensity(annotation.CloudIntensity);
		}
	}

	private void PropCloudIntensity_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
	{
		if (_propUpdating || _selSpec is not { } annotation || !CanEditCloudIntensity(annotation))
			return;
		if (!double.IsFinite(args.NewValue))
		{
			RefreshPropPanel();
			return;
		}
		ApplyStyleEdit(s => s with { CloudIntensity = RevisionCloudGeometry.Intensity(args.NewValue) },
			UiText.L("云线强度"), CanEditCloudIntensity);
	}

	private static bool CanEditCloudIntensity(AnnotSpec annotation) =>
		RevisionCloudGeometry.IsCloud(annotation) || annotation is { HasCallout: true, Callout: AnnotationCallout.Cloud };

	private static bool HasShapeFillProperties(AnnotSpec annotation) =>
		(annotation.Type is "rect" or "ellipse" or "polygon" or "arc") && !RevisionCloudGeometry.IsCloud(annotation);

	private static void ConfigureRevisionCloud(AnnotSpec annotation)
	{
		annotation.LineStyle = LineStyles.RevisionCloud;
		annotation.FillStyle = FillStyles.None;
		annotation.FillColor = 0;
		annotation.ExternalPattern = null;
		annotation.IsFillHighlight = false;
	}

	private void ShowPointerAnnotationProperties()
	{
		if (_selSpec != null && (_annotationSideTab != 3 || _sidePanelCollapsed || _annotationPaneCollapsed))
			SelectPanelTab(3);
	}
}
