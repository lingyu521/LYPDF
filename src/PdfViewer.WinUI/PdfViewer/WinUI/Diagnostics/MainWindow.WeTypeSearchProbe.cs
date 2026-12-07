using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private Action<NativeImeEditResult>? _findProbeClosed;

	private async Task RunWeTypeSearchLiveProbeAsync(string directory)
	{
		string resultPath = Path.Combine(directory, "wetype-search-live-result.json");
		string statePath = Path.Combine(directory, "wetype-search-live-state.json");
		bool escape = Environment.GetEnvironmentVariable("LYPDF_WETYPE_SEARCH_ACTION") == "Escape";
		bool usedSta = false, searchInvoked = false, selectionRestored = false;
		string? finalReason = null, finalText = null;
		int finalStart = -1, finalLength = -1;
		try
		{
			RegionCheck(string.Equals(Path.GetDirectoryName(_doc.FilePath), Path.TrimEndingDirectorySeparator(directory), StringComparison.OrdinalIgnoreCase),
				"search probe requires its private PDF");
			const string initial = "原词";
			TxtFind.Text = initial;
			TxtFind.SelectAll();
			_findProbeClosed = result =>
			{
				finalReason = result.Reason.ToString();
				finalText = TxtFind.Text;
				finalStart = TxtFind.SelectionStart;
				finalLength = TxtFind.SelectionLength;
			};
			RegionCheck(TxtFind.Focus(FocusState.Programmatic), "focus the search field");
			TxtFind.SelectAll();
			nint owner = WindowNative.GetWindowHandle(this);
			uint uiThread = GetTestImeWindowProcess(owner, out _);
			File.WriteAllText(Path.Combine(directory, "wetype-search-live-ready.json"), JsonSerializer.Serialize(new {
				Pid = Environment.ProcessId, OwnerHwnd = owner.ToInt64(), UiThreadId = uiThread, RequestedEditor = "sta",
				SearchAction = escape ? "Escape" : "Submit", InitialText = initial, InitialStart = TxtFind.SelectionStart,
				InitialLength = TxtFind.SelectionLength, ActiveWeType = WeTypeInputProfile.IsActive()
			}));
			long deadline = Environment.TickCount64 + 120000;
			string? priorState = null;
			while (finalReason == null && Environment.TickCount64 < deadline)
			{
				var sta = _staFindInput;
				nint popup = sta?.WindowHwnd ?? 0, edit = sta?.EditorHwnd ?? 0;
				uint thread = GetTestImeWindowProcess(edit, out uint editPid);
				uint popupThread = GetTestImeWindowProcess(popup, out uint popupPid);
				nint popupOwner = popup == 0 ? 0 : GetProbeImeOwner(popup, 4);
				bool detached = popup != 0 && edit != 0 && thread != 0 && popupThread == thread && thread != uiThread &&
					editPid == Environment.ProcessId && popupPid == editPid && popupOwner == 0 && GetProbeImeRoot(edit, 2) == popup;
				bool foreground = detached && GetForegroundWindow() == popup;
				bool focused = foreground && ProbeThreadFocus(thread) == edit;
				usedSta |= focused && sta?.ActiveWeType == true;
				string state = JsonSerializer.Serialize(new { ActiveWeType = sta?.ActiveWeType == true, Foreground = foreground,
					EditorFocused = focused, Native = detached, Sta = detached, DetachedTopLevel = detached,
					PopupOwnerHwnd = popupOwner.ToInt64(), PopupHwnd = popup.ToInt64(), EditorHwnd = edit.ToInt64(),
					EditorThreadId = thread, UiThreadId = uiThread, Composing = sta?.Composing, DraftText = sta?.ReadSnapshot().Text ?? TxtFind.Text });
				if (state != priorState)
				{
					File.WriteAllText(statePath + ".tmp", state);
					File.Move(statePath + ".tmp", statePath, true);
					priorState = state;
				}
				await Task.Delay(60);
			}
			RegionCheck(usedSta && finalReason != null, "search editor ran with real WeType and completed the requested action");
			if (!escape)
				await RegionWaitAsync(() => _documentFindRequestedQuery == "你好" || _documentFindQuery == "你好", "Enter launched document search");
			searchInvoked = _documentFindRequestedQuery == "你好" || _documentFindQuery == "你好";
			selectionRestored = escape ? finalStart == 0 && finalLength == initial.Length : finalStart == 2 && finalLength == 0;
			RegionCheck(finalReason == (escape ? "Escape" : "Submit") && finalText == (escape ? initial : "你好") &&
				selectionRestored && searchInvoked != escape, "search text, original/caret selection and submit behavior");
			File.WriteAllText(resultPath, JsonSerializer.Serialize(new { Passed = true, UsedSta = usedSta, SearchInvoked = searchInvoked,
				ExpectedActionCompleted = true, Reason = finalReason, Text = finalText, SelectionStart = finalStart, SelectionLength = finalLength }));
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			File.WriteAllText(resultPath, JsonSerializer.Serialize(new { Passed = false, UsedSta = usedSta, SearchInvoked = searchInvoked,
				ExpectedActionCompleted = false, Reason = finalReason, Text = finalText, SelectionStart = finalStart, SelectionLength = finalLength, Error = error.ToString() }));
			Environment.Exit(1);
		}
		finally { _findProbeClosed = null; }
	}

	private async Task RunWeTypeSearchProbeAsync(string directory)
	{
		string result = Path.Combine(directory, "wetype-search.json");
		try
		{
			RegionCheck(TxtFind.Focus(FocusState.Programmatic), "focus the search control");
			TryOpenNativeFindInput(forceProfileForProbe: true);
			await RegionWaitAsync(() => _nativeFindOpen && OwnImeEditor() != 0, "Win32 search editor opened");
			RegionCheck(SetTestImeText(OwnImeEditor(), "工程图"), "set native editor text");
			SendTestImeKey(OwnImeEditor(), 0x0100, 13, 0);
			await RegionWaitAsync(() => !_nativeFindOpen && TxtFind.Text == "工程图", "native Enter transferred search text");

			RegionCheck(TxtFind.Focus(FocusState.Programmatic), "return to the search control");
			TryOpenNativeFindInput(forceProfileForProbe: true);
			await RegionWaitAsync(() => _nativeFindOpen && OwnImeEditor() != 0, "Win32 search editor reopened");
			RegionCheck(SetTestImeText(OwnImeEditor(), "应取消"), "set cancel sample text");
			SendTestImeKey(OwnImeEditor(), 0x0100, 27, 0);
			await RegionWaitAsync(() => !_nativeFindOpen && TxtFind.Text == "工程图", "native Escape preserved prior search text");
			File.WriteAllText(result, JsonSerializer.Serialize(new { Passed = true, NativeSearchControl = true, TextCommitted = true,
				EscapeRestoresText = true, ThirdPartyCandidateObserved = false }));
			Environment.Exit(0);
		}
		catch (Exception error)
		{
			File.WriteAllText(result, JsonSerializer.Serialize(new { Passed = false, Error = error.ToString() }));
			Environment.Exit(1);
		}
	}

	private nint OwnImeEditor()
	{
		nint popup = FindTestImeChild(WindowNative.GetWindowHandle(this), 0, "Static", NativeImeEdit.PopupTitle);
		if (popup == 0)
			popup = FindTestImeWindow(null, NativeImeEdit.PopupTitle);
		if (popup == 0 || GetTestImeWindowProcess(popup, out uint pid) == 0 || pid != Environment.ProcessId)
			return 0;
		return FindTestImeChild(popup, 0, "Edit", null);
	}

	[DllImport("user32.dll", EntryPoint = "FindWindowW", CharSet = CharSet.Unicode, ExactSpelling = true)]
	private static extern nint FindTestImeWindow(string? className, string? title);

	[DllImport("user32.dll", EntryPoint = "FindWindowExW", CharSet = CharSet.Unicode, ExactSpelling = true)]
	private static extern nint FindTestImeChild(nint parent, nint childAfter, string? className, string? title);

	[DllImport("user32.dll", EntryPoint = "GetWindowThreadProcessId", ExactSpelling = true)]
	private static extern uint GetTestImeWindowProcess(nint window, out uint processId);

	[DllImport("user32.dll", EntryPoint = "SetWindowTextW", CharSet = CharSet.Unicode, ExactSpelling = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool SetTestImeText(nint window, string text);

	[DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
	private static extern nint SendTestImeKey(nint window, uint message, nuint wParam, nint lParam);
}
