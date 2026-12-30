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
	private bool ClipboardTextFocus()
	{
		DependencyObject dependencyObject = FocusManager.GetFocusedElement(RootGrid.XamlRoot) as DependencyObject;
		while (dependencyObject != null)
		{
			if (dependencyObject is TextBox or RichEditBox or PasswordBox or ComboBox or TextBlock { IsTextSelectionEnabled: true })
			{
				return true;
			}
			if (dependencyObject is DrawingTableView drawingTableView)
			{
				return (object)drawingTableView != AnnoListPanel;
			}
			dependencyObject = VisualTreeHelper.GetParent(dependencyObject);
		}
		return false;
	}

	private bool ClipboardListFocus()
	{
		var root = _annotationWindowActive ? AnnoListPanel.XamlRoot : RootGrid.XamlRoot;
		if (root == null) return false;
		DependencyObject dependencyObject = FocusManager.GetFocusedElement(root) as DependencyObject;
		while (dependencyObject != null)
		{
			if ((object)dependencyObject == AnnoListPanel)
			{
				return true;
			}
			dependencyObject = VisualTreeHelper.GetParent(dependencyObject);
		}
		return false;
	}

	private async Task CopyContextAsync(bool list = false)
	{
		ClearCopiedSnapshotOutline();
		list |= AnnoListPanel.SelectedItems.Count > 1 && AnnoListPanel.SelectedItems.OfType<AnnoRow>().Any((AnnoRow r) => r.Spec == _selSpec);
		if (((_selSpec != null) | list) || ClipboardListFocus())
		{
			await CopyAnnotationsAsync(list || ClipboardListFocus());
		}
		else
		{
			await CopySelectionAsync();
		}
	}

	private async Task<bool> CopyAnnotationsAsync(bool fromList = false)
	{
		var session = _book.Active;
		PdfDocument? sourceDocument = session?.Doc;
		bool Current() => !_shutdownRequested && session == _book.Active && sourceDocument == session?.Doc &&
			sourceDocument is { IsDisposed: false };
		try
		{
			if (sourceDocument == null || !Current())
			{
				return false;
			}
			List<AnnotSpec> selectedAnnotationSet = GetSelectedAnnotationSet(fromList);
			if (selectedAnnotationSet.Count == 0)
			{
				TxtStatus.Text = UiText.L("请先选中要复制的批注");
				return false;
			}
			int num = PageOfAnnot(selectedAnnotationSet[0]);
			List<AnnotSpec> list = AnnotsOnPage(num);
			HashSet<string> ids = selectedAnnotationSet.Select((AnnotSpec a) => a.Id).ToHashSet();
			bool flag;
			do
			{
				flag = false;
				foreach (AnnotSpec item in list)
				{
					if (item.ParentId != null && ids.Contains(item.ParentId))
					{
						flag |= ids.Add(item.Id);
					}
				}
				foreach (AnnotSpec item2 in ExpandGroupedAnnotations(list.Where((AnnotSpec a) => ids.Contains(a.Id)), num))
				{
					flag |= ids.Add(item2.Id);
				}
			}
			while (flag);
			int sourceVersion = sourceDocument.ContentVersion;
			AnnotSpec[] items = list.Where(a => ids.Contains(a.Id)).ToArray();
			Task? previous = _annotationCopyInFlight;
			Task copy = WriteAnnotationCopyAsync(sourceDocument, sourceVersion, num, items, previous);
			_annotationCopyInFlight = copy;
			try
			{
				await copy;
			}
			finally
			{
				if (_annotationCopyInFlight == copy)
				{
					_annotationCopyInFlight = null;
				}
			}
			_lastPastePayload = null;
			_pasteCount = 0;
			if (Current())
				TxtStatus.Text = UiText.LF($"已复制 {ids.Count} 个批注，可跨页或跨文件粘贴");
			return true;
		}
		catch (Exception ex)
		{
			if (Current())
				TxtStatus.Text = UiText.L("复制批注失败：") + ex.Message;
			return false;
		}
	}

	private async Task WriteAnnotationCopyAsync(PdfDocument document, int version, int page,
		IReadOnlyList<AnnotSpec> items, Task? previous)
	{
		if (previous != null)
		{
			try
			{
				await previous;
			}
			catch (Exception ex)
			{
				Logger.Warn("[ANNOTATION-CLIPBOARD] Previous copy failed: " + ex.Message);
			}
		}
		AnnotationPageFrame? frame = await ReadAnnotationClipboardFrameAsync(document, page, version);
		string json = AnnotationClipboard.Encode(items, frame);
		await NativeAnnotationClipboard.WriteAsync(WindowNative.GetWindowHandle(this), json);
	}

	private static async Task<AnnotationPageFrame?> ReadAnnotationClipboardFrameAsync(PdfDocument document, int page, int version)
	{
		using (await PdfiumGate.EnterAsync())
		{
			if (document.IsDisposed || document.ContentVersion != version || page < 0 || page >= document.PageCount)
			{
				return null;
			}
			try
			{
				return new AnnotationPageFrame(OcrPdfRenderer.Frame(document, page), document.GetCachedUserUnit(page));
			}
			catch (IOException)
			{
				var (width, height) = document.GetMediaBox(page);
				return double.IsFinite(width) && double.IsFinite(height) && width > 0 && height > 0
					? new AnnotationPageFrame(new OcrPageFrame(0, 0, width, height, 0, 0, width, height, document.GetPageRotation(page)))
					: null;
			}
		}
	}

	private static bool ClipboardHasAnnotations()
	{
		try
		{
			return NativeAnnotationClipboard.HasContent;
		}
		catch
		{
			return false;
		}
	}

	private PdfPoint ClipboardPastePoint(Windows.Foundation.Point scrollerPoint)
	{
		Windows.Foundation.Point contentPt = Scroller.TransformToVisual(ContentHost).TransformPoint(scrollerPoint);
		var (x, y) = ToPagePt(contentPt);
		return new PdfPoint(x, y);
	}

	private async Task PasteAnnotationsAsync(bool originalPosition = false, PdfPoint? at = null)
	{
		if (SignedDocumentEditingBlocked() || _pasteInFlight || _doc == null)
		{
			return;
		}
		if (_annotDragging || _geomDrag != GeomDrag.None || _polyPts.Count > 0)
		{
			TxtStatus.Text = UiText.L("请先结束当前绘制或编辑再粘贴");
			return;
		}
		TabSession session = _s;
		PdfDocument doc = _doc;
		int page = _page;
		int version = doc.ContentVersion;
		_pasteInFlight = true;
		try
		{
			if (_annotationCopyInFlight is { } copy)
			{
				await copy;
			}
			if (!Current())
			{
				return;
			}
			if (!ClipboardHasAnnotations())
			{
				if (!await PasteClipboardImageAsync(session, page, at) && Current())
				{
					TxtStatus.Text = UiText.L("剪贴板中没有可粘贴的批注或图片。");
				}
				return;
			}
			string text = await NativeAnnotationClipboard.ReadAsync(WindowNative.GetWindowHandle(this));
			AnnotationPageFrame? frame = await ReadAnnotationClipboardFrameAsync(doc, page, version);
			if (!Current() || frame == null || SignedDocumentEditingBlocked(doc))
			{
				return;
			}
			int offset = text == _lastPastePayload && _lastPasteSession?.TryGetTarget(out TabSession? lastSession) == true &&
				lastSession == session && _lastPastePage == page
				? _pasteCount : 0;
			if (!originalPosition && !at.HasValue)
			{
				offset++;
			}
			List<AnnotSpec> copies = AnnotationClipboard.PlaceCopies(text, frame, originalPosition, at,
				offset, DateTime.Now, out bool outsidePage);
			CommitPastedAnnotations(session, page, copies);
			_lastPastePayload = text;
			_lastPasteSession = new WeakReference<TabSession>(session);
			_lastPastePage = page;
			_pasteCount = offset;
			TxtStatus.Text = UiText.LF($"已粘贴 {copies.Count} 个批注 · 可一步撤销") +
				(outsidePage ? UiText.L(" · 部分批注超出目标页面，保持原尺寸") : "");
		}
		catch (Exception ex)
		{
			if (Current())
			{
				TxtStatus.Text = UiText.L("粘贴批注失败：") + ex.Message;
			}
		}
		finally
		{
			_pasteInFlight = false;
		}

		bool Current() => !_shutdownRequested && session == _book.Active && session.Doc == doc &&
			!doc.IsDisposed && doc.ContentVersion == version && page == _page;
	}

	private void CommitPastedAnnotations(TabSession session, int page, List<AnnotSpec> copies)
	{
		int index;
		string frozen;
		HashSet<string> ids;
		if (!SignedDocumentEditingBlocked(session.Doc))
		{
			string author = _viewerPreferences.EffectiveAnnotationAuthor;
			foreach (AnnotSpec copy in copies)
				if (copy.ParentId == null && copy.Type != "reply" && copy.PageMeasurementScale == null &&
					string.IsNullOrWhiteSpace(copy.Author))
					copy.Author = author;
			if (!session.AnnotsByPage.TryGetValue(page, out List<AnnotSpec> value))
			{
				value = (session.AnnotsByPage[page] = new List<AnnotSpec>());
			}
			index = value.Count;
			frozen = AnnotationClipboard.Encode(copies);
			ids = copies.Select((AnnotSpec a) => a.Id).ToHashSet();
			session.Undo.Push(new LambdaCommand(UiText.LF($"粘贴 {copies.Count} 个批注"), (IEntityResolver _) =>
			{
				Insert();
			}, (IEntityResolver _) =>
			{
				Remove();
			}));
			Insert();
			ClearCopiedSnapshotOutline();
		}
		void Insert()
		{
			if (!session.AnnotsByPage.TryGetValue(page, out List<AnnotSpec> value2))
			{
				value2 = (session.AnnotsByPage[page] = new List<AnnotSpec>());
			}
			value2.InsertRange(Math.Min(index, value2.Count), AnnotationClipboard.Decode(frozen).Items);
			if (session == _book.Active)
			{
				AfterAnnotChange();
				if (_page == page)
				{
					SelectAnnotationSet(value2.Where((AnnotSpec a) => ids.Contains(a.Id)));
				}
			}
		}
		void Remove()
		{
			if (session.AnnotsByPage.TryGetValue(page, out List<AnnotSpec> value2))
			{
				value2.RemoveAll((AnnotSpec a) => ids.Contains(a.Id));
			}
			if (session == _book.Active)
			{
				SelectAnnot(null);
				AfterAnnotChange();
			}
		}
	}

	private void MenuPaste_Click(object sender, RoutedEventArgs e)
	{
		RunWindowCommand(() => PasteAnnotationsAsync());
	}

	private void MenuPasteOriginal_Click(object sender, RoutedEventArgs e)
	{
		RunWindowCommand(() => PasteAnnotationsAsync(originalPosition: true));
	}

	private void AnnoCopy_Click(object sender, RoutedEventArgs e)
	{
		RunWindowCommand(() => CopyAnnotationsAsync(fromList: true));
	}

	private static bool IsImageAnnotation(AnnotSpec spec)
	{
		string type = spec.Type;
		if ((type == "stamp" || type == "snapshot"))
		{
			byte[] rasterBgra = spec.RasterBgra;
			if (rasterBgra == null || rasterBgra.Length <= 0)
			{
				rasterBgra = spec.VectorPdf;
				if (rasterBgra != null)
				{
					return rasterBgra.Length > 0;
				}
				return false;
			}
			return true;
		}
		return false;
	}

	private static void ApplyNewImageOutline(AnnotSpec spec)
	{
		spec.ImageOutline = true;
		spec.Color = AnnotSpec.DefaultStrokeColor;
		spec.Thickness = AnnotSpec.DefaultStrokePoints;
	}

	private void PropImageOutline_Changed(object sender, RoutedEventArgs e)
	{
		if (_propUpdating)
		{
			return;
		}
		AnnotSpec selSpec = _selSpec;
		if (selSpec != null && !selSpec.Locked && IsImageAnnotation(selSpec))
		{
			ApplyStyleEdit((StyleSnapshot s) => s with
			{
				ImageOutline = (PropImageOutline.IsChecked == true)
			}, UiText.L("图片轮廓"));
		}
	}

	private async Task<bool> PasteClipboardImageAsync(TabSession session, int page, PdfPoint? at, DataPackageView? clipboard = null)
	{
		PdfDocument document = session.Doc;
		if (document == null)
		{
			return false;
		}
		int version = document.ContentVersion;
		IRandomAccessStream? stream = null;
		try
		{
			if (clipboard == null && NativeAnnotationClipboard.HasPng)
				stream = await NativeAnnotationClipboard.OpenPngAsync(WindowNative.GetWindowHandle(this));
			if (stream == null)
			{
				DataPackageView content = clipboard ?? Clipboard.GetContent();
				if (content.Contains(StandardDataFormats.Bitmap))
				{
					stream = await (await content.GetBitmapAsync()).OpenReadAsync();
				}
				else
				{
					if (!content.Contains(StandardDataFormats.StorageItems))
						return false;
					StorageFile[] array = (await content.GetStorageItemsAsync()).OfType<StorageFile>().ToArray();
					if (array.Length != 1 || !new ReadOnlySpan<string>(new string[7] { ".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff", ".gif" }).Contains(array[0].FileType, StringComparer.OrdinalIgnoreCase))
						return false;
					stream = await array[0].OpenReadAsync();
				}
			}
			return await PasteImageStreamAsync(document, session, page, version, stream, at);
		}
		finally
		{
			stream?.Dispose();
		}
	}

	private async Task<bool> PasteImageStreamAsync(PdfDocument document, TabSession session, int page, int version,
		IRandomAccessStream stream, PdfPoint? at)
	{
		if (!Current())
			return true;
		BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
		if (decoder.PixelWidth == 0 || decoder.PixelHeight == 0)
		{
			throw new IOException(UiText.L("图片尺寸无效。"));
		}
		double num = Math.Min(1.0, Math.Sqrt(4194304.0 / ((double)decoder.PixelWidth * (double)decoder.PixelHeight)));
		uint w = (uint)Math.Max(1.0, Math.Floor((double)decoder.PixelWidth * num));
		uint h = (uint)Math.Max(1.0, Math.Floor((double)decoder.PixelHeight * num));
		PixelDataProvider pixelDataProvider = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, new BitmapTransform
		{
			ScaledWidth = w,
			ScaledHeight = h
		}, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
		if (decoder.OrientedPixelWidth != decoder.PixelWidth)
		{
			uint num2 = h;
			h = w;
			w = num2;
		}
		byte[] pixels = pixelDataProvider.DetachPixelData();
		AnnotSpec item5;
		using (await PdfiumGate.EnterAsync())
		{
			if (!Current() || SignedDocumentEditingBlocked(document))
			{
				return true;
			}
			var visible = document.GetVisibleBox(page);
			double item = visible.Width;
			double item2 = visible.Height;
			double num3 = -(document.GetPageRotation(page) * 90 + NormRot());
			bool flag = Math.Abs(num3 % 180.0) > 1.0;
			(double Width, double Height) tuple = ImagePhysicalDimensions(decoder);
			double unit = document.GetCachedUserUnit(page);
			double item3 = tuple.Width / unit;
			double item4 = tuple.Height / unit;
			byte[] vectorPdf = VectorSnapshot.FromImage(pixels, (int)w, (int)h, item3, item4);
			PdfPoint pdfPoint = at ?? ClipboardPastePoint(new Windows.Foundation.Point(Scroller.ViewportWidth / 2.0, Scroller.ViewportHeight / 2.0));
			double num4 = (flag ? item4 : item3);
			double num5 = (flag ? item3 : item4);
			double num6 = Math.Clamp(double.IsFinite(pdfPoint.X) ? (pdfPoint.X - num4 / 2.0) : ((item - num4) / 2.0), 0.0, Math.Max(0.0, item - num4));
			double num7 = Math.Clamp(double.IsFinite(pdfPoint.Y) ? (pdfPoint.Y - num5 / 2.0) : ((item2 - num5) / 2.0), 0.0, Math.Max(0.0, item2 - num5));
			item5 = new AnnotSpec
			{
				Type = "stamp",
				IsImageAnnotation = true,
				StampLabel = UiText.L("图片"),
				RasterBgra = pixels,
				RasterW = (int)w,
				RasterH = (int)h,
				VectorPdf = vectorPdf,
				VectorRotation = num3,
				FillOpacity = 1.0,
				OriginalWidthPt = item3,
				OriginalHeightPt = item4,
				Pts = new List<PdfPoint>(2)
				{
					new PdfPoint(num6, num7),
					new PdfPoint(num6 + num4, num7 + num5)
				},
				StampBox = new PdfRect(num6, num7, num4, num5)
			};
			ApplyNewImageOutline(item5);
		}
		if (!Current())
		{
			return true;
		}
		ExitContentEditing();
		SetAnnotTool(null);
		SetCursorMode(CursorMode.Select);
		CommitPastedAnnotations(session, page, new List<AnnotSpec>(1) { item5 });
		TxtStatus.Text = UiText.L("已粘贴图片批注。拖动手柄调整大小，按住 Shift 保持宽高比，也可在属性面板修改宽高。");
		return true;

		bool Current()
		{
			if (!_shutdownRequested && !document.IsDisposed && session == _s && document == _doc && page == _page)
			{
				return version == document.ContentVersion;
			}
			return false;
		}
	}

	private AnnotationVertexContext? _sizeTarget;
	private TextBox? _sizeField;

	private bool CanSizeBasicShape(AnnotSpec s) =>
		s.Type is "rect" or "ellipse" && !s.Locked && !HasMultipleAnnotationSelection &&
		string.IsNullOrEmpty(s.GroupId) && string.IsNullOrEmpty(s.ParentId) && !s.HasCallout &&
		s.Measurement == null && !RevisionCloudGeometry.IsCloud(s) && s.Pts.Count == 2 &&
		s.Pts[0].X != s.Pts[1].X && s.Pts[0].Y != s.Pts[1].Y && _doc is { HasSignatures: false };

	private void GeometrySize_GotFocus(object sender, RoutedEventArgs e)
	{
		_sizeField = (TextBox)sender;
		_sizeTarget = !_sizeField.IsReadOnly && _selSpec is { } spec && (IsImageAnnotation(spec) || CanSizeBasicShape(spec))
			? NewAnnotationVertexContext(spec, default) : null;
	}

	private void CommitGeometrySize(object sender, bool cancel)
	{
		var context = _sizeTarget;
		if (!ReferenceEquals(sender, _sizeField) || context == null || !AnnotationVertexContextCurrent(context) ||
			_propUpdating || _refreshingPropPanel || _geomDrag != GeomDrag.None) return;
		var spec = context.Target;
		if (cancel) { UpdateGeometry(spec); return; }
		if (IsImageAnnotation(spec)) { ApplyImageSize(sender); return; }
		if (!CanSizeBasicShape(spec)) return;

		bool width = ReferenceEquals(sender, PropGeoW);
		string input = ((TextBox)sender).Text;
		double mm = PageMillimetresPerUnit;
		var a = spec.Pts[0];
		var b = spec.Pts[1];
		double origin = width ? Math.Min(a.X, b.X) : Math.Min(a.Y, b.Y);
		double original = width ? Math.Abs(a.X - b.X) : Math.Abs(a.Y - b.Y);
		if ((!double.TryParse(input, NumberStyles.Float, CultureInfo.CurrentCulture, out var value) &&
			!double.TryParse(input, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) ||
			!double.IsFinite(value) || value <= 0 || value > 10000 || !(mm > 0) ||
			!double.IsFinite(origin + value / mm) || origin + value / mm <= origin)
		{
			UpdateGeometry(spec);
			TxtStatus.Text = UiText.L("请输入大于 0 且不超过 10000 mm 的宽度和高度。");
			return;
		}
		if (value == double.Parse((original * mm).ToString("F1", CultureInfo.CurrentCulture), CultureInfo.CurrentCulture) || Math.Abs(value / mm - original) < 1e-8)
		{
			UpdateGeometry(spec);
			return;
		}
		double end = origin + value / mm;
		var after = spec.Pts.Select(p => width
			? new PdfPoint(p.X == origin ? origin : end, p.Y)
			: new PdfPoint(p.X, p.Y == origin ? origin : end)).ToArray();
		CommitAnnotationVertexGeometry(context, after, UiText.LF($"{UiText.L("修改")}几何"),
			context.AttachmentBefore, context.CurvesBefore, context.ArcBefore, context.CloudOutlineBefore);
	}

	private void PropImageSize_KeyDown(object sender, KeyRoutedEventArgs e)
	{
		if (e.Key is VirtualKey.Enter or VirtualKey.Escape)
		{
			e.Handled = true;
			CommitGeometrySize(sender, e.Key == VirtualKey.Escape);
			if (ReferenceEquals(_sizeField, sender) && _selSpec == _sizeTarget?.Target)
				GeometrySize_GotFocus(sender, e);
		}
	}

	private void PropImageSize_LostFocus(object sender, RoutedEventArgs e)
	{
		CommitGeometrySize(sender, false);
		if (ReferenceEquals(_sizeField, sender)) { _sizeField = null; _sizeTarget = null; }
	}

	private static (double Width, double Height) ImageOriginalBounds(AnnotSpec image)
	{
		PdfRect pdfRect = AnnotationClipboard.Bounds([image]);
		bool flag = Math.Abs(image.VectorRotation % 180.0) > 1.0;
		if (!(image.OriginalWidthPt > 0.0) || !(image.OriginalHeightPt > 0.0))
		{
			return (Width: pdfRect.Width, Height: pdfRect.Height);
		}
		if (!flag)
		{
			return (Width: image.OriginalWidthPt, Height: image.OriginalHeightPt);
		}
		return (Width: image.OriginalHeightPt, Height: image.OriginalWidthPt);
	}

	private void PropImageAspect_Changed(object sender, RoutedEventArgs e)
	{
		if (_propUpdating)
		{
			return;
		}
		AnnotSpec image = _selSpec;
		if (image == null || !IsImageAnnotation(image) || image.Locked || HasMultipleAnnotationSelection || SignedDocumentEditingBlocked())
		{
			return;
		}
		bool before = image.KeepAspectRatio;
		bool after = PropImageKeepAspect.IsChecked == true;
		if (before != after)
		{
			_undo.Push(new LambdaCommand(UiText.L("锁定宽高比"), (IEntityResolver _) =>
			{
				Apply(after);
			}, (IEntityResolver _) =>
			{
				Apply(before);
			}));
			Apply(after);
		}
		void Apply(bool value)
		{
			image.KeepAspectRatio = value;
			RefreshPropPanel();
		}
	}

	private void PropImageScale_Changed(NumberBox sender, NumberBoxValueChangedEventArgs e)
	{
		if (!_propUpdating && !_refreshingPropPanel && _geomDrag == GeomDrag.None)
		{
			AnnotSpec selSpec = _selSpec;
			if (selSpec != null && !selSpec.Locked && IsImageAnnotation(selSpec) && !HasMultipleAnnotationSelection && !SignedDocumentEditingBlocked() && double.IsFinite(e.NewValue) && !(e.NewValue <= 0.0))
			{
				(double, double) tuple = ImageOriginalBounds(selSpec);
				ResizeImageTo(selSpec, tuple.Item1 * e.NewValue / 100.0, tuple.Item2 * e.NewValue / 100.0);
			}
		}
	}

	private void ApplyImageSize(object sender)
	{
		if (_propUpdating || _refreshingPropPanel || _geomDrag != GeomDrag.None)
		{
			return;
		}
		AnnotSpec selSpec = _selSpec;
		if (selSpec == null || selSpec.Locked || !IsImageAnnotation(selSpec) || HasMultipleAnnotationSelection || SignedDocumentEditingBlocked())
		{
			return;
		}
		PdfRect pdfRect = AnnotationClipboard.Bounds([selSpec]);
		bool flag = ReferenceEquals(sender, PropGeoW);
		TextBox textBox = (flag ? PropGeoW : PropGeoH);
		if ((!double.TryParse(textBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var result) && !double.TryParse(textBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out result)) || !double.IsFinite(result) || result <= 0.0 || result > 1000000.0)
		{
			TxtStatus.Text = UiText.L("图片宽高必须是大于零的有效数值。单位为毫米。");
			RefreshPropPanel();
			return;
		}
		double num = (flag ? pdfRect.Width : pdfRect.Height);
		if (!(Math.Abs(result - num * PageMillimetresPerUnit) < 0.051))
		{
			double num2 = result / PageMillimetresPerUnit;
			double num3 = (flag ? (num2 / pdfRect.Width) : 1.0);
			double num4 = (flag ? 1.0 : (num2 / pdfRect.Height));
			if (PropImageKeepAspect.IsChecked == true || DrawingShiftDown)
			{
				num3 = (num4 = (flag ? num3 : num4));
			}
			ResizeImageTo(selSpec, pdfRect.Width * num3, pdfRect.Height * num4);
		}
	}

	private void ResizeImageTo(AnnotSpec image, double width, double height)
	{
		PdfRect box = AnnotationClipboard.Bounds([image]);
		if (!(box.Width <= 0.0) && !(box.Height <= 0.0) && double.IsFinite(width) && double.IsFinite(height) && !(width <= 0.0) && !(height <= 0.0) && (!(Math.Abs(width - box.Width) < 0.0001) || !(Math.Abs(height - box.Height) < 0.0001)))
		{
			if (image.OriginalWidthPt <= 0.0 || image.OriginalHeightPt <= 0.0)
			{
				bool flag = Math.Abs(image.VectorRotation % 180.0) > 1.0;
				image.OriginalWidthPt = (flag ? box.Height : box.Width);
				image.OriginalHeightPt = (flag ? box.Width : box.Height);
			}
			double sx = width / box.Width;
			double sy = height / box.Height;
			List<PdfPoint> before = image.Pts.ToList();
			List<PdfPoint> after = before.Select((PdfPoint p) => new PdfPoint(box.X + (p.X - box.X) * sx, box.Y + (p.Y - box.Y) * sy)).ToList();
			List<PdfRect> quads = image.QuadRects?.ToList();
			List<PdfRect> nextQuads = quads?.Select((PdfRect r) => new PdfRect(box.X + (r.X - box.X) * sx, box.Y + (r.Y - box.Y) * sy, r.Width * sx, r.Height * sy)).ToList();
			string id = image.Id;
			_undo.Push(new LambdaCommand(UiText.L("修改图片尺寸"), (IEntityResolver _) =>
			{
				ApplyGeometry(id, after, nextQuads);
			}, (IEntityResolver _) =>
			{
				ApplyGeometry(id, before, quads);
			}));
			ApplyGeometry(id, after, nextQuads);
		}
	}
}
