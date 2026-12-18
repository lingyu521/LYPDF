// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using WinUI.TableView;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task VerifyRectangularCloudToolsAsync(string directory, Action<bool, string> check,
		Func<UIElement, string, Task> capture)
	{
		string file = Path.Combine(directory, "rectangular-clouds.pdf");
		await Task.Run(() => PdfBlankDocument.WriteNew(file, 600, 460, 1));
		check(await OpenPdfAsync(file), "open empty sheet for cloud tools");
		SetContinuousReading(false);
		GoToFitPage(0);
		await WaitForTextProbeLayoutAsync();
		await ApplyAnnotIconsAsync();
		foreach (var button in new[] { TglAnnotRectCloud, TglAnnotRectCloudCallout })
		{
			string tool = (string)button.Tag;
			check(button.Content is Image { Source: not null } && AnnotToolButtons.Contains(button) &&
				AnnotationMenu.Items.OfType<MenuFlyoutItem>().Any(i => i.Text == ToolName(tool) && Equals(i.Tag, tool)),
				tool + " real icon, toolbar and menu");
		}
		await capture(AnnotBar, "cloud-tools");
		AnnotTool_Click(TglAnnotRectCloud, new RoutedEventArgs());
		AnnotPointerPressed((195, 115));
		AnnotPointerReleased((195, 115));
		AnnotPointerPressed((195, 40));
		check(_polyPts.Count == 1 && AnnotsHere.Count == 0 && TglAnnotRectCloud.IsChecked == true &&
			TglAnnotRevisionCloud.IsChecked != true, "reject degenerate rectangle and keep first corner");
		Preview(55, 40);
		AnnotPointerPressed((55, 40));
		AnnotPointerReleased((55, 40));
		var rect = AnnotsHere.Single();
		check(rect.Type == "rect" && RevisionCloudGeometry.IsCloud(rect) && !rect.HasFillContent &&
			rect.Pts.Count == 2 && _annotTool == null && _lastAnnotationDrawingCommand == RectCloudTool,
			"two clicks create a hollow rectangular cloud in reverse direction");
		await _s.Undo.UndoAsync();
		check(AnnotsHere.Count == 0, "undo rectangle as one markup");
		await _s.Undo.RedoAsync();
		check(AnnotsHere.Count == 1, "redo rectangular cloud");
		AnnotTool_Click(TglAnnotRectCloudCallout, new RoutedEventArgs());
		AnnotPointerPressed((55, 165));
		AnnotPointerReleased((55, 165));
		AnnotPointerPressed((59, 169));
		check(_polyPts.Count == 1 && !_calloutCloudReady, "undersized callout does not open text editor");
		Preview(195, 240);
		AnnotPointerPressed((195, 240));
		check(_calloutCloudReady && StampGhostLayer.Children.Count > 0 && _inlineTextEditor == null &&
			AnnotsHere.Count == 1, "ready to place rectangular cloud label");
		check(UndoMultiPointVertex() && _polyPts.Count == 1 && !_calloutCloudReady, "undo only opposite corner");
		AnnotPointerPressed((199, 245));
		AnnotPointerMoved((320, 202));
		FinishLabel(320, 202, "复核净高");
		var callout = AnnotsHere.Last();
		check(callout.Callout == AnnotationCallout.Cloud && !callout.HasPolygonCloud && callout.Pts.Count == 5 &&
			callout.IssueText == "复核净高" && _lastAnnotationDrawingCommand == RectCloudCalloutTool, "callout issue equals its label");
		AnnotTool_Click(TglAnnotRectCloudCallout, new RoutedEventArgs());
		AnnotPointerPressed((50, 295));
		AnnotPointerPressed((182, 374));
		CancelMultiPointAnnotation();
		check(_polyPts.Count == 0 && !_calloutCloudReady && StampGhostLayer.Children.Count == 0 &&
			AnnotsHere.Count == 2, "cancel before label placement");
		AnnotTool_Click(TglAnnotRectCloudCallout, new RoutedEventArgs());
		AnnotPointerPressed((50, 295));
		AnnotPointerPressed((182, 374));
		FinishLabel(230, 335, "");
		check(AnnotsHere.Count == 3 && AnnotsHere.Last().IssueText == "", "blank rectangular cloud callout");
		AnnotTool_Click(TglAnnotRevisionCloud, new RoutedEventArgs());
		AnnotPointerPressed((290, 40));
		AnnotPointerPressed((355, 47));
		AnnotPointerPressed((340, 105));
		AnnotMultiPointFinish();
		check(AnnotsHere.Last().Type == "polygon" && RevisionCloudGeometry.IsCloud(AnnotsHere.Last()), "free cloud remains polygon");
		AnnotTool_Click(TglAnnotRevisionCloud, new RoutedEventArgs());
		AnnotPointerPressed((400, 40), controlDown: true);
		AnnotPointerMoved((530, 115));
		AnnotPointerReleased((530, 115));
		check(AnnotsHere.Last().Type == "rect" && RevisionCloudGeometry.IsCloud(AnnotsHere.Last()), "Ctrl drag still draws rectangle");
		AnnotTool_Click(TglAnnotCloudCallout, new RoutedEventArgs());
		AnnotPointerPressed((410, 285), controlDown: true);
		AnnotPointerMoved((535, 348));
		AnnotPointerReleased((535, 348));
		FinishLabel(462, 398, "Ctrl");
		check(AnnotsHere.Last() is { Callout: AnnotationCallout.Cloud, HasPolygonCloud: false }, "Ctrl drag still creates a cloud callout");
		AnnotTool_Click(TglAnnotCloudCallout, new RoutedEventArgs());
		AnnotPointerPressed((490, 161));
		AnnotPointerPressed((560, 190));
		AnnotPointerPressed((520, 240));
		AnnotMultiPointFinish();
		FinishLabel(460, 255, "多边形");
		check(AnnotsHere.Last().HasPolygonCloud, "free cloud callout remains polygon");
		SetAnnotTool(null);
		foreach (var a in AnnotsHere) a.Author = "QA";
		rect = AnnotsHere.Single(a => a.Id == rect.Id);
		rect.Note = "旧内容";
		RefreshAnnoPanelList();
		check(_allAnnotationRows.Single(row => row.Spec.Id == rect.Id).IssueText == rect.Note, "old contents visible in issue column");
		SaveIssue(_s, 0, rect, "");
		RefreshAnnoPanelList();
		check(_allAnnotationRows.Single(row => row.Spec.Id == rect.Id).IssueText == "", "clear a legacy issue in the list");
		await _s.Undo.UndoAsync();
		check(rect.IssueText == "旧内容", "undo restores the old contents");
		await _s.Undo.RedoAsync();
		await RegionWaitAsync(() => _s.BookmarkReadOperations == 0, "cloud sample ready");
		check(await SaveCurrentPdfAsync(), "save cloud fixture");
		using (await PdfiumGate.EnterAsync())
		{
			using var pdf = new PdfDocument(file);
			var marks = AnnotPdfReader.Read(pdf)[0];
			check(marks.Count == 7 && marks.Any(a => a.Id == rect.Id && a.Type == "rect" && RevisionCloudGeometry.IsCloud(a) && a.IssueText == "" && a.Note == "旧内容") &&
				marks.Any(a => a.Id == callout.Id && a.IssueText == "复核净高" && a.HasCallout && !a.HasPolygonCloud) &&
				marks.Any(a => a.HasCallout && a.Text == ""), "reopen both new tools, blank and nonblank callouts");
		}
		await capture(ContentHost, "cloud-sheet");
		bool previous = _annotationDockBottom;
		SetAnnotationDock(true, persist: false);
		SelectPanelTab(2);
		RefreshAnnoPanelList();
		await RegionWaitAsync(() => AnnoListPanel.ActualWidth > 0 && AnnoListPanel.IsLoaded, "show actual annotation table");
		var columns = AnnoListPanel.Columns;
		check(columns.Count(c => Equals(c.Header, DraftText("问题描述", "Issue description"))) == 1 &&
			!columns.Any(c => Equals(c.Header, UiText.L("内容"))) &&
			_allAnnotationRows.Any(row => row.IssueText == "复核净高"), "only one issue column with visible contents");
		foreach (var column in columns)
		{
			if (column.CanSort) SortAnnotationColumn(column);
			AnnoListPanel.UpdateLayout();
			await Task.Delay(45);
			var title = TypographyVisuals(AnnoListPanel).OfType<TableViewColumnHeader>()
				.SelectMany(h => TypographyVisuals(h).OfType<TextBlock>()).FirstOrDefault(t => t.Text == column.Header?.ToString());
			check(title != null && !title.IsTextTrimmed && title.ActualWidth > 0, "full header " + column.Header);
		}
		await capture(AnnoListPanel, "cloud-list");
		ClearAnnotationTableSorting();
		SetAnnotationDock(false, persist: false);
		SelectPanelTab(2);
		AnnoListPanel.UpdateLayout();
		await Task.Delay(160);
		check(columns.All(c => c.Width.Value >= (c.MinWidth ?? 0)), "side dock respects all minimum widths");
		await capture(AnnoListPanel, "cloud-list-side");
		SetAnnotationDock(previous, persist: false);

		void Preview(double x, double y)
		{
			AnnotPointerMoved((x,y));
			RefreshMultiPointPreview();
			check(_multiPointPreview?.Children.OfType<Microsoft.UI.Xaml.Shapes.Path>().Any(p =>
				p.Data is PathGeometry g && g.Figures.Any(f => f.Segments.OfType<BezierSegment>().Any())) == true,
				"live scalloped preview for " + _annotTool);
		}

		void FinishLabel(double x, double y, string label)
		{
			AnnotPointerPressed((x,y));
			check(_inlineTextEditor != null && _inlineCalloutVisual != null, "label editor with leader");
			SetInlineText(label);
			ResizeInlineText();
			FinishInlineText();
		}
	}
}
