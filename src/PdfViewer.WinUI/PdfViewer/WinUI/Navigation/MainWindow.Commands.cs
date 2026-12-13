using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;
using Windows.System;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private void RunWindowCommand(Func<Task> execute, [CallerMemberName] string source = "")
	{
		if (_shutdownRequested)
			return;

		var session = _book.Active;
		var document = session?.Doc;
		UiCommand.Start(execute, error =>
		{
			if (!_shutdownRequested && session == _book.Active && document == session?.Doc &&
				document?.IsDisposed != true && RootGrid.IsLoaded)
				TxtStatus.Text = UiText.L("操作未完成：") + error.Message;
		}, source);
	}

	private void InitializeClipboardShortcuts()
	{
		// The grid and text editors own their native shortcuts. The annotation list has a
		// separate non-grid route, but both routes use the same command implementations.
		AnnoListPanel.NonGridClipboardKey = key =>
		{
			if (ClipboardTextFocus() || DialogHost.IsOpen)
				return false;

			switch (key)
			{
				case VirtualKey.X when CanCutAnnotations(fromList: true):
					RunWindowCommand(() => CutAnnotationsAsync(fromList: true));
					return true;
				case VirtualKey.C:
					RunWindowCommand(() => CopyAnnotationsAsync(fromList: true));
					return true;
				case VirtualKey.V:
					RunWindowCommand(() => PasteAnnotationsAsync());
					return true;
				default:
					return false;
			}
		};

		AddControlShortcut(RootGrid, VirtualKey.C, shift: false, () => TryClipboard(VirtualKey.C));
		AddControlShortcut(RootGrid, VirtualKey.V, shift: false, () => TryClipboard(VirtualKey.V));
		AddControlShortcut(AnnoListPanel, VirtualKey.V, shift: true, TryPasteInPlaceShortcut);
		AddControlShortcut(RootGrid, VirtualKey.V, shift: true, TryPasteInPlaceShortcut);

		bool TryClipboard(VirtualKey key)
		{
			if (DrawingTableView.TryFocusedClipboard(RootGrid.XamlRoot, key) ||
				(key == VirtualKey.C && TryCopyDrawingReviewText()))
				return true;
			if (ClipboardTextFocus() || DialogHost.IsOpen)
				return false;

			if (key == VirtualKey.C)
				RunWindowCommand(() => CopyContextAsync());
			else
				RunWindowCommand(() => PasteAnnotationsAsync());
			return true;
		}
	}

	private bool TryPasteInPlaceShortcut()
	{
		if (ClipboardTextFocus() || DialogHost.IsOpen)
			return false;
		RunWindowCommand(() => PasteAnnotationsAsync(originalPosition: true));
		return true;
	}

	private void InitializeSaveShortcuts()
	{
		AddControlShortcut(RootGrid, VirtualKey.S, shift: false, () => Save(saveAs: false));
		AddControlShortcut(RootGrid, VirtualKey.S, shift: true, () => Save(saveAs: true));

		bool Save(bool saveAs)
		{
			if (DialogHost.IsOpen)
				return false;
			RunWindowCommand(() => SaveCurrentPdfAsync(saveAs: saveAs), saveAs ? "KEYBOARD-SAVE-AS" : "KEYBOARD-SAVE");
			return true;
		}
	}

	private static void AddControlShortcut(UIElement owner, VirtualKey key, bool shift, Func<bool> handle)
	{
		var accelerator = new KeyboardAccelerator
		{
			Key = key,
			Modifiers = VirtualKeyModifiers.Control | (shift ? VirtualKeyModifiers.Shift : VirtualKeyModifiers.None)
		};
		accelerator.Invoked += (_, args) =>
		{
			if (handle())
				args.Handled = true;
		};
		owner.KeyboardAccelerators.Add(accelerator);
	}
}
