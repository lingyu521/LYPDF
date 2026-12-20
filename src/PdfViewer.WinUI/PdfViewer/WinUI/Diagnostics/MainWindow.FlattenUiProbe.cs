// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;
using Windows.Foundation;
using WinRT.Interop;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task CheckFlattenUiAsync(string directory, string path, Action<bool,string> check,
		Func<string,Task<ContentDialog>> find)
	{
		bool pointer = Environment.GetEnvironmentVariable("LYPDF_FLATTEN_POINTER") == "1";
		int theme = CmbTheme.SelectedIndex;
		string language = UiText.CurrentLanguage;
		var fixture = _annotsByPage[0].ToList();
		var paths = Enumerable.Range(1, 8).Select(i => Path.Combine(directory,
			$"document-{i:00}-extended-drawing-name-for-truncation-and-scrolling.pdf")).ToArray();
		foreach (var file in paths) File.Copy(path, file);
		try
		{
			// Keep the engine busy so opening and cancelling the progress state are deterministic.
			using (await PdfiumGate.EnterAsync())
			{
				var pending = new FlattenPanel(this, FlattenScope.Page);
				var opened = pending.ShowAsync();
				var waiting = await find("flattenPage");
				check(!waiting.IsPrimaryButtonEnabled && pending._rows.Count == 0, "preflight opens before engine is available");
				await ClickDocumentProbeDialogAsync(() => waiting, "CloseButton");
				await opened.WaitAsync(TimeSpan.FromSeconds(6));
				check(pending._rows.Count == 0, "preflight stop cancels the queued read");
			}
			foreach (int i in Enumerable.Range(1, 25))
				_annotsByPage[0].Add(new() { Id = $"test-{i}", Type = "line", Author = $"Review {i:00}",
					Pts = [new(i, 100), new(i, 125)] });
			foreach (int choice in new[] { 1, 2, 3 })
			foreach (string locale in new[] { "zh-CN", "en-US" })
			{
				UiText.Initialize(locale);
				ApplyThemeSelection(choice);
				ApplyUiTheme();
				await Task.Delay(120);
				string prefix = $"{locale}-{choice}-";
				var externalGroup = FlattenLabel("revu");
				check(externalGroup.Category == FlattenLabel("group").Category &&
					externalGroup.Label == (locale == "zh-CN" ? "外部批注组" : "External markup group"),
					prefix + "external group filter label and category");
				var panel = new FlattenPanel(this, choice == 2 ? FlattenScope.Page : FlattenScope.Document);
				var show = panel.ShowAsync();
				var dialog = await find(choice == 2 ? "flattenPage" : "flattenDocument");
				await RegionWaitAsync(() => panel._rows.Count == 1, "ready single");
				await Settle();
				var size = MovableDialog.Ensure(dialog);
				T Element<T>(string tag) where T : FrameworkElement => TypographyVisuals(dialog).OfType<T>().First(e => Equals(e.Tag, tag));
				async Task Shot(string name)
				{
					await Settle();
					await CaptureDialogAsync(size.Surface!, Path.Combine(directory, prefix + name + ".png"));
				}
				void Bounds()
				{
					var summary = Element<TextBlock>("flatSummary");
					var primary = TypographyVisuals(dialog).OfType<Button>().First(b => b.Name == "PrimaryButton");
					var surface = size.Surface!;
					double bottom = summary.TransformToVisual(surface).TransformPoint(default).Y + summary.ActualHeight;
					double y = primary.TransformToVisual(surface).TransformPoint(default).Y;
					check(bottom <= y && y + primary.ActualHeight <= surface.ActualHeight + 1 &&
						primary.ActualWidth > 0 && size.ResizeHandles.Count == 8, prefix + "summary and actions in bounds");
				}
				Bounds();
				await Shot("single");
				if (pointer && locale == "zh-CN" && choice != 3)
				{
					await VerifyFlattenPointerAsync(dialog, check);
					Bounds();
				}
				var scroll = Element<ScrollViewer>("flatAuthorScroll");
				scroll.ChangeView(null, scroll.ScrollableHeight, null, true);
				await Settle();
				var box = Element<CheckBox>("flatAuthor:Review 25");
				var actual = box.TransformToVisual(scroll).TransformBounds(new Rect(0,0,box.ActualWidth,box.ActualHeight));
				check(scroll.ScrollableHeight > 0 && actual.Bottom <= scroll.ActualHeight + 1 && actual.Right <= scroll.ActualWidth - 23,
					prefix + "last author above bottom with scrollbar clearance");
				box.Focus(FocusState.Keyboard);
				await Settle();
				double offset = scroll.VerticalOffset;
				int previous = panel._rows[0].Selected.Length;
				((IToggleProvider)new CheckBoxAutomationPeer(box).GetPattern(PatternInterface.Toggle)).Toggle();
				await Settle();
				check(ReferenceEquals(box, Element<CheckBox>("flatAuthor:Review 25")) && Math.Abs(scroll.VerticalOffset - offset) < 1 &&
					box.FocusState != FocusState.Unfocused && panel._rows[0].Selected.Length == previous - 1, prefix + "selection preserves focus and scroll");
				var search = Element<TextBox>("flatAuthorSearch");
				search.Text = "Review 12";
				await RegionWaitAsync(() => TypographyVisuals(dialog).OfType<CheckBox>().Count(c =>
					c.Tag is string key && key.StartsWith("flatAuthor:", StringComparison.Ordinal)) == 1,
					prefix + "search result displayed");
				InvokeRegionButton(Element<Button>("flatAuthorClear"));
				await RegionWaitAsync(() => panel._rows[0].Selected.Length == previous - 2, prefix + "wait for Clear command");
				check(panel._rows[0].Selected.Length == previous - 2, prefix + "clear only visible results");
				InvokeRegionButton(Element<Button>("flatAuthorAll"));
				await RegionWaitAsync(() => panel._rows[0].Selected.Length == previous - 1, prefix + "wait for All command");
				check(panel._rows[0].Selected.Length == previous - 1, prefix + "select visible only");
				InvokeRegionButton(Element<Button>("flatAuthorInvert"));
				await RegionWaitAsync(() => panel._rows[0].Selected.Length == previous - 2, prefix + "wait for Invert command");
				check(panel._rows[0].Selected.Length == previous - 2, prefix + "invert only visible results");
				InvokeRegionButton(Element<Button>("flatAuthorInvert"));
				await RegionWaitAsync(() => panel._rows[0].Selected.Length == previous - 1, prefix + "wait for Invert command");
				search.Text = "no-such-author";
				await RegionWaitAsync(() => !TypographyVisuals(dialog).OfType<CheckBox>().Any(c =>
					c.Tag is string key && key.StartsWith("flatAuthor:", StringComparison.Ordinal)),
					prefix + "empty search result displayed");
				check(!Element<Button>("flatAuthorAll").IsEnabled && panel._rows[0].Selected.Length == previous - 1, prefix + "empty search preserves selection");
				search.Text = "";
				await RegionWaitAsync(() => TypographyVisuals(dialog).OfType<CheckBox>().Any(c =>
					Equals(c.Tag,"flatAuthor:Review 25")), prefix + "full list restored");
				InvokeRegionButton(Element<Button>("flatDetails"));
				await Settle();
				check(Element<ListView>("flatPreview").Items.Count > 20 && Element<TextBlock>("flatDetailPage").Text == "1", prefix + "details list and page column");
				if (choice == 3) await Shot("details");
				InvokeRegionButton(Element<Button>("flatDetails"));
				await Settle();
				check(Element<CheckBox>("flatAuthor:Review 25").IsChecked == false, prefix + "return retains filters");
				dialog.Hide();
				await show;

				panel = new FlattenPanel(this, FlattenScope.Batch);
				show = panel.ShowAsync();
				dialog = await find("flattenBatch");
				size = MovableDialog.Ensure(dialog);
				if (choice == 3) await Shot("empty");
				check(!dialog.IsPrimaryButtonEnabled, prefix + "empty batch");
				await panel.CollectAsync(() => Task.FromResult(paths.Prepend(path)));
				await Settle();
				var fileScroll = Element<ScrollViewer>("flatFiles");
				fileScroll.ChangeView(null, fileScroll.ScrollableHeight, null, true);
				await Settle();
				var last = panel._rows.Last();
				var remove = last.Remove!;
				var rc = remove.TransformToVisual(fileScroll).TransformBounds(new Rect(0,0,remove.ActualWidth,remove.ActualHeight));
				check(fileScroll.ScrollableHeight > 0 && rc.Right < fileScroll.ActualWidth - 22 && rc.Bottom <= fileScroll.ActualHeight + 1,
					prefix + "last remove command is reachable");
				last.RangeInput!.Text = "1-9";
				check(last.Invalid && !dialog.IsPrimaryButtonEnabled, prefix + "invalid range blocks output");
				await Shot("batch");
				last.RangeInput.Text = "1";
				InvokeRegionButton(remove);
				await RegionWaitAsync(() => panel._rows.Count == 8, prefix + "wait for removal");
				await Settle();
				check(panel._rows.Count == 8 && dialog.IsPrimaryButtonEnabled, prefix + "remove row leaves a working table");
				InvokeRegionButton(Element<Button>("flatDetails"));
				await Settle();
				check(Element<ListView>("flatPreview").Items.Count > 25, prefix + "batch detail rows");
				if (choice == 3) await Shot("batch-details");
				InvokeRegionButton(Element<Button>("flatDetails"));
				await Settle();
				if (pointer && locale == "zh-CN" && choice == 3)
				{
					await VerifyFlattenPointerAsync(dialog, check);
					Bounds();
				}
				var bounds = size.Bounds;
				size.BeginResize(default, MovableDialog.ResizeEdges.Right | MovableDialog.ResizeEdges.Bottom);
				size.Move(new Point(482 - bounds.Width, 490 - bounds.Height));
				size.End();
				await Settle();
				Bounds();
				check(size.Bounds.Width < 560 && panel._rows[0].RangeInput!.ActualWidth > 60, prefix + "narrow page range remains usable");
				await Shot("narrow");
				var tab = Element<ToggleButton>("flatSection1");
				((IToggleProvider)new ToggleButtonAutomationPeer(tab).GetPattern(PatternInterface.Toggle)).Toggle();
				await Settle();
				check(Element<Grid>("flatKindPanel").Visibility == Visibility.Visible && Element<ScrollViewer>("flatKindScroll").ActualHeight > 45, prefix + "compact type panel");
				if (choice == 3) await Shot("narrow-types");
				size.BeginResize(default, MovableDialog.ResizeEdges.Right | MovableDialog.ResizeEdges.Bottom);
				size.Move(new Point(bounds.Width - size.Bounds.Width, bounds.Height - size.Bounds.Height));
				size.End();
				await Settle();
				Bounds();
				check(panel._rows.Count == 8 && panel._rows[0].RangeInput!.ActualWidth > 70, prefix + "wide table restored");
				dialog.Hide();
				await show;
			}
		}
		finally
		{
			UiText.Initialize(language);
			ApplyThemeSelection(theme);
			ApplyUiTheme();
			_annotsByPage[0] = fixture;
		}

		async Task Settle()
		{
			await Task.Delay(95);
			RootGrid.UpdateLayout();
		}
	}

	[System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetSystemMetrics")]
	private static extern int FlattenScreenMetric(int index);

	// Explicit foreground-only test. Reuse the same Win32 input path as the zoom test.
	private async Task VerifyFlattenPointerAsync(ContentDialog dialog, Action<bool,string> check)
	{
		nint window = WindowNative.GetWindowHandle(this);
		var state = MovableDialog.Ensure(dialog);
		var presenter = AppWindow.Presenter as Microsoft.UI.Windowing.OverlappedPresenter;
		bool pinned = presenter?.IsAlwaysOnTop == true;
		try
		{
			AppWindow.Show();
			if (presenter != null) presenter.IsAlwaysOnTop = true;
			BringToFront();
			await Task.Delay(250);
			var original = state.Bounds;
			await Drag((FrameworkElement)dialog.Title, 18, 0);
			check(state.Bounds.X > original.X + 8 && !state.Dragging, $"{dialog.Tag} title pointer drag dx={state.Bounds.X-original.X:0.#} released={!state.Dragging}");
			var before = state.Bounds;
			await Drag(state.ResizeHandles[7], -56, -32);
			check(state.PointerResizeStarts > 0 && state.PointerResizeMoves > 0 && !state.Resizing &&
				state.Bounds.Width < before.Width - 25 && state.Bounds.Height < before.Height - 12, $"{dialog.Tag} pointer corner resize {state.PointerResizeStarts}/{state.PointerResizeMoves} dw={state.Bounds.Width-before.Width:0.#} dh={state.Bounds.Height-before.Height:0.#}");
		}
		finally
		{
			if (presenter != null) presenter.IsAlwaysOnTop = pinned;
		}

		async Task Drag(FrameworkElement handle, int dx, int dy)
		{
			double scale = handle.XamlRoot.RasterizationScale;
			Point p = handle.TransformToVisual(null).TransformPoint(new Point(handle.ActualWidth / 2, handle.ActualHeight / 2));
			var at = new ProbeScreenPoint { X = (int)Math.Round(p.X * scale), Y = (int)Math.Round(p.Y * scale) };
			bool OnTarget() => ProbeGetAncestor(ProbeWindowFromPoint(at), 2) == window;
			bool Stationary() => ProbeGetCursorPos(out var now) && now.X == at.X && now.Y == at.Y;
			RegionCheck(ProbeClientToScreen(window, ref at), "dialog screen coordinates");
			await RegionWaitAsync(OnTarget, $"isolated dialog handle {handle.Name} ({at.X}, {at.Y}), visible={AppWindow.IsVisible}, foreground={GetForegroundWindow()==window}, hit={ProbeGetAncestor(ProbeWindowFromPoint(at),2)==window}, pinned={presenter?.IsAlwaysOnTop}");
			RegionCheck(ProbeGetCursorPos(out var initial), "cursor position");
			var start = at;
			try
			{
				RegionCheck(ProbeSetCursorPos(at.X, at.Y), "place cursor on drag handle");
				await Task.Delay(70);
				RegionCheck(Stationary() && OnTarget() &&
					!Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.LeftButton)
						.HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down), "pointer ready for drag");
				ProbeMouseEvent(0x0002, 0, 0, 0, 0);
				try
				{
					for (int step = 1; step <= 4; step++)
					{
						await Task.Delay(45);
						RegionCheck(GetForegroundWindow() == window && Stationary() && OnTarget() && state.Dragging, "dialog captured drag");
						at.X = start.X + (int)Math.Round(scale * dx * step / 4);
						at.Y = start.Y + (int)Math.Round(scale * dy * step / 4);
						// Send real absolute pointer motion on the virtual desktop, including secondary monitors.
						uint Axis(int pixel, int origin, int extent) => (uint)Math.Clamp(
							(int)((pixel - FlattenScreenMetric(origin) + 0.5) * 65536 / FlattenScreenMetric(extent)), 0, 65535);
						ProbeMouseEvent(0xC001, Axis(at.X, 76, 78), Axis(at.Y, 77, 79), 0, 0);
					}
					await Task.Delay(70);
				}
				finally { ProbeMouseEvent(0x0004, 0, 0, 0, 0); }
				await RegionWaitAsync(() => !state.Dragging, "pointer released before restoring cursor");
			}
			finally
			{
				if (Stationary()) ProbeSetCursorPos(initial.X, initial.Y);
			}
			await Task.Delay(150);
		}
	}
}
