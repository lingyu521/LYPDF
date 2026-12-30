// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Services.App;
using PdfViewer.WinUI.Dialogs;
using Windows.Graphics;
using WinRT.Interop;
using Placement = PdfViewer.Services.App.ViewerPreferences.AnnotationPlacement;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	// The secondary HWND is deliberately absent from App's document receiver list.
	// It borrows the existing panel on this same dispatcher, including live editors.
	// One HWND per main window. Only _annotationWindow denotes an attached
	// panel. The parked shell holds no document, editor or panel reference.
	private Window? _annotationShell;
	private Grid? _annotationPanelSlot;
	private Window? _annotationWindow;
	private ContentControl? _annotationWindowRoot;
	private long _annotationAttachment;
	private DispatcherQueueTimer? _annotationScreenCheck;
	private int _annotationScreenMisses;
	private bool _annotationWindowActive;
	private bool _annotationMoving;
	private bool _annotationHasModal;
	private bool _annotationDisplayQueued;
	private uint _annotationDisplayDpi;

	[StructLayout(LayoutKind.Sequential)]
	private struct AnnotationScreenRect
	{
		public int Left, Top, Right, Bottom;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct AnnotationScreenInfo
	{
		public int Size;
		public AnnotationScreenRect Monitor, Work;
		public uint Flags;
	}

	[DllImport("user32.dll", ExactSpelling = true)]
	private static extern nint MonitorFromRect(ref AnnotationScreenRect rect, uint flags);

	[DllImport("user32.dll", ExactSpelling = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool GetMonitorInfoW(nint monitor, ref AnnotationScreenInfo info);

	[StructLayout(LayoutKind.Sequential)]
	private struct AnnotationThreadInfo
	{
		public int Size;
		public uint Flags;
		public nint Active, Focus, Capture, Menu, Moving, Caret;
		public AnnotationScreenRect CaretRect;
	}

	[DllImport("user32.dll", ExactSpelling = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool GetGUIThreadInfo(uint thread, ref AnnotationThreadInfo info);

	[DllImport("kernel32.dll", ExactSpelling = true)]
	private static extern uint GetCurrentThreadId();

	[DllImport("user32.dll", ExactSpelling = true)]
	private static extern uint GetDpiForWindow(nint window);

	private static bool MovingAnnotationWindow()
	{
		var info = new AnnotationThreadInfo { Size = Marshal.SizeOf<AnnotationThreadInfo>() };
		return GetGUIThreadInfo(GetCurrentThreadId(), ref info) && (info.Flags & 2) != 0; // GUI_INMOVESIZE
	}

	private static RectInt32? VisibleAnnotationScreen(RectInt32 bounds)
	{
		// Query only the draggable strip, in physical pixels including negative
		// coordinates. No nearest-monitor fallback for a disconnected display.
		if (bounds.Width < 72 || bounds.Height < 12) return null;
		var strip = new AnnotationScreenRect
		{
			Left = bounds.X, Top = bounds.Y,
			Right = (int)Math.Min(int.MaxValue, (long)bounds.X + bounds.Width),
			Bottom = (int)Math.Min(int.MaxValue, (long)bounds.Y + Math.Min(48, bounds.Height))
		};
		nint monitor = MonitorFromRect(ref strip, 0); // MONITOR_DEFAULTTONULL
		var info = new AnnotationScreenInfo { Size = Marshal.SizeOf<AnnotationScreenInfo>() };
		if (monitor == 0 || !GetMonitorInfoW(monitor, ref info)) return null;
		var work = info.Work;
		if (Math.Min(work.Right, strip.Right) - (long)Math.Max(work.Left, strip.Left) < 72 ||
			Math.Min(work.Bottom, strip.Bottom) - (long)Math.Max(work.Top, strip.Top) < 12) return null;
		return new RectInt32(work.Left, work.Top, work.Right - work.Left, work.Bottom - work.Top);
	}

	private static RectInt32 ClampAnnotationBounds(RectInt32 rect, RectInt32 work)
	{
		int w = Math.Min(rect.Width, work.Width), h = Math.Min(rect.Height, work.Height);
		return new RectInt32(Math.Clamp(rect.X, work.X, work.X + work.Width - w),
			Math.Clamp(rect.Y, work.Y, work.Y + work.Height - h), w, h);
	}

	private static RectInt32 AnnotationBounds(AppWindow window)
	{
		var position = window.Position;
		var size = window.Size;
		return new RectInt32(position.X, position.Y, size.Width, size.Height);
	}

	private RectInt32 InitialAnnotationBounds()
	{
		if (_viewerPreferences.AnnotationWindow is { Width: >= 320, Height: >= 200 } p)
		{
			var saved = new RectInt32(p.Left, p.Top, p.Width, p.Height);
			if (VisibleAnnotationScreen(saved) is { } work) return ClampAnnotationBounds(saved, work);
		}
		RectInt32 area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
		double scale = RootGrid.XamlRoot?.RasterizationScale ?? 1;
		int width = Math.Min(area.Width, (int)(1160 * scale)), height = Math.Min(area.Height, (int)(730 * scale));
		return new RectInt32(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height);
	}

	private void RememberAnnotationBounds(AppWindow window)
	{
		if (window.Presenter is not OverlappedPresenter p || p.State == OverlappedPresenterState.Minimized) return;
		bool maximized = p.State == OverlappedPresenterState.Maximized;
		if (maximized && _viewerPreferences.AnnotationWindow is { } previous)
		{
			_viewerPreferences.AnnotationWindow = previous with { Maximized = true };
			return;
		}
		var bounds = AnnotationBounds(window);
		if (bounds.Width < 320 || bounds.Height < 200 || VisibleAnnotationScreen(bounds) is not { } work) return;
		var normal = ClampAnnotationBounds(bounds, work);
		_viewerPreferences.AnnotationWindow = new Placement(normal.X, normal.Y, normal.Width, normal.Height, maximized);
	}

	// Windows may apply WM_DPICHANGED after MoveAndResize. Only restore the
	// saved physical rectangle after the HWND has reached the target monitor.
	private void RestoreAnnotationWindow(Window window, RectInt32 saved, bool maximize)
	{
		var app = window.AppWindow;
		if (!AnnotationBounds(app).Equals(saved)) app.MoveAndResize(saved);
		_annotationDisplayDpi = GetDpiForWindow(WindowNative.GetWindowHandle(window));
		long attachment = _annotationAttachment;
		if (maximize && app.Presenter is OverlappedPresenter presenter) presenter.Maximize();
		else DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
		{
			if (attachment != _annotationAttachment || window != _annotationWindow || MovingAnnotationWindow() ||
				app.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Restored }) return;
			var live = AnnotationBounds(app);
			// A drag to another position takes precedence over the startup correction.
			if (live.X == saved.X && live.Y == saved.Y && !live.Equals(saved))
				app.MoveAndResize(saved);
		});
	}

	private void AnnotationDisplayChanged(AppWindow sender, AppWindowChangedEventArgs args)
	{
		if (_annotationMoving || _annotationDisplayQueued || _annotationWindow == null ||
			(!args.DidPositionChange && !args.DidSizeChange)) return;
		long attachment = _annotationAttachment;
		_annotationDisplayQueued = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
		{
			if (attachment != _annotationAttachment || _annotationWindow?.AppWindow != sender) return;
			_annotationDisplayQueued = false;
			CorrectAnnotationDpi();
		});
	}

	private void CorrectAnnotationDpi()
	{
		if (_annotationWindow is not { } window || _annotationMoving || MovingAnnotationWindow() ||
			window.AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Restored }) return;
		uint dpi = GetDpiForWindow(WindowNative.GetWindowHandle(window));
		if (dpi == 0 || dpi == _annotationDisplayDpi) return;
		var live = AnnotationBounds(window.AppWindow);
		if (VisibleAnnotationScreen(live) is not { } work) return;
		_annotationDisplayDpi = dpi;
		// Normal dragging/resizing on a monitor is unrestricted. Only correct
		// a DPI transition that made the outer frame larger than its work area.
		if (live.Width > work.Width || live.Height > work.Height)
			window.AppWindow.MoveAndResize(ClampAnnotationBounds(live, work));
	}

	private void CheckAnnotationScreen(DispatcherQueueTimer sender, object args)
	{
		if (_annotationWindow is not { } window || _annotationMoving || _shutdownRequested) return;
		try
		{
			var app = window.AppWindow;
			if (app.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized }) return;
			if (MovingAnnotationWindow()) return;
			CorrectAnnotationDpi();
			if (VisibleAnnotationScreen(AnnotationBounds(app)) == null)
			{
				// Ignore transient display changes during a move or wake.
				if (++_annotationScreenMisses >= 2) ReturnAnnotationPanel();
				return;
			}
			_annotationScreenMisses = 0;
			RememberAnnotationBounds(app);
		}
		catch (Exception error) { Logger.Exception("Annotation screen", error); }
	}

	private void RefreshAnnotationWindowTheme()
	{
		if (_annotationWindow is not { } window || _annotationWindowRoot is not { } host) return;
		host.RequestedTheme = RootGrid.ActualTheme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
		host.RequestedTheme = RootGrid.ActualTheme;
		ModelessDialogWindow.ApplyWindowCaption(window, RootGrid.ActualTheme, ThemePalette);
	}

	private void RefreshAnnotationWindowTitle()
	{
		if (_annotationWindow is not { } window) return;
		var active = _book.Active;
		string name = active?.DisplayName ?? DraftText("请先打开 PDF", "Open a PDF first");
		if (active?.FilePath is { } path && _book.Sessions.Any(s => s != active &&
			string.Equals(s.DisplayName, name, StringComparison.OrdinalIgnoreCase)))
			name += " · " + Path.GetDirectoryName(path);
		string title = DraftText("批注清单", "Markup list") + " — " + name + (active?.HasUnsavedChanges == true ? " *" : "");
		if (window.Title != title) window.Title = title;
	}

	private void ActivateAnnotationWindow()
	{
		if (_annotationWindow is not { } window || _annotationHasModal) return;
		if (window.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
			presenter.Restore();
		window.Activate();
	}

	private void AnnotationModalChanged(FrameworkElement owner, bool open)
	{
		if (_annotationWindowRoot is not { } host || owner != RootGrid) return;
		_annotationHasModal = open;
		host.IsEnabled = !open && _annotationPauses == 0;
		if (open && _annotationWindowActive) Activate();
	}

	private Window CreateAnnotationShell()
	{
		// Keep the return command on the same XamlRoot for the shell's entire
		// lifetime. Its automation provider must not follow the table across HWNDs.
		var slot = new Grid();
		var layout = new Grid();
		layout.Children.Add(slot);
		if (BtnAnnoReturn.Parent is Panel source) source.Children.Remove(BtnAnnoReturn);
		BtnAnnoReturn.HorizontalAlignment = HorizontalAlignment.Right;
		BtnAnnoReturn.VerticalAlignment = VerticalAlignment.Top;
		BtnAnnoReturn.Margin = new Thickness(0, 4, 6, 0);
		layout.Children.Add(BtnAnnoReturn);
		var root = new ContentControl
		{
			Content = layout, IsTabStop = false,
			HorizontalContentAlignment = HorizontalAlignment.Stretch,
			VerticalContentAlignment = VerticalAlignment.Stretch
		};
		var window = new Window { Content = root };
		_annotationPanelSlot = slot;
		window.Activated += AnnotationWindowActivated;
		window.AppWindow.Closing += AnnotationWindowClosing;
		window.AppWindow.Changed += AnnotationDisplayChanged;
		_annotationScreenCheck = DispatcherQueue.CreateTimer();
		_annotationScreenCheck.Interval = TimeSpan.FromSeconds(1);
		_annotationScreenCheck.Tick += CheckAnnotationScreen;
		return window;
	}

	private void CloseAnnotationShell()
	{
		if (_annotationShell is not { } shell) return;
		_annotationShell = null;
		_annotationPanelSlot = null;
		if (_annotationScreenCheck != null)
		{
			_annotationScreenCheck.Stop();
			_annotationScreenCheck.Tick -= CheckAnnotationScreen;
			_annotationScreenCheck = null;
		}
		shell.Activated -= AnnotationWindowActivated;
		shell.AppWindow.Closing -= AnnotationWindowClosing;
		shell.AppWindow.Changed -= AnnotationDisplayChanged;
		shell.Close();
	}

	private void AnnotationWindowActivated(object sender, WindowActivatedEventArgs args) =>
		_annotationWindowActive = _annotationWindow != null && args.WindowActivationState != WindowActivationState.Deactivated;

	private void AnnotationWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
	{
		if (_annotationShell?.AppWindow != sender) return;
		args.Cancel = true;
		QueueAnnotationReturn();
	}

	private void QueueAnnotationReturn()
	{
		if (_annotationWindow == null) return;
		long attachment = _annotationAttachment;
		DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
		{
			if (_annotationAttachment == attachment && !_shutdownRequested) ReturnAnnotationPanel();
		});
	}

	private void AnnotationPopOut_Click(object sender, RoutedEventArgs args)
	{
		if (_annotationMoving || _shutdownRequested || DialogHost.IsOpen || _annotationPauses != 0) return;
		if (_annotationWindow != null) { ActivateAnnotationWindow(); return; }
		SetAnnotationPaneCollapsed(false);
		_annotationMoving = true;
		try
		{
			var resume = CaptureAnnotationControls();
			var bounds = InitialAnnotationBounds();
			bool maximize = _viewerPreferences.AnnotationWindow?.Maximized == true;
			_annotationAttachment++;
			bool reuse = _annotationShell != null;
			var window = _annotationShell ??= CreateAnnotationShell();
			_annotationWindow = window;
			_annotationWindowRoot = (ContentControl)window.Content;
			_annotationWindowRoot.IsEnabled = true;
			if (reuse && window.AppWindow.Presenter is OverlappedPresenter prior &&
				prior.State != OverlappedPresenterState.Restored) prior.Restore(false);
			DialogHost.ModalChanged += AnnotationModalChanged;
			RefreshAnnotationWindowTitle();
			RefreshAnnotationWindowTheme();
			string icon = ProductIconSchemes.ResolveIcon(AppContext.BaseDirectory, ProductIconScheme);
			if (File.Exists(icon)) window.AppWindow.SetIcon(icon);
			window.AppWindow.MoveAndResize(bounds);
			_viewerPreferences.AnnotationWindow = new Placement(bounds.X, bounds.Y, bounds.Width, bounds.Height, maximize);
			if (window.AppWindow.Presenter is OverlappedPresenter presenter)
			{
				presenter.IsMaximizable = presenter.IsMinimizable = presenter.IsResizable = true;
			}
			DetachAnnotationPanel();
			AnnoTitleBar.Padding = new Thickness(6, 4, 114, 4);
			_annotationPanelSlot!.Children.Add(PanelAnnotHost);
			if (_annotationSideTab == 2) SelectPanelTab(0);
			_annotationBottomOpen = true;
			BottomAnnotationPanel.Visibility = AnnoWindowStrip.Visibility = PanelAnnotHost.Visibility = Visibility.Visible;
			BtnPanelAnnot.IsChecked = true;
			AnnoBottomResizeRow.Height = new GridLength(0);
			BottomAnnotationResizeHost.Visibility = Visibility.Collapsed;
			BottomAnnotationPanel.Height = 37;
			ApplyAnnotationView();
			if (reuse) window.AppWindow.Show(false);
			window.Activate();
			RestoreAnnotationWindow(window, bounds, maximize);
			_annotationScreenMisses = 0;
			_annotationScreenCheck!.Start();
			resume();
		}
		catch (Exception error)
		{
			Logger.Exception("Open annotation window", error);
			_annotationMoving = false;
			ReturnAnnotationPanel();
			TxtStatus.Text = DraftText("无法弹出清单，已保留停靠面板。", "Could not open the window. The list remains docked.");
		}
		finally { _annotationMoving = false; }
	}

	private void DetachAnnotationPanel()
	{
		AnnoHeaderOverflowFlyout.Hide();
		_annotationListContextMenu?.Hide();
		if (PanelAnnotHost.Parent is Panel parent) parent.Children.Remove(PanelAnnotHost);
	}

	private void AnnotationReturn_Click(object sender, RoutedEventArgs args) => QueueAnnotationReturn();

	private void ReturnAnnotationPanel(bool disposing = false)
	{
		if (_annotationWindow is not { } window || _annotationMoving)
		{
			if (disposing) CloseAnnotationShell();
			return;
		}
		_annotationMoving = true;
		try
		{
			_annotationAttachment++;
			_annotationScreenCheck?.Stop();
			DialogHost.ModalChanged -= AnnotationModalChanged;
			_annotationDisplayQueued = false;
			try { RememberAnnotationBounds(window.AppWindow); }
			catch (Exception error) { Logger.Exception("Save annotation bounds", error); }
			Action? resume = disposing ? null : CaptureAnnotationControls();
			DetachAnnotationPanel();
			window.AppWindow.Hide();
			window.Title = DraftText("批注清单", "Markup list");
			_annotationWindowRoot = null;
			_annotationWindow = null;
			_annotationHasModal = _annotationWindowActive = false;
			if (!disposing)
			{
				AnnoTitleBar.Padding = new Thickness(6, 4, 6, 4);
				_annotationDockBottom = _viewerPreferences.AnnotationListDockBottom = true;
				AnnoWindowStrip.Visibility = Visibility.Collapsed;
				AnnoBottomResizeRow.Height = new GridLength(8);
				BottomAnnotationResizeHost.Visibility = Visibility.Visible;
				MoveAnnotationPanel(true);
				SetBottomAnnotationOpen(true);
				UpdateAnnotationDockControls();
				ApplyAnnotationView();
			}
			SaveAnnotationPreferences();
			resume?.Invoke();
		}
		finally
		{
			_annotationMoving = false;
			if (disposing) CloseAnnotationShell();
		}
	}
}
