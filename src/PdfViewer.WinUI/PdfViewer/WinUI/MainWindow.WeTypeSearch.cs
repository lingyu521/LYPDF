using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;
using Windows.Graphics;
using WinRT.Interop;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private bool _nativeFindOpen;
	private long _nativeFindRestoringFocusUntil;
	private WeTypeStaEdit? _staFindInput;
	private DispatcherQueueTimer? _staFindPoll;
	private bool _findStaAwaitNewFocus;

	private void InitializeWeTypeFindInput()
	{
		if (!Array.Exists(Environment.GetCommandLineArgs(), a => a.StartsWith("--selftest", StringComparison.Ordinal)) ||
			(Environment.GetEnvironmentVariable("LYPDF_WETYPE_SEARCH_LIVE_PROBE") == "1" &&
			Array.IndexOf(Environment.GetCommandLineArgs(), Program.DocumentCommandsProbeSwitch) >= 0 &&
			System.IO.Directory.Exists(Environment.GetEnvironmentVariable("LYPDF_DOCUMENT_COMMANDS_FIXTURES"))))
		{
			_staFindPoll = DispatcherQueue.CreateTimer();
			_staFindPoll.Interval = TimeSpan.FromMilliseconds(200);
			RectInt32? previousBounds = null;
			_staFindPoll.Tick += (_, _) =>
			{
				if (_staFindInput != null)
				{
					if (TryGetNativeTextBounds(TxtFind, out _, out var bounds) && !bounds.Equals(previousBounds))
					{
						previousBounds = bounds;
						_staFindInput.UpdateBounds(bounds);
					}
					return;
				}
				if (TxtFind.XamlRoot is not { } root || !ReferenceEquals(FocusManager.GetFocusedElement(root), TxtFind))
					_staFindPoll.Stop();
				else if (!_findStaAwaitNewFocus)
					TryOpenNativeFindInput();
				else if (!WeTypeInputProfile.IsActive())
					_findStaAwaitNewFocus = false;
			};
			void Detach()
			{
				_staFindPoll.Stop();
				previousBounds = null;
				var active = _staFindInput;
				_staFindInput = null;
				_nativeFindOpen = false;
				active?.Discard();
			}
			Closed += (_, _) => Detach();
			TxtFind.Unloaded += (_, _) => Detach();
		}
		TxtFind.GotFocus += (_, _) =>
		{
			if (!_nativeFindOpen && Environment.TickCount64 >= _nativeFindRestoringFocusUntil)
				_findStaAwaitNewFocus = false;
			_staFindPoll?.Start();
			ScheduleNativeFindInput(explicitClick: false);
		};
		TxtFind.AddHandler(UIElement.PointerPressedEvent,
			new PointerEventHandler((_, args) =>
			{
				if (args.GetCurrentPoint(TxtFind).Properties.IsLeftButtonPressed)
				{
					_findStaAwaitNewFocus = false;
					ScheduleNativeFindInput(explicitClick: true);
				}
			}), handledEventsToo: true);
	}

	private void ScheduleNativeFindInput(bool explicitClick)
	{
		if (_nativeFindOpen || (!explicitClick && (_findStaAwaitNewFocus || Environment.TickCount64 < _nativeFindRestoringFocusUntil)))
			return;
		DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => TryOpenNativeFindInput());
	}

	private void TryOpenNativeFindInput(bool forceProfileForProbe = false)
	{
		if (_nativeFindOpen || _shutdownRequested || !TxtFind.IsLoaded || !TxtFind.IsEnabled ||
			TxtFind.IsReadOnly || _findComposing || TxtFind.XamlRoot is not { } root ||
			!ReferenceEquals(FocusManager.GetFocusedElement(root), TxtFind) || (!forceProfileForProbe && !WeTypeInputProfile.IsActive()))
			return;

		if (!TryGetNativeTextBounds(TxtFind, out var owner, out var bounds))
			return;

		if (_staFindPoll != null)
		{
			if (_findStaAwaitNewFocus || GetForegroundWindow() != owner)
				return;
			var sourceSession = _s;
			string syncedText = TxtFind.Text;
			WeTypeStaEdit? opened = null;
			bool IsCurrentSearch() => ReferenceEquals(_staFindInput, opened) && ReferenceEquals(sourceSession, _s) && TxtFind.IsLoaded && !_shutdownRequested;
			var fore = (TxtFind.Foreground as Microsoft.UI.Xaml.Media.SolidColorBrush)?.Color;
			var back = (TxtFind.Background as Microsoft.UI.Xaml.Media.SolidColorBrush)?.Color;
			bool dark = TxtFind.ActualTheme == ElementTheme.Dark;
			uint foreground = fore is { A: > 0 } f ? (uint)(f.R | f.G << 8 | f.B << 16) : dark ? 0xFFFFFFu : 0u;
			uint background = back is { A: 255 } b ? (uint)(b.R | b.G << 8 | b.B << 16) : dark ? 0x302D2Du : 0xFFFFFFu;
			opened = WeTypeStaEdit.TryOpen(owner, bounds, TxtFind.Text, TxtFind.SelectionStart, TxtFind.SelectionLength, result =>
			{
				if (!ReferenceEquals(_staFindInput, opened)) return;
				_staFindInput = null;
				_nativeFindOpen = false;
				_findStaAwaitNewFocus = true;
				if (!ReferenceEquals(sourceSession, _s) || result.Reason == NativeImeCloseReason.Discard || TxtFind.Text != syncedText) return;
				NativeFindInputClosed(result);
				_findProbeClosed?.Invoke(result);
			}, changed: value =>
			{
				if (!IsCurrentSearch()) return;
				if (TxtFind.Text != syncedText) { opened?.Discard(); return; }
				if (TxtFind.Text != value.Text) TxtFind.Text = value.Text;
				syncedText = value.Text;
			}, fontFamily: TxtFind.FontFamily.Source, fontPixelHeight: (int)Math.Round(TxtFind.FontSize * root.RasterizationScale),
				textColorRef: foreground, backgroundColorRef: background);
			_staFindInput = opened;
			_nativeFindOpen = opened != null;
			return;
		}
		_nativeFindOpen = true;
		if (NativeImeEdit.TryShow(owner, bounds, TxtFind.Text, TxtFind.SelectionStart, TxtFind.SelectionLength, NativeFindInputClosed) == null)
		{
			_nativeFindOpen = false;
			Logger.Warn("[FIND-IME] native edit could not open");
			return;
		}
		Logger.Info("[FIND-IME] using native edit for WeType");
	}

	private void NativeFindInputClosed(NativeImeEditResult result)
	{
		_nativeFindRestoringFocusUntil = Environment.TickCount64 + 250;
		_nativeFindOpen = false;
		if (_shutdownRequested || !TxtFind.IsLoaded)
			return;
		TxtFind.Text = result.Text;
		int start = Math.Clamp(result.SelectionStart, 0, result.Text.Length);
		TxtFind.Select(start, Math.Clamp(result.SelectionLength, 0, result.Text.Length - start));
		if (result.Reason == NativeImeCloseReason.Submit)
		{
			var session = _s;
			DispatcherQueue.TryEnqueue(() =>
			{
				if (!_shutdownRequested && ReferenceEquals(_s, session) && TxtFind.Text == result.Text)
					_ = FindOnEnterAsync();
			});
		}
	}

	private bool TryGetNativeTextBounds(FrameworkElement editor, out nint owner, out RectInt32 bounds, double localTop = 0)
	{
		owner = WindowNative.GetWindowHandle(this);
		bounds = default;
		Win32TextPoint origin = default;
		if (editor.XamlRoot is not { } root || !GetTextInputClientOrigin(owner, ref origin))
			return false;
		Rect control = editor.TransformToVisual(RootGrid).TransformBounds(new Rect(0, localTop, editor.ActualWidth, editor.ActualHeight));
		double scale = root.RasterizationScale;
		bounds = new RectInt32(origin.X + (int)Math.Round(control.X * scale),
			origin.Y + (int)Math.Round(control.Y * scale), (int)Math.Round(control.Width * scale),
			(int)Math.Round(control.Height * scale));
		return bounds.Width > 0 && bounds.Height > 0;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct Win32TextPoint
	{
		public int X;
		public int Y;
	}

	[DllImport("user32.dll", EntryPoint = "ClientToScreen", ExactSpelling = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool GetTextInputClientOrigin(nint window, ref Win32TextPoint point);
}
