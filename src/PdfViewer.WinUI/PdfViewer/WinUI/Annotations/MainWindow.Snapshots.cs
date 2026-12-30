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
	private (TabSession Session, PdfDocument Document, int Page, int Version)? _copiedSnapshotPage;
	private int _snapshotCommandVersion;

	private void CompleteSnapshotCopy(PdfRect bounds)
	{
		_lastPastePayload = null;
		_pasteCount = 0;
		SetAnnotTool(null);
		SetCursorMode(CursorMode.Select);
		RebuildAnnotLayer();
		if (_doc is { IsDisposed: false } document)
		{
			_copiedSnapshotPage = (_s, document, _page, document.ContentVersion);
			Canvas.SetLeft(CopiedSnapshotOutline, ViewportZoomMath.PtToDip(bounds.X));
			Canvas.SetTop(CopiedSnapshotOutline, ViewportZoomMath.PtToDip(bounds.Y));
			CopiedSnapshotOutline.Width = ViewportZoomMath.PtToDip(bounds.Width);
			CopiedSnapshotOutline.Height = ViewportZoomMath.PtToDip(bounds.Height);
			UpdateCopiedSnapshotOutline();
			CopiedSnapshotOutline.Visibility = Visibility.Visible;
		}
		TxtStatus.Text = UiText.L("矢量快照已复制；在 LYPDF 中按 Ctrl+V 粘贴矢量批注，在其他应用中粘贴图片。");
	}

	private void UpdateCopiedSnapshotOutline()
	{
		if (_copiedSnapshotPage is not { } origin)
			return;
		if (origin.Session != _s || origin.Document != _doc || origin.Document.IsDisposed ||
			origin.Page != _page || origin.Version != origin.Document.ContentVersion)
		{
			ClearCopiedSnapshotOutline();
			return;
		}
		CopiedSnapshotOutline.StrokeThickness = 1.5 / Math.Max(0.01, _zoom);
	}

	private bool ClearCopiedSnapshotOutline()
	{
		if (_snapshotCopyInFlight)
			_snapshotCommandVersion++;
		if (_copiedSnapshotPage == null)
			return false;
		_copiedSnapshotPage = null;
		CopiedSnapshotOutline.Visibility = Visibility.Collapsed;
		return true;
	}

	private void InitializeSnapshotOutlineCommands()
	{
		CopiedSnapshotLayer.RenderTransform = SelectionLayer.RenderTransform;
		CopiedSnapshotOutline.StrokeDashArray = new DoubleCollection { 3, 2 };

		foreach (MenuBarItem menu in MainMenu.Items)
			foreach (MenuFlyoutItem item in MenuCommands(menu.Items))
				if (item != MenuAnnotationPaste && item != MenuAnnotationPasteInPlace)
					item.Click += (_, _) => ClearCopiedSnapshotOutline();

		foreach (var frame in _toolbarFrames.Values)
			foreach (ButtonBase button in Buttons(frame.Content))
				button.Click += (_, _) => ClearCopiedSnapshotOutline();
		foreach (ButtonBase button in StatusAidButtons.Children.OfType<ButtonBase>())
			button.Click += (_, _) => ClearCopiedSnapshotOutline();

		foreach (KeyboardAccelerator shortcut in RootGrid.KeyboardAccelerators)
			if (shortcut.Key is not (VirtualKey.V or VirtualKey.Escape))
				shortcut.Invoked += (_, args) =>
				{
					if (args.Handled)
						ClearCopiedSnapshotOutline();
				};

		static IEnumerable<MenuFlyoutItem> MenuCommands(IEnumerable<MenuFlyoutItemBase> items)
		{
			foreach (var item in items)
				if (item is MenuFlyoutItem command)
					yield return command;
				else if (item is MenuFlyoutSubItem submenu)
					foreach (var nested in MenuCommands(submenu.Items))
						yield return nested;
		}

		static IEnumerable<ButtonBase> Buttons(object? element)
		{
			if (element is ButtonBase button)
				return [button];
			if (element is Panel panel)
				return panel.Children.SelectMany(Buttons);
			if (element is ContentControl content)
				return Buttons(content.Content);
			if (element is Border border)
				return Buttons(border.Child);
			return [];
		}
	}

	internal async Task<bool> CaptureForSnapshotAsync(AnnotSpec spec, Action<int>? capturedRotation = null)
	{
		TabSession session = _s;
		PdfDocument doc = session.Doc;
		int page = _page;
		if (_shutdownRequested || doc == null || doc.IsDisposed || spec.Pts.Count < 2)
		{
			return false;
		}
		int version = doc.ContentVersion;
		PdfRect box = AnnotationClipboard.Bounds(new AnnotSpec[1] { spec });
		try
		{
			await _gate.WaitAsync();
			try
			{
				if (_shutdownRequested || doc.IsDisposed || session.Doc != doc || session != _book.Active || _page != page || doc.ContentVersion != version)
				{
					return false;
				}
				int quarterTurns = (doc.GetPageRotation(page) + NormRot() / 90) % 4;
				PdfDocument editable = EditableSnapshot(doc, session);
				try
				{
					await Task.Run(() =>
					{
						spec.VectorPdf = VectorSnapshot.Capture(editable, page, box);
						using PdfDocument pdfDocument = new PdfDocument(spec.VectorPdf);
						RenderedBitmap renderedBitmap = pdfDocument.RenderRegion(0, RasterBudget.Resolve(box.Width, box.Height, 150.0).Scale * 72.0, 0.0, 0.0, box.Width, box.Height, transparentBackground: true);
						if (renderedBitmap.Pixels == null)
						{
							throw new IOException(UiText.L("矢量快照预览失败。"));
						}
						spec.RasterBgra = renderedBitmap.Pixels;
						spec.RasterW = renderedBitmap.Width;
						spec.RasterH = renderedBitmap.Height;
					});
					bool num = !_shutdownRequested && !doc.IsDisposed && session == _book.Active && doc == session.Doc && _page == page && doc.ContentVersion == version;
					if (num)
					{
						capturedRotation?.Invoke(quarterTurns);
					}
					return num;
				}
				finally
				{
					if (editable != null)
					{
						((IDisposable)editable).Dispose();
					}
				}
			}
			finally
			{
				_gate.Release();
			}
		}
		catch (Exception ex)
		{
			spec.VectorPdf = null;
			Logger.Warn("矢量快照失败：" + ex);
			if (!_shutdownRequested && session == _book.Active && doc == session.Doc && _page == page)
			{
				TxtStatus.Text = UiText.L("矢量快照失败：") + UiText.L(ex.Message);
			}
			return false;
		}
	}

	private void PrepareSnapshotPreviewScene()
	{
		HashSet<string> active = (from spec in AnnotsHere
			where spec.VectorPdf != null
			select spec.Id).ToHashSet(StringComparer.Ordinal);
		GeneralTransform generalTransform = Scroller.TransformToVisual(SelectionLayer);
		double k = 1.3333333333333333;
		Windows.Foundation.Point[] corners = new Windows.Foundation.Point[4]
		{
			new Windows.Foundation.Point(0f, 0f),
			new Windows.Foundation.Point(Scroller.ViewportWidth, 0.0),
			new Windows.Foundation.Point(0.0, Scroller.ViewportHeight),
			new Windows.Foundation.Point(Scroller.ViewportWidth, Scroller.ViewportHeight)
		}.Select(generalTransform.TransformPoint).ToArray();
		int num = Enumerable.Count(AnnotsHere, (AnnotSpec spec) => spec.VectorPdf != null && spec.Pts.Count >= 2 && spec.Pts.Max((PdfPoint point) => point.X) >= corners.Min((Windows.Foundation.Point point) => point.X) / k && spec.Pts.Min((PdfPoint point) => point.X) <= corners.Max((Windows.Foundation.Point point) => point.X) / k && spec.Pts.Max((PdfPoint point) => point.Y) >= corners.Min((Windows.Foundation.Point point) => point.Y) / k && spec.Pts.Min((PdfPoint point) => point.Y) <= corners.Max((Windows.Foundation.Point point) => point.Y) / k);
		if (_stampGhost?.VectorPdf != null)
		{
			active.Add(_stampGhost.Id);
		}
		_snapshotPreviewSceneCount = Math.Max(1, num + ((_stampGhost?.VectorPdf != null) ? 1 : 0));
		string[] array = _vectorSnapshotCache.Keys.Where((string id) => !active.Contains(id)).ToArray();
		foreach (string key in array)
		{
			_vectorSnapshotCache.Remove(key);
		}
	}

	private (int Width, int Height, double Scale) SnapshotPreviewBudget(AnnotSpec spec, double widthPt, double heightPt, bool coarse = false)
	{
		if (Math.Abs(spec.VectorRotation % 180.0) > 1.0)
		{
			double num = heightPt;
			heightPt = widthPt;
			widthPt = num;
		}
		(int, int, double) tuple = RasterBudget.Resolve(widthPt, heightPt, 96.0 * _zoom * (RootGrid.XamlRoot?.RasterizationScale ?? 1.0));
		long num2 = Math.Max(1L, 16252928L / (long)_snapshotPreviewSceneCount);
		if (coarse)
		{
			num2 = Math.Min(num2, 1048576L);
		}
		double num3 = Math.Min(1.0, Math.Sqrt((double)num2 / (double)Math.Max(1L, (long)tuple.Item1 * (long)tuple.Item2)));
		return (Width: Math.Max(1, (int)Math.Floor((double)tuple.Item1 * num3)), Height: Math.Max(1, (int)Math.Floor((double)tuple.Item2 * num3)), Scale: tuple.Item3 * num3);
	}

	private WriteableBitmap? SnapshotRasterPreview(AnnotSpec spec)
	{
		byte[] rasterBgra = spec.RasterBgra;
		if (rasterBgra == null || rasterBgra.Length <= 0 || spec.RasterW <= 0 || spec.RasterH <= 0)
		{
			return null;
		}
		var key = (rasterBgra, spec.RasterW, spec.RasterH);
		if (_snapshotRasterCache.TryGetValue(key, out var existing))
		{
			_snapshotRasterCache[key] = (existing.Image, ++_snapshotRasterUse);
			return existing.Image;
		}
		WriteableBitmap writeableBitmap = new WriteableBitmap(spec.RasterW, spec.RasterH);
		PixelWriter.CopyStraightAlpha(writeableBitmap, rasterBgra);
		// Repeated placements share immutable pixels. Bound retained previews by
		// bytes as well as count, without evicting the ninth small image on a page.
		const long budget = 64L * 1024 * 1024;
		if (rasterBgra.LongLength <= budget)
		{
			long used = _snapshotRasterCache.Keys.Sum(item => item.Source.LongLength);
			while (_snapshotRasterCache.Count >= 256 || used + rasterBgra.LongLength > budget)
			{
				var oldest = _snapshotRasterCache.MinBy(entry => entry.Value.Used).Key;
				used -= oldest.Source.LongLength;
				_snapshotRasterCache.Remove(oldest);
			}
			_snapshotRasterCache[key] = (writeableBitmap, ++_snapshotRasterUse);
		}
		return writeableBitmap;
	}

	private void CacheSnapshotPreview(AnnotSpec spec, byte[] bytes, int width, int height, WriteableBitmap image)
	{
		_vectorSnapshotCache.Remove(spec.Id);
		long num = (long)image.PixelWidth * (long)image.PixelHeight * 4;
		while (_vectorSnapshotCache.Count > 0 && _vectorSnapshotCache.Values.Sum(((byte[] Source, int W, int H, WriteableBitmap Bitmap) value) => (long)value.Bitmap.PixelWidth * (long)value.Bitmap.PixelHeight * 4) + num > 67108864)
		{
			_vectorSnapshotCache.Remove(_vectorSnapshotCache.Keys.First());
		}
		_vectorSnapshotCache[spec.Id] = (bytes, width, height, image);
	}

	private WriteableBitmap? VectorSnapshotPreview(AnnotSpec spec, double widthPt, double heightPt, bool coarse = false)
	{
		if (spec.VectorPdf == null)
		{
			return null;
		}
		(int, int, double) tuple = SnapshotPreviewBudget(spec, widthPt, heightPt, coarse);
		if (_vectorSnapshotCache.TryGetValue(spec.Id, out (byte[], int, int, WriteableBitmap) value) && value.Item1 == spec.VectorPdf && value.Item2 == tuple.Item1 && value.Item3 == tuple.Item2)
		{
			return value.Item4;
		}
		long num = 16252928L / (long)_snapshotPreviewSceneCount;
		if (spec.RasterW >= tuple.Item1 && spec.RasterH >= tuple.Item2 && (long)spec.RasterW * (long)spec.RasterH <= num)
		{
			WriteableBitmap writeableBitmap = SnapshotRasterPreview(spec);
			if ((object)writeableBitmap != null)
			{
				CacheSnapshotPreview(spec, spec.VectorPdf, tuple.Item1, tuple.Item2, writeableBitmap);
				return writeableBitmap;
			}
		}
		if (_vectorSnapshotPending.Add(spec.Id))
		{
			_ = ObserveReaderWorkAsync(RefreshVectorSnapshotPreviewAsync(spec, tuple.Item1, tuple.Item2, coarse), "VECTOR-SNAPSHOT-PREVIEW");
		}
		if (value.Item1 != spec.VectorPdf)
		{
			return null;
		}
		return value.Item4;
	}

	private async Task RefreshVectorSnapshotPreviewAsync(AnnotSpec spec, int width, int height, bool coarse = false)
	{
		TabSession session = _s;
		PdfDocument doc = session.Doc;
		int page = _page;
		byte[] bytes = spec.VectorPdf;
		int version = doc?.ContentVersion ?? 0;
		bool pendingReleased = false;
		try
		{
			await _gate.WaitAsync();
			RenderedBitmap renderedBitmap;
			try
			{
				if (_shutdownRequested || doc == null || doc.IsDisposed || doc.ContentVersion != version || session.Doc != doc || session != _book.Active || _page != page || spec.VectorPdf != bytes || spec.Pts.Count < 2)
				{
					return;
				}
				(int, int, double) tuple = SnapshotPreviewBudget(spec, Math.Abs(spec.Pts[1].X - spec.Pts[0].X), Math.Abs(spec.Pts[1].Y - spec.Pts[0].Y), coarse);
				if (tuple.Item1 != width || tuple.Item2 != height)
				{
					return;
				}
				_snapshotPreviewRenders++;
				renderedBitmap = await Task.Run(() =>
				{
					PdfDocument pdfDocument = CachedVectorDocument(bytes);
					var (num, num2) = pdfDocument.GetPageSize(0);
					return pdfDocument.RenderRegion(0, Math.Min((double)width / num, (double)height / num2) * 72.0, 0.0, 0.0, num, num2, transparentBackground: true);
				});
			}
			finally
			{
				_gate.Release();
			}
			if (renderedBitmap.Pixels == null || doc.ContentVersion != version || spec.VectorPdf != bytes || session != _book.Active || session.Doc != doc || _page != page || (!AnnotsHere.Any((AnnotSpec a) => a == spec) && !(_stampGhost?.Id == spec.Id)))
			{
				return;
			}
			(int, int, double) tuple2 = SnapshotPreviewBudget(spec, Math.Abs(spec.Pts[1].X - spec.Pts[0].X), Math.Abs(spec.Pts[1].Y - spec.Pts[0].Y), coarse);
			if (tuple2.Item1 == width && tuple2.Item2 == height)
			{
				WriteableBitmap writeableBitmap = new WriteableBitmap(renderedBitmap.Width, renderedBitmap.Height);
				PixelWriter.CopyStraightAlpha(writeableBitmap, renderedBitmap.Pixels);
				writeableBitmap.Invalidate();
				CacheSnapshotPreview(spec, bytes, width, height, writeableBitmap);
				_vectorSnapshotPending.Remove(spec.Id);
				pendingReleased = true;
				ScheduleVectorRefresh();
				if (_stampGhost?.Id == spec.Id)
				{
					RedrawStampGhost();
				}
			}
		}
		catch (Exception ex)
		{
			Logger.Warn("快照预览更新失败：" + ex.Message);
		}
		finally
		{
			if (!pendingReleased)
			{
				_vectorSnapshotPending.Remove(spec.Id);
				if (!_shutdownRequested && session == _s && _page == page && AnnotsHere.Any((AnnotSpec a) => a.Id == spec.Id))
				{
					ScheduleVectorRefresh();
				}
			}
		}
	}

	private void DrawSnapshotImage(AnnotSpec s, double k, double opacity)
	{
		if (s.Pts.Count < 2)
		{
			return;
		}
		double num = Math.Abs(s.Pts[1].X - s.Pts[0].X);
		double num2 = Math.Abs(s.Pts[1].Y - s.Pts[0].Y);
		// The scroller transform may still describe the previous zoom or page.
		// Raster pictures move with the annotation canvas. Unlike vector tiles,
		// they have no viewport refresh that could recreate a skipped visual.
		bool rasterPicture = s.IsImageAnnotation && s.VectorPdf == null && s.RasterBgra is { Length: > 0 };
		if (!rasterPicture && _stampGhost?.Id != s.Id)
		{
			GeneralTransform generalTransform = Scroller.TransformToVisual(SelectionLayer);
			double num3 = 1.3333333333333333;
			Windows.Foundation.Point[] source = new Windows.Foundation.Point[4]
			{
				new Windows.Foundation.Point(0f, 0f),
				new Windows.Foundation.Point(Scroller.ViewportWidth, 0.0),
				new Windows.Foundation.Point(0.0, Scroller.ViewportHeight),
				new Windows.Foundation.Point(Scroller.ViewportWidth, Scroller.ViewportHeight)
			}.Select(generalTransform.TransformPoint).ToArray();
			double num4 = Math.Min(s.Pts[0].X, s.Pts[1].X) * num3;
			double num5 = Math.Min(s.Pts[0].Y, s.Pts[1].Y) * num3;
			if (num4 + num * num3 < source.Min((Windows.Foundation.Point p) => p.X) || num4 > source.Max((Windows.Foundation.Point p) => p.X) || num5 + num2 * num3 < source.Min((Windows.Foundation.Point p) => p.Y) || num5 > source.Max((Windows.Foundation.Point p) => p.Y))
			{
				return;
			}
		}
		bool requested = false;
		if (!(_stampGhost?.Id != s.Id) || !DrawVectorSnapshotTiles(s, opacity, out requested))
		{
			WriteableBitmap writeableBitmap = (requested ? (SnapshotRasterPreview(s) ?? VectorSnapshotPreview(s, num, num2, coarse: true)) : (VectorSnapshotPreview(s, num, num2) ?? SnapshotRasterPreview(s)));
			if (writeableBitmap == null)
			{
				return;
			}
			double num6 = num;
			double num7 = num2;
			if (Math.Abs(s.VectorRotation % 180.0) > 1.0)
			{
				double num8 = num7;
				num7 = num6;
				num6 = num8;
			}
			Microsoft.UI.Xaml.Controls.Image image = new Microsoft.UI.Xaml.Controls.Image
			{
				Source = writeableBitmap,
				Width = num6 * k,
				Height = num7 * k,
				Stretch = Stretch.Fill,
				Opacity = opacity,
				RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
				RenderTransform = new RotateTransform
				{
					Angle = s.VectorRotation
				}
			};
			Canvas.SetLeft(image, ((s.Pts[0].X + s.Pts[1].X) / 2.0 - num6 / 2.0) * k);
			Canvas.SetTop(image, ((s.Pts[0].Y + s.Pts[1].Y) / 2.0 - num7 / 2.0) * k);
			AppendAnnotationElement(image);
		}
		if (s.ImageOutline && s.Thickness > 0.0 && PdfContentOps.A(s.Color) > 0)
		{
			Microsoft.UI.Xaml.Shapes.Rectangle rectangle = new Microsoft.UI.Xaml.Shapes.Rectangle
			{
				Name = "ImageOutline",
				Width = num * k,
				Height = num2 * k,
				Stroke = new SolidColorBrush(ToColor(s.Color)),
				StrokeThickness = s.Thickness * k,
				Opacity = opacity,
				IsHitTestVisible = false
			};
			Canvas.SetLeft(rectangle, Math.Min(s.Pts[0].X, s.Pts[1].X) * k);
			Canvas.SetTop(rectangle, Math.Min(s.Pts[0].Y, s.Pts[1].Y) * k);
			AppendAnnotationElement(rectangle);
		}
	}

	internal void RememberOpened(string path)
	{
		try
		{
			if ((Environment.GetCommandLineArgs().Contains("--document-output") || Environment.GetCommandLineArgs().Contains("--comparison-print") || Environment.GetCommandLineArgs().Contains("--comparison-workflow") || Environment.GetCommandLineArgs().Contains("--aci-colors")) && (_recentStore == null || !_comparisonRecentIsolated))
			{
				_recentStore = new RecentFilesStore(System.IO.Path.Combine(AppContext.BaseDirectory, "_qa", Environment.GetCommandLineArgs().Contains("--aci-colors") ? "aci-recent.json" : "comparison-recent.json"));
				_comparisonRecentIsolated = true;
			}
			RecentStore.Remember(path);
		}
		catch
		{
		}
		RefreshRecentFileMenu();
		HideStartPage();
	}

	private int _recentHomeRefresh;

	internal void ShowStartPage()
	{
		StartPage.Visibility = Visibility.Visible;
		_recentStore?.Refresh();
		HomeClearRecent.IsEnabled = RecentStore.Count != 0;
		RefreshRecentFileMenu();
		int refresh = ++_recentHomeRefresh;
		_ = ObserveReaderWorkAsync(RefreshRecentHomeAsync(RecentStore.Items.ToArray(), refresh), "RECENT-HOME");
	}

	private async Task RefreshRecentHomeAsync(RecentFileEntry[] entries, int refresh)
	{
		// FileInfo can wait for a mapped or network drive. Only apply results to the current home view.
		var files = await Task.Run(() =>
		{
			var existing = new List<(RecentFileEntry Entry, long Size)>(entries.Length);
			foreach (RecentFileEntry entry in entries)
			{
				if (refresh != Volatile.Read(ref _recentHomeRefresh))
					break;
				try
				{
					var info = new FileInfo(entry.Path);
					if (info.Exists)
						existing.Add((entry, info.Length));
				}
				catch (Exception error) when (error is IOException or UnauthorizedAccessException or
					ArgumentException or NotSupportedException or SecurityException)
				{
					// Keep the history entry so it can return when the path becomes accessible.
				}
			}
			return existing;
		});
		if (refresh != _recentHomeRefresh || _shutdownRequested || StartPage.Visibility != Visibility.Visible)
			return;

		_homeRecents = files.Select(file => UiRecentItem(file.Entry, file.Size)).ToArray();
		ApplyRecentFilter();
	}

	internal void HideStartPage()
	{
		_recentHomeRefresh++;
		StartPage.Visibility = Visibility.Collapsed;
		if (HomeSearch.Text.Length > 0)
			HomeSearch.Text = string.Empty;
	}

	private void RecentList_ItemClick(object sender, ItemClickEventArgs e)
	{
		if (e.ClickedItem is RecentItemVm recentItemVm && !string.IsNullOrWhiteSpace(recentItemVm.Path))
		{
			RunWindowCommand(() => OpenRecentFileAsync(recentItemVm.Path));
		}
	}

	private void InitializeStatusControls()
	{
		StatusBarArea.SizeChanged += (object _, SizeChangedEventArgs _) =>
		{
			UpdateStatusAidLayout();
		};
		AutomationProperties.SetName(TglOrtho, UiText.L("正交限制"));
		AutomationProperties.SetName(TglGridView, UiText.L("显示图形格栅"));
		AutomationProperties.SetName(TglGridSnap, UiText.L("捕捉格栅"));
		AutomationProperties.SetName(BtnGridSettings, UiText.L("图形格栅设置"));
		ToolTipService.SetToolTip(BtnGridSettings, UiText.L("图形格栅设置"));
		UpdateStatusAidLayout();
	}

	private void UpdateStatusAidLayout()
	{
		double actualWidth = StatusBarArea.ActualWidth;
		bool hasDocument = _doc != null;
		bool compact = actualWidth < 1050;
		StPos.Visibility = ((!(actualWidth >= 1350.0)) ? Visibility.Collapsed : Visibility.Visible);
		StSize.Visibility = hasDocument && !compact ? Visibility.Visible : Visibility.Collapsed;
		StPaperType.Visibility = hasDocument && actualWidth >= 760 ? Visibility.Visible : Visibility.Collapsed;
		StVectorDpi.Visibility = hasDocument && actualWidth >= 900 ? Visibility.Visible : Visibility.Collapsed;
		QuickFindOpen.Visibility = hasDocument && !compact ? Visibility.Visible : Visibility.Collapsed;
		PageNavigationButtons.Spacing = actualWidth < 780 ? 2 : 6;
		StRotation.Visibility = hasDocument && actualWidth >= 1670 ? Visibility.Visible : Visibility.Collapsed;
		if (StatusRightColumn.Width.IsAuto != compact)
			StatusRightColumn.Width = compact ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
		StatusRightInfoGrid.ColumnSpacing = compact ? 3 : 6;
		bool flag = actualWidth < 780.0;
		StatusAidButtons.Spacing = ((!flag) ? 2 : 0);
		foreach (ButtonBase item in StatusAidButtons.Children.OfType<ButtonBase>())
		{
			item.Width = ((item is ToggleButton) ? (flag ? 24 : ((actualWidth < 900.0) ? 28 : 30)) : (flag ? 20 : ((actualWidth < 900.0) ? 22 : 24)));
		}
		foreach (Border item2 in StatusAidButtons.Children.OfType<Border>())
		{
			item2.Margin = new Thickness(flag ? 1 : 2, 0.0, flag ? 1 : 2, 0.0);
		}
		TxtPage.MaxWidth = ((actualWidth < 780.0) ? 75 : ((actualWidth < 1050.0) ? 100 : 180));
		TxtPage.TextTrimming = TextTrimming.CharacterEllipsis;
		ToolTipService.SetToolTip(TxtPage, TxtPage.Text);
	}

	private void SyncStatusScaleButton()
	{
		bool hasDocument = _doc != null && !_shutdownRequested;
		bool perPage = _viewerPreferences.MeasurementScalePerPage;
		var scale = hasDocument ? CurrentMeasurementScale : null;
		BtnMeasureScale.IsEnabled = hasDocument;
		BtnMeasureScale.IsChecked = scale != null;
		MenuMeasureScale.IsEnabled = hasDocument && perPage;
		string label = UiText.L(perPage ? "设置当前页比例" : "测量设置");
		AutomationProperties.SetName(BtnMeasureScale, label);
		StatusEditMeasurementScale.Text = label;
		StatusClearPageScale.IsEnabled = hasDocument && perPage && scale != null;
		StatusClearPageScale.Visibility = perPage ? Visibility.Visible : Visibility.Collapsed;
		ToolTipService.SetToolTip(BtnMeasureScale, scale == null ? label : perPage
			? UiText.LF($"当前页比例 {scale.Source}。点击修改。")
			: UiText.LF($"全局测量比例 {scale.Source}。点击打开测量设置。"));
		ApplyStatusToggleIconAsync(BtnMeasureScale, "MeasureScale");
	}

	private async void StatusScale_Click(object sender, RoutedEventArgs e)
	{
		SyncStatusScaleButton();
		await OpenMeasurementScaleSettingAsync();
		SyncMeasurementToolbar();
	}

	private void ClearPageScale_Click(object sender, RoutedEventArgs e)
	{
		if (_doc != null && _viewerPreferences.MeasurementScalePerPage)
			ClearCurrentPageMeasurementScale();
	}

	private void ClearCurrentPageMeasurementScale()
	{
		if (SignedDocumentEditingBlocked())
		{
			SyncStatusScaleButton();
			return;
		}
		TabSession session = _s;
		List<AnnotSpec> list = AnnotsHere;
		List<AnnotSpec> previous = list.Where((AnnotSpec a) => a.PageMeasurementScale != null).ToList();
		if (previous.Count == 0)
		{
			SyncStatusScaleButton();
			return;
		}
		Apply(clear: true);
		session.Undo.Push(new LambdaCommand(UiText.L("停用当前页比例"), (IEntityResolver _) =>
		{
			Apply(clear: true);
		}, (IEntityResolver _) =>
		{
			Apply(clear: false);
		}));
		TxtStatus.Text = UiText.L("已停用当前页比例；已有测量保持不变，可撤销。");
		void Apply(bool clear)
		{
			list.RemoveAll((AnnotSpec a) => a.PageMeasurementScale != null);
			if (!clear)
			{
				list.AddRange(previous);
			}
			if (session == _s)
			{
				RebuildAnnotLayer();
				SyncMeasurementToolbar();
			}
		}
	}

	internal static List<PdfPoint> ShapeOutline(AnnotSpec spec)
	{
		double x = spec.Pts.Min((PdfPoint p) => p.X);
		double y = spec.Pts.Min((PdfPoint p) => p.Y);
		double w = spec.Pts.Max((PdfPoint p) => p.X) - x;
		double h = spec.Pts.Max((PdfPoint p) => p.Y) - y;
		if (spec.Type != "ellipse")
		{
			return new List<PdfPoint>
			{
				new PdfPoint(x, y),
				new PdfPoint(x + w, y),
				new PdfPoint(x + w, y + h),
				new PdfPoint(x, y + h)
			};
		}
		return (from i in Enumerable.Range(0, 96)
			select new PdfPoint(x + w / 2.0 + w / 2.0 * Math.Cos((double)i * Math.PI / 48.0), y + h / 2.0 + h / 2.0 * Math.Sin((double)i * Math.PI / 48.0))).ToList();
	}

	private void DrawStroke(AnnotSpec spec, IReadOnlyList<PdfPoint> points, bool closed, double opacity)
	{
		if (closed && RevisionCloudGeometry.Create(spec) is { } cloud)
		{
			DrawCloudStroke(spec, cloud, opacity);
			return;
		}
		AppendAnnotationElement(CreateStrokeShape(spec, points, closed, opacity));
	}

	private Shape CreateStrokeShape(AnnotSpec spec, IReadOnlyList<PdfPoint> points, bool closed, double opacity)
	{
		if (spec.CurveSegments is { Count: > 0 } && spec.LineStyle != LineStyles.Wavy)
			return CurveStroke(AnnotationCurveGeometry.Curves(spec), spec, opacity, closed);
		Polyline polyline = new Polyline
		{
			Stroke = new SolidColorBrush(ToColor(spec.Color)),
			StrokeThickness = Math.Max(0.5, spec.Thickness * 1.3333333333333333),
			StrokeLineJoin = PenLineJoin.Round,
			Opacity = opacity
		};
		List<PdfPoint> list = ((spec.LineStyle == LineStyles.Wavy) ? AnnotationStrokeGeometry.WaveWithEndings(spec, points, closed) : points.ToList());
		if (closed && list.Count > 0)
		{
			PdfPoint pdfPoint = list[0];
			if (!pdfPoint.Equals(list[list.Count - 1]))
			{
				list.Add(list[0]);
			}
		}
		foreach (PdfPoint item in list)
		{
			polyline.Points.Add(new Windows.Foundation.Point(item.X * 1.3333333333333333, item.Y * 1.3333333333333333));
		}
		if (spec.Type == "line" && spec.ImportedPolylineStroke?.ActiveDashes(spec.LineStyle) is { Length: > 0 } dashes)
			ApplyDash(polyline, dashes);
		else if (spec.LineStyle != LineStyles.Wavy)
			ApplyDash(polyline, spec.LineStyle);
		return polyline;
	}

	private void DrawArrow(AnnotSpec spec, double opacity, Canvas? target = null)
	{
		var points = AnnotationCurveGeometry.Sample(spec);
		DrawLineEnding(points, spec.Arrow, spec, opacity, target ?? AnnotLayer);
		DrawLineEnding(points.Reverse().ToList(), spec.ArrowTail, spec, opacity, target ?? AnnotLayer, start: true);
	}

	private void DrawLineEnding(IReadOnlyList<PdfPoint> line, ArrowStyles style, AnnotSpec spec, double opacity,
		Canvas target, bool start = false)
	{
		var shared = spec.ImportedPolylineStroke;
		var ending = shared?.ActiveEnding(style, start);
		List<PdfPoint> list = ending?.Shape(line, spec.Thickness) ??
			AnnotationStrokeGeometry.Arrow(line, style, spec.Thickness);
		if (list.Count == 0)
		{
			return;
		}
		var stroke = new SolidColorBrush(ToColor(spec.Color));
		double width = Math.Max(0.5, ViewportZoomMath.PtToDip(spec.Thickness));
		if (ending?.Open == true)
		{
			var arrow = new Polyline { Stroke = stroke, StrokeThickness = width, Opacity = opacity };
			foreach (PdfPoint point in list)
				arrow.Points.Add(new(ViewportZoomMath.PtToDip(point.X), ViewportZoomMath.PtToDip(point.Y)));
			AppendAnnotationElement(target, arrow);
			return;
		}
		uint fill = ending == null ? spec.Color : shared!.ResolveFill(ending, spec.Color);
		bool flag = ((style == ArrowStyles.Hollow || style == ArrowStyles.HollowCircle));
		Polygon polygon = new Polygon
		{
			Fill = flag ? null : new SolidColorBrush(ToColor(fill)),
			Stroke = flag ? stroke : null,
			StrokeThickness = width,
			Opacity = opacity
		};
		foreach (PdfPoint item in list)
		{
			polygon.Points.Add(new Windows.Foundation.Point(item.X * 1.3333333333333333, item.Y * 1.3333333333333333));
		}
		AppendAnnotationElement(target, polygon);
	}
}
