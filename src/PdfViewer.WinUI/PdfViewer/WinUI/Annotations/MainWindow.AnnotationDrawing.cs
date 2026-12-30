using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.Windows.Storage.Pickers;
using PdfViewer.Annotations;
using PdfViewer.Automation;
using PdfViewer.Cad;
using PdfViewer.Drawings;
using PdfViewer.Localization;
using PdfViewer.Ocr;
using PdfViewer.Services;
using PdfViewer.Services.Annotations;
using PdfViewer.Services.App;
using PdfViewer.Services.Automation;
using PdfViewer.Services.Cad;
using PdfViewer.Services.Drawings;
using PdfViewer.Services.Ocr;
using PdfViewer.Services.Signatures;
using PdfViewer.Services.Theme;
using PdfViewer.UndoRedo;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;
using WinRT;
using WinRT.Interop;
using WinRT.LYPDF_WinUIVtableClasses;
using WinUI.TableView;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Text;
using Windows.UI.ViewManagement;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private void MenuSnapshot_Click(object sender, RoutedEventArgs e)
	{
		SetAnnotTool("snapshot");
	}

	private void AnnotTool_Click(object sender, RoutedEventArgs e)
	{
		ToggleButton toggleButton = (ToggleButton)sender;
		string text = (string)toggleButton.Tag;
		if (TextMarkupTools.Contains(text))
		{
			if (_textSel.TryGetValue(_page, out (int, int) value) && value.Item2 > 0)
			{
				toggleButton.IsChecked = _annotTool == text;
				AddTextMarkupFromSelection(text);
				return;
			}
			SetAnnotTool(_annotTool == text ? null : text);
			if (_annotTool != null)
				_ = ObserveReaderWorkAsync(EnsureTextSnapshotAsync(), "ANNOT-TEXT-TOOL");
		}
		else if (text == "stamp" && _annotTool != "stamp")
		{
			toggleButton.IsChecked = false;
			ShowStampPicker(toggleButton);
		}
		else if (_annotTool == text)
		{
			SetAnnotTool(null);
		}
		else
		{
			SetAnnotTool(text);
		}
	}

	private void ShowStampPicker(FrameworkElement anchor)
	{
		MenuFlyout menuFlyout = new MenuFlyout();
		PopulateStampPicker(menuFlyout.Items);
		menuFlyout.ShowAt(anchor);
	}

	private void PopulateStampPicker(IList<MenuFlyoutItemBase> items)
	{
		string[] stampLabels = StampLabels;
		foreach (string text in stampLabels)
		{
			MenuFlyoutItem menuFlyoutItem = new MenuFlyoutItem
			{
				Text = ((text == _stampLabel) ? ("✓ " + UiText.L(text)) : UiText.L(text))
			};
			string picked = text;
			menuFlyoutItem.Click += (object _, RoutedEventArgs _) =>
			{
				_stampLabel = picked;
				_customStampTemplate = null;
				SaveAnnotDefaults();
				SetAnnotTool("stamp");
				TxtStatus.Text = UiText.LF($"图章「{picked}」—— 移动预览，单击盖章");
			};
			items.Add(menuFlyoutItem);
		}
		items.Add(new MenuFlyoutSeparator());
		if (_customStamps == null)
		{
			_customStamps = CustomStampStore.Load();
		}
		foreach (AnnotSpec stamp in _customStamps)
		{
			MenuFlyoutItem menuFlyoutItem2 = new MenuFlyoutItem
			{
				Text = stamp.StampLabel
			};
			menuFlyoutItem2.Click += (object _, RoutedEventArgs _) =>
			{
				_customStampTemplate = stamp;
				SetAnnotTool("stamp");
			};
			items.Add(menuFlyoutItem2);
		}
		MenuFlyoutItem menuFlyoutItem3 = new MenuFlyoutItem
		{
			Text = UiText.L("导入自定义图章（PDF / 图片）…")
		};
		menuFlyoutItem3.Click += async (object _, RoutedEventArgs _) =>
		{
			await ImportCustomStampAsync();
		};
		items.Add(menuFlyoutItem3);
		MenuFlyoutItem menuFlyoutItem4 = new MenuFlyoutItem
		{
			Text = UiText.L("指定图章文件夹…")
		};
		menuFlyoutItem4.Click += (object _, RoutedEventArgs _) =>
		{
			ChooseStampFolder();
		};
		items.Add(menuFlyoutItem4);
		try
		{
			string[] array = StampFolderCatalog.Files(_viewerPreferences.StampFolder);
			if (array.Length == 0)
			{
				return;
			}
			MenuFlyoutSubItem menuFlyoutSubItem = new MenuFlyoutSubItem
			{
				Text = UiText.L("文件夹图章")
			};
			stampLabels = array;
			foreach (string path in stampLabels)
			{
				MenuFlyoutItem menuFlyoutItem5 = new MenuFlyoutItem
				{
					Text = System.IO.Path.GetFileName(path)
				};
				menuFlyoutItem5.Click += async (object _, RoutedEventArgs _) =>
				{
					await UseFolderStampAsync(path);
				};
				menuFlyoutSubItem.Items.Add(menuFlyoutItem5);
			}
			items.Add(menuFlyoutSubItem);
		}
		catch (Exception ex)
		{
			TxtStatus.Text = UiText.L("图章文件夹读取失败：") + ex.Message;
		}
	}

	private void SetAnnotTool(string? tool, bool rememberCommand = true, LineStyles? lineStyle = null)
	{
		if (EditingReview is { Aligning:true } review) review.CancelAlignment();
		CancelAddLeader();
		ClearCopiedSnapshotOutline();
		CancelFormatPainter();
		CancelImageLeader();
		ToggleButton[] annotToolButtons;
		if (tool != null && (BlockDraftNavigation() || (tool != LassoTool && SignedDocumentEditingBlocked())))
		{
			foreach (var button in _draftButtons) button.IsChecked = (string)button.Tag == _annotTool;
			annotToolButtons = AnnotToolButtons;
			foreach (ToggleButton obj in annotToolButtons)
			{
				obj.IsChecked = (string)obj.Tag == _annotTool;
			}
			return;
		}
		if (tool != null)
		{
			if (!IsLayerPick(tool) && tool is not ("snapshot" or "erase" or "erasepolygon"))
				ShowAnnotationsForEditing();
			ExitContentEditing();
		}
		if (tool != null && tool != LassoTool)
		{
			ExitAnnotationGroupEditing(restoreSelection: false);
		}
		_measurementDrawing = null;
		_measurementDrawingScale = null;
		_calibratingMeasurement = false;
		bool eraseRangeToolActive = EraseRangeToolActive;
		if (_inlineTextEditor != null)
		{
			FinishInlineText(returnToPointer: false);
		}
		_markupPicking = false;
		CancelPointerMarquee();
		bool resetClicks = tool != null || TwoPointAnnotationActive;
		_annotTool = tool;
		_drawingLineStyle = tool is "line" or "polyline" ? lineStyle : null;
		if (rememberCommand)
		{
			RememberAnnotationDrawingCommand(tool);
			if (tool == "highlight")
				_lastAnnotationDrawingCommand = null;
		}
		if (resetClicks)
		{
			_clickCount = 0;
			_clickLastMs = 0L;
		}
		_eraseDrawingTarget = null;
		_snapIndicator = null;
		SyncViewToolbar();
		if (tool != null && tool != LassoTool && !IsLayerPick(tool) && !EraseRangeToolActive && !TextMarkupTools.Contains(tool) && MenuSnapContent.IsChecked)
		{
			UiCommand.Start(() => EnsureContentSnapAsync());
		}
		_stampGhost = null;
		StampGhostLayer.Children.Clear();
		annotToolButtons = AnnotToolButtons;
		foreach (ToggleButton obj2 in annotToolButtons)
		{
			obj2.IsChecked = (string)obj2.Tag == tool;
		}
		if (IsCoolGrayTheme)
		{
			UiCommand.Start(() => ApplyAnnotIconsAsync());
		}
		_polyPts.Clear();
		_calloutCloudReady = false;
		_polyHasHover = false;
		_penPts.Clear();
		_annotDragging = false;
		_multiPointRawHover = null;
		CancelPenPreview();
		if (_multiPointPreviewPending)
		{
			CompositionTarget.Rendering -= MultiPointPreviewFrame;
			_multiPointPreviewPending = false;
		}
		if (_multiPointPreview != null)
		{
			AnnotLayer.Children.Remove(_multiPointPreview);
		}
		_multiPointPreview = null;
		DrawDrawingSnapMarker();
		if (eraseRangeToolActive)
		{
			ContentHost.ReleasePointerCaptures();
			PickCursorLayer.Children.Clear();
		}
		if (tool != null && tool != LassoTool && CursorModeNow == CursorMode.Select)
		{
			_cursorMode = CursorMode.Hand;
			_textSnap = null;
			_textSelecting = false;
			ClearSelection();
		}
		RefreshModeUi();
		Logger.Info($"[TOOL] pid={Environment.ProcessId} 工具={tool ?? "-"} 模式={CursorModeNow}");
		TextBlock txtStatus = TxtStatus;
		string text;
		if (tool == null)
		{
			text = UiText.L("已退出批注模式");
		}
		else if (TwoPointAnnotationActive)
		{
			text = TwoPointDrawingPrompt();
		}
		else if (MultiPointTools.Contains(tool))
		{
			text = UiText.LF($"批注：{ToolName(tool)} —— 逐点单击；Enter / 双击完成，Backspace 撤回，Esc 取消");
		}
		else
		{
			text = ((tool == "pen") ? UiText.LF($"批注：{ToolName(tool)} —— 按住拖动，抬笔定稿") : UiText.LF($"批注：{ToolName(tool)} —— 在页面上拖动即可绘制"));
		}
		txtStatus.Text = text;
		if (IsCalloutTool(tool))
			TxtStatus.Text = CalloutPrompt();
		if (IsArcTool(tool))
			TxtStatus.Text = ArcDrawingPrompt();
		if (tool == "cloud")
			TxtStatus.Text = UiText.L("逐点绘制云线，按 Enter 闭合。按住 Ctrl 可拖出矩形云线");
		SyncLayerPick(tool);
		if (tool == LassoTool)
			TxtStatus.Text = UiText.L("套索选择：按住左键圈选批注，按 Ctrl 或 Shift 可追加选择");
		if (tool == "erase")
		{
			TxtStatus.Text = UiText.L("擦除内容：拖动框选，松开执行；Esc 取消。");
		}
		if (tool == "erasepolygon")
		{
			TxtStatus.Text = UiText.L("多边形擦除：逐点拾取，双击或 Enter 执行；Esc 取消。");
		}
		bool flag;
		switch (tool)
		{
		case "erase":
		case "erasepolygon":
		case "rect":
		case RectCloudTool:
		case RectCloudCalloutTool:
		case "line":
		case "polyline":
		case "polygon":
			case CircularArcTool:
			case EllipticalArcTool:
			case SectorArcTool:
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		SyncDraftTool(tool);
		if (flag)
		{
			Scroller.Focus(FocusState.Programmatic);
		}
	}

	internal static string ToolName(string tool)
	{
		return tool switch
		{
			"rect" => UiText.L("矩形"), 
			"ellipse" => UiText.L("椭圆"), 
			"line" => UiText.L("直线"), 
			CircularArcTool => UiText.L("圆弧"),
			EllipticalArcTool => UiText.L("椭圆弧"),
			SectorArcTool => UiText.L("扇形"),
			"pen" => UiText.L("自由笔"), 
			"polyline" => UiText.L("折线"), 
			"polygon" => UiText.L("多边形"), 
			"cloud" => UiText.L("修订云线"),
			RectCloudTool => DraftText("矩形云线", "Rectangular cloud"),
			RectCloudCalloutTool => DraftText("矩形云线引注", "Rectangular cloud callout"),
			ArrowCalloutTool => UiText.L("引线文本框"),
			CloudCalloutTool => UiText.L("云线引注"),
			LassoTool => UiText.L("套索选择"),
			"text" => UiText.L("文本框"), 
			"reply" => UiText.L("回复"), 
			"highlight" => UiText.L("高亮"), 
			"underline" => UiText.L("下划线"), 
			"strikeout" => UiText.L("删除线"), 
			"squiggly" => UiText.L("波浪线"), 
			"stamp" => UiText.L("图章"), 
			"snapshot" => UiText.L("快照"), 
			"erase" => UiText.L("矩形擦除"), 
			"erasepolygon" => UiText.L("多边形擦除"), 
			_ => tool, 
		};
	}

	internal bool AnnotPointerPressed((double X, double Y) pagePt, bool controlDown = false)
	{
		if (_annotTool == null || _doc == null)
		{
			return false;
		}
		if (!double.IsFinite(pagePt.X) || !double.IsFinite(pagePt.Y))
		{
			return false;
		}
		Scroller.Focus(FocusState.Programmatic);
		if (_annotTool == LassoTool)
		{
			BeginMarquee(ToDip(new PdfPoint(pagePt.X, pagePt.Y)), pointerSelection: true, lasso: true);
			return true;
		}
		if (IsLayerPick(_annotTool))
		{
			var pickPoint = new PdfPoint(pagePt.X, pagePt.Y);
			RunWindowCommand(() => QueueLayerPickAsync(pickPoint, controlDown));
			return true;
		}
		bool startCloudRectangle = controlDown && (_annotTool == "cloud" || CloudCalloutPickingVertices);
		if (startCloudRectangle)
		{
			_polyPts.Clear();
			_polyHasHover = false;
			_multiPointRawHover = null;
		}
		var rawPoint = new PdfPoint(pagePt.X, pagePt.Y);
		PdfPoint pdfPoint = AssistDrawingPoint(rawPoint, DrawingShiftDown);
		if (DraftingSymbols.Find(_annotTool) is { } draft)
		{
			PickDraft(draft, pdfPoint);
			return true;
		}
		if (startCloudRectangle && _annotTool == CloudCalloutTool)
		{
			StartCalloutCloudRectangle(rawPoint, pdfPoint);
			return true;
		}
		if (IsCalloutTool(_annotTool) && !CloudCalloutPickingVertices && !PickingRectCloudCallout && _inlineTextEditor == null)
		{
			PickCalloutPoint(pdfPoint);
			return true;
		}
		if (startCloudRectangle)
		{
			_annotDragging = true;
			_annotRawFrom = new PdfPoint(pagePt.X, pagePt.Y);
			_annotFrom = _annotTo = pdfPoint;
			RefreshMultiPointPreview();
			TxtStatus.Text = UiText.L("拖动确定矩形云线的范围");
			return true;
		}
		string annotTool = _annotTool;
		bool flag = ((annotTool == "erase" || annotTool == "erasepolygon"));
		if (flag && (_annotTool == "erase" || _polyPts.Count == 0))
		{
			BeginEraseDrawingTarget();
		}
		if (_annotTool == "text")
		{
			var text = new AnnotSpec { Type = "text", Color = _annotStroke };
			ApplyAnnoDefault(text);
			text.Pts = [pdfPoint, pdfPoint.Offset(180, text.TextBoxMinHeight > 0
				? text.TextBoxMinHeight : TextAnnotationGeometry.ContentHeight(text))];
			BeginInlineText(text);
			return true;
		}
		if (_annotTool == "stamp")
		{
			AnnotSpec annotSpec = StampAt(pdfPoint);
			if (annotSpec != null && CommitSpec(annotSpec))
				ReturnToAnnotationPointer();
			return true;
		}
		if (TextMarkupTools.Contains(_annotTool))
		{
			return BeginMarkupTextPick(pagePt);
		}
		if (PointPickingAnnotationActive)
		{
			if (IsArcTool(_annotTool))
			{
				PickArcPoint(pdfPoint);
				return true;
			}
			Scroller.Focus(FocusState.Programmatic);
			if (NearPolygonStart(pdfPoint, rawPoint))
			{
				FinishPointDraft(ClosingOrdinaryPolyline);
				return true;
			}
			if (CloudCalloutPickingVertices && _polyPts.Count >= AnnotationCalloutGeometry.MaximumCloudVertices)
			{
				TxtStatus.Text = UiText.L("已达云线引注节点上限，按 Enter 闭合或撤回上一点。");
				return true;
			}
			if (PickingRectangleCorners)
			{
				if (_polyPts.Count == 0)
				{
					_annotRawFrom = rawPoint;
					_annotFrom = _annotTo = pdfPoint;
					_polyPts.Add(pdfPoint);
				}
				else
				{
					ResolveRectangleCorner(rawPoint, pdfPoint);
					if (DrawingConstraints.VisibleDrag(_annotFrom, _annotTo, DrawingPixelsPerPoint, area: true))
					{
						_polyPts[0] = _annotFrom;
						_polyPts.Add(_annotTo);
					}
				}
			}
			else if (_polyPts.Count == 0 || Distance(_polyPts[^1], pdfPoint) * DrawingPixelsPerPoint >= 2.0)
				_polyPts.Add(pdfPoint);
			_multiPointRawHover = null;
			_polyHover = pdfPoint;
			_polyHasHover = true;
			if (TwoPointAnnotationActive)
			{
				if (_polyPts.Count == 2)
					AnnotMultiPointFinish();
				else
					RefreshMultiPointPreview();
				return true;
			}
			RefreshMultiPointPreview();
			if (_measurementDrawing.HasValue || _calibratingMeasurement)
			{
				AutoFinishMeasurement();
				return true;
			}
			TxtStatus.Text = ((_annotTool == "erasepolygon") ? UiText.LF($"多边形擦除：已拾取 {_polyPts.Count} 个点（双击或 Enter 擦除，Esc 取消）") : UiText.LF($"{ToolName(_annotTool)}：{_polyPts.Count} 个点 · Enter 完成 · Backspace 撤回 · Esc 取消"));
			return true;
		}
		if (_annotTool == "pen")
		{
			_penPts.Clear();
			_penPts.Add(pdfPoint);
			_annotDragging = true;
			RebuildAnnotLayer(includeDraft: true);
			return true;
		}
		_annotDragging = true;
		_annotRawFrom = new PdfPoint(pagePt.X, pagePt.Y);
		_annotFrom = (_annotTo = pdfPoint);
		return true;
	}

	internal void AnnotPointerMoved((double X, double Y) pagePt)
	{
		if (IsLayerPick(_annotTool)) return;
		if (!double.IsFinite(pagePt.X) || !double.IsFinite(pagePt.Y))
		{
			return;
		}
		if (MultiPointAnnotationActive && _polyPts.Count > 0)
		{
			_multiPointRawHover = new PdfPoint(pagePt.X, pagePt.Y);
			QueueMultiPointPreview();
			return;
		}
		PdfPoint? snapIndicator = _snapIndicator;
		PdfPoint pdfPoint = AssistDrawingPoint(new PdfPoint(pagePt.X, pagePt.Y), DrawingShiftDown);
		if (DraftingSymbols.Find(_annotTool) is { } draft)
		{
			PreviewDraft(DraftAt(draft, pdfPoint));
			if (!Nullable.Equals(snapIndicator, _snapIndicator)) DrawDrawingSnapMarker();
			return;
		}
		if (IsCalloutTool(_annotTool) && !CloudCalloutPickingVertices && !PickingRectCloudCallout && _inlineTextEditor == null)
		{
			PreviewCallout(pdfPoint);
			if (!Nullable.Equals(snapIndicator, _snapIndicator))
				DrawDrawingSnapMarker();
			return;
		}
		if (PointPickingAnnotationActive && _polyPts.Count > 0)
		{
			_polyHover = pdfPoint;
			_polyHasHover = true;
			QueueMultiPointPreview();
		}
		else if (_markupPicking)
		{
			_markupLast = pagePt;
			UpdateTextSelectDrag(pagePt.X, pagePt.Y);
		}
		else if (!_annotDragging)
		{
			if (_annotTool != null && !Nullable.Equals(snapIndicator, _snapIndicator))
			{
				if (MultiPointAnnotationActive)
				{
					DrawDrawingSnapMarker();
				}
				else
				{
					RebuildAnnotLayer(includeDraft: false, refreshPanels: false);
				}
			}
		}
		else if (_annotTool == "pen")
		{
			if (_penPts.Count > 0 && Distance(_penPts[^1], pdfPoint) >= PenSampleStep)
			{
				_penPts.Add(pdfPoint);
				QueuePenPreview();
			}
		}
		else
		{
			if (EraseRangeToolActive)
			{
				_annotTo = pdfPoint;
			}
			else
			{
				ResolveDrawingDrag(new PdfPoint(pagePt.X, pagePt.Y), pdfPoint);
			}
			RebuildAnnotLayer(includeDraft: true);
		}
	}

	internal void AnnotPointerReleased((double X, double Y) pagePt)
	{
		if (IsLayerPick(_annotTool) || PickingRectangleCorners) return;
		if (IsCalloutTool(_annotTool))
		{
			if (_annotDragging)
			{
				var raw = new PdfPoint(pagePt.X, pagePt.Y);
				FinishCalloutCloudRectangle(double.IsFinite(raw.X) && double.IsFinite(raw.Y)
					? AssistDrawingPoint(raw, DrawingShiftDown) : _annotFrom);
			}
			return;
		}
		if (_markupPicking)
		{
			FinishMarkupTextPick(pagePt);
			return;
		}
		if (!double.IsNaN(pagePt.X) && !double.IsNaN(pagePt.Y))
		{
			PdfPoint pdfPoint = AssistDrawingPoint(new PdfPoint(pagePt.X, pagePt.Y), DrawingShiftDown);
			if (_annotTool == "pen" && _annotDragging)
			{
				_penPts.Add(pdfPoint);
			}
			else if (_annotDragging && !EraseRangeToolActive)
			{
				ResolveDrawingDrag(new PdfPoint(pagePt.X, pagePt.Y), pdfPoint);
			}
			else
			{
				_annotTo = pdfPoint;
			}
		}
		if (PointPickingAnnotationActive || !_annotDragging)
		{
			return;
		}
		_annotDragging = false;
		if (_annotTool == "pen")
		{
			CancelPenPreview();
		}
		if (_annotTool == "erase")
		{
			List<PdfPoint> points = ContentEraseRegion.Rectangle(_annotFrom, _annotTo);
			if (Math.Abs(_annotTo.X - _annotFrom.X) * 1.3333333333333333 * _zoom < 4.0 || Math.Abs(_annotTo.Y - _annotFrom.Y) * 1.3333333333333333 * _zoom < 4.0)
			{
				CancelEraseDrawing();
				TxtStatus.Text = UiText.L("擦除框太小，未修改页面。");
			}
			else
			{
				CompleteEraseGesture(points);
			}
			return;
		}
		AnnotSpec annotSpec = ((_annotTool == "pen") ? BuildPenSpec() : BuildSpec(_annotTool, _annotFrom, _annotTo));
		if (annotSpec == null)
		{
			RebuildAnnotLayer();
			TxtStatus.Text = UiText.L("批注太小，已忽略（请拖出更大的范围）");
		}
		else if (annotSpec.Type == "snapshot")
		{
			RunWindowCommand(() => CommitSnapshotAsync(annotSpec));
		}
		else if (annotSpec.Type == "text")
		{
			BeginInlineText(annotSpec);
		}
		else
		{
			bool showProperties = _annotTool == "cloud" || annotSpec.LineStyle == LineStyles.TextLine;
			if (!CommitSpec(annotSpec)) return;
			ReturnToAnnotationPointer();
			if (showProperties)
			{
				SelectAnnot(annotSpec);
				ShowNewTextLineProperties(annotSpec);
			}
		}
	}

	private async Task CommitSnapshotAsync(AnnotSpec spec)
	{
		if (_snapshotCopyInFlight)
		{
			RebuildAnnotLayer();
			TxtStatus.Text = UiText.L("快照抓取中…");
			return;
		}
		TabSession session = _s;
		PdfDocument doc = _doc;
		int page = _page;
		int version = doc?.ContentVersion ?? 0;
		int commandVersion = _snapshotCommandVersion;
		bool drawingSnapshot = _annotTool == "snapshot";
		if (!Current())
		{
			return;
		}
		_snapshotCopyInFlight = true;
		try
		{
			TxtStatus.Text = UiText.L("快照抓取中…");
			int clipboardQuarterTurns = 0;
			if (!(await CaptureForSnapshotAsync(spec, (int value) =>
			{
				clipboardQuarterTurns = value;
			})))
			{
				if (Current())
				{
					RebuildAnnotLayer();
				}
			}
			else
			{
				if (!Current())
				{
					return;
				}
				AnnotationPageFrame? frame = await ReadAnnotationClipboardFrameAsync(doc, page, version);
				string json = await Task.Run(() => AnnotationClipboard.Encode(new AnnotSpec[1] { spec }, frame));
				if (Current())
				{
					PdfRect pdfRect = AnnotationClipboard.Bounds(new AnnotSpec[1] { spec });
					if (await NativeAnnotationClipboard.WriteSnapshotAsync(WindowNative.GetWindowHandle(this), json, spec.RasterBgra, spec.RasterW, spec.RasterH, Current, (double)spec.RasterW * 72.0 / pdfRect.Width, (double)spec.RasterH * 72.0 / pdfRect.Height, clipboardQuarterTurns) && Current())
					{
						CompleteSnapshotCopy(pdfRect);
					}
				}
			}
		}
		catch (Exception ex)
		{
			if (Current())
			{
				RebuildAnnotLayer();
				TxtStatus.Text = UiText.L("快照复制失败：") + ex.Message;
			}
			Logger.Info("[SNAPSHOT] " + ex);
		}
		finally
		{
			_snapshotCopyInFlight = false;
		}
		bool Current()
		{
			if (!_shutdownRequested && commandVersion == _snapshotCommandVersion && doc != null && !doc.IsDisposed &&
				session == _s && doc == _doc && page == _page && doc.ContentVersion == version)
			{
				if (drawingSnapshot)
				{
					return _annotTool == "snapshot";
				}
				return true;
			}
			return false;
		}
	}

	internal void AnnotMultiPointFinish() => FinishPointDraft(false);

	private void FinishPointDraft(bool closePolyline)
	{
		if (FinishMeasurementDraft() || !PointPickingAnnotationActive)
		{
			return;
		}
		if (IsArcTool(_annotTool))
		{
			TxtStatus.Text = ArcDrawingPrompt();
			return;
		}
		if (TwoPointAnnotationActive && _polyPts.Count != 2)
		{
			TxtStatus.Text = TwoPointDrawingPrompt();
			return;
		}
		if (PickingRectCloudCallout)
		{
			FinishCalloutCloudRectangle(_annotTo);
			return;
		}
		if (CloudCalloutPickingVertices)
		{
			FinishCalloutCloudPolygon();
			return;
		}
		List<PdfPoint> list = _polyPts.ToList();
		if (_annotTool == "erasepolygon")
		{
			_polyPts.Clear();
			_polyHasHover = false;
			CompleteEraseGesture(list);
			return;
		}
		string command = closePolyline ? "polygon" : _annotTool!;
		bool closed = closePolyline || ClosedAnnotationDraft;
		if (!MultiPointGeometry.CanFinish(list, closed))
		{
			TxtStatus.Text = UiText.LF($"{ToolName(_annotTool)}：需要至少 {(closed ? 3 : 2)} 个有效节点，多边形不能退化为直线；草稿已保留。");
			return;
		}
		var annotSpec = command == RectCloudTool ? BuildSpec("cloud", list[0], list[1])
			: BuildPointSpec(command == "cloud" ? "polygon" : command, list);
		if (annotSpec == null) return;
		if (command == "cloud") ConfigureRevisionCloud(annotSpec);
		_polyPts.Clear();
		_polyHasHover = false;
		if (!CommitSpec(annotSpec)) return;
		ReturnToAnnotationPointer();
		DrawingPointerHost.ReleasePointerCaptures();
		Scroller.ReleasePointerCaptures();
		SelectAnnot(annotSpec);
		TxtStatus.Text = UiText.LF($"{ToolName(command)}已完成，可直接修改属性。");
		ShowNewTextLineProperties(annotSpec);
	}

	private void ResolveRectangleCorner(PdfPoint raw, PdfPoint snapped)
	{
		// Re-evaluate both snaps from the original pick. A fallback while hovering
		// must not displace the first corner on a subsequent click.
		_annotFrom = _polyPts[0];
		ResolveDrawingDrag(raw, snapped);
	}

	private void DrawRectangleDraft(Canvas layer)
	{
		if (!DrawingConstraints.VisibleDrag(_annotFrom, _annotTo, DrawingPixelsPerPoint, area: true)) return;
		if (PickingRectCloudCallout)
		{
			PreviewCalloutRectangle(layer, _annotTo, .8);
			return;
		}
		if (_annotTool == RectCloudTool)
		{
			if (BuildSpec("cloud", _annotFrom, _annotTo) is { } cloud)
				DrawCalloutCloudOutline(layer, cloud, RevisionCloudGeometry.Create(cloud), .8);
			return;
		}
		var spec = BuildPointSpec("rect", [_annotFrom, _annotTo]);
		const double dip = 96.0 / 72;
		double left = Math.Min(_annotFrom.X, _annotTo.X) * dip, top = Math.Min(_annotFrom.Y, _annotTo.Y) * dip;
		double width = Math.Abs(_annotFrom.X - _annotTo.X) * dip, height = Math.Abs(_annotFrom.Y - _annotTo.Y) * dip;
		var box = new Microsoft.UI.Xaml.Shapes.Rectangle
		{
			Width = width, Height = height, Opacity = .7,
			Stroke = new SolidColorBrush(ToColor(spec.Color)), StrokeThickness = Math.Max(.5, spec.Thickness * dip),
			Fill = new SolidColorBrush(ToColor(PdfContentOps.WithAlpha(spec.FillColor, spec.FillOpacity * PdfContentOps.A(spec.FillColor) / 255.0)))
		};
		ApplyDash(box, spec.LineStyle);
		Canvas.SetLeft(box, left);
		Canvas.SetTop(box, top);
		layer.Children.Add(box);
		// Avoid allocating a large raster on every frame while picking the opposite corner.
		if (IsPatternedShape(spec) && (spec.EffectiveHatchPattern is not { } pattern ||
			HatchVector.EstimateGeomCount(pattern, width, height, spec.EffectiveFillScale * dip) > 512 ||
			!AddHatch(spec, left, top, width, height, .7 * spec.FillOpacity, ellipse: false, target: layer)))
			box.Fill = PatternedGeometryPreviewBrush(spec);
	}

	private AnnotSpec BuildPointSpec(string type, List<PdfPoint> points)
	{
		var spec = new AnnotSpec { Type = type, Color = _annotStroke, Thickness = _annotThickness, Pts = points };
		if (type == "line")
		{
			spec.HatchColor = _annotFill == 0 ? _annotStroke : _annotFill;
			if (_drawingLineStyle != LineStyles.TextLine)
				spec.Arrow = _annotArrow;
		}
		ApplyAnnoDefault(spec);
		ApplyDrawingLineStyle(spec);
		return spec;
	}

	// A completed placement ends the gesture, but Enter can still repeat the last command.
	private void ReturnToAnnotationPointer()
	{
		_clickCount = 0;
		_clickLastMs = 0;
		SetCursorMode(CursorMode.Select);
	}

	private bool CommitSpec(AnnotSpec spec)
	{
		if (SignedDocumentEditingBlocked())
		{
			return false;
		}
		int count = AnnotsHere.Count;
		AnnotsHere.Add(spec);
		RememberCompletedAnnotationCommand(spec);
		PushAddAnnot(spec, count);
		RebuildAnnotLayer();
		if (spec.Pts.Count > 0)
		{
			double num = spec.Pts.Min((PdfPoint p) => p.X);
			double num2 = spec.Pts.Min((PdfPoint p) => p.Y);
			double num3 = spec.Pts.Max((PdfPoint p) => p.X);
			double num4 = spec.Pts.Max((PdfPoint p) => p.Y);
			try
			{
				Windows.Foundation.Point point = SelectionLayer.TransformToVisual(RootGrid).TransformPoint(new Windows.Foundation.Point(num * 1.3333333333333333, num2 * 1.3333333333333333));
				Windows.Foundation.Point point2 = SelectionLayer.TransformToVisual(RootGrid).TransformPoint(new Windows.Foundation.Point(num3 * 1.3333333333333333, num4 * 1.3333333333333333));
				Logger.Info($"[ANNOT] pid={Environment.ProcessId} 添加 {spec.Type} 页点框=({num:F0},{num2:F0})-({num3:F0},{num4:F0}) 屏幕框=({point.X:F0},{point.Y:F0})-({point2.X:F0},{point2.Y:F0}) zoom={_zoom:F4} 共={AnnotsHere.Count}");
			}
			catch
			{
			}
		}
		RefreshPropPanel();
		TxtStatus.Text = UiText.LF($"已添加{ToolName(spec.Type)}批注（当前页共 {AnnotsHere.Count} 个，可撤销）—— Ctrl+S 保存 PDF");
		CheckTextLineLength(spec);
		return true;
	}

	private double PenSampleStep => 0.35 / DrawingPixelsPerPoint;

	private AnnotSpec? BuildPenSpec()
	{
		if (_penPts.Count < 2)
		{
			return null;
		}
		double extent = Math.Abs(_penPts[^1].X - _penPts[0].X) + Math.Abs(_penPts[^1].Y - _penPts[0].Y);
		if (extent * DrawingPixelsPerPoint < 4.0 && _penPts.Count < 4)
		{
			return null;
		}
		var points = FreehandGeometry.Smooth(_penPts, PenSampleStep);
		if (points.Count < 2)
			return null;
		AnnotSpec annotSpec = new AnnotSpec
		{
			Type = "pen",
			Color = _annotStroke,
			Thickness = _annotThickness,
			Pts = points
		};
		ApplyAnnoDefault(annotSpec);
		return annotSpec;
	}

	private AnnotSpec? BuildSpec(string tool, PdfPoint p1, PdfPoint p2)
	{
		if (!DrawingConstraints.VisibleDrag(p1, p2, DrawingPixelsPerPoint, area: tool != "text"))
			return null;
		AnnotSpec annotSpec = new AnnotSpec
		{
			Type = tool == "cloud" ? "rect" : tool,
			Color = _annotStroke,
			FillColor = 0u,
			HatchColor = ((_annotFill == 0) ? _annotStroke : _annotFill),
			Thickness = _annotThickness,
			Pts = { p1, p2 }
		};
		switch (tool)
		{
		case "highlight":
			annotSpec.Color = _annotHighlight;
			annotSpec.FillColor = _annotHighlight;
			annotSpec.FillOpacity = _annotFillOpacity;
			break;
		case "text":
			double height = Math.Abs(p2.Y - p1.Y);
			annotSpec.Text = "";
			annotSpec.FontSize = Math.Clamp(height > 4.0 ? height : 12.0, 6.0, 48.0);
			break;
		case "stamp":
			annotSpec = BuildStampSpec(p1, p2, _stampLabel) ?? annotSpec;
			break;
		}
		if (tool != "highlight")
		{
			ApplyAnnoDefault(annotSpec);
		}
		if (tool == "cloud")
			ConfigureRevisionCloud(annotSpec);
		return annotSpec;
	}

	private AnnotSpec? BuildStampSpec(PdfPoint p1, PdfPoint p2, string label)
	{
		double num = Math.Min(p1.X, p2.X);
		double num2 = Math.Min(p1.Y, p2.Y);
		double num3 = Math.Abs(p2.X - p1.X);
		double num4 = Math.Abs(p2.Y - p1.Y);
		if (num3 < 20.0 || num4 < 12.0)
		{
			return null;
		}
		TextOutline textOutline = TextOutlineProvider.Get(label, "SimHei", (float)(num4 * 0.55));
		if (textOutline == null)
		{
			TxtStatus.Text = UiText.LF($"取字形轮廓失败（字体 {"SimHei"} 不可用）⇒ 只画框");
			return new AnnotSpec
			{
				Type = "stamp",
				Pts = { p1, p2 },
				StampBox = new PdfRect(num, num2, num3, num4),
				StampFrameEllipse = false,
				StampFrameStroke = _annotStroke,
				StampFrameFill = PdfContentOps.WithAlpha(4294967040u, 0.35),
				StampFrameWidth = AnnotSpec.DefaultStrokePoints,
				Color = _annotStroke,
				StampLabel = label
			};
		}
		double offX = num + (num3 - textOutline.Width) / 2.0 - textOutline.MinX;
		double offY = num2 + (num4 - textOutline.Height) / 2.0 - textOutline.MinY;
		List<List<PdfPoint>> stampOutline = textOutline.Polys.Select((List<PdfPoint> poly) => poly.Select((PdfPoint pdfPoint) => pdfPoint.Offset(offX, offY)).ToList()).ToList();
		return new AnnotSpec
		{
			Type = "stamp",
			Pts = { p1, p2 },
			StampBox = new PdfRect(num, num2, num3, num4),
			StampFrameEllipse = false,
			StampFrameStroke = _annotStroke,
			StampFrameFill = PdfContentOps.WithAlpha(4294967040u, 0.35),
			StampFrameWidth = AnnotSpec.DefaultStrokePoints,
			StampOutline = stampOutline,
			StampOutlineFill = PdfContentOps.Pack(192, 0, 0),
			Color = _annotStroke,
			StampLabel = label
		};
	}

	internal void UpdateAnnotGeometry()
	{
		PdfDocument doc = _doc;
		if (doc != null)
		{
			(double Width, double Height) pageSize = doc.GetPageSize(_page);
			double item = pageSize.Width;
			double item2 = pageSize.Height;
			double num = ViewportZoomMath.PtToDip(item);
			double num2 = ViewportZoomMath.PtToDip(item2);
			int num3 = NormRot();
			var (angle, x, y) = DocRotateParts(num, num2);
			AnnotDocRotate.Angle = angle;
			AnnotDocTranslate.X = x;
			AnnotDocTranslate.Y = y;
			AnnotLayer.Width = num;
			AnnotLayer.Height = num2;
			var visible = doc.GetVisibleBox(_page);
			var (num4, num5) = (visible.Width, visible.Height);
			StampGhostLayer.Width = num4 * 1.3333333333333333;
			StampGhostLayer.Height = num5 * 1.3333333333333333;
			AnnotRotate.Angle = num3;
			ScaleTransform annotScale = AnnotScale;
			double scaleX = (AnnotScale.ScaleY = _zoom);
			annotScale.ScaleX = scaleX;
			(AnnotTranslate.X, AnnotTranslate.Y) = num3 switch
			{
				90 => (num2, 0.0), 
				180 => (num, num2), 
				270 => (0.0, num), 
				_ => (0.0, 0.0), 
			};
			QueueCadGridRefresh();
		}
	}

	internal void RebuildAnnotLayer(bool includeDraft = false, bool refreshPanels = true, bool limitToViewport = false)
	{
		if (refreshPanels && _geomDrag is not (GeomDrag.Vertex or GeomDrag.Resize) &&
			((!_annotDragging && _polyPts.Count == 0) || _geomDrag != GeomDrag.None))
		{
			InvalidateAnnotationControlSnap();
		}
		var scene = BeginAnnotationVisualRebuild();
		PrepareSnapshotPreviewScene();
		InvalidateMultiplyPresentation();
		_multiPointPreview = null;
		_drawingSnapVisual = null;
		_penPreview = null;
		DrawGhostIfDragging();
		Rect? pageArea = limitToViewport && scene != null ? BeginContinuousAnnotationViewport(scene) : null;
		ContinuousAnnotationViewport? viewport = scene?.Viewport;
		foreach (AnnotSpec item in _annotationsVisible ? AnnotsHere : Enumerable.Empty<AnnotSpec>())
		{
			UIElement[] elements = [];
			if (viewport != null && pageArea is Rect visible && TryGetDeferredAnnotationBounds(item, out Rect bounds) &&
				!AnnotationAreasOverlap(visible, bounds))
			{
				viewport.Deferred.Add(item, bounds);
			}
			else if (item != _inlineTextSpec)
			{
				elements = DrawSpec(item);
			}
			if (scene != null)
				scene.Objects[item] = elements;
		}
		var groupSelection = CaptureAnnotationElements(_ => DrawAnnotationGroupSelection());
		if (scene != null)
			scene.GroupSelection = groupSelection;
		DrawExternalPointerSelection();
		RestoreAnnotationMovePreview(scene);
		DrawDrawingSnapMarker();
		if (refreshPanels)
		{
			RefreshAnnoPanelList();
			ScheduleAnnotationThumbRefresh();
		}
		if (!includeDraft || _annotTool == null)
		{
			if (PointPickingAnnotationActive && _polyPts.Count > 0)
			{
				DrawMultiPointDraft();
			}
			if (_annotTool == "pen" && _annotDragging)
			{
				DrawPenDraft();
			}
		}
		else if (_annotTool == "pen")
		{
			DrawPenDraft();
		}
		else if (PointPickingAnnotationActive)
		{
			DrawMultiPointDraft();
		}
		else
		{
			if (_annotFrom.Equals(_annotTo))
			{
				return;
			}
			string annotTool = _annotTool;
			if ((annotTool == "snapshot" || annotTool == "erase"))
			{
				double num = 1.3333333333333333;
				Microsoft.UI.Xaml.Shapes.Rectangle rectangle = new Microsoft.UI.Xaml.Shapes.Rectangle
				{
					Width = Math.Abs(_annotTo.X - _annotFrom.X) * num,
					Height = Math.Abs(_annotTo.Y - _annotFrom.Y) * num,
					Stroke = new SolidColorBrush(ToColor(4294901760u)),
					StrokeThickness = 1.0 / Math.Max(0.01, _zoom),
					IsHitTestVisible = false,
					Tag = ((_annotTool == "erase") ? "ERASE_DRAFT" : "SNAPSHOT_DRAFT")
				};
				if (_annotTool == "erase")
				{
					rectangle.Fill = new SolidColorBrush(ToColor(285147136u));
				}
				Canvas.SetLeft(rectangle, Math.Min(_annotFrom.X, _annotTo.X) * num);
				Canvas.SetTop(rectangle, Math.Min(_annotFrom.Y, _annotTo.Y) * num);
				AppendAnnotationElement(rectangle);
			}
			else
			{
				AnnotSpec annotSpec = BuildSpec(_annotTool, _annotFrom, _annotTo);
				if (annotSpec != null)
				{
					DrawSpec(annotSpec, draft: true);
				}
			}
		}
	}

	private void DrawPenDraft()
	{
		if (_penPts.Count < 2)
		{
			return;
		}
		double num = 1.3333333333333333;
		Polyline polyline = new Polyline
		{
			Stroke = new SolidColorBrush(ToColor(_annotStroke)),
			StrokeThickness = Math.Max(0.5, _annotThickness * num),
			StrokeLineJoin = PenLineJoin.Round,
			StrokeStartLineCap = PenLineCap.Round,
			StrokeEndLineCap = PenLineCap.Round,
			Opacity = 0.7
		};
		foreach (PdfPoint item in FreehandGeometry.Smooth(_penPts, PenSampleStep))
		{
			polyline.Points.Add(new Windows.Foundation.Point(item.X * num, item.Y * num));
		}
		AppendAnnotationElement(polyline);
		_penPreview = polyline;
	}

	private UIElement[] DrawSpec(AnnotSpec s, bool draft = false)
	{
		if (s.PageMeasurementScale != null || s.Type == "reply")
			return [];
		return CaptureAnnotationElements(elements =>
		{
			if (s.Measurement != null)
				DrawMeasurement(s);
			else
				DrawSpecBody(s, draft);
			if (elements.Count == 0)
				return;
			string tag = "hl-band:" + s.Id;
			foreach (var element in elements)
				if (element is FrameworkElement frameworkElement)
					frameworkElement.Tag = tag;
			// Selection handles belong to the scene but must keep their own tags.
			if (!draft && _selSpec == s && !HasMultipleAnnotationSelection && s.Pts.Count != 0)
				DrawSelectionAdornments(s);
		});
	}

	private void DrawSpecBody(AnnotSpec s, bool draft)
	{
		double num = 1.3333333333333333;
		double num2 = (draft ? 0.6 : 1.0);
		string type = s.Type;
		if ((type == "stamp" || type == "snapshot"))
		{
			num2 *= Math.Clamp(s.FillOpacity, 0.0, 1.0);
		}
		switch (s.Type)
		{
		case "polygon":
			DrawPolygonAnnotation(s, num2);
			break;
		case "arc":
			DrawArcAnnotation(s, num2);
			break;
		case "polyline":
		case "pen":
			DrawPolylineAnnotation(s, num2);
			break;
		case "text":
		{
			if (s.Pts.Count < 2)
			{
				break;
			}
			PdfPoint pdfPoint = TextAnnotationGeometry.GlyphOrigin(s);
			if (s.HasCallout)
				DrawCalloutParts(AnnotLayer, s, num2);
			uint background = s.FillColor;
			if (PdfContentOps.A(background) > 0)
			{
				Polygon polygon = new Polygon
				{
					Name = "TextBoxBackground",
					Fill = new SolidColorBrush(ToColor(PdfContentOps.WithAlpha(background, Math.Clamp(s.FillOpacity, 0.0, 1.0) * PdfContentOps.A(background) / 255.0))),
					Opacity = num2,
					Tag = "hl-band:" + s.Id
				};
				foreach (PdfPoint item4 in TextAnnotationGeometry.Frame(s))
				{
					polygon.Points.Add(new Windows.Foundation.Point(item4.X * num, item4.Y * num));
				}
				AppendAnnotationElement(polygon);
			}
			FrameworkElement glyphs;
			if (s.TextContentWidth.HasValue && s.TextContentHeight.HasValue && s.TextOutline is { Count: > 0 } contours)
				glyphs = CreateTextOutlineVisual(s, contours, num);
			else
				glyphs = WrappedTextPreview(s, num, ref pdfPoint) ?? CreateFallbackTextVisual(s, num);
			glyphs.Name = "TextAnnotationGlyphs";
			glyphs.Tag = "hl-band:" + s.Id;
			glyphs.Opacity = num2;
			glyphs.RenderTransform = new RotateTransform { Angle = s.Rotation };
			Canvas.SetLeft(glyphs, pdfPoint.X * num);
			Canvas.SetTop(glyphs, pdfPoint.Y * num);
			AppendAnnotationElement(glyphs);
			if (!s.TextFrame)
			{
				break;
			}
			if (s.HasCallout)
			{
				AddCalloutPath(AnnotLayer, s, TextAnnotationGeometry.Frame(s), true, true, num2, color: s.EffectiveTextFrameColor);
				break;
			}
			Polygon polygon2 = new Polygon
			{
				Name = "TextBoxFrame",
				Stroke = new SolidColorBrush(ToColor(s.EffectiveTextFrameColor)),
				StrokeThickness = Math.Max(0.5, s.Thickness * num),
				Opacity = num2,
				Tag = "hl-band:" + s.Id
			};
			foreach (PdfPoint item6 in TextAnnotationGeometry.Frame(s))
			{
				polygon2.Points.Add(new Windows.Foundation.Point(item6.X * num, item6.Y * num));
			}
			AppendAnnotationElement(polygon2);
			break;

		}
		case "squiggly":
		case "strikeout":
		case "underline":
		{
			SolidColorBrush stroke = new SolidColorBrush(ToColor(s.Color));
			double num13 = Math.Max(0.8, s.Thickness * num);
			foreach (TextMarkupBand item7 in TextMarkupOrientation.Bands(s))
			{
				(PdfPoint Start, PdfPoint End) tuple = TextMarkupOrientation.Line(s, item7);
				PdfPoint item = tuple.Start;
				PdfPoint item2 = tuple.End;
				PathFigure pathFigure2 = new PathFigure
				{
					StartPoint = new Windows.Foundation.Point(item.X * num, item.Y * num),
					IsClosed = false,
					IsFilled = false
				};
				if (s.Type == "squiggly")
				{
					foreach (WaveBezier item8 in TextMarkupOrientation.Wave(s, item7))
					{
						pathFigure2.Segments.Add(new BezierSegment
						{
							Point1 = new Windows.Foundation.Point(item8.Control1.X * num, item8.Control1.Y * num),
							Point2 = new Windows.Foundation.Point(item8.Control2.X * num, item8.Control2.Y * num),
							Point3 = new Windows.Foundation.Point(item8.End.X * num, item8.End.Y * num)
						});
					}
				}
				else
				{
					pathFigure2.Segments.Add(new LineSegment
					{
						Point = new Windows.Foundation.Point(item2.X * num, item2.Y * num)
					});
				}
				PathGeometry pathGeometry = new PathGeometry();
				pathGeometry.Figures.Add(pathFigure2);
				AppendAnnotationElement(new Microsoft.UI.Xaml.Shapes.Path
				{
					Data = pathGeometry,
					Stroke = stroke,
					StrokeThickness = ((s.Type == "squiggly") ? (Math.Max(0.6, s.Thickness) * num) : num13),
					Opacity = num2,
					StrokeStartLineCap = PenLineCap.Round,
					StrokeEndLineCap = PenLineCap.Round
				});
			}
			break;
		}
		case "ellipse":
		case "rect":
		{
			if (s.Pts.Count < 2)
			{
				break;
			}
			if (RevisionCloudGeometry.IsCloud(s))
			{
				DrawStroke(s, ShapeOutline(s), closed: true, num2);
				break;
			}
			double num9 = Math.Min(s.Pts[0].X, s.Pts[1].X) * num;
			double num10 = Math.Min(s.Pts[0].Y, s.Pts[1].Y) * num;
			double num11 = Math.Abs(s.Pts[1].X - s.Pts[0].X) * num;
			double num12 = Math.Abs(s.Pts[1].Y - s.Pts[0].Y) * num;
			bool patternedPreview = IsPatternedGeometryPreview(s);
			if (s.Type == "ellipse")
			{
				// Keep the PDF boundary on the stroke centreline. XAML Ellipse normally
				// insets the entire stroke and would let a separate hatch cover it.
				var fill = new Ellipse { Width = num11, Height = num12, Opacity = num2, UseLayoutRounding = false };
				Canvas.SetLeft(fill, num9);
				Canvas.SetTop(fill, num10);
				if (s.IsFillHighlight && !patternedPreview)
					TryDrawSharpMultiplyFill(s, num2);
				else
				{
					double alpha = Math.Clamp(s.FillOpacity, 0, 1);
					fill.Fill = patternedPreview ? PatternedGeometryPreviewBrush(s) :
						new SolidColorBrush(ToColor(PdfContentOps.WithAlpha(s.FillColor, alpha * PdfContentOps.A(s.FillColor) / 255.0)));
					AppendAnnotationElement(fill);
					if (!patternedPreview && !AddHatch(s, num9, num10, num11, num12, num2 * alpha, true)
						&& s.FillStyle != FillStyles.None && PdfContentOps.A(s.FillColor) == 0)
						fill.Fill = new SolidColorBrush(ToColor(PdfContentOps.WithAlpha(s.HatchColor, alpha * PdfContentOps.A(s.HatchColor) / 255.0)));
				}
				if (UsesCustomClosedStroke(s))
					DrawStroke(s, ShapeOutline(s), closed: true, num2);
				else
				{
					double thickness = Math.Max(.5, s.Thickness * num);
					var border = new Ellipse { Width = num11 + thickness, Height = num12 + thickness,
						Opacity = num2, UseLayoutRounding = false, Stroke = new SolidColorBrush(ToColor(s.Color)), StrokeThickness = thickness };
					ApplyDash(border, s.LineStyle);
					Canvas.SetLeft(border, num9 - thickness / 2);
					Canvas.SetTop(border, num10 - thickness / 2);
					AppendAnnotationElement(border);
				}
				break;
			}
			if (s.IsFillHighlight || patternedPreview)
			{
				if (!patternedPreview)
					TryDrawSharpMultiplyFill(s, num2);
				Shape shape2 = new Microsoft.UI.Xaml.Shapes.Rectangle();
				shape2.Width = num11;
				shape2.Height = num12;
				shape2.Opacity = num2;
				shape2.Fill = patternedPreview ? PatternedGeometryPreviewBrush(s) : new SolidColorBrush(ToColor(0u));
				shape2.Stroke = new SolidColorBrush(ToColor(s.Color));
				shape2.StrokeThickness = Math.Max(0.5, s.Thickness * num);
				ApplyDash(shape2, s.LineStyle);
				Canvas.SetLeft(shape2, num9);
				Canvas.SetTop(shape2, num10);
				AppendAnnotationElement(shape2);
				if (UsesCustomClosedStroke(s))
				{
					shape2.Stroke = null;
					DrawStroke(s, ShapeOutline(s), closed: true, num2);
				}
				break;
			}
			Shape shape3 = new Microsoft.UI.Xaml.Shapes.Rectangle();
			shape3.Width = num11;
			shape3.Height = num12;
			shape3.Opacity = num2;
			shape3.Fill = new SolidColorBrush(ToColor(PdfContentOps.WithAlpha(s.FillColor, Math.Clamp(s.FillOpacity, 0.0, 1.0) * (double)(int)PdfContentOps.A(s.FillColor) / 255.0)));
			shape3.Stroke = new SolidColorBrush(ToColor(s.Color));
			shape3.StrokeThickness = Math.Max(0.5, s.Thickness * num);
			ApplyDash(shape3, s.LineStyle);
			Canvas.SetLeft(shape3, num9);
			Canvas.SetTop(shape3, num10);
			AppendAnnotationElement(shape3);
			if (UsesCustomClosedStroke(s))
			{
				shape3.Stroke = null;
				DrawStroke(s, ShapeOutline(s), closed: true, num2);
			}
			if (!AddHatch(s, num9, num10, num11, num12, num2 * Math.Clamp(s.FillOpacity, 0.0, 1.0), false) && s.FillStyle != FillStyles.None && PdfContentOps.A(s.FillColor) == 0)
			{
				shape3.Fill = new SolidColorBrush(ToColor(PdfContentOps.WithAlpha(s.HatchColor, Math.Clamp(s.FillOpacity, 0.0, 1.0) * (double)(int)PdfContentOps.A(s.HatchColor) / 255.0)));
			}
			break;
		}
		case "highlight":
		{
			double opacity = num2 * AnnotationPlacement.HighlightOpacity(s.FillOpacity) * PdfContentOps.A(s.FillColor) / 255.0;
			SolidColorBrush fill = new SolidColorBrush(ToColor(PdfContentOps.WithAlpha(s.FillColor, 1.0)));
			foreach (var band in TextMarkupOrientation.Bands(s))
			{
				Shape shape;
				if (band.Shape.HasValue)
				{
					var polygon = new Polygon();
					foreach (var point in band.Quad.Corners())
						polygon.Points.Add(new Windows.Foundation.Point(point.X * num, point.Y * num));
					shape = polygon;
				}
				else
				{
					shape = new Microsoft.UI.Xaml.Shapes.Rectangle { Width = Math.Max(1, band.Rect.Width * num), Height = Math.Max(1, band.Rect.Height * num) };
					Canvas.SetLeft(shape, band.Rect.X * num);
					Canvas.SetTop(shape, band.Rect.Y * num);
				}
				shape.Fill = fill;
				shape.Opacity = opacity;
				shape.Tag = "hl-band:" + s.Id;
				AppendAnnotationElement(shape);
			}
			break;
		}
		case "line":
			DrawStraightLine(s, num2, AnnotLayer);
			break;
		case "stamp":
		{
			if (s.VectorPdf != null || s.RasterBgra != null)
			{
				DrawSnapshotImage(s, num, num2);
				break;
			}
			double length = s.StampBox.X * num;
			double length2 = s.StampBox.Y * num;
			double width = s.StampBox.Width * num;
			double height = s.StampBox.Height * num;
			if (s.StampFrameEllipse.HasValue && (PdfContentOps.A(s.StampFrameFill) > 0 || PdfContentOps.A(s.StampFrameStroke) > 0))
			{
				Shape shape = ((s.StampFrameEllipse == true) ? ((Shape)new Ellipse()) : ((Shape)new Microsoft.UI.Xaml.Shapes.Rectangle()));
				shape.Width = width;
				shape.Height = height;
				shape.Opacity = num2;
				if (PdfContentOps.A(s.StampFrameFill) > 0)
				{
					shape.Fill = new SolidColorBrush(ToColor(s.StampFrameFill));
				}
				if (PdfContentOps.A(s.StampFrameStroke) > 0)
				{
					shape.Stroke = new SolidColorBrush(ToColor(s.StampFrameStroke));
					shape.StrokeThickness = Math.Max(1.0, s.StampFrameWidth * num);
				}
				Canvas.SetLeft(shape, length);
				Canvas.SetTop(shape, length2);
				AppendAnnotationElement(shape);
			}
			List<List<PdfPoint>> stampOutline = s.StampOutline;
			if (stampOutline == null || stampOutline.Count <= 0)
			{
				break;
			}
			GeometryGroup geometryGroup = new GeometryGroup
			{
				FillRule = FillRule.Nonzero
			};
			foreach (List<PdfPoint> item9 in s.StampOutline)
			{
				if (item9.Count >= 3)
				{
					PathFigure pathFigure = new PathFigure
					{
						IsClosed = true,
						IsFilled = true
					};
					pathFigure.StartPoint = new Windows.Foundation.Point(item9[0].X * num, item9[0].Y * num);
					for (int i = 1; i < item9.Count; i++)
					{
						pathFigure.Segments.Add(new LineSegment
						{
							Point = new Windows.Foundation.Point(item9[i].X * num, item9[i].Y * num)
						});
					}
					geometryGroup.Children.Add(new PathGeometry
					{
						Figures = { pathFigure }
					});
				}
			}
			AppendAnnotationElement(new Microsoft.UI.Xaml.Shapes.Path
			{
				Data = geometryGroup,
				Fill = new SolidColorBrush(ToColor(s.StampOutlineFill)),
				Opacity = num2
			});
			break;
		}
		case "snapshot":
			DrawSnapshotImage(s, num, num2);
			break;
		}
	}

	private void DrawPolygonAnnotation(AnnotSpec spec, double opacity)
	{
		if (RevisionCloudGeometry.IsCloud(spec))
		{
			DrawStroke(spec, spec.Pts, closed: true, opacity);
			return;
		}
		bool patternedPreview = IsPatternedGeometryPreview(spec);
		bool drawHatch = !patternedPreview && !spec.IsFillHighlight && (spec.FillStyle != FillStyles.None || spec.ExternalPattern != null);
		bool separateStroke = drawHatch || UsesCustomClosedStroke(spec);
		var boundary = AnnotationCurveGeometry.Sample(spec);
		Shape polygon;
		if (spec.CurveSegments is { Count: > 0 })
			polygon = CurveStroke(AnnotationCurveGeometry.Curves(spec), spec, opacity, true, drawStroke: !separateStroke);
		else
		{
			var linear = new Polygon
			{
				Stroke = separateStroke ? null : new SolidColorBrush(ToColor(spec.Color)),
				StrokeThickness = Math.Max(.5, ViewportZoomMath.PtToDip(spec.Thickness)), Opacity = opacity
			};
			ApplyDash(linear, spec.LineStyle);
			foreach (var point in boundary)
				linear.Points.Add(CalloutDip(point));
			polygon = linear;
		}
		double fillOpacity = Math.Clamp(spec.FillOpacity, 0.0, 1.0);
		if (patternedPreview)
		{
			polygon.Fill = PatternedGeometryPreviewBrush(spec);
		}
		else if (spec.IsFillHighlight && spec.HasFillContent && spec.Pts.Count >= 3)
		{
			TryDrawSharpMultiplyFill(spec, opacity);
		}
		else if (PdfContentOps.A(spec.FillColor) > 0)
		{
			polygon.Fill = new SolidColorBrush(ToColor(PdfContentOps.WithAlpha(spec.FillColor,
				fillOpacity * PdfContentOps.A(spec.FillColor) / 255.0)));
		}
		AppendAnnotationElement(polygon);
		if (drawHatch && boundary.Count >= 3)
		{
			double left = ViewportZoomMath.PtToDip(boundary.Min(p => p.X));
			double top = ViewportZoomMath.PtToDip(boundary.Min(p => p.Y));
			double width = ViewportZoomMath.PtToDip(boundary.Max(p => p.X)) - left;
			double height = ViewportZoomMath.PtToDip(boundary.Max(p => p.Y)) - top;
			AddHatch(spec, left, top, width, height, opacity * fillOpacity, ellipse: false);
		}
		if (separateStroke)
			DrawStroke(spec, boundary, closed: true, opacity);
	}

	private void DrawStraightLine(AnnotSpec spec, double opacity, Canvas layer)
	{
		if (spec.LineStyle == LineStyles.TextLine && spec.TextLine != null)
			DrawTextLine(spec, opacity, layer);
		else
			AppendAnnotationElement(layer, CreateStrokeShape(spec, spec.Pts, closed: false, opacity));
		DrawArrow(spec, opacity, layer);
	}

	private void DrawPolylineAnnotation(AnnotSpec spec, double opacity)
	{
		if (spec.LineStyle == LineStyles.TextLine && spec.TextLine != null)
		{
			DrawTextLine(spec, opacity);
			DrawArrow(spec, opacity);
			return;
		}
		if (spec.CurveSegments is { Count: > 0 })
		{
			AppendAnnotationElement(CurveStroke(AnnotationCurveGeometry.Curves(spec), spec, opacity, false));
			DrawArrow(spec, opacity);
			return;
		}
		bool pen = spec.Type == "pen";
		var polyline = new Polyline
		{
			Stroke = new SolidColorBrush(ToColor(spec.Color)),
			StrokeThickness = Math.Max(0.5, ViewportZoomMath.PtToDip(spec.Thickness)),
			StrokeLineJoin = PenLineJoin.Round,
			StrokeStartLineCap = pen ? PenLineCap.Round : PenLineCap.Flat,
			StrokeEndLineCap = pen ? PenLineCap.Round : PenLineCap.Flat,
			Opacity = opacity
		};
		if (spec.ImportedPolylineStroke?.ActiveDashes(spec.LineStyle) is { Length: > 0 } dashes)
		{
			var collection = new DoubleCollection();
			foreach (float dash in dashes)
				collection.Add(ViewportZoomMath.PtToDip(dash) / polyline.StrokeThickness);
			polyline.StrokeDashArray = collection;
		}
		else
			ApplyDash(polyline, spec.LineStyle);
		var points = spec.LineStyle == LineStyles.Wavy
			? AnnotationStrokeGeometry.WaveWithEndings(spec, spec.Pts, closed: false) : spec.Pts;
		foreach (PdfPoint point in points)
			polyline.Points.Add(new(ViewportZoomMath.PtToDip(point.X), ViewportZoomMath.PtToDip(point.Y)));
		AppendAnnotationElement(polyline);
		if (!pen)
			DrawArrow(spec, opacity);
	}

	private bool AddHatch(AnnotSpec s, double x, double y, double w, double h, double opacity, bool ellipse, Canvas? target = null)
	{
		double num = Content?.XamlRoot?.RasterizationScale ?? 1.0;
		try
		{
			UIElement uIElement = HatchRenderer.Build(s, w, h, opacity, ellipse, num * _zoom);
			if (uIElement == null)
			{
				return false;
			}
			Canvas.SetLeft(uIElement, x);
			Canvas.SetTop(uIElement, y);
			AppendAnnotationElement(target ?? AnnotLayer, uIElement);
			return true;
		}
		catch (Exception ex)
		{
			Logger.Error($"[HATCH] pid={Environment.ProcessId} 图案 {s.FillStyle} 渲染异常 ⇒ 跳过图案：{ex.GetType().Name}: {ex.Message}");
			return false;
		}
	}

	private static double Clamp01(double v)
	{
		if (!(v < 0.0))
		{
			if (!(v > 1.0))
			{
				return v;
			}
			return 1.0;
		}
		return 0.0;
	}

	private void ReleaseDocumentBackdrop()
	{
		++_mulBdGen;
		_mulBdPending = false;
		_mulBdFailUntil = DateTime.MinValue;
		_mulBdPixels = null;
		_mulBdBmp = null;
		_mulBdPxPerPt = 0;
		_mulBdCapped = false;
		_lastMulSource = null;
		_backdropSrc = null;
		_backdropBuf = null;
		_backdropW = _backdropH = 0;
		InvalidateMultiplyPresentation();
	}

	private void SeedBackdrop(WriteableBitmap wb, byte[] enginePixels)
	{
		_backdropSrc = wb;
		_backdropBuf = (byte[])enginePixels.Clone();
		_backdropW = wb.PixelWidth;
		_backdropH = wb.PixelHeight;
	}

	private byte[]? GetPageBackdrop()
	{
		if (!(PageImage.Source is WriteableBitmap writeableBitmap))
		{
			return null;
		}
		if ((object)writeableBitmap == _backdropSrc && _backdropBuf != null && _backdropW == writeableBitmap.PixelWidth && _backdropH == writeableBitmap.PixelHeight)
		{
			return _backdropBuf;
		}
		int num = writeableBitmap.PixelWidth * writeableBitmap.PixelHeight * 4;
		if (num <= 0)
		{
			return null;
		}
		byte[] array = new byte[num];
		PixelWriter.ReadBack(writeableBitmap, array);
		_backdropSrc = writeableBitmap;
		_backdropBuf = array;
		_backdropW = writeableBitmap.PixelWidth;
		_backdropH = writeableBitmap.PixelHeight;
		return array;
	}

	internal bool CurrentPageHasMultiplyFill()
	{
		if (!_annotationsVisible) return false;
		foreach (AnnotSpec item in AnnotsHere)
		{
			bool flag = item.IsFillHighlight && item.HasFillContent;
			if (flag)
			{
				bool flag2;
				switch (item.Type)
				{
				case "rect":
				case "ellipse":
				case "polygon":
					flag2 = true;
					break;
				default:
					flag2 = false;
					break;
				}
				flag = flag2;
			}
			if (flag)
			{
				return true;
			}
		}
		return false;
	}

	private (double X, double Y) PageToDisplay(double px, double py)
	{
		PdfDocument doc = _doc;
		if (doc == null)
		{
			return (X: px, Y: py);
		}
		int num = (doc.GetPageRotation(_page) % 4 + 4) % 4;
		if (num == 0)
		{
			return (X: px, Y: py);
		}
		var visible = doc.GetVisibleBox(_page);
		var (num2, num3) = (visible.Width, visible.Height);
		return num switch
		{
			1 => (X: num3 - py, Y: px), 
			2 => (X: num2 - px, Y: num3 - py), 
			3 => (X: py, Y: num2 - px), 
			_ => (X: px, Y: py), 
		};
	}

	private (double X0, double Y0, double X1, double Y1) PtsBoxToDisplay(PdfPoint a, PdfPoint b)
	{
		var (val, val2) = PageToDisplay(a.X, a.Y);
		var (val3, val4) = PageToDisplay(b.X, b.Y);
		return (X0: Math.Min(val, val3), Y0: Math.Min(val2, val4), X1: Math.Max(val, val3), Y1: Math.Max(val2, val4));
	}

	private (double X0, double Y0, double X1, double Y1)? MulUnionBox()
	{
		if (!_annotationsVisible) return null;
		double num = double.MaxValue;
		double num2 = double.MaxValue;
		double num3 = double.MinValue;
		double num4 = double.MinValue;
		bool flag = false;
		foreach (AnnotSpec item in AnnotsHere)
		{
			if (!item.IsFillHighlight || !item.HasFillContent)
			{
				continue;
			}
			bool flag2;
			switch (item.Type)
			{
			case "rect":
			case "ellipse":
			case "polygon":
				flag2 = true;
				break;
			default:
				flag2 = false;
				break;
			}
			if (flag2 && item.Pts.Count >= 2)
			{
				(double, double, double, double) tuple = PtsBoxToDisplay(new PdfPoint(item.Pts.Min((PdfPoint p) => p.X), item.Pts.Min((PdfPoint p) => p.Y)), new PdfPoint(item.Pts.Max((PdfPoint p) => p.X), item.Pts.Max((PdfPoint p) => p.Y)));
				num = Math.Min(num, tuple.Item1);
				num2 = Math.Min(num2, tuple.Item2);
				num3 = Math.Max(num3, tuple.Item3);
				num4 = Math.Max(num4, tuple.Item4);
				flag = true;
			}
		}
		if (!flag)
		{
			return null;
		}
		return (num, num2, num3, num4);
	}

	private void EnsureMulBackdrop()
	{
		(double, double, double, double)? tuple = MulUnionBox();
		if (!tuple.HasValue)
		{
			_mulBdPixels = null;
			_mulBdBmp = null;
			_mulBdPxPerPt = 0.0;
			return;
		}
		double num = Content?.XamlRoot?.RasterizationScale ?? 1.0;
		double val = 1.3333333333333333 * _zoom * num;
		bool num2 = _mulBdPixels != null && Math.Abs(tuple.Value.Item1 - _mulBdX0) <= 1.0 && Math.Abs(tuple.Value.Item2 - _mulBdY0) <= 1.0 && Math.Abs(tuple.Value.Item3 - _mulBdX1) <= 1.0 && Math.Abs(tuple.Value.Item4 - _mulBdY1) <= 1.0;
		double num3 = ((_mulBdPxPerPt > 0.0) ? (_mulBdPxPerPt / Math.Max(val, 1E-06)) : 0.0);
		if ((!num2 || (!(num3 >= 0.8) && !_mulBdCapped)) && !_mulBdPending && !(DateTime.Now < _mulBdFailUntil))
		{
			double ptW = tuple.Value.Item3 - tuple.Value.Item1;
			double ptH = tuple.Value.Item4 - tuple.Value.Item2;
			double rdpi = MulBackdropRdpi(ptW, ptH, num, out var capped);
			int gen = ++_mulBdGen;
			_mulBdPending = true;
			_ = ObserveReaderWorkAsync(RenderMulBackdropAsync(gen, tuple.Value.Item1, tuple.Value.Item2, ptW, ptH, rdpi, capped), "MULTIPLY-BACKDROP");
		}
	}

	private double MulBackdropRdpi(double ptW, double ptH, double dpiScale, out bool capped)
	{
		double num = 96.0 * _zoom * dpiScale;
		double num2 = Math.Max(ptW, ptH) * num / 72.0;
		capped = num2 > 8192.0;
		if (capped)
		{
			num *= 8192.0 / num2;
		}
		return num;
	}

	private RenderedBitmap RenderMulBackdropCore(int page, double ptW, double ptH, double x0, double y0, double rdpi)
	{
		PdfDocument doc = _doc;
		if (doc == null)
		{
			return default;
		}
		return RenderMulBackdropCore(doc, page, ptW, ptH, x0, y0, rdpi);
	}

	private static RenderedBitmap RenderMulBackdropCore(PdfDocument doc, int page, double ptW, double ptH, double x0, double y0, double rdpi)
	{
		double item = doc.GetPageSize(page).Height;
		(double, double, double, double) tuple = (x0, item - (y0 + ptH), ptW, ptH);
		RenderedBitmap got = default;
		doc.RenderRegions(page, rdpi, new (double, double, double, double)[1] { tuple }, (int i, RenderedBitmap r) =>
		{
			got = r;
			return false;
		}, showExternalAnnotations: true);
		return got;
	}

	private async Task RenderMulBackdropAsync(int gen, double x0, double y0, double ptW, double ptH, double rdpi, bool capped)
	{
		PdfDocument doc = _doc;
		if (doc == null)
		{
			_mulBdPending = false;
			return;
		}
		int page = _page;
		bool ok = false;
		try
		{
			await _gate.WaitAsync();
			RenderedBitmap renderedBitmap;
			try
			{
				if (_shutdownRequested || doc.IsDisposed || doc != _doc || _page != page || gen != _mulBdGen)
				{
					return;
				}
				renderedBitmap = await Task.Run(() => RenderMulBackdropCore(doc, page, ptW, ptH, x0, y0, rdpi));
			}
			finally
			{
				_gate.Release();
			}
			if (!_shutdownRequested && !doc.IsDisposed && doc == _doc && _page == page && gen == _mulBdGen && renderedBitmap.Pixels != null && renderedBitmap.Width > 0 && renderedBitmap.Height > 0)
			{
				WriteableBitmap writeableBitmap = new WriteableBitmap(renderedBitmap.Width, renderedBitmap.Height);
				PixelWriter.Copy(writeableBitmap, renderedBitmap.Pixels);
				_mulBdPixels = renderedBitmap.Pixels;
				_mulBdW = renderedBitmap.Width;
				_mulBdH = renderedBitmap.Height;
				_mulBdBmp = writeableBitmap;
				_mulBdX0 = x0;
				_mulBdY0 = y0;
				_mulBdX1 = x0 + ptW;
				_mulBdY1 = y0 + ptH;
				_mulBdPxPerPt = (double)renderedBitmap.Width / Math.Max(ptW, 1E-06);
				_mulBdCapped = capped;
				ok = true;
				Logger.Info($"[MUL] pid={Environment.ProcessId} 并集底图就绪 {renderedBitmap.Width}x{renderedBitmap.Height}px px/pt={_mulBdPxPerPt:F3} rdpi={rdpi:F1} 触顶={capped} box=({x0:F1},{y0:F1})-({_mulBdX1:F1},{_mulBdY1:F1})");
			}
		}
		catch (Exception ex)
		{
			Logger.Info($"[MUL] pid={Environment.ProcessId} 并集底图渲染异常：{ex.Message}");
		}
		finally
		{
			// An old tab's completion must not clear the current tab's pending
			// request or postpone a new render with its retry deadline.
			if (gen == _mulBdGen)
			{
				_mulBdPending = false;
				if (!ok)
					_mulBdFailUntil = DateTime.Now + MulBdFailBackoff;
				else if (!_shutdownRequested && !doc.IsDisposed && doc == _doc && _page == page)
					RebuildAnnotLayer();
			}
		}
	}

	private WriteableBitmap? BuildMultiplyImage(AnnotSpec s, bool ellipse, double opacity)
	{
		bool flag = PdfContentOps.A(s.FillColor) > 0;
		bool flag2 = s.ExternalPattern != null;
		if (!flag2)
		{
			FillStyles fillStyle = s.FillStyle;
			bool flag3 = (uint)fillStyle <= 1u;
			flag2 = !flag3;
		}
		bool flag4 = flag2;
		if (!flag && !flag4)
		{
			Logger.Info($"[MUL] pid={Environment.ProcessId} 退回普通填充：填充色透明且无图案（无可乘颜色）");
			return null;
		}
		if (s.Pts.Count < 2 || _doc == null)
		{
			return null;
		}
		double num = s.Pts.Min((PdfPoint p) => p.X);
		double num2 = s.Pts.Min((PdfPoint p) => p.Y);
		double num3 = s.Pts.Max((PdfPoint p) => p.X);
		double num4 = s.Pts.Max((PdfPoint p) => p.Y);
		if (!(num3 > num) || !(num4 > num2))
		{
			return null;
		}
		(double, double, double, double) tuple = PtsBoxToDisplay(new PdfPoint(num, num2), new PdfPoint(num3, num4));
		int num5 = (_doc.GetPageRotation(_page) % 4 + 4) % 4;
		var visible = _doc.GetVisibleBox(_page);
		double item = visible.Width;
		double item2 = visible.Height;
		(double, double, double, double, double, double) tuple2 = num5 switch
		{
			1 => (0.0, -1.0, item2, 1.0, 0.0, 0.0), 
			2 => (-1.0, 0.0, item, 0.0, -1.0, item2), 
			3 => (0.0, 1.0, 0.0, -1.0, 0.0, item), 
			_ => (1.0, 0.0, 0.0, 0.0, 1.0, 0.0), 
		};
		byte[] array = null;
		int num6 = 0;
		int num7 = 0;
		double num8 = 0.0;
		double num9 = 0.0;
		double num10 = 0.0;
		if (_mulBdPixels != null && _mulBdPxPerPt > 0.0 && tuple.Item1 >= _mulBdX0 - 0.5 && tuple.Item2 >= _mulBdY0 - 0.5 && tuple.Item3 <= _mulBdX1 + 0.5 && tuple.Item4 <= _mulBdY1 + 0.5)
		{
			array = _mulBdPixels;
			num6 = _mulBdW;
			num7 = _mulBdH;
			num8 = _mulBdPxPerPt;
			num9 = _mulBdX0;
			num10 = _mulBdY0;
		}
		else if (_rotation == 0 && PageImage.Source is WriteableBitmap)
		{
			var (num11, num12) = _doc.GetPageSize(_page);
			if (num11 > 0.0 && num12 > 0.0)
			{
				byte[] pageBackdrop = GetPageBackdrop();
				if (pageBackdrop != null && _backdropW > 0)
				{
					array = pageBackdrop;
					num6 = _backdropW;
					num7 = _backdropH;
					num8 = (double)num6 / num11;
					num9 = 0.0;
					num10 = 0.0;
				}
			}
		}
		if (array == null)
		{
			Logger.Info($"[MUL] pid={Environment.ProcessId} 退回普通填充：底图未就绪");
			return null;
		}
		double num13 = Content?.XamlRoot?.RasterizationScale ?? 1.0;
		double num14 = Math.Min(1.3333333333333333 * _zoom * num13,
			MultiplyFillPixels.MaxFragmentDimension / Math.Max(num3 - num, num4 - num2));
		if (!double.IsFinite(num14) || num14 <= 0) return null;
		int num15 = Math.Max(1, (int)Math.Round((num3 - num) * num14));
		int num16 = Math.Max(1, (int)Math.Round((num4 - num2) * num14));
		double num17 = Clamp01(s.FillOpacity) * Clamp01(opacity);
		double num18 = (flag ? ((double)(int)PdfContentOps.A(s.FillColor) / 255.0) : 1.0);
		byte b = (byte)Math.Round(255.0 * Clamp01(num17 * num18));
		double num19 = (double)(int)b / 255.0;
		byte[] array2 = (flag4 ? RasterPatternLayer(s, num15, num16, num14, num, num2, ellipse) : null);
		Windows.UI.Color color = ToColor(s.FillColor);
		byte r = color.R;
		byte g = color.G;
		byte b2 = color.B;
		byte[] array3 = new byte[num15 * num16 * 4];
		bool[] array4 = ((s.Type == "polygon") ? new bool[num15] : null);
		double num20 = (double)num15 / 2.0;
		double num21 = (double)num16 / 2.0;
		for (int num22 = 0; num22 < num16; num22++)
		{
			if (array4 != null)
			{
				PolygonFillGeometry.MaskRow(s.Pts, num, num2 + ((double)num22 + 0.5) / num14, num14, array4);
			}
			int num23 = num22 * num15 * 4;
			double num24 = (ellipse ? (((double)num22 + 0.5 - num21) / num21) : 0.0);
			for (int num25 = 0; num25 < num15; num25++)
			{
				int num26 = num23 + num25 * 4;
				if (array4 != null && !array4[num25])
				{
					continue;
				}
				if (ellipse)
				{
					double num27 = ((double)num25 + 0.5 - num20) / num20;
					if (num27 * num27 + num24 * num24 > 1.0)
					{
						array3[num26 + 3] = 0;
						continue;
					}
				}
				double num28 = num + ((double)num25 + 0.5) / num14;
				double num29 = num2 + ((double)num22 + 0.5) / num14;
				double num30 = tuple2.Item1 * num28 + tuple2.Item2 * num29 + tuple2.Item3;
				double num31 = tuple2.Item4 * num28 + tuple2.Item5 * num29 + tuple2.Item6;
				int num32 = (int)((num30 - num9) * num8);
				int num33 = (int)((num31 - num10) * num8);
				if (num32 < 0 || num32 >= num6 || num33 < 0 || num33 >= num7)
				{
					array3[num26 + 3] = 0;
					continue;
				}
				int num34 = (num33 * num6 + num32) * 4;
				byte b3 = byte.MaxValue;
				byte b4;
				byte b5;
				byte b6;
				if (array2 != null)
				{
					b4 = array2[num26 + 2];
					b5 = array2[num26 + 1];
					b6 = array2[num26];
					b3 = array2[num26 + 3];
				}
				else
				{
					b4 = r;
					b5 = g;
					b6 = b2;
				}
				switch (b3)
				{
				case 0:
					// Empty hatch cells must not paint over lower markups.
					continue;
				case byte.MaxValue:
					array3[num26] = (byte)((double)(b6 * array[num34] / 255) * num19);
					array3[num26 + 1] = (byte)((double)(b5 * array[num34 + 1] / 255) * num19);
					array3[num26 + 2] = (byte)((double)(b4 * array[num34 + 2] / 255) * num19);
					break;
				default:
				{
					double num35 = (double)(int)b3 / 255.0;
					array3[num26] = (byte)(((double)(b6 * array[num34] / 255) * num35 + (double)(int)array[num34] * (1.0 - num35)) * num19);
					array3[num26 + 1] = (byte)(((double)(b5 * array[num34 + 1] / 255) * num35 + (double)(int)array[num34 + 1] * (1.0 - num35)) * num19);
					array3[num26 + 2] = (byte)(((double)(b4 * array[num34 + 2] / 255) * num35 + (double)(int)array[num34 + 2] * (1.0 - num35)) * num19);
					break;
				}
				}
				array3[num26 + 3] = b;
			}
		}
		WriteableBitmap writeableBitmap = new WriteableBitmap(num15, num16);
		PixelWriter.Copy(writeableBitmap, array3);
		_lastMulAlpha = b;
		Logger.Info($"[MUL] pid={Environment.ProcessId} 已合成正片叠底：{num15}x{num16}px alpha={b} eff={num17:F3} 填充={(flag4 ? $"图案({s.FillStyle})" : "实心")}{(flag ? "+背景" : "无背景")} 底图来源={((_mulBdPixels != null && num8 == _mulBdPxPerPt) ? "并集(设备分辨率)" : "撑场")}");
		return writeableBitmap;
	}

	private byte[]? RasterPatternLayer(AnnotSpec s, int pw, int ph, double outPxPerPt, double x0, double y0, bool ellipse)
	{
		if (pw <= 0 || ph <= 0)
		{
			return null;
		}
		byte[] array = new byte[pw * ph * 4];
		if (PdfContentOps.A(s.FillColor) > 0)
		{
			Windows.UI.Color color = ToColor(s.FillColor);
			byte b = PdfContentOps.A(s.FillColor);
			for (int i = 0; i < array.Length; i += 4)
			{
				array[i] = color.B;
				array[i + 1] = color.G;
				array[i + 2] = color.R;
				array[i + 3] = b;
			}
		}
		HatchPattern hatchPattern = s.EffectiveHatchPattern;
		if (hatchPattern == null || hatchPattern.TileW <= 0f || hatchPattern.TileH <= 0f || hatchPattern.Elements.Count == 0)
		{
			return array;
		}
		double num = Content?.XamlRoot?.RasterizationScale ?? 1.0;
		if (!(num > 0.0))
		{
			num = 1.0;
		}
		double num2 = s.EffectiveFillScale * 1.3333333333333333 * _zoom * num;
		if ((double)hatchPattern.TileW * num2 < 1.0)
		{
			return array;
		}
		double dot = ((s.FillDotSize <= 0.0) ? 1.0 : s.FillDotSize) * 1.3333333333333333 * _zoom * num;
		double lwPx = HatchPatternOps.StrokeWidth(s.FillLineWidth, s.EffectiveFillScale) * 1.3333333333333333 * _zoom * num;
		HatchRaster.DrawPattern(array, pw, ph, hatchPattern, num2, lwPx, dot, ToColor(s.HatchColor), byte.MaxValue, ellipse);
		if (HatchRaster.HasUnsupportedElement(hatchPattern) && !_mulRasterWarned)
		{
			_mulRasterWarned = true;
			Logger.Info($"[MUL] pid={Environment.ProcessId} 图案层栅格化不支持的图元（图案 {s.FillStyle}）⇒ 该类图元在高亮层不显示；普通填充路径不受影响");
		}
		return array;
	}

	private List<Shape> RenderedHighlightBands(string specId)
	{
		return (from r in AnnotLayer.Children.OfType<Shape>()
			where r.Tag as string == "hl-band:" + specId
			select r).ToList();
	}

	private string? CheckHighlightRendering(AnnotSpec spec)
	{
		int num = spec.QuadRects?.Count ?? 0;
		List<Shape> list = RenderedHighlightBands(spec.Id);
		if (num > 0 && list.Count != num)
		{
			return $"高亮渲染层元素数 {list.Count} ≠ 数据层行带数 {num} —— " + "渲染端没走「逐行行带」这条路（用户会看到一个大方块）";
		}
		if (list.Count == 0)
		{
			return "高亮在渲染层没有任何元素（未上屏）";
		}
		Shape rectangle = list[0];
		if (rectangle.Stroke != null)
		{
			return "高亮行带带了描边（WPF 基线无描边 ⇒ 观感是「方框」而不是「荧光笔」）";
		}
		if (!(rectangle.Opacity > 0.02) || !(rectangle.Opacity < 0.9))
		{
			return $"高亮行带不透明度 {rectangle.Opacity:F3} 不在 (0.02, 0.9) 内 —— 大概率是 " + "`WithAlpha` 第二参口径（0..1）被传成了 0..255（⇒ 被钳成 1.0 = 全不透明）";
		}
		return null;
	}

	private static Windows.UI.Color ToColor(uint argb)
	{
		return Windows.UI.Color.FromArgb(PdfContentOps.A(argb), PdfContentOps.R(argb), PdfContentOps.G(argb), PdfContentOps.B(argb));
	}

	private void BtnClearAnnots_Click(object sender, RoutedEventArgs e)
	{
		ClearPageAnnots();
	}

	internal async Task<(int Written, bool Ok, long Bytes)> WriteAnnotsToStreamAsync(Stream target)
	{
		PdfDocument doc = _doc;
		TabSession session = _s;
		await _gate.WaitAsync();
		try
		{
			if (doc.IsDisposed || doc != _doc)
			{
				return (Written: 0, Ok: false, Bytes: 0L);
			}
			if (doc.HasSignatures)
			{
				byte[] original = SignedOriginalBytes(doc, session);
				target.SetLength(0L);
				target.Position = 0L;
				await target.WriteAsync(original);
				await target.FlushAsync();
				return (Written: 0, Ok: true, Bytes: original.LongLength);
			}
			using PdfDocument copy = EditableSnapshot(doc, session);
			int written = session.AnnotsByPage.Where((KeyValuePair<int, List<AnnotSpec>> p) => p.Key >= 0 && p.Key < doc.PageCount).Sum((KeyValuePair<int, List<AnnotSpec>> p) => p.Value.Count);
			target.SetLength(0L);
			target.Position = 0L;
			var (ok, bytes) = PdfiumSave.SaveTo(copy.DocPtr, target);
			await target.FlushAsync();
			return (Written: written, Ok: ok, Bytes: bytes);
		}
		finally
		{
			_gate.Release();
		}
	}

	private ScrollViewer CreateAnnotationAlignmentToolbar()
	{
		ToolbarFlowPanel toolbarFlowPanel = new ToolbarFlowPanel
		{
			Orientation = Orientation.Horizontal,
			Spacing = 2.0,
			Padding = new Thickness(2.0)
		};
		(AnnotationAlignmentCommand, string, string)[] alignmentCommands = AlignmentCommands;
		for (int i = 0; i < alignmentCommands.Length; i++)
		{
			(AnnotationAlignmentCommand, string, string) tuple = alignmentCommands[i];
			AnnotationAlignmentCommand command = tuple.Item1;
			string item = tuple.Item2;
			Button button = ToolbarElement<Button>("<Button xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Width='36' Height='32' Padding='0' Background='{ThemeResource ControlBg}' Foreground='{ThemeResource PanelFg}' BorderBrush='{ThemeResource BorderKey}' HorizontalContentAlignment='Center' VerticalContentAlignment='Center'/>");
			button.Content = UiText.L(item);
			button.Tag = "AnnotationAlignment:" + command;
			AutomationProperties.SetName(button, UiText.L(item));
			ToolTipService.SetToolTip(button, UiText.L(item));
			button.Click += (object _, RoutedEventArgs _) =>
			{
				RunWindowCommand(() => AlignSelectedAnnotationsAsync(command));
			};
			_annotationAlignmentButtons.Add(command, button);
			toolbarFlowPanel.Children.Add(button);
		}
		ScrollViewer scrollViewer = new ScrollViewer
		{
			Content = toolbarFlowPanel,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
			VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
			ZoomMode = ZoomMode.Disabled
		};
		TopToolbarDock.Children.Add(scrollViewer);
		MenuFlyoutSubItem submenu = CreateAnnotationAlignmentMenu(fromList: false);
		_annotationAlignmentMainMenu = submenu;
		AnnotationMenu.Items.Insert(AnnotationMenu.Items.IndexOf(MenuAnnotationFormatPainter) + 1, submenu);
		submenu.Loaded += (object _, RoutedEventArgs _) =>
		{
			RefreshAlignmentMenu(submenu, fromList: false);
		};
		return scrollViewer;
	}

	private int AlignmentAvailableUnitCount(bool fromList = false)
	{
		if (!AnnotationAlignmentOperationBusy)
		{
			PdfDocument doc = _doc;
			if (doc != null && !doc.IsDisposed && !doc.HasSignatures)
			{
				try
				{
					List<AnnotSpec> selectedAnnotationSet = GetSelectedAnnotationSet(fromList);
					List<AnnotSpec> source = (from a in AnnotationGrouping.Expand(AnnotsHere, selectedAnnotationSet)
						where a.PageMeasurementScale == null && a.ParentId == null && a.Type != "reply"
						select a).ToList();
					if (source.Any((AnnotSpec a) => a.Locked))
					{
						return 0;
					}
					return source.Select((AnnotSpec a) => (!string.IsNullOrWhiteSpace(a.GroupId)) ? ("group:" + a.GroupId) : ("annotation:" + a.Id)).Distinct(StringComparer.Ordinal).Count();
				}
				catch (InvalidOperationException)
				{
					return 0;
				}
			}
		}
		return 0;
	}

	private static bool AlignmentUnitCountAllows(int units, AnnotationAlignmentCommand command)
	{
		bool flag = (uint)(command - 6) <= 1u;
		return units >= (flag ? 3 : 2);
	}

	private void RefreshAnnotationAlignmentCommands()
	{
		if (_annotationAlignmentButtons.Count == 0)
		{
			return;
		}
		int units = AlignmentAvailableUnitCount();
		foreach (var (command, button2) in _annotationAlignmentButtons)
		{
			button2.IsEnabled = AlignmentUnitCountAllows(units, command);
		}
		if (_annotationAlignmentMainMenu != null)
		{
			RefreshAlignmentMenu(_annotationAlignmentMainMenu, units);
		}
	}

	private MenuFlyoutSubItem CreateAnnotationAlignmentMenu(bool fromList, Func<bool>? current = null)
	{
		MenuFlyoutSubItem menuFlyoutSubItem = new MenuFlyoutSubItem
		{
			Text = UiText.L("对齐"),
			Tag = "AnnotationAlignmentMenu"
		};
		int units = AlignmentAvailableUnitCount(fromList);
		(AnnotationAlignmentCommand, string, string)[] alignmentCommands = AlignmentCommands;
		for (int i = 0; i < alignmentCommands.Length; i++)
		{
			(AnnotationAlignmentCommand, string, string) tuple = alignmentCommands[i];
			AnnotationAlignmentCommand command = tuple.Item1;
			string item = tuple.Item2;
			MenuFlyoutItem menuFlyoutItem = new MenuFlyoutItem
			{
				Text = UiText.L(item),
				Tag = command,
				IsEnabled = AlignmentUnitCountAllows(units, command)
			};
			menuFlyoutItem.Click += (object _, RoutedEventArgs _) =>
			{
				Func<bool>? func = current;
				if (func == null || func())
				{
					RunWindowCommand(() => AlignSelectedAnnotationsAsync(command, fromList));
				}
			};
			menuFlyoutSubItem.Items.Add(menuFlyoutItem);
		}
		return menuFlyoutSubItem;
	}

	private void RefreshAlignmentMenu(MenuFlyoutSubItem submenu, bool fromList)
	{
		RefreshAlignmentMenu(submenu, AlignmentAvailableUnitCount(fromList));
	}

	private static void RefreshAlignmentMenu(MenuFlyoutSubItem submenu, int units)
	{
		foreach (MenuFlyoutItem item in submenu.Items.OfType<MenuFlyoutItem>())
		{
			if (item.Tag is AnnotationAlignmentCommand command)
			{
				item.IsEnabled = AlignmentUnitCountAllows(units, command);
			}
		}
	}

	private void AddAnnotationAlignmentCommands(MenuFlyout menu, bool fromList, Func<bool> current)
	{
		menu.Items.Add(CreateAnnotationAlignmentMenu(fromList, current));
	}

	private async Task<bool> AlignSelectedAnnotationsAsync(AnnotationAlignmentCommand command, bool fromList = false)
	{
		if (AnnotationAlignmentOperationBusy)
		{
			return false;
		}
		PdfDocument document = _doc;
		if (document == null || document.IsDisposed || SignedDocumentEditingBlocked())
		{
			return false;
		}
		TabSession session = _s;
		int page = _page;
		int version = document.ContentVersion;
		Func<bool> selectionCurrent = CaptureAnnotationMenuGuard(fromList);
		string primaryIdentity = _selSpec?.Id;
		try
		{
			List<AnnotSpec> selected = GetSelectedAnnotationSet(fromList);
			AnnotSpec primary = ((_selSpec != null && selected.Any((AnnotSpec a) => a.Id == _selSpec.Id)) ? _selSpec : selected.LastOrDefault());
			_annotationAlignmentBusy = true;
			RefreshAnnotationAlignmentCommands();
			await _gate.WaitAsync();
			double screenRotationDegrees;
			try
			{
				if (!Current() || document.IsDisposed || session != _s || document != session.Doc || document.ContentVersion != version || _page != page)
				{
					return false;
				}
				screenRotationDegrees = (double)document.GetPageRotation(page) * 90.0 + (double)NormRot();
			}
			finally
			{
				_gate.Release();
			}
			if (!Current())
			{
				return false;
			}
			AnnotationAlignmentPlan annotationAlignmentPlan = AnnotationAlignment.BuildPlan(AnnotsHere, selected.Select((AnnotSpec a) => a.Id), primary?.Id, screenRotationDegrees, command);
			if (!annotationAlignmentPlan.CanApply)
			{
				TextBlock txtStatus = TxtStatus;
				string text;
				if (annotationAlignmentPlan.Failure == AnnotationAlignmentFailure.Locked)
				{
					text = UiText.L("选中的批注或组内成员已锁定，请先解锁。");
				}
				else
				{
					text = ((annotationAlignmentPlan.Failure == AnnotationAlignmentFailure.NotEnoughUnits) ? UiText.L("对齐至少需要两个批注或组，分布至少需要三个。") : UiText.L("批注几何无效，未应用对齐。"));
				}
				txtStatus.Text = text;
				return false;
			}
			if (annotationAlignmentPlan.Moves.Count == 0)
			{
				TxtStatus.Text = UiText.L("所选批注已满足对齐要求。");
				return false;
			}
			Dictionary<string, AnnotationAlignmentMove> offsets = annotationAlignmentPlan.Moves.ToDictionary((AnnotationAlignmentMove move) => move.AnnotationId, StringComparer.Ordinal);
			Dictionary<string, AnnotationGrouping.Geometry> before = AnnotsHere.Where((AnnotSpec a) => offsets.ContainsKey(a.Id)).ToDictionary((AnnotSpec a) => a.Id, AnnotationGrouping.Geometry.Capture, StringComparer.Ordinal);
			Dictionary<string, AnnotationGrouping.Geometry> after = new Dictionary<string, AnnotationGrouping.Geometry>(StringComparer.Ordinal);
			foreach (AnnotSpec item in AnnotsHere.Where((AnnotSpec a) => offsets.ContainsKey(a.Id)))
			{
				AnnotationGrouping.Geometry geometry = before[item.Id];
				AnnotationAlignmentMove delta = offsets[item.Id];
				var moved = new AnnotSpec { Type = item.Type, Callout = item.Callout };
				geometry.Apply(moved, delta.Dx, delta.Dy);
				after.Add(item.Id, AnnotationGrouping.Geometry.Capture(moved));
			}
			string description = UiText.L(AlignmentCommands.Single(((AnnotationAlignmentCommand Command, string Label, string Icon) item) => item.Command == command).Label);
			session.Undo.Push(new LambdaCommand(description, (IEntityResolver _) =>
			{
				Apply(after);
			}, (IEntityResolver _) =>
			{
				Apply(before);
			}));
			Apply(after);
			TxtStatus.Text = UiText.L("已对齐所选批注（可撤销）。");
			return true;
		}
		catch (Exception ex)
		{
			TxtStatus.Text = UiText.L("批注对齐失败：") + ex.Message;
			return false;
		}
		finally
		{
			_annotationAlignmentBusy = false;
			RefreshAnnotationAlignmentCommands();
		}
		void Apply(Dictionary<string, AnnotationGrouping.Geometry> geometries)
		{
			if (session.AnnotsByPage.TryGetValue(page, out List<AnnotSpec> value))
			{
				foreach (AnnotSpec item2 in value)
				{
					if (geometries.TryGetValue(item2.Id, out AnnotationGrouping.Geometry value2))
					{
						value2.Apply(item2);
					}
				}
				if (session == _book.Active)
				{
					AfterAnnotChange();
					RefreshPropPanel();
				}
			}
		}
		bool Current()
		{
			if (selectionCurrent())
			{
				return string.Equals(_selSpec?.Id, primaryIdentity, StringComparison.Ordinal);
			}
			return false;
		}
	}

	private IEnumerable<(ButtonBase Button, string Key)> AnnotationAlignmentIconTargets()
	{
		return from item in AlignmentCommands
			where _annotationAlignmentButtons.ContainsKey(item.Command)
			select ((ButtonBase, string Icon))(_annotationAlignmentButtons[item.Command], Icon: item.Icon);
	}

	private void InitializeAnnotationDrawingKeyboard()
	{
		if (_annotationDrawingKeyboardInitialized)
		{
			return;
		}
		_annotationDrawingKeyboardInitialized = true;
		RootGrid.PreviewKeyDown += (object _, KeyRoutedEventArgs args) =>
		{
			if (args.Key == VirtualKey.Enter && !args.Handled && !new VirtualKey[5]
			{
				VirtualKey.Control,
				VirtualKey.Shift,
				VirtualKey.Menu,
				VirtualKey.LeftWindows,
				VirtualKey.RightWindows
			}.Any(BookmarkModifier) && HandleAnnotationDrawingEnterPress(args.KeyStatus.WasKeyDown))
			{
				args.Handled = true;
			}
		};
		RootGrid.AddHandler(UIElement.KeyUpEvent, (KeyEventHandler)((object _, KeyRoutedEventArgs args) =>
		{
			if (args.Key == VirtualKey.Enter)
			{
				_annotationDrawingEnterHeld = false;
			}
		}), handledEventsToo: true);
	}

	private bool HandleAnnotationDrawingEnterPress(bool wasKeyDown)
	{
		if (wasKeyDown)
		{
			return _annotationDrawingEnterHeld;
		}
		_annotationDrawingEnterHeld = false;
		if (!TryHandleAnnotationDrawingEnter())
		{
			return false;
		}
		_annotationDrawingEnterHeld = true;
		return true;
	}

	private static bool RepeatableAnnotationCommand(string? tool)
	{
		if (DraftingSymbols.Find(tool) != null) return true;
		switch (tool)
		{
		case "line":
		case "rect":
		case "text":
		case "ellipse":
		case CircularArcTool:
		case EllipticalArcTool:
		case SectorArcTool:
		case "polygon":
		case "cloud":
		case RectCloudTool:
		case RectCloudCalloutTool:
		case ArrowCalloutTool:
		case CloudCalloutTool:
		case "polyline":
		case "squiggly":
		case "strikeout":
		case "underline":
		case "pen":
		case "stamp":
			return true;
		default:
			return false;
		}
	}

	private void RememberAnnotationDrawingCommand(string? tool)
	{
		if (RepeatableAnnotationCommand(tool))
		{
			_lastAnnotationDrawingCommand = tool;
			_lastDrawingLineStyle = _drawingLineStyle;
		}
	}

	private void RememberCompletedAnnotationCommand(AnnotSpec spec)
	{
		if (spec.Measurement == null && spec.PageMeasurementScale == null &&
			(_annotTool == spec.Type || ((_annotTool is "cloud" or RectCloudTool) && RevisionCloudGeometry.IsCloud(spec)) ||
			 (spec.HasCallout && IsCalloutTool(_annotTool))))
		{
			RememberAnnotationDrawingCommand(_annotTool);
		}
	}

	private bool AnnotationDrawingCommandBlocked()
	{
		if (!_shutdownRequested && !_closePromptActive)
		{
			PdfDocument doc = _doc;
			if (doc != null && !doc.IsDisposed && !DialogHost.IsOpen && !DocumentKeyboardEditingFocus() && !_contentEditOn && _bookmarkPick == null && !_ocrPicking && _ocrCancel == null && !_ocrManaging && !_regionDialogOpen && !_overlayOn && !_formatPainterActive && _imageLeaderSource == null && _geomDrag == GeomDrag.None && !_historyRunning && !_pageEditInFlight && !_saveRunning && !_flattenInFlight && !_eraseInFlight && !_colorWorkflowRunning)
			{
				return _documentOutputBusy;
			}
		}
		return true;
	}

	private bool AnnotationReadingSurfaceFocused()
	{
		DependencyObject dependencyObject = FocusManager.GetFocusedElement(RootGrid.XamlRoot) as DependencyObject;
		if (dependencyObject == null || (object)dependencyObject == RootGrid)
		{
			return true;
		}
		DependencyObject dependencyObject2 = dependencyObject;
		while (dependencyObject2 != null)
		{
			if ((object)dependencyObject2 == Scroller)
			{
				return true;
			}
			dependencyObject2 = VisualTreeHelper.GetParent(dependencyObject2);
		}
		return false;
	}

	private bool TryHandleAnnotationDrawingEnter()
	{
		if (EditingReview?.Aligning == true) return false;
		if (AnnotationDrawingCommandBlocked())
		{
			return false;
		}
		if (_measurementDrawing.HasValue || _calibratingMeasurement || _annotTool == "erasepolygon")
		{
			if (!AnnotationReadingSurfaceFocused())
			{
				return false;
			}
			AnnotMultiPointFinish();
			return true;
		}
		if (RepeatableAnnotationCommand(_annotTool))
		{
			if (!AnnotationReadingSurfaceFocused())
			{
				return false;
			}
			RememberAnnotationDrawingCommand(_annotTool);
			if (CloudCalloutActive && _calloutCloudReady)
				return true;
			if (MultiPointAnnotationActive)
			{
				if (_polyPts.Count == 0)
				{
					FinishDrawingAndSelect();
					Scroller.Focus(FocusState.Programmatic);
					return true;
				}
				AnnotMultiPointFinish();
				if (_annotTool == null)
				{
					Scroller.Focus(FocusState.Programmatic);
				}
				return true;
			}
			FinishDrawingAndSelect();
			Scroller.Focus(FocusState.Programmatic);
			return true;
		}
		if (_annotTool != null || _dragging || _spacePan || _marqueeActive || _textSelecting || CursorModeNow != CursorMode.Select || !AnnotationReadingSurfaceFocused() || !RepeatableAnnotationCommand(_lastAnnotationDrawingCommand))
		{
			return false;
		}
		if (SignedDocumentEditingBlocked())
		{
			return true;
		}
		SetAnnotTool(_lastAnnotationDrawingCommand, lineStyle: _lastDrawingLineStyle);
		if (_annotTool != null && TextMarkupTools.Contains(_annotTool))
		{
			_ = ObserveReaderWorkAsync(EnsureTextSnapshotAsync(), "ANNOT-TEXT-ENTER");
		}
		Scroller.Focus(FocusState.Programmatic);
		return true;
	}

	private bool TryUndoAnnotationDraft()
	{
		if (_draftStart != null && DraftingSymbols.Find(_annotTool) is { } tool && !AnnotationDrawingCommandBlocked())
		{
			StampGhostLayer.Children.Clear();
			SyncDraftTool(tool.Key);
			return true;
		}
		if ((MultiPointAnnotationActive || _calloutCloudReady) && !_measurementDrawing.HasValue && !_calibratingMeasurement)
		{
			PdfDocument doc = _doc;
			if (doc != null && !doc.IsDisposed && !_shutdownRequested && !_closePromptActive && !DialogHost.IsOpen && !(_inlineTextEditor != null) && !(_contentTextEditor != null) && !_contentEditOn && _bookmarkPick == null && !_formatPainterActive && _imageLeaderSource == null)
			{
				return UndoMultiPointVertex();
			}
		}
		return false;
	}
}
