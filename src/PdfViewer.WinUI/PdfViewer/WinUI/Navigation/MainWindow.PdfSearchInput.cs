// SPDX-License-Identifier: GPL-3.0-only
using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;
using WinRT.Interop;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
    private sealed partial class LocalSearchWindow
    {
        private WeTypeStaEdit? input;
        private RectInt32 inputBounds;
        private bool waitForFocus;
        private readonly Button clearQuery = new()
        {
            Content = "×", Width = 30, Height = 26, MinHeight = 0, MinWidth = 0,
            Padding = new Thickness(0), Margin = new Thickness(0, 0, 2, 0),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed, IsTabStop = false
        };

        private void WireQueryInput(Grid top)
        {
            Id(clearQuery, "Clear");
            AutomationProperties.SetName(clearQuery, L("清空搜索", "Clear search"));
            Put(top, clearQuery);
            clearQuery.Click += (_, _) => { DetachInput(); query.Text = ""; FocusQuery(); };
            clearQuery.PointerExited += (_, _) =>
            {
                if (input == null && !clearQuery.IsPressed) clearQuery.Visibility = Visibility.Collapsed;
            };
            query.GotFocus += (_, _) => ScheduleInput();
            query.AddHandler(UIElement.PointerReleasedEvent,
                new PointerEventHandler((_, _) => ScheduleInput()), true);
            window.AppWindow.Changed += (_, args) =>
            {
                if (input != null && (args.DidPositionChange || args.DidSizeChange)) UpdateInput();
            };
            query.SizeChanged += (_, _) => { if (input != null) UpdateInput(); };
        }

        private void ScheduleInput()
        {
            waitForFocus = false;
            queue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, UpdateInput);
        }

        private void DetachInput()
        {
            var previous = input;
            input = null;
            previous?.Discard();
            clearQuery.Visibility = Visibility.Collapsed;
        }

        private void UpdateInput()
        {
            if (!visible || closing || confirming || waitForFocus || !query.IsLoaded ||
                !query.IsEnabled || query.XamlRoot is not { } xaml || composition.IsActive) return;
            nint hwnd = WindowNative.GetWindowHandle(window);
            if (input == null && (!ReferenceEquals(FocusManager.GetFocusedElement(xaml), query) ||
                GetForegroundWindow() != hwnd || !WeTypeInputProfile.IsActive())) return;
            Win32TextPoint origin = default;
            if (!GetTextInputClientOrigin(hwnd, ref origin)) return;
            double scale = xaml.RasterizationScale;
            var point = query.TransformToVisual(root).TransformPoint(default);
            int Px(double dip) => (int)Math.Round(dip * scale);
            // Keep the XAML border and clear affordance accessible beside the EDIT.
            var area = new RectInt32(origin.X + Px(point.X + 6), origin.Y + Px(point.Y + 3),
                Px(query.ActualWidth - 40), Px(query.ActualHeight - 6));
            if (area.Width < 8 || area.Height < 8) return;
            if (input != null)
            {
                if (!area.Equals(inputBounds)) input.UpdateBounds(inputBounds = area);
                return;
            }

            string synced = query.Text;
            WeTypeStaEdit? opened = null;
            bool CurrentInput() => opened != null && ReferenceEquals(input, opened) && visible && !closing;
            void Sync(NativeImeEditResult value)
            {
                if (synced != value.Text) query.Text = synced = value.Text;
                clearQuery.Visibility = synced.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            bool dark = query.ActualTheme == ElementTheme.Dark;
            static uint Color(Brush brush, uint fallback) => brush is SolidColorBrush { Color: { A: 255 } c }
                ? (uint)(c.R | c.G << 8 | c.B << 16) : fallback;
            inputBounds = area;
            opened = WeTypeStaEdit.TryOpen(hwnd, area, synced, query.SelectionStart, query.SelectionLength, result =>
            {
                if (!CurrentInput()) return;
                input = null;
                waitForFocus = true;
                // Returning from the STA can precede pointer release on the clear button.
                if (!clearQuery.IsPointerOver && !clearQuery.IsPressed) clearQuery.Visibility = Visibility.Collapsed;
                if (result.Reason == NativeImeCloseReason.Discard || query.Text != synced) return;
                if (result.Text != synced) query.Text = result.Text;
                int start = Math.Clamp(result.SelectionStart, 0, result.Text.Length);
                query.Select(start, Math.Clamp(result.SelectionLength, 0, result.Text.Length - start));
                if (result.Reason is NativeImeCloseReason.NextField or NativeImeCloseReason.PreviousField)
                {
                    query.Focus(FocusState.Keyboard);
                    FocusManager.TryMoveFocus(result.Reason == NativeImeCloseReason.NextField
                        ? FocusNavigationDirection.Next : FocusNavigationDirection.Previous,
                        new FindNextElementOptions { SearchRoot = root });
                }
            }, changed: value =>
            {
                if (!CurrentInput()) return;
                if (query.Text != synced) { DetachInput(); return; }
                Sync(value);
            }, keepTextOnEscape: true, fontFamily: query.FontFamily.Source, fontPixelHeight: Px(query.FontSize),
                textColorRef: Color(query.Foreground, dark ? 0xFFFFFFu : 0u),
                backgroundColorRef: Color(query.Background, dark ? 0x302D2Du : 0xFFFFFFu),
                dialogTextLimit: 2048, searchKey: (key, ctrl) =>
                {
                    if (!CurrentInput() || query.Text != synced || confirming) return;
                    SearchCommand((VirtualKey)key, ctrl, false);
                });
            input = opened;
            if (opened != null) Sync(opened.ReadSnapshot());
        }
    }
}
