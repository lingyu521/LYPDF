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
	private TabSession? _continuousAnnotationSession;
	private Microsoft.UI.Dispatching.DispatcherQueueTimer? _continuousWheelTimer;
	private double? _continuousWheelTarget;
	private int _continuousWheelCorrections;
	private volatile bool _continuousWheelInProgress;
	private bool _thumbnailRenderDeferredForWheel;
	private readonly Dictionary<int, string> _continuousPreviewKeys = new();

	private bool ContinuousNavigationBlocked()
	{
		if (BlockDraftNavigation()) return true;
		if (!_continuousReading || !ContinuousInteractionInProgress)
		{
			return false;
		}
		TxtStatus.Text = UiText.L("请先完成或取消当前绘制、编辑或文字选择。");
		return true;
	}

	// The new tab owns the page layout immediately, but WinUI commits the old
	// scroll offset asynchronously. Use the new tab's intended page-local point.
	private Windows.Foundation.Point? PendingContinuousZoomPoint(Windows.Foundation.Point pointer)
	{
		if (!_continuousReading || _viewSession == null || _viewSession != _book.Active ||
			_page < 0 || _page >= _continuousRects.Count ||
			(_pendingTabRestore != _viewSession && !ContinuousPositionPending))
			return null;
		Rect page = _continuousRects[_page];
		Rect viewport = ReadingViewportRectangle();
		bool saved = _pendingTabRestore == _viewSession && _viewSession.HasViewState;
		double x = saved ? _viewSession.ViewCenterX * _zoom : page.Width / 2;
		double y = saved ? _viewSession.ViewCenterY * _zoom :
			page.Height < viewport.Height ? page.Height / 2 : viewport.Height / 2 - 16;
		return new Windows.Foundation.Point(x + pointer.X - viewport.X - viewport.Width / 2,
			y + pointer.Y - viewport.Y - viewport.Height / 2);
	}

	private void CaptureContinuousZoomAnchor(Windows.Foundation.Point viewportPoint, Windows.Foundation.Point? restoring = null)
	{
		_continuousAnchorPage = -1;
		if (!_continuousReading || _continuousRects.Count == 0)
		{
			return;
		}
		Windows.Foundation.Point point = restoring is { } local
			? new Windows.Foundation.Point(_continuousRects[_page].X + local.X, _continuousRects[_page].Y + local.Y)
			: Scroller.TransformToVisual(WorkspaceHost).TransformPoint(viewportPoint);
		int num = _continuousRects.FindIndex((Rect r) => r.Contains(point));
		if (num >= 0)
		{
			Rect rect = _continuousRects[num];
			if (!(rect.Width <= 0.0) && !(rect.Height <= 0.0))
			{
				_continuousAnchorPage = num;
				_continuousAnchorX = (point.X - rect.X) / rect.Width;
				_continuousAnchorY = (point.Y - rect.Y) / rect.Height;
			}
		}
	}

	private void ResetContinuousDocument()
	{
		_cancelContinuousPosition?.Invoke();
		ResetContinuousWheelTarget();
		ObserveContinuousAnnotationChanges(null);
		_continuousTimer?.Stop();
		_continuousGeneration++;
		_continuousPresentedKey = "";
		_continuousPreviewKeys.Clear();
		_continuousRequestedKey = "";
		_continuousVisibleDoc = null;
		_continuousExplicitPage = null;
		_continuousHost?.Children.Clear();
		_continuousRects.Clear();
		Task continuousReleaseTask = _continuousReleaseTask;
		if (continuousReleaseTask == null || continuousReleaseTask.IsCompleted)
		{
			_continuousReleaseTask = ReleaseContinuousSnapshotAsync();
		}
	}

	private async Task ReleaseContinuousSnapshotAsync()
	{
		await _gate.WaitAsync();
		try
		{
			_continuousSnapshot?.Dispose();
			_continuousSnapshot = null;
			_continuousSnapshotSource = null;
		}
		finally
		{
			_gate.Release();
		}
	}

	private void MenuContinuousReading_Click(object sender, RoutedEventArgs e)
	{
		if (EditingReview is { } review)
		{
			review.Close();
			if (review.Mounted) return;
		}
		SetContinuousReading(value: true);
	}

	private void SyncContinuousModeButtons()
	{
		MenuContinuousReading.IsChecked = _continuousReading;
		if (BtnContinuousReading != null)
		{
			BtnContinuousReading.IsChecked = _continuousReading;
		}
		MenuSinglePage.IsChecked = !_continuousReading && !_facingPages;
		MenuFacingPages.IsChecked = !_continuousReading && _facingPages;
		if (BtnSinglePage != null)
		{
			BtnSinglePage.IsChecked = !_continuousReading && !_facingPages;
			BtnFacingPages.IsChecked = !_continuousReading && _facingPages;
		}
	}

	private void SetContinuousReading(bool value, bool refresh = true)
	{
		_cancelContinuousPosition?.Invoke();
		ResetContinuousWheelTarget();
		CancelTabViewRestore();
		FinishInlineText();
		_continuousReading = value;
		_continuousGeneration++;
		_continuousPresentedKey = "";
		_continuousRequestedKey = "";
		_continuousTimer?.Stop();
		if (value)
		{
			_facingPages = false;
			_spreadGeneration++;
			SpreadPageHost.Visibility = Visibility.Collapsed;
			if (_overlayOn)
			{
				ExitOverlay();
			}
			_autoFit = false;
			if (_continuousHost == null)
			{
				_continuousHost = new Canvas
				{
					HorizontalAlignment = HorizontalAlignment.Left,
					VerticalAlignment = VerticalAlignment.Top
				};
				WorkspaceHost.Children.Insert(0, _continuousHost);
			}
			_continuousHost.Visibility = Visibility.Visible;
		}
		else if (_continuousHost != null)
		{
			_continuousHost.Visibility = Visibility.Collapsed;
			ResetContinuousDocument();
		}
		SyncContinuousModeButtons();
		if (value)
		{
			TxtStatus.Text = UiText.L("连续阅读：滚轮缩放，Ctrl＋滚轮上下滚动。");
		}
		if (refresh && _doc != null)
		{
			RequestRender("SetContinuousReading");
			RootGrid.UpdateLayout();
			if (value)
			{
				PositionContinuousWorkspace();
			}
		}
	}

	private void UpdateContinuousWorkspace(PdfDocument doc)
	{
		if (_continuousHost == null)
		{
			return;
		}
		ObserveContinuousAnnotationChanges(_s);
		if (_continuousVisibleDoc != doc)
		{
			_continuousHost.Children.Clear();
			_continuousPresentedKey = "";
			_continuousPreviewKeys.Clear();
			_continuousRequestedKey = "";
			_continuousVisibleDoc = doc;
			_continuousExplicitPage = null;
			_continuousGeneration++;
		}
		double num = 0.0;
		double num2 = 0.0;
		double num3 = Math.Max(12.0, 16.0 * _zoom);
		_continuousRects.Clear();
		for (int i = 0; i < doc.PageCount; i++)
		{
			(double, double) pageSize = doc.GetPageSize(i);
			(double, double) tuple = ContentSize(pageSize.Item1, pageSize.Item2, _zoom);
			_continuousRects.Add(new Rect(0.0, num2, tuple.Item1, tuple.Item2));
			num = Math.Max(num, tuple.Item1);
			num2 += tuple.Item2 + ((i + 1 < doc.PageCount) ? num3 : 0.0);
		}
		double num4 = WorkspacePanPadding(num, Scroller.ViewportWidth);
		double num5 = Math.Max(16.0, Scroller.ViewportHeight * 0.5);
		for (int j = 0; j < _continuousRects.Count; j++)
		{
			Rect rect = _continuousRects[j];
			_continuousRects[j] = new Rect(num4 + (num - rect.Width) / 2.0, num5 + rect.Y, rect.Width, rect.Height);
		}
		Rect rect2 = _continuousRects[Math.Clamp(_page, 0, _continuousRects.Count - 1)];
		ContentHost.Margin = new Thickness(rect2.X, rect2.Y, 0.0, 0.0);
		SpreadPageHost.Visibility = Visibility.Collapsed;
		WorkspaceHost.Width = num + 2.0 * num4;
		WorkspaceHost.Height = num2 + 2.0 * num5;
		_continuousHost.Width = WorkspaceHost.Width;
		_continuousHost.Height = WorkspaceHost.Height;
		foreach (Microsoft.UI.Xaml.Controls.Image item in _continuousHost.Children.OfType<Microsoft.UI.Xaml.Controls.Image>())
		{
			if (item.Tag is int num6 && num6 >= 0 && num6 < _continuousRects.Count)
			{
				Rect rect3 = _continuousRects[num6];
				item.Width = rect3.Width;
				item.Height = rect3.Height;
				Canvas.SetLeft(item, rect3.X);
				Canvas.SetTop(item, rect3.Y);
			}
		}
	}

	private void ScrollContinuousToPage(int page, bool centerHorizontally = false)
	{
		if (_continuousReading && page >= 0 && page < _continuousRects.Count)
		{
			ResetContinuousWheelTarget();
			Rect rect = _continuousRects[page];
			Rect viewport = ReadingViewportRectangle();
			// Page rectangles and ScrollViewer offsets are both in workspace coordinates.
			// TransformToVisual can still reflect the previous offset during ScrollViewer layout.
			double horizontal = Math.Clamp(rect.X + (rect.Width - viewport.Width) / 2.0, 0.0, Scroller.ScrollableWidth);
			double top = rect.Height < viewport.Height ? rect.Y + (rect.Height - viewport.Height) / 2.0 : rect.Y - 16.0;
			double vertical = Math.Clamp(top, 0.0, Scroller.ScrollableHeight);
			_continuousExplicitPage = centerHorizontally ? page : null;
			_continuousExplicitH = horizontal;
			_continuousExplicitV = vertical;
			bool wasMoving = _continuousMoving;
			_continuousMoving = true;
			try
			{
				Scroller.ChangeView(centerHorizontally ? horizontal : null, vertical, null, disableAnimation: true);
			}
			finally
			{
				_continuousMoving = wasMoving;
			}
			QueueContinuousRender();
		}
	}

	private void ScrollContinuousWheel(int delta)
	{
		// A page transition can delay ScrollViewer's reported offset while another wheel
		// event is already waiting. Advance from the requested offset throughout the burst.
		double target = Math.Clamp((_continuousWheelTarget ?? Scroller.VerticalOffset) - delta, 0.0, Scroller.ScrollableHeight);
		_continuousWheelInProgress = true;
		_continuousWheelTarget = target;
		_continuousWheelCorrections = 0;
		if (_continuousWheelTimer == null)
		{
			_continuousWheelTimer = DispatcherQueue.CreateTimer();
			_continuousWheelTimer.Interval = TimeSpan.FromMilliseconds(200);
			_continuousWheelTimer.IsRepeating = false;
			_continuousWheelTimer.Tick += (_, _) =>
			{
				if (_continuousWheelTarget is not double finalTarget || _shutdownRequested || !_continuousReading ||
					_doc == null || Math.Abs(Scroller.VerticalOffset - finalTarget) <= 0.5 || _continuousWheelCorrections == 2)
				{
					ResetContinuousWheelTarget();
					return;
				}
				_continuousWheelCorrections++;
				Scroller.ChangeView(null, finalTarget, null, disableAnimation: true);
				if (_continuousWheelTarget.HasValue)
					_continuousWheelTimer.Start();
			};
		}
		_continuousWheelTimer.Stop();
		_continuousWheelTimer.Start();
		Scroller.ChangeView(null, target, null, disableAnimation: true);
	}

	private void ResetContinuousWheelTarget()
	{
		_continuousWheelTimer?.Stop();
		_continuousWheelTarget = null;
		_continuousWheelInProgress = false;
		if (_thumbnailRenderDeferredForWheel)
		{
			_thumbnailRenderDeferredForWheel = false;
			QueueVisibleThumbRender();
		}
	}

	private void ContinuousViewChanged()
	{
		if (Scroller.ViewportWidth <= 0.0 || Scroller.ViewportHeight <= 0.0)
		{
			return;
		}
		ObserveReadingViewportResize();
		if (ReadingViewportResizePending || !_continuousReading || _continuousMoving || ContinuousPositionPending || BookmarkPositionPending || _restoringTabGeometry || _pendingTabRestore != null || _doc == null || _continuousRects.Count == 0)
		{
			return;
		}
		if (ContinuousInteractionInProgress)
		{
			QueueContinuousRender();
			return;
		}
		if (_continuousExplicitPage == _page)
		{
			if (Math.Abs(Scroller.HorizontalOffset - _continuousExplicitH) < 2.0 && Math.Abs(Scroller.VerticalOffset - _continuousExplicitV) < 2.0)
			{
				QueueContinuousRender();
				return;
			}
			_continuousExplicitPage = null;
		}
		double y = Scroller.TransformToVisual(WorkspaceHost).TransformPoint(new Windows.Foundation.Point(0.0, Scroller.ViewportHeight / 2.0)).Y;
		int num = 0;
		double num2 = double.MaxValue;
		for (int i = 0; i < _continuousRects.Count; i++)
		{
			Rect rect = _continuousRects[i];
			double num3;
			if (y < rect.Y)
			{
				num3 = rect.Y - y;
			}
			else
			{
				num3 = ((y > rect.Bottom) ? (y - rect.Bottom) : 0.0);
			}
			if (num3 < num2)
			{
				num2 = num3;
				num = i;
			}
		}
		if (num != _page)
		{
			double horizontalOffset = Scroller.HorizontalOffset;
			double verticalOffset = Scroller.VerticalOffset;
			_continuousMoving = true;
			try
			{
				_ctxMenu?.Hide();
				FinishInlineText();
				SetQuickFindScrolledPage(num);
				StepPage(limitAnnotationsToViewport: true);
				SyncPanelsToPage();
				if (_continuousWheelTarget == null && (Math.Abs(Scroller.HorizontalOffset - horizontalOffset) > 0.5 ||
					Math.Abs(Scroller.VerticalOffset - verticalOffset) > 0.5))
				{
					Scroller.ChangeView(horizontalOffset, verticalOffset, null, disableAnimation: true);
				}
			}
			finally
			{
				_continuousMoving = false;
			}
		}
		QueueContinuousRender();
	}

	private bool ActivateContinuousPage(PointerRoutedEventArgs e)
	{
		if (!_continuousReading || _doc == null)
		{
			return false;
		}
		Windows.Foundation.Point position = e.GetCurrentPoint(WorkspaceHost).Position;
		if (ContinuousInteractionInProgress)
		{
			if (_page < 0 || _page >= _continuousRects.Count || !_continuousRects[_page].Contains(position))
			{
				e.Handled = true;
				return true;
			}
			return false;
		}
		if (!ActivateContinuousPageAt(position))
		{
			return false;
		}
		e.Handled = true;
		return true;
	}

	private bool ActivateContinuousPageAt(Windows.Foundation.Point p)
	{
		int num = _continuousRects.FindIndex((Rect r) => r.Contains(p));
		if (num < 0 || num == _page)
		{
			return false;
		}
		double horizontalOffset = Scroller.HorizontalOffset;
		double verticalOffset = Scroller.VerticalOffset;
		_continuousExplicitPage = num;
		_continuousExplicitH = horizontalOffset;
		_continuousExplicitV = verticalOffset;
		_continuousMoving = true;
		try
		{
			_ctxMenu?.Hide();
			FinishInlineText();
			_page = num;
			StepPage();
			SyncPanelsToPage();
			RootGrid.UpdateLayout();
			Scroller.ChangeView(horizontalOffset, verticalOffset, null, disableAnimation: true);
		}
		finally
		{
			_continuousMoving = false;
		}
		return true;
	}

	private void PromoteContinuousPage(int page)
	{
		Microsoft.UI.Xaml.Controls.Image pageImage = PageImage;
		Canvas? continuousHost = _continuousHost;
		pageImage.Source = (((object)continuousHost == null) ? null : continuousHost.Children.OfType<Microsoft.UI.Xaml.Controls.Image>().FirstOrDefault((Microsoft.UI.Xaml.Controls.Image i) => i.Tag is int num && num == page)?.Source);
		_pageImageRot = _rotation;
	}

	private void ObserveContinuousAnnotationChanges(TabSession? session)
	{
		if (_continuousAnnotationSession == session)
			return;
		if (_continuousAnnotationSession != null)
			_continuousAnnotationSession.Undo.StateChanged -= ContinuousAnnotationStateChanged;
		_continuousAnnotationSession = session;
		if (session != null)
			session.Undo.StateChanged += ContinuousAnnotationStateChanged;
	}

	private void ContinuousAnnotationStateChanged(object? sender, EventArgs e)
	{
		// Some commands register the transaction before applying it on this dispatcher turn.
		DispatcherQueue.TryEnqueue(() =>
		{
			if (ReferenceEquals(sender, _continuousAnnotationSession?.Undo) && _continuousAnnotationSession == _s)
				QueueContinuousRender();
		});
	}

	private (Rect Rect, int Page)[] ContinuousPreviewPages(double viewportTop)
	{
		double top = viewportTop - Scroller.ViewportHeight;
		double bottom = viewportTop + 2.0 * Scroller.ViewportHeight;
		return (from v in _continuousRects.Select((Rect r, int i) => (Rect: r, Page: i))
			where v.Rect.Bottom >= top && v.Rect.Y <= bottom
			orderby (!(v.Rect.Bottom >= viewportTop) || !(v.Rect.Y <= viewportTop + Scroller.ViewportHeight)) ? 1 : 0, Math.Abs((v.Rect.Y + v.Rect.Bottom) / 2.0 - (viewportTop + Scroller.ViewportHeight / 2.0))
			select v).Take(128).ToArray();
	}

	private void QueueContinuousRender()
	{
		if (!_continuousReading)
		{
			return;
		}
		PdfDocument doc = _doc;
		if (doc == null || _continuousHost == null || _continuousRects.Count == 0 || _shutdownRequested)
		{
			return;
		}
		double y = Scroller.TransformToVisual(WorkspaceHost).TransformPoint(new Windows.Foundation.Point(0f, 0f)).Y;
		double value = RootGrid.XamlRoot?.RasterizationScale ?? 1.0;
		string text = ContinuousPreviewKey(doc, _s.AnnotationPreviewRevision, value) + ":" +
			string.Join(',', ContinuousPreviewPages(y).Select(preview => preview.Page).Order());
		if (text == _continuousRequestedKey)
		{
			return;
		}
		_continuousRequestedKey = text;
		_continuousGeneration++;
		ScheduleContinuousPreview();
	}

	private void ScheduleContinuousPreview()
	{
		if (_continuousTimer == null)
		{
			_continuousTimer = DispatcherQueue.CreateTimer();
			_continuousTimer.Interval = TimeSpan.FromMilliseconds(100L);
			_continuousTimer.IsRepeating = false;
			_continuousTimer.Tick += async (Microsoft.UI.Dispatching.DispatcherQueueTimer _, object _) =>
			{
				if (!_shutdownRequested && _continuousReading)
				{
					if (!_continuousRendering)
					{
						_continuousRendering = true;
						try
						{
							_continuousRenderTask = RenderContinuousPagesAsync();
							await _continuousRenderTask;
							return;
						}
						finally
						{
							_continuousRendering = false;
						}
					}
					_continuousTimer.Start();
				}
			};
		}
		_continuousTimer.Stop();
		_continuousTimer.Start();
	}

	private string ContinuousPreviewKey(PdfDocument doc, long annotationRevision, double dpi) =>
		$"{doc.GetHashCode()}:{doc.ContentVersion}:{_rotation}:{_zoom:F4}:{dpi:F3}:{doc.DisableLineWeights}:{_annotationsVisible}:{annotationRevision}";

	private async Task RenderContinuousPagesAsync()
	{
		if (!_continuousReading)
		{
			return;
		}
		PdfDocument doc = _doc;
		if (doc == null || _continuousHost == null || _shutdownRequested)
		{
			return;
		}
		int generation = _continuousGeneration;
		int version = doc.ContentVersion;
		int rotation = _rotation;
		bool disableLineWeights = doc.DisableLineWeights;
		bool showAnnotations = _annotationsVisible;
		TabSession session = _s;
		double y = Scroller.TransformToVisual(WorkspaceHost).TransformPoint(new Windows.Foundation.Point(0f, 0f)).Y;
		(Rect, int)[] source = ContinuousPreviewPages(y);
		long annotationRevision = session.AnnotationPreviewRevision;
		double dpi = RootGrid.XamlRoot?.RasterizationScale ?? 1.0;
		string previewKey = ContinuousPreviewKey(doc, annotationRevision, dpi);
		string key = previewKey + ":" + string.Join(',', source.Select(((Rect Rect, int Page) tuple) => tuple.Page).Order());
		if (key == _continuousPresentedKey)
		{
			return;
		}
		double num = source.Sum(((Rect Rect, int Page) tuple) => Math.Min(tuple.Rect.Width * dpi, 1600.0) * Math.Min(tuple.Rect.Height * dpi, 1600.0));
		double budgetFactor = ((num > 12000000.0) ? Math.Sqrt(12000000.0 / num) : 1.0);
		(int Page, Rect Rect, int Width, int Height)[] requests = source.Select(((Rect Rect, int Page) tuple) =>
		{
			double num4 = tuple.Rect.Width * dpi;
			double num5 = tuple.Rect.Height * dpi;
			double num6 = Math.Min(1.0, 1600.0 / Math.Max(num4, num5)) * budgetFactor;
			return (Page: tuple.Page, Rect: tuple.Rect, Width: Math.Max(1, (int)Math.Ceiling(num4 * num6)), Height: Math.Max(1, (int)Math.Ceiling(num5 * num6)));
		}).ToArray();
		Canvas host = _continuousHost;
		var wanted = requests.Select(request => request.Page).ToHashSet();
		var previews = host.Children.OfType<Microsoft.UI.Xaml.Controls.Image>()
			.Where(image => image.Tag is int)
			.ToDictionary(image => (int)image.Tag);
		foreach (var (page, image) in previews)
		{
			if (wanted.Contains(page))
				continue;
			host.Children.Remove(image);
			_continuousPreviewKeys.Remove(page);
		}

		try
		{
			foreach (var request in requests)
			{
				previews.TryGetValue(request.Page, out var image);
				if (_continuousPreviewKeys.TryGetValue(request.Page, out string? imageKey) && imageKey == previewKey &&
					image?.Source is BitmapSource bitmap && bitmap.PixelWidth == request.Width && bitmap.PixelHeight == request.Height)
					continue;

				if (!await WaitForBackgroundRasterGateAsync(Current))
					return;

				(bool Retry, byte[]? Pixels) result;
				try
				{
					if (OpeningThumbnailsPending())
					{
						double top = Scroller.TransformToVisual(WorkspaceHost).TransformPoint(new Windows.Foundation.Point()).Y;
						if (!requests.Any(r => r.Page != _page && r.Rect.Bottom > top && r.Rect.Y < top + Scroller.ViewportHeight))
						{
							ScheduleContinuousPreview();
							return;
						}
					}
					result = await Task.Run(() => RenderPreview(request.Page, request.Width, request.Height));
				}
				finally
				{
					_gate.Release();
				}

				if (!Current())
					return;
				if (result.Retry)
				{
					ScheduleContinuousPreview();
					return;
				}
				if (result.Pixels == null)
					continue;

				if (image == null)
				{
					image = new Microsoft.UI.Xaml.Controls.Image { Tag = request.Page, Stretch = Stretch.Fill };
					host.Children.Add(image);
				}
				image.Source = SpreadBitmap(result.Pixels, request.Width, request.Height);
				image.Width = request.Rect.Width;
				image.Height = request.Rect.Height;
				Canvas.SetLeft(image, request.Rect.X);
				Canvas.SetTop(image, request.Rect.Y);
				_continuousPreviewKeys[request.Page] = previewKey;
				if (request.Page == _page)
					FinishInitialPdfView(doc);
			}
			_continuousPresentedKey = key;
		}
		catch (Exception ex)
		{
			if (Current())
			{
				_continuousRequestedKey = "";
			}
			Logger.Warn("连续阅读渲染：" + ex.Message);
		}
		(bool Retry, byte[]? Pixels) RenderPreview(int page, int width, int height)
		{
			PdfDocument? snapshot = _continuousSnapshot;
			bool reuseSnapshot = snapshot is { IsDisposed: false } && _continuousSnapshotSource == doc &&
				_continuousSnapshotVersion == version && _continuousSnapshotAnnotationRevision == annotationRevision;
			// Forms and older engines may not support interruption during page loading.
			// During a wheel burst, only use a page already loaded in this preview snapshot.
			if (ShouldYield() || (_continuousWheelInProgress &&
				(!reuseSnapshot || snapshot!.DisableLineWeights != disableLineWeights || !snapshot.IsPageHandleHeld(page))))
				return (true, null);

			if (!reuseSnapshot)
			{
				// An unchanged file already has an immutable backing store. Do not
				// serialize all pages just to render an adjacent-page preview.
				var replacement = doc.CanReuseOriginalForReading && !disableLineWeights &&
					session.SavedAnnotationsFor(doc) != null && !session.HasUnsavedAnnotations
					? doc.CreateOriginalSnapshot(doc.FilePath)
					: doc.UsesMappedInput && doc.CanShareHistoryInput
						? PageEditCopy(doc, session)
						: ReadOnlySnapshot(doc, session);
				if (ShouldYield())
				{
					replacement.Dispose();
					return (true, null);
				}
				snapshot?.Dispose();
				snapshot = _continuousSnapshot = replacement;
				_continuousSnapshotSource = doc;
				_continuousSnapshotVersion = version;
				_continuousSnapshotAnnotationRevision = annotationRevision;
			}

			snapshot!.DisableLineWeights = disableLineWeights;
			if (ShouldYield() || (_continuousWheelInProgress && !snapshot.IsPageHandleHeld(page)))
				return (true, null);
			nint handle = snapshot.AcquirePreviewPage(page, ShouldYield);
			if (handle == IntPtr.Zero)
				return (ShouldYield(), null);
			if (ShouldYield())
				return (true, null);

			byte[]? pixels = RasterExport.RenderInteractivePreview(snapshot, handle, width, height, rotation, ShouldYield, showAnnotations);
			return (pixels == null, pixels);
		}

		bool ShouldYield() => !Current() || BackgroundRasterDeferred;

		bool Current()
		{
			if (!_shutdownRequested && _continuousReading && !doc.IsDisposed && generation == _continuousGeneration && doc == _doc && session == _s)
			{
				return version == doc.ContentVersion && disableLineWeights == doc.DisableLineWeights && showAnnotations == _annotationsVisible &&
					annotationRevision == session.AnnotationPreviewRevision;
			}
			return false;
		}
	}
}
