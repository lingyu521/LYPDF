using System;
using System.Linq;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private WeTypeStaEdit? _draftFieldInput;

	// The detached desktop EDIT owns IME composition. Copy back confirmed text only,
	// before the dialog reads its fields, and never into another dialog or document.
	private Action<bool> AttachDraftInput(ContentDialog dialog, TextBox[] fields)
	{
		if (fields.Length == 0 || (Environment.GetCommandLineArgs().Any(a => a.StartsWith("--selftest",StringComparison.Ordinal)) &&
			Environment.GetEnvironmentVariable("LYPDF_WETYPE_DRAFT_LIVE_PROBE") != "1"))
			return _ => { };
		var session = _s;
		int page = _page;
		var compositions = fields.ToDictionary(b => b,b => new TextInputComposition(b));
		var timer = DispatcherQueue.CreateTimer();
		timer.Interval = TimeSpan.FromMilliseconds(150);
		bool disposed = false;
		TextBox? editing = null, waitForClick = null;
		string original = "";
		WeTypeStaEdit? active = null;
		RectInt32 previous = default;
		bool Current() => !disposed && !_shutdownRequested && _s == session && _page == page && dialog.IsLoaded;

		void Finish(NativeImeEditResult? value)
		{
			var field = editing;
			if (ReferenceEquals(_draftFieldInput,active)) _draftFieldInput = null;
			active = null;
			editing = null;
			waitForClick = field;
			if (!Current() || field == null || !field.IsLoaded || field.Text != original ||
				value is not { } result || result.Reason == NativeImeCloseReason.Discard) return;
			string text = result.Text.ReplaceLineEndings("\n");
			if (field.Text.ReplaceLineEndings("\n") != text) field.Text = text.ReplaceLineEndings("\r\n");
			int start = RichAnnotationPosition(result.Text, result.SelectionStart);
			int end = RichAnnotationPosition(result.Text, result.SelectionStart + result.SelectionLength);
			start = Math.Min(start,field.Text.Length);
			field.Select(start, Math.Clamp(end - start, 0, field.Text.Length - start));
			if (result.Reason == NativeImeCloseReason.Escape) dialog.Hide();
			else if (result.Reason is NativeImeCloseReason.NextField or NativeImeCloseReason.PreviousField)
			{
				field.Focus(FocusState.Keyboard);
				FocusManager.TryMoveFocus(result.Reason == NativeImeCloseReason.NextField
					? FocusNavigationDirection.Next : FocusNavigationDirection.Previous, new FindNextElementOptions { SearchRoot = dialog });
			}
		}

		void Stop(bool apply)
		{
			if (disposed) return;
			if (apply)
			{
				if (active != null) Finish(active.CloseAndReadCommitted());
				return;
			}
			disposed = true;
			timer.Stop();
			active?.Discard();
			Finish(null);
			foreach (var composition in compositions.Values) composition.Dispose();
		}

		bool Bounds(TextBox field, out nint owner, out RectInt32 area)
		{
			owner = 0;
			area = default;
			// The TextBox also contains its header. Cover just the editable viewport.
			if (FindDescendant<ScrollViewer>(field) is not { Name: "ContentElement" } content ||
				!TryGetNativeTextBounds(content,out owner,out area)) return false;
			double scale = field.XamlRoot.RasterizationScale;
			int x = (int)Math.Round(content.Padding.Left * scale);
			int y = (int)Math.Round(content.Padding.Top * scale);
			area = new RectInt32(area.X + x,area.Y + y,area.Width - x - (int)Math.Round(content.Padding.Right * scale),
				area.Height - y - (int)Math.Round(content.Padding.Bottom * scale));
			return area.Width >= 8 && area.Height >= 8;
		}

		void Refresh()
		{
			if (!Current()) { if (active != null) Stop(false); return; }
			var field = FocusManager.GetFocusedElement(dialog.XamlRoot) as TextBox;
			if (active != null && editing != null)
			{
				if (editing.Text != original || !editing.IsLoaded) { active.Discard(); Finish(null); return; }
				if (!Bounds(editing,out var parent,out var next)) return;
				if (field != editing && GetForegroundWindow() == parent && active.WindowHwnd != 0)
					Finish(active.CloseAndReadCommitted());
				else
				{
					if (!next.Equals(previous)) active.UpdateBounds(previous = next);
					return;
				}
			}
			if (field != waitForClick) waitForClick = null;
			if (field == null || !compositions.TryGetValue(field,out var ime) || ime.IsActive || AnnotationLeftButtonDown ||
				!field.IsEnabled || field.IsReadOnly || !field.IsLoaded || !Bounds(field,out var owner,out var area) ||
				GetForegroundWindow() != owner) return;
			if (!WeTypeInputProfile.IsActive()) { waitForClick = null; return; }
			if (waitForClick == field) return;
			_prepareDraftInputForProbe?.Invoke(field);
			original = field.Text;
			string text = original.ReplaceLineEndings("\n");
			int start = NativeAnnotationPosition(text,Math.Min(field.SelectionStart,text.Length));
			int end = NativeAnnotationPosition(text,Math.Min(field.SelectionStart + field.SelectionLength,text.Length));
			bool dark = field.ActualTheme == ElementTheme.Dark;
			static uint ColorRef(Brush brush, uint fallback) => brush is SolidColorBrush { Color: { A: 255 } c }
				? (uint)(c.R | c.G << 8 | c.B << 16) : fallback;
			WeTypeStaEdit? opened = null;
			opened = WeTypeStaEdit.TryOpen(owner,area,text.ReplaceLineEndings("\r\n"),start,end-start,
				result => { if (ReferenceEquals(active,opened)) Finish(result); },
				multiline: field.AcceptsReturn, fontFamily: field.FontFamily.Source,
				fontPixelHeight: (int)Math.Round(field.FontSize * field.XamlRoot.RasterizationScale),
				textColorRef: ColorRef(field.Foreground, dark ? 0xFFFFFFu : 0u),
				backgroundColorRef: ColorRef(field.Background, dark ? 0x39332Fu : 0xFFFFFFu),
				dialogTextLimit: field.MaxLength);
			if (opened == null) return;
			previous = area;
			editing = field;
			_draftFieldInput = active = opened;
		}

		foreach (var field in fields)
		{
			field.GotFocus += (_, _) => DispatcherQueue.TryEnqueue(Refresh);
			field.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) =>
			{
				waitForClick = null;
				DispatcherQueue.TryEnqueue(Refresh);
			}),true);
		}
		timer.Tick += (_, _) => Refresh();
		dialog.Opened += (_, _) => { timer.Start(); DispatcherQueue.TryEnqueue(Refresh); };
		dialog.Closed += (_, _) => Stop(false);
		return Stop;
	}
}
