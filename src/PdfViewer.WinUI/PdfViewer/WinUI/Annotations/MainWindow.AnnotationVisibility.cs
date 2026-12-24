// SPDX-License-Identifier: GPL-3.0-only
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	// View-only, shared by tabs and both panes in this window. Never stored in the PDF.
	private volatile bool _annotationsVisible = true;
	private string AnnotationVisibilityIcon => _annotationsVisible ? "AnnotationsShown" : "AnnotationsHidden";

	private void SyncAnnotationVisibilityButton()
	{
		TglAnnotationVisibility.IsChecked = _annotationsVisible;
		TglAnnotationVisibility.IsEnabled = _doc is { IsDisposed: false } && !_shutdownRequested;
		string name = DraftText("显示批注", "Show annotations");
		AutomationProperties.SetName(TglAnnotationVisibility, name);
		ToolTipService.SetToolTip(TglAnnotationVisibility, _annotationsVisible
			? DraftText("隐藏批注（仅影响查看）", "Hide annotations in this window") : name);
	}

	private void AnnotationVisibility_Click(object sender, RoutedEventArgs e)
	{
		bool visible = TglAnnotationVisibility.IsChecked == true;
		if (_doc == null || _annotDragging || _polyPts.Count > 0 || _geomDrag != GeomDrag.None ||
			_inlineTextIme?.IsActive == true || _staAnnotationInput?.Composing == true || _contentTextEditor != null)
		{
			SyncAnnotationVisibilityButton();
			TxtStatus.Text = DraftText("请先完成当前编辑，再切换批注显示。", "Finish the current edit before toggling annotations.");
			return;
		}
		if (!visible)
		{
			FinishInlineText();
			CancelFormatPainter();
			CancelImageLeader();
			CancelAddLeader();
			CancelMarquee();
			if (_annotTool != null && !IsLayerPick(_annotTool)) SetCursorMode(CursorMode.Select);
			ExitAnnotationGroupEditing(restoreSelection: false);
			ClearExternalPointerSelection();
			SelectAnnot(null, rebuildLayer: false);
		}
		SetAnnotationVisibility(visible);
		TxtStatus.Text = visible ? DraftText("已显示批注", "Annotations shown") :
			DraftText("已隐藏批注，保存和导出不受影响。", "Annotations hidden. Saving and exporting are unchanged.");
	}

	private void ShowAnnotationsForEditing()
	{
		if (!_annotationsVisible) SetAnnotationVisibility(true);
	}

	private void SetAnnotationVisibility(bool visible)
	{
		if (_annotationsVisible == visible) return;
		_annotationsVisible = visible;
		SyncAnnotationVisibilityButton();
		UiCommand.Start(() => ApplyStatusToggleIconAsync(TglAnnotationVisibility, AnnotationVisibilityIcon));
		InvalidateAnnotationControlSnap();
		AnnotLayer.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
		// External appearances may already be in a base bitmap, tiles or an adjacent page.
		// Retire these generations without invalidating the text selection or document history.
		InvalidateReadingRaster();
		_ownedBaseRaster = null;
		PageImage.Source = null;
		_continuousGeneration++;
		_continuousPresentedKey = _continuousRequestedKey = "";
		_continuousPreviewKeys.Clear();
		if (_continuousHost != null)
			foreach (var image in _continuousHost.Children.OfType<Image>().Where(i => i.Tag is int))
				image.Source = null;
		if (_thumbs != null)
			foreach (var item in _thumbs)
			{
				item.Preview = null;
				item.Image = null;
				_thumbnailRenderAnnotationState.Remove(item);
			}
		RefreshThumbList();
		RequestRender("AnnotationVisibility");
		QueueContinuousRender();
		EditingReview?.AnnotationVisibilityChanged();
	}
}
