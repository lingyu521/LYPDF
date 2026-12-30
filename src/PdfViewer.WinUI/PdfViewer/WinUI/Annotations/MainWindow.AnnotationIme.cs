using System;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;
using Windows.Graphics;
using Windows.UI.Core;
using PdfViewer.Services.Annotations;
using PdfViewer.Services.App;
using VirtualKey = Windows.System.VirtualKey;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private NativeImeEdit? _nativeAnnotationInput;
	private WeTypeStaEdit? _staAnnotationInput;
	private string? _staAnnotationSyncedText;
	private bool _staAnnotationNeedsFocus;
	private DispatcherQueueTimer? _nativeAnnotationInputPoll;
	private long _nativeAnnotationRestoringFocusUntil;
	private Point? _nativeAnnotationReturnPoint;
	private bool _annotationUsesIndependentInput;

	private void WatchForNativeAnnotationInput(RichEditBox editor)
	{
		_staAnnotationNeedsFocus = false;
		_nativeAnnotationRestoringFocusUntil = 0;
		_nativeAnnotationReturnPoint = null;
		_annotationUsesIndependentInput = false;
		bool independent = true;
		if (Array.Exists(Environment.GetCommandLineArgs(), a => a.StartsWith("--selftest", StringComparison.Ordinal)))
		{
			bool live = Environment.GetEnvironmentVariable("LYPDF_WETYPE_INLINE_LIVE_PROBE") == "1";
			string? mode = live ? Environment.GetEnvironmentVariable("LYPDF_WETYPE_LIVE_EDITOR") : null;
			if (Array.IndexOf(Environment.GetCommandLineArgs(), Program.DocumentCommandsProbeSwitch) < 0 ||
				!System.IO.Directory.Exists(Environment.GetEnvironmentVariable("LYPDF_DOCUMENT_COMMANDS_FIXTURES")) ||
				mode == "xaml" || (!live && Environment.GetEnvironmentVariable("LYPDF_WETYPE_INLINE_PROBE") != "1")) return;
			independent = mode == "sta";
		}
		_annotationUsesIndependentInput = independent;

		// Focus can stay in the same control when the user switches between Chinese input profiles.
		var poll = DispatcherQueue.CreateTimer();
		poll.Interval = TimeSpan.FromMilliseconds(250);
		void Open()
		{
			if (_staAnnotationNeedsFocus)
			{
				if (WeTypeInputProfile.IsActive()) return;
				_staAnnotationNeedsFocus = false;
			}
			TryOpenNativeAnnotationInput(editor, independentSta: independent);
		}
		poll.Tick += (_, _) => Open();
		_nativeAnnotationInputPoll = poll;
		editor.GotFocus += (_, _) =>
		{
			if (!ReferenceEquals(_inlineTextEditor, editor)) return;
			if (_staAnnotationInput == null && Environment.TickCount64 >= _nativeAnnotationRestoringFocusUntil)
				_staAnnotationNeedsFocus = false;
			poll.Start();
			DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => Open());
		};
		editor.LostFocus += (_, _) => poll.Stop();
		editor.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, args) =>
		{
			if (!ReferenceEquals(_inlineTextEditor, editor) || !args.GetCurrentPoint(editor).Properties.IsLeftButtonPressed) return;
			_staAnnotationNeedsFocus = false;
			poll.Start();
		}), handledEventsToo: true);
		editor.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) =>
		{
			if (ReferenceEquals(_inlineTextEditor, editor))
				DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => Open());
		}), handledEventsToo: true);
		poll.Start();
	}

	private static bool AnnotationLeftButtonDown =>
		(InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.LeftButton) & CoreVirtualKeyStates.Down) != 0;

	// Do not first put a known WeType session into the WinUI text store. If its
	// preedit starts there, moving focus no longer preserves that composition.
	private bool TryFocusIndependentAnnotationInput(RichEditBox editor)
	{
		if (!_annotationUsesIndependentInput || _staAnnotationNeedsFocus || !WeTypeInputProfile.IsActive())
			return false;
		if (_inlineFocusPointer != null || AnnotationLeftButtonDown)
			return true; // The opening click positions the caret before handing over keyboard focus.
		TryOpenNativeAnnotationInput(editor, independentSta: true, explicitFocus: true);
		return _staAnnotationInput != null;
	}

	// A click in the annotation frame can reach WinUI outside the native text rectangle.
	private bool PrepareNativeAnnotationFrameClick(RichEditBox editor, Point point)
	{
		if (!ReferenceEquals(_inlineTextEditor, editor))
			return false;
		if (_staAnnotationInput != null || _nativeAnnotationInput != null)
		{
			_nativeAnnotationReturnPoint = point;
			// Let the independent editor finish IME notifications when it loses foreground.
			// A same-thread child can still own keyboard focus after a click routed to WinUI.
			if (_nativeAnnotationInput is { } input && !input.HasUncommittedComposition())
				input.FlushAndClose();
			return false;
		}
		_staAnnotationNeedsFocus = false;
		_nativeAnnotationRestoringFocusUntil = 0;
		_nativeAnnotationInputPoll?.Start();
		return true;
	}

	private void TryOpenNativeAnnotationInput(RichEditBox editor, bool forceProfileForProbe = false, bool independentSta = false, bool explicitFocus = false)
	{
		// Let WinUI finish placing the caret or extending the mouse selection before transferring focus.
		if (!ReferenceEquals(editor, _inlineTextEditor) || _nativeAnnotationInput != null || _staAnnotationInput != null || _shutdownRequested ||
			_inlinePendingCaretPoint != null || AnnotationLeftButtonDown ||
			_inlineTextIme?.IsActive == true || Environment.TickCount64 < _nativeAnnotationRestoringFocusUntil ||
			!editor.IsLoaded || editor.XamlRoot is not { } root ||
			(!explicitFocus && !ReferenceEquals(FocusManager.GetFocusedElement(root), editor)) ||
			!TryGetNativeTextBounds(editor, out var owner, out var bounds, localTop: -_inlineBaselineShiftDip) || GetForegroundWindow() != owner ||
			(!forceProfileForProbe && !WeTypeInputProfile.IsActive()))
			return;

		var session = _inlineTextSession;
		int page = _inlineTextPage;
		string text = GetInlineText();
		var selection = editor.Document.Selection;
		int start = Math.Clamp(selection.StartPosition, 0, text.Length);
		int end = Math.Clamp(selection.EndPosition, start, text.Length);
		int nativeStart = NativeAnnotationPosition(text, start);
		bool CurrentDraft() => ReferenceEquals(editor, _inlineTextEditor) && ReferenceEquals(session, _inlineTextSession) &&
			ReferenceEquals(session, _s) && _page == page;
		void CopyBack(NativeImeEditResult value)
		{
			if (CurrentDraft())
				ApplyNativeAnnotationText(editor, value);
		}

		void OnClosed(NativeImeEditResult value)
		{
			if (!CurrentDraft()) return;
			_nativeAnnotationRestoringFocusUntil = Environment.TickCount64 + 300;
			_nativeAnnotationInput = null;
			_staAnnotationInput = null;
			var returnPoint = _nativeAnnotationReturnPoint;
			_nativeAnnotationReturnPoint = null;
			if (value.Reason != NativeImeCloseReason.Discard)
				CopyBack(value);
			if (returnPoint is { } point && value.Reason is (NativeImeCloseReason.Blur or NativeImeCloseReason.Discard) &&
				GetForegroundWindow() == owner)
			{
				// CopyBack applies the old HWND selection. The deliberate new click must win.
				_inlinePendingCaretPoint = point;
				_staAnnotationNeedsFocus = false;
				_nativeAnnotationRestoringFocusUntil = 0;
				QueueInlineTextFocus(editor, FocusState.Pointer);
				_nativeAnnotationInputPoll?.Start();
			}
			if (value.Reason == NativeImeCloseReason.Escape)
				FinishDrawingAndSelect();
			else if (value.Reason == NativeImeCloseReason.Submit)
			{
				FinishInlineText();
				SetAnnotTool(null);
				SetCursorMode(CursorMode.Select);
			}
		}
		string nativeText = text.Replace("\n", "\r\n");
		int nativeLength = NativeAnnotationPosition(text, end) - nativeStart;
		if (independentSta)
		{
			var spec = _inlineTextSpec!;
			var ink = ToColor(spec.Color);
			var paper = ToColor(spec.FillColor);
			uint inkRef = (uint)(ink.R | ink.G << 8 | ink.B << 16);
			uint paperRef = paper.A == 0 ? 0xFFFFFFu : (uint)(paper.R | paper.G << 8 | paper.B << 16);
			// The independent EDIT has a single typeface. Use the insertion
			// point's face, including the same resolved Chinese fallback as RichEdit.
			var insertion = editor.Document.GetRange(start, start).CharacterFormat;
			double fontSize = insertion.Size > 0 ? insertion.Size : spec.FontSize;
			string fontFamily = AnnotationTypeface.Family(string.IsNullOrWhiteSpace(insertion.Name) ? spec.FontFamily : insertion.Name);
			WeTypeAnnotationLayout ReadLayout()
			{
				double scale = DrawingPixelsPerPoint;
				return new(Math.Max(1, (int)Math.Round(fontSize * scale)),
					(int)Math.Round(FormattedTextOutlineProvider.TextInset * scale), _inlineAlignment is 1 or 2 ? _inlineAlignment : 0,
					editor.TextWrapping == TextWrapping.Wrap);
			}
			var layout = ReadLayout();
			RectInt32 previous = StaAnnotationBounds(bounds, layout);
			WeTypeStaEdit? host = null;
			bool nativeReady = false, capturing = false;
			int request = 0;
			bool IsActiveSession() => nativeReady && CurrentDraft() && ReferenceEquals(_staAnnotationInput, host);
			async void RefreshPageBackground()
			{
				if (!IsActiveSession()) return;
				request++;
				if (capturing) return;
				capturing = true;
				try
				{
					int generation;
					do
					{
						generation = request;
						// A freshly laid out callout can precede the viewport's first usable frame.
						// Only retry the initial capture, and never deliver a stale editor position.
						for (int attempt = 0; IsActiveSession() && generation == request; attempt++)
						{
							if (TryGetNativeTextBounds(Scroller, out _, out var viewport) &&
								await WeTypePageBackdrop.CaptureAsync(Scroller, viewport, previous) is { } captured)
							{
								if (IsActiveSession() && generation == request) host!.UpdateBackdrop(captured);
								break;
							}
							if (host!.BackdropPresented) break;
							if (attempt >= 2)
							{
								Logger.Warn("[ANNOT-IME] first page backdrop unavailable after layout");
								break;
							}
							await System.Threading.Tasks.Task.Delay(32);
						}
					} while (IsActiveSession() && generation != request);
				}
				catch (Exception ex)
				{
					Logger.Exception("Capture input editor page background", ex);
				}
				finally { capturing = false; }
			}
			void LayoutChanged(object? sender, object e)
			{
				if (!CurrentDraft() || !ReferenceEquals(_staAnnotationInput, host) ||
					!TryGetNativeTextBounds(editor, out _, out var current, localTop: -_inlineBaselineShiftDip)) return;
				var nextLayout = ReadLayout();
				var next = StaAnnotationBounds(current, nextLayout);
				if (previous.Equals(next) && nextLayout == layout) return;
				previous = next;
				layout = nextLayout;
				host?.UpdateBounds(next, nextLayout);
				RefreshPageBackground();
			}
			void StaClosed(NativeImeEditResult result)
			{
				editor.LayoutUpdated -= LayoutChanged;
				bool shown = host?.BackdropPresented == true;
				nativeReady = false;
				if (!ReferenceEquals(_staAnnotationInput, host)) return;
				editor.Opacity = 1;
				_staAnnotationNeedsFocus = true;
				if (!string.Equals(_staAnnotationSyncedText, GetInlineText(), StringComparison.Ordinal))
					result = result with { Reason = NativeImeCloseReason.Discard };
				_staAnnotationSyncedText = null;
				OnClosed(result);
				if (!shown && CurrentDraft() && GetForegroundWindow() == owner)
				{
					Logger.Info("[ANNOT-IME] desktop editor closed before its first frame");
					QueueInlineTextFocus(editor, FocusState.Programmatic);
				}
			}
			_staAnnotationSyncedText = text;
			host = WeTypeStaEdit.TryOpen(owner, previous, nativeText, nativeStart, nativeLength,
				StaClosed, v =>
				{
					if (!ReferenceEquals(_staAnnotationInput, host) || !CurrentDraft()) return;
					if (!string.Equals(_staAnnotationSyncedText, GetInlineText(), StringComparison.Ordinal)) { host?.Discard(); return; }
					CopyBack(v);
					_staAnnotationSyncedText = GetInlineText();
				},
				multiline: true, keepTextOnEscape: true, fontFamily: fontFamily,
				textColorRef: inkRef, backgroundColorRef: paperRef, annotationLayout: layout, ready: active =>
				{
					if (!active || host == null || !CurrentDraft() || !ReferenceEquals(_staAnnotationInput, host)) return;
					nativeReady = true;
					Logger.Info("[ANNOT-IME] WeType desktop editor ready");
					_observeWeTypeBackdropStartForProbe?.Invoke(host);
					// The EDIT can already receive IME messages. Its first paint waits for this capture.
					editor.Opacity = 0;
					RefreshPageBackground();
				});
			_staAnnotationInput = host;
			if (host != null) editor.LayoutUpdated += LayoutChanged;
			return;
		}
		_nativeAnnotationInput = NativeImeEdit.TryShow(owner, bounds, nativeText, nativeStart, nativeLength,
			OnClosed, multiline: true, keepTextOnEscape: true, changed: CopyBack, useChildWindow: true, wrap: editor.TextWrapping == TextWrapping.Wrap);
		if (_nativeAnnotationInput != null)
			Logger.Info("[ANNOT-IME] using native edit for WeType");
	}

	// Leave room for an uncommitted pinyin syllable even when the annotation is still empty.
	private static RectInt32 StaAnnotationBounds(RectInt32 bounds, WeTypeAnnotationLayout layout)
	{
		// Give the last glyph and caret room when the native font advances round up at this DPI.
		int extra = layout.Wrap ? 0 : Math.Max(Math.Max(3, layout.FontHeight / 2), Math.Clamp(layout.FontHeight * 4, 48, 160) - bounds.Width);
		bounds.X -= (int)Math.Round(extra * (layout.Alignment / 2.0));
		bounds.Width += extra;
		bounds.Height = Math.Max(bounds.Height, layout.FontHeight + 2 * layout.Inset + 2);
		return bounds;
	}

	private void FinishNativeAnnotationInput()
	{
		_annotationUsesIndependentInput = false;
		_nativeAnnotationReturnPoint = null;
		_nativeAnnotationInputPoll?.Stop();
		_nativeAnnotationInputPoll = null;
		var independent = _staAnnotationInput;
		_staAnnotationInput = null;
		if (independent != null && _inlineTextEditor != null) _inlineTextEditor.Opacity = 1;
		var committed = independent?.CloseAndReadCommitted();
		if (committed is { } value && _inlineTextEditor is { } editor && _staAnnotationSyncedText == GetInlineText())
			ApplyNativeAnnotationText(editor, value);
		_staAnnotationSyncedText = null;
		var input = _nativeAnnotationInput;
		_nativeAnnotationInput = null;
		input?.FlushAndClose();
	}

	private void ApplyNativeAnnotationText(RichEditBox editor, NativeImeEditResult value)
	{
		string before = GetInlineText();
		string after = value.Text.Replace("\r\n", "\n").Replace('\r', '\n');
		if (!string.Equals(before, after, StringComparison.Ordinal))
		{
			// Replace the changed range so existing character formats survive outside the edit.
			int prefix = 0;
			while (prefix < before.Length && prefix < after.Length && before[prefix] == after[prefix])
				prefix++;
			if (prefix > 0 && prefix < before.Length && char.IsLowSurrogate(before[prefix]))
				prefix--;
			int oldEnd = before.Length;
			int newEnd = after.Length;
			while (oldEnd > prefix && newEnd > prefix && before[oldEnd - 1] == after[newEnd - 1])
			{
				oldEnd--;
				newEnd--;
			}
			if (oldEnd < before.Length && char.IsLowSurrogate(before[oldEnd]))
			{
				oldEnd++;
				newEnd++;
			}
			editor.Document.GetRange(prefix, oldEnd).Text = after[prefix..newEnd].Replace('\n', '\r');
		}

		int start = RichAnnotationPosition(value.Text, value.SelectionStart);
		int end = RichAnnotationPosition(value.Text, value.SelectionStart + value.SelectionLength);
		editor.Document.Selection.SetRange(start, end);
	}

	private static void SetInlineRunTypeface(Microsoft.UI.Text.ITextRange range, string family, double size)
	{
		var format = range.CharacterFormat;
		format.Name = family;
		format.FontStretch = Windows.UI.Text.FontStretch.Normal;
		format.Size = (float)size;
		range.CharacterFormat = format;
	}

	private static int NativeAnnotationPosition(string text, int richPosition)
	{
		int position = richPosition;
		for (int index = 0; index < richPosition; index++)
			if (text[index] == '\n') position++;
		return position;
	}

	private static int RichAnnotationPosition(string text, int nativePosition)
	{
		int position = nativePosition;
		for (int index = 1; index < nativePosition; index++)
			if (text[index - 1] == '\r' && text[index] == '\n') position--;
		return position;
	}
}
