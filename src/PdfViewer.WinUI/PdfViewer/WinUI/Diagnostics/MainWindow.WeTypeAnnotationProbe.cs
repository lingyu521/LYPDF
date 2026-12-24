using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using PdfViewer.Annotations;
using WinRT.Interop;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private Action<WeTypeStaEdit>? _observeWeTypeBackdropStartForProbe;

	private async Task RunWeTypeAnnotationProbeAsync(string directory, bool live)
	{
		string resultPath = Path.Combine(directory, live ? "wetype-live-result.json" : "wetype-annotation.json");
		AnnotSpec? spec = null;
		string kind = live ? Environment.GetEnvironmentVariable("LYPDF_WETYPE_ANNOTATION_KIND") ?? "Text" : "Text";
		bool usedNative = false;
		bool usedSta = false;
		bool backdropPresented = false;
		byte? initialNativeAlpha = null, paintedNativeAlpha = null;
		string requestedEditor = Environment.GetEnvironmentVariable("LYPDF_WETYPE_LIVE_EDITOR") ?? "native";
		bool committed = false, saved = false, reopened = false, textPreserved = false;
		bool activeProfileWhileFocused = false;
		string expected = Environment.GetEnvironmentVariable("LYPDF_WETYPE_EXPECTED_TEXT") ?? "你好";
		string blur = live ? Environment.GetEnvironmentVariable("LYPDF_WETYPE_BLUR_CASE") ?? "None" : "None";
		bool testBlur = blur is "CancelComposition" or "AfterSpace";
		const string seed = "原文";
		string? finishRequest = testBlur ? "wetype-blur-" + Guid.NewGuid().ToString("N") + ".request" : null;
		bool endRequested = false, seeded = false;
		System.Collections.Generic.List<TextFormatRun>? loadedRuns = null, beforeNativeEditRuns = null, reopenedRuns = null;
		long? finishedAt = null;
		try
		{
			if (live && requestedEditor == "sta")
				_observeWeTypeBackdropStartForProbe = host => initialNativeAlpha = ReadProbeWindowAlpha(host.WindowHwnd);
			string document = _doc.FilePath;
			RegionCheck(string.Equals(Path.GetDirectoryName(document), Path.TrimEndingDirectorySeparator(directory), StringComparison.OrdinalIgnoreCase),
				"probe must use a private PDF copy");
			if (live && Guid.TryParse(Environment.GetEnvironmentVariable("LYPDF_WETYPE_TEST_PROFILE"), out var profile))
			{
				// Test window only. Never register an IME or change desktop/default input preferences.
				AppWindow.Show();
				BringToFront();
				nint window = WindowNative.GetWindowHandle(this);
				await RegionWaitAsync(() => GetForegroundWindow() == window, "foreground test window");
				var layouts = new nint[GetTestKeyboardLayouts(0, null)];
				int count = GetTestKeyboardLayouts(layouts.Length, layouts);
				nint chinese = layouts.Take(count).FirstOrDefault(layout => ((long)layout & 0xFFFF) == 0x0804);
				RegionCheck(chinese != 0, "Simplified Chinese keyboard layout is already installed");
				int hr = WeTypeInputProfile.CarryToCurrentThread(new(0x0804, profile, chinese));
				await RegionWaitAsync(WeTypeInputProfile.IsActive, $"test thread WeType profile {hr:X8}");
				await WaitForTextProbeLayoutAsync();
			}
			spec = new AnnotSpec
			{
				Type = "text", Pts = [new(120, 145), new(310, 170)], Text = testBlur ? seed : live ? "" : "ABC DEF",
				FontFamily = "Microsoft YaHei", FontSize = 20, TextBoxWidth = 190,
				TextRuns = live ? null : [new(0, 3, "Arial", 20), new(4, 3, "Segoe UI", 24)]
			};
			if (testBlur)
			{
				RegionCheck(requestedEditor == "sta", "blur scenario requires the independent STA");
				expected = blur == "CancelComposition" ? seed : seed + "你好";
				BeginInlineText(spec);
				FinishInlineText();
				string seedId = spec.Id;
				RegionCheck(AnnotsHere.Contains(spec) && spec.Text == seed && await SaveCurrentPdfAsync() &&
					await OpenPdfAsync(document, forceReload: true), "save and reopen the seeded annotation");
				spec = AnnotsHere.Single(annot => annot.Id == seedId && annot.Type == "text" && annot.Text == seed);
				seeded = true;
			}
			if (kind == "Text")
				BeginInlineText(spec);
			else
			{
				RegionCheck(!testBlur && kind is "Arrow" or "Cloud" or "RectCloud", "new callout probe");
				SetContinuousReading(false);
				GoToFitPage(0);
				await WaitForTextProbeLayoutAsync();
				SetAnnotTool(kind == "Arrow" ? ArrowCalloutTool : kind == "Cloud" ? CloudCalloutTool : RectCloudCalloutTool);
				AnnotPointerPressed((55, 110));
				AnnotPointerReleased((55, 110));
				if (kind == "Cloud")
				{
					AnnotPointerPressed((135, 110));
					AnnotPointerPressed((135, 180));
					AnnotMultiPointFinish();
				}
				if (kind == "RectCloud") AnnotPointerPressed((135, 180));
				AnnotPointerPressed((210, 145));
				spec = _inlineTextSpec;
				RegionCheck(spec is { HasCallout: true } && _annotTool != null && !AnnotsHere.Contains(spec),
					"callout opened through its final placement point");
			}
			var editor = _inlineTextEditor;
			RegionCheck(editor != null, "open the annotation editor");
			await RegionWaitAsync(() => editor.IsLoaded && editor.ActualWidth > 10, "annotation editor layout");
			RegionCheck(editor.Height > 0 && editor.ActualHeight > 0, "empty editor has a first line before typing");
			if (kind == "Text" && _nativeAnnotationInput == null && _staAnnotationInput == null)
				editor.Focus(FocusState.Programmatic);
			usedNative = _nativeAnnotationInput != null;
			if (live)
			{
				nint owner = WindowNative.GetWindowHandle(this);
				uint uiThread = GetTestImeWindowProcess(owner, out _);
				File.WriteAllText(Path.Combine(directory, "wetype-live-ready.json"), JsonSerializer.Serialize(new
				{
					Pid = Environment.ProcessId, OwnerHwnd = owner.ToInt64(), UiThreadId = uiThread,
					ActiveWeType = WeTypeInputProfile.IsActive(), TsfActiveFlags = ReadTestTsfFlags(), AnnotationEditorOpen = true,
					RequestedEditor = requestedEditor, BlurCase = blur, FinishRequest = finishRequest, Seeded = seeded
				}));
				string statePath = Path.Combine(directory, "wetype-live-state.json");
				if (TryGetNativeTextBounds(Scroller, out _, out var view) &&
					TryGetNativeTextBounds(editor, out _, out var rect, localTop: -_inlineBaselineShiftDip))
				{
					File.WriteAllText(Path.Combine(directory, "wetype-input-area.json"), JsonSerializer.Serialize(new
					{
						X = rect.X - view.X, Y = rect.Y - view.Y, rect.Width, rect.Height,
						ViewWidth = view.Width, ViewHeight = view.Height, Kind = kind
					}));
				}
				string? lastState = null;
				long deadline = Environment.TickCount64 + 120000;
				while (_inlineTextEditor != null && Environment.TickCount64 < deadline)
				{
					var sta = _staAnnotationInput;
					nint popupHwnd = sta?.WindowHwnd ?? 0;
					nint editHwnd = sta?.EditorHwnd ?? 0;
					bool staNow = popupHwnd != 0 && editHwnd != 0;
					bool nativeNow = _nativeAnnotationInput != null || staNow;
					usedNative |= nativeNow;
					usedSta |= staNow;
					backdropPresented |= staNow && sta!.BackdropPresented;
					if (backdropPresented && staNow)
						paintedNativeAlpha ??= ReadProbeWindowAlpha(popupHwnd);
					uint editThread = 0;
					nint popupOwner = 0;
					bool detachedTopLevel = false;
					if (staNow)
					{
						editThread = GetTestImeWindowProcess(editHwnd, out uint editPid);
						uint popupThread = GetTestImeWindowProcess(popupHwnd, out uint popupPid);
						popupOwner = GetProbeImeOwner(popupHwnd, 4); // GW_OWNER
						detachedTopLevel = popupThread != 0 && popupThread == editThread && editThread != uiThread &&
							editPid == Environment.ProcessId && popupPid == editPid && popupOwner == 0 &&
							GetProbeImeRoot(editHwnd, 2) == popupHwnd;
					}
					else if (nativeNow)
					{
						editHwnd = OwnImeEditor();
						editThread = GetTestImeWindowProcess(editHwnd, out _);
					}
					bool hasForeground = GetForegroundWindow() == (staNow ? popupHwnd : owner);
					bool editorHasFocus = staNow ? detachedTopLevel && ProbeThreadFocus(editThread) == editHwnd :
						nativeNow ? editHwnd != 0 && ProbeThreadFocus(editThread) == editHwnd :
						editor.XamlRoot is { } root && ReferenceEquals(Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root), editor);
					bool activeWeType = staNow ? sta!.ActiveWeType : WeTypeInputProfile.IsActive();
					activeProfileWhileFocused |= hasForeground && editorHasFocus && activeWeType &&
						staNow == (requestedEditor == "sta") && nativeNow == (requestedEditor != "xaml");
					if (finishRequest != null && File.Exists(Path.Combine(directory, finishRequest)))
					{
						RegionCheck(staNow && editorHasFocus && hasForeground && activeWeType, "blur request still belongs to the focused test editor");
						endRequested = true;
						finishedAt = Environment.TickCount64;
						FinishInlineText(); // Same WinUI completion used when focus returns to the drawing.
						break;
					}
					var snapshot = staNow ? sta!.ReadSnapshot() : (NativeImeEditResult?)null;
					string state = JsonSerializer.Serialize(new { ActiveWeType = activeWeType, Foreground = hasForeground,
						EditorFocused = editorHasFocus, Native = nativeNow, Sta = staNow, DetachedTopLevel = detachedTopLevel,
						BackdropPresented = staNow && sta!.BackdropPresented,
						PopupOwnerHwnd = popupOwner.ToInt64(),
						PopupHwnd = popupHwnd.ToInt64(), EditorHwnd = editHwnd.ToInt64(), EditorThreadId = editThread, UiThreadId = uiThread,
						Composing = staNow ? sta!.Composing : _inlineTextIme?.IsActive,
						SelectionStart = snapshot?.SelectionStart ?? editor.Document.Selection.StartPosition,
						SelectionLength = snapshot?.SelectionLength ?? editor.Document.Selection.EndPosition - editor.Document.Selection.StartPosition,
						DraftText = snapshot?.Text ?? GetInlineText() });
					if (state != lastState)
					{
						File.WriteAllText(statePath + ".tmp", state);
						File.Move(statePath + ".tmp", statePath, true);
						lastState = state;
					}
					await Task.Delay(testBlur ? 5 : 75);
				}
				RegionCheck(_inlineTextEditor == null, "wait for the real input and Ctrl+Enter");
				RegionCheck(!testBlur || endRequested, "WinUI ended this edit through the dedicated blur request");
			}
			else
			{
				loadedRuns = ReadInlineRuns(GetInlineText());
				TryOpenNativeAnnotationInput(editor, forceProfileForProbe: true);
				await RegionWaitAsync(() => _nativeAnnotationInput != null && OwnImeEditor() != 0, "native annotation editor opened");
				usedNative = true;
				beforeNativeEditRuns = ReadInlineRuns(GetInlineText());
				RegionCheck(SetTestImeText(OwnImeEditor(), "ABC 中文\r\nDEF"), "set simulated multiline native input");
				FinishInlineText();
				RegionCheck(spec.Text == "ABC 中文\nDEF" && ProbeMixedAnnotationRuns(spec.TextRuns),
					"on close, synchronize the native editor and preserve existing formatted spans");
			}
			committed = AnnotsHere.Contains(spec) && _nativeAnnotationInput == null && _staAnnotationInput == null;
			RegionCheck(committed, "annotation committed and temporary HWND released");
			RegionCheck(kind == "Text" || (_annotTool == null && CursorModeNow == CursorMode.Select),
				"new callout returned to pointer");
			saved = await SaveCurrentPdfAsync();
			RegionCheck(saved, "save fixture PDF");
			reopened = await OpenPdfAsync(document, forceReload: true);
			RegionCheck(reopened, "reopen fixture PDF");
			var reopenedAnnotation = AnnotsHere.SingleOrDefault(annot => annot.Type == "text" && annot.Id == spec.Id);
			textPreserved = reopenedAnnotation?.Text == spec.Text && (kind == "Text" ||
				reopenedAnnotation?.Callout == spec.Callout && reopenedAnnotation.HasPolygonCloud == spec.HasPolygonCloud);
			RegionCheck(textPreserved, "saved annotation id and text reopen");
			if (!live)
			{
				reopenedRuns = reopenedAnnotation?.TextRuns;
				RegionCheck(ProbeMixedAnnotationRuns(reopenedRuns), "saved original and inserted font runs reopen");
			}
			if (live)
			{
				RegionCheck(activeProfileWhileFocused && usedNative == (requestedEditor != "xaml") &&
					usedSta == (requestedEditor == "sta"), "WeType and requested editor exercised");
				RegionCheck(requestedEditor != "sta" || (backdropPresented && initialNativeAlpha == 0 && paintedNativeAlpha == 255),
					$"native annotation editor reveals the prepared first frame (initial alpha={initialNativeAlpha}, painted alpha={paintedNativeAlpha})");
				RegionCheck(string.Equals(spec.Text, expected, StringComparison.Ordinal), "committed text equals expected Chinese");
			}
			File.WriteAllText(resultPath, JsonSerializer.Serialize(new { Passed = true, UsedNative = usedNative, UsedSta = usedSta, BackdropPresented = backdropPresented,
				InitialNativeAlpha = initialNativeAlpha, PaintedNativeAlpha = paintedNativeAlpha,
				ActiveWeTypeWhileFocused = activeProfileWhileFocused, AnnotationCommitted = committed, Text = spec.Text,
				BlurCase = blur, Seeded = seeded, FinishedFromUi = endRequested, FinishTick = finishedAt,
				Saved = saved, Reopened = reopened, SavedAndReopened = textPreserved,
				LoadedRuns = loadedRuns, BeforeNativeEditRuns = beforeNativeEditRuns, FinalRuns = live ? null : spec.TextRuns, ReopenedRuns = reopenedRuns }));
			_observeWeTypeBackdropStartForProbe = null;
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			_observeWeTypeBackdropStartForProbe = null;
			File.WriteAllText(resultPath, JsonSerializer.Serialize(new { Passed = false, UsedNative = usedNative, UsedSta = usedSta,
				BackdropPresented = backdropPresented, InitialNativeAlpha = initialNativeAlpha, PaintedNativeAlpha = paintedNativeAlpha,
				ActiveWeTypeWhileFocused = activeProfileWhileFocused, AnnotationCommitted = committed, Text = spec?.Text,
				BlurCase = blur, Seeded = seeded, FinishedFromUi = endRequested, FinishTick = finishedAt,
				Saved = saved, Reopened = reopened, SavedAndReopened = textPreserved, Runs = spec?.TextRuns,
				LoadedRuns = loadedRuns, BeforeNativeEditRuns = beforeNativeEditRuns, ReopenedRuns = reopenedRuns, Error = error.ToString() }));
			Environment.Exit(1);
		}
	}

	[DllImport("user32.dll", EntryPoint = "GetKeyboardLayoutList")]
	private static extern int GetTestKeyboardLayouts(int size, [Out] nint[]? layouts);

	private static byte? ReadProbeWindowAlpha(nint window) =>
		window != 0 && GetLayeredWindowAttributes(window, out _, out byte alpha, out uint flags) && (flags & 2) != 0 ? alpha : null;

	[DllImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool GetLayeredWindowAttributes(nint window, out uint color, out byte alpha, out uint flags);

	private static bool ProbeMixedAnnotationRuns(System.Collections.Generic.List<TextFormatRun>? runs) =>
		runs != null && runs.SequenceEqual(new TextFormatRun[] {
			new(0, 3, "Arial", 20), new(3, 4, "Microsoft YaHei", 20), new(7, 3, "Segoe UI", 24) });

	private static nint ProbeThreadFocus(uint thread)
	{
		var info = new ProbeImeThreadInfo { Size = (uint)Marshal.SizeOf<ProbeImeThreadInfo>() };
		return thread != 0 && GetProbeImeGuiThreadInfo(thread, ref info) ? info.Focus : 0;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct ProbeImeThreadInfo
	{
		public uint Size, Flags;
		public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
		public int Left, Top, Right, Bottom;
	}

	[DllImport("user32.dll", EntryPoint = "GetGUIThreadInfo", ExactSpelling = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool GetProbeImeGuiThreadInfo(uint thread, ref ProbeImeThreadInfo info);
	[DllImport("user32.dll", EntryPoint = "GetWindow", ExactSpelling = true)]
	private static extern nint GetProbeImeOwner(nint window, uint command);
	[DllImport("user32.dll", EntryPoint = "GetAncestor", ExactSpelling = true)]
	private static extern nint GetProbeImeRoot(nint window, uint flag);

	private static unsafe uint? ReadTestTsfFlags()
	{
		if (GetTestTsfThreadManager(out nint manager) != 0 || manager == 0)
			return null;
		try
		{
			Guid iid = new("3e90ade3-7594-4cb0-bb58-69628f5f458c");
			if (Marshal.QueryInterface(manager, in iid, out nint extended) != 0 || extended == 0)
				return null;
			try
			{
				var getFlags = (delegate* unmanaged[Stdcall]<nint, uint*, int>)(*(nint**)extended)[15]; // ITfThreadMgrEx::GetActiveFlags
				uint flags = 0;
				return getFlags(extended, &flags) == 0 ? flags : null;
			}
			finally { Marshal.Release(extended); }
		}
		finally { Marshal.Release(manager); }
	}

	[DllImport("msctf.dll", EntryPoint = "TF_GetThreadMgr", ExactSpelling = true)]
	private static extern int GetTestTsfThreadManager(out nint manager);
}
