using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Services.App;
using WinRT.Interop;
using Windows.Graphics;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace PdfViewer.WinUI.Dialogs;

internal sealed class ModelessDialogWindow(ContentDialog dialog, Grid root, string title, double initialWidth = 1320.0)
{
	private bool _closing;

	private bool _fitting;

	private UiThemePalette? _captionTheme;

	private ElementTheme _theme;

	internal Grid Root => root;

	internal Window? Window { get; private set; }

	internal (int Background, int Foreground) NativeCaptionStatus { get; private set; } = (-1, -1);

	internal nint Handle
	{
		get
		{
			if (!(Window == null))
			{
				return WindowNative.GetWindowHandle(Window);
			}
			return 0;
		}
	}

	internal void Activate()
	{
		if (Window?.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } overlappedPresenter)
		{
			overlappedPresenter.Restore();
		}
		Window?.Activate();
	}

	internal void RefreshTheme(ElementTheme theme)
	{
		_theme = theme;
		var intermediateTheme = theme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
		root.RequestedTheme = intermediateTheme;
		root.RequestedTheme = theme;
		dialog.RequestedTheme = intermediateTheme;
		dialog.RequestedTheme = theme;
		ApplyNativeCaption();
		root.DispatcherQueue.TryEnqueue(ApplyNativeCaption);
	}

	private void ApplyNativeCaption()
	{
		if (Window is not { } window)
			return;

		NativeCaptionStatus = ApplyWindowCaption(window, _theme, _captionTheme);
	}

	internal static (int Background, int Foreground) ApplyWindowCaption(Window window, ElementTheme elementTheme, UiThemePalette? palette)
	{
		nint handle = WindowNative.GetWindowHandle(window);
		bool highContrast = new AccessibilitySettings().HighContrast;
		Color? background = null;
		Color? foreground = null;
		Color? hover = null;
		Color? pressed = null;
		if (!highContrast && palette is { } theme)
		{
			Color surface = theme.Color("HeaderBg");
			background = surface;
			foreground = CompositeOver(theme.Color("HeaderFg"), surface);
			hover = CompositeOver(theme.Color("ControlHoverBg"), surface);
			pressed = CompositeOver(theme.Color("ControlPressedBg"), surface);
		}
		if (AppWindowTitleBar.IsCustomizationSupported())
		{
			AppWindowTitleBar caption = window.AppWindow.TitleBar;
			caption.BackgroundColor = caption.InactiveBackgroundColor = background;
			caption.ForegroundColor = caption.InactiveForegroundColor = foreground;
			caption.ButtonBackgroundColor = caption.ButtonInactiveBackgroundColor = background;
			caption.ButtonForegroundColor = caption.ButtonInactiveForegroundColor = foreground;
			caption.ButtonHoverBackgroundColor = hover;
			caption.ButtonPressedBackgroundColor = pressed;
			caption.ButtonHoverForegroundColor = caption.ButtonPressedForegroundColor = foreground;
		}

		int darkMode = !highContrast && elementTheme == ElementTheme.Dark ? 1 : 0;
		if (DwmSetWindowAttribute(handle, 20, ref darkMode, 4) < 0)
			DwmSetWindowAttribute(handle, 19, ref darkMode, 4);
		int backgroundRef = ToColorRef(background);
		int foregroundRef = ToColorRef(foreground);
		return (DwmSetWindowAttribute(handle, 35, ref backgroundRef, 4),
			DwmSetWindowAttribute(handle, 36, ref foregroundRef, 4));
	}

	private static Color CompositeOver(Color foreground, Color background)
	{
		byte Blend(byte ink, byte paper) => (byte)((ink * foreground.A + paper * (255 - foreground.A) + 127) / 255);
		return Color.FromArgb(255, Blend(foreground.R, background.R), Blend(foreground.G, background.G),
			Blend(foreground.B, background.B));
	}

	private static int ToColorRef(Color? color) => color is { } rgb ? rgb.R | (rgb.G << 8) | (rgb.B << 16) : -1;

	[DllImport("dwmapi.dll")]
	private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);

	internal void SetProductIcon(string scheme)
	{
		string icon = ProductIconSchemes.ResolveIcon(AppContext.BaseDirectory, scheme);
		if (File.Exists(icon))
			Window?.AppWindow.SetIcon(icon);
	}

	internal async Task ShowAsync(Window owner, ElementTheme theme)
	{
		Window window = new Window
		{
			Title = title,
			Content = root
		};
		Window = window;
		MovableDialog.DragState drag = MovableDialog.Ensure(dialog);
		drag.WindowHosted = true;
		_captionTheme = UiThemePalette.For((FrameworkElement)owner.Content);
		drag.ApplyTheme(_captionTheme);
		if (drag.Header is Grid grid)
		{
			grid.MinHeight = 0.0;
			grid.Padding = new Thickness(24.0, 0.0, 24.0, 0.0);
			grid.RowDefinitions[0].Height = new GridLength(0.0);
			foreach (FrameworkElement item in from c in grid.Children.OfType<FrameworkElement>()
				where Grid.GetRow(c) == 0 && c != drag.CaptionPalette
				select c)
			{
				item.Visibility = Visibility.Collapsed;
			}
		}
		RefreshTheme(theme);
		dialog.Opened += CaptionOpened;
		SetProductIcon((owner as MainWindow)?.ProductIconScheme ?? ProductIconSchemes.Default);
		RectInt32 workArea = DisplayArea.GetFromWindowId(owner.AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
		double scale = (owner.Content as FrameworkElement)?.XamlRoot?.RasterizationScale ?? 1.0;
		int num = Math.Min(workArea.Width, Math.Max(760, (int)(initialWidth * scale)));
		int num2 = Math.Min(workArea.Height, Math.Max(540, (int)(850.0 * scale)));
		window.AppWindow.MoveAndResize(new RectInt32(workArea.X + Math.Max(0, (workArea.Width - num) / 2), workArea.Y + Math.Max(0, (workArea.Height - num2) / 2), num, num2));
		if (window.AppWindow.Presenter is OverlappedPresenter overlappedPresenter)
		{
			overlappedPresenter.IsResizable = true;
			overlappedPresenter.IsMinimizable = true;
			overlappedPresenter.IsMaximizable = true;
		}
		window.AppWindow.Changed += (AppWindow _, AppWindowChangedEventArgs args) =>
		{
			if (!_closing && args.DidSizeChange && window.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Restored })
			{
				RectInt32 workArea2 = DisplayArea.GetFromWindowId(window.AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
				double num3 = root.XamlRoot?.RasterizationScale ?? scale;
				int num4 = Math.Min(workArea2.Width, (int)Math.Ceiling(780.0 * num3));
				int num5 = Math.Min(workArea2.Height, (int)Math.Ceiling(540.0 * num3));
				SizeInt32 size = window.AppWindow.Size;
				if (size.Width < num4 || size.Height < num5)
				{
					window.AppWindow.Resize(new SizeInt32(Math.Max(size.Width, num4), Math.Max(size.Height, num5)));
				}
			}
		};
		window.AppWindow.Closing += (AppWindow _, AppWindowClosingEventArgs args) =>
		{
			if (!_closing)
			{
				args.Cancel = true;
				dialog.Hide();
			}
		};
		root.LayoutUpdated += Layout;
		try
		{
			window.Activate();
			while (!root.IsLoaded || root.XamlRoot == null || root.ActualWidth <= 0.0 || root.ActualHeight <= 0.0)
			{
				await Task.Delay(15);
			}
			await DialogHost.ShowAsync(dialog, root, 0.0, modal: false, theme: _captionTheme);
		}
		finally
		{
			_closing = true;
			root.LayoutUpdated -= Layout;
			dialog.Opened -= CaptionOpened;
			window.Close();
			Window = null;
			_captionTheme = null;
		}

		void CaptionOpened(ContentDialog sender, ContentDialogOpenedEventArgs args) => ApplyNativeCaption();

		void Fit()
		{
			if (_closing || _fitting || !root.IsLoaded || root.ActualWidth <= 0.0 || root.ActualHeight <= 0.0)
			{
				return;
			}
			_fitting = true;
			try
			{
				double actualWidth = root.ActualWidth;
				double actualHeight = root.ActualHeight;
				if (!(dialog.Resources["ContentDialogMaxWidth"] is double num3) || Math.Abs(num3 - actualWidth) > 0.5)
				{
					dialog.Resources["ContentDialogMaxWidth"] = actualWidth;
				}
				if (!(dialog.Resources["ContentDialogMaxHeight"] is double num4) || Math.Abs(num4 - actualHeight) > 0.5)
				{
					dialog.Resources["ContentDialogMaxHeight"] = actualHeight;
				}
				dialog.MaxWidth = actualWidth;
				dialog.MaxHeight = actualHeight;
				dialog.Width = actualWidth;
				dialog.Height = actualHeight;
				dialog.Margin = new Thickness(0.0);
				FrameworkElement surface = drag.Surface;
				if ((object)surface != null)
				{
					surface.Margin = new Thickness(0.0);
					surface.MaxWidth = actualWidth;
					surface.MaxHeight = actualHeight;
					surface.Width = actualWidth;
					surface.Height = actualHeight;
					surface.HorizontalAlignment = HorizontalAlignment.Stretch;
					surface.VerticalAlignment = VerticalAlignment.Stretch;
					if (surface is Border border)
					{
						border.CornerRadius = new CornerRadius(0.0);
					}
				}
			}
			finally
			{
				_fitting = false;
			}
		}
		void Layout(object? sender, object args)
		{
			Fit();
		}
	}
}
