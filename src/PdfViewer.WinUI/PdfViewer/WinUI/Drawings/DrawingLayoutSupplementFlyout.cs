using System;
using System.Linq;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Drawings;
using PdfViewer.Localization;
using PdfViewer.Services.Drawings;

namespace PdfViewer.WinUI;

internal static class DrawingLayoutSupplementFlyout
{
    internal static Flyout Create(DrawingTemplateStore store, Func<DrawingTemplatePaper?> reference,
        Func<DrawingTemplateStore.Scheme?> selectedScheme, bool fixedScheme,
        Action<DrawingTemplateStore.SupplementResult> finished, Func<Exception, string> describeError)
    {
        var targetLabel = new TextBlock { TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap };
        var schemeBox = new ComboBox { Header = UiText.L("图框样板方案"), MinWidth = 280, Tag = "drawingSupplementScheme" };
        var sourceBox = new ComboBox { Header = UiText.L("复制坐标自"), MinWidth = 280, Tag = "drawingSupplementSource" };
        var status = new TextBlock { TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap, FontSize = UiTypography.Caption };
        var apply = new Button { Tag = "drawingSupplementApply" };
        var flyout = new Flyout
        {
            Content = new StackPanel { Spacing = 8, MaxWidth = 420, Children = { targetLabel, schemeBox, sourceBox, status, apply } }
        };
        DrawingTemplatePaper? target = null;
        DrawingTemplateStore.Scheme[] schemes = [];
        DrawingTemplateStore.Layout[] sources = [];
        DrawingTemplateStore.Layout? existing = null;
        bool updating = false;

        flyout.Opening += (_, _) =>
        {
            updating = true;
            target = reference();
            try
            {
                var selected = selectedScheme();
                schemes = fixedScheme ? selected == null ? [] : [selected] : store.ReadCatalog().Schemes.ToArray();
                schemeBox.ItemsSource = schemes.Select(scheme => scheme.Name + (scheme.Shared ? "" : " · " + UiText.L("单图幅"))).ToArray();
                int index = Array.FindIndex(schemes, scheme => scheme.Id == selected?.Id);
                schemeBox.SelectedIndex = index >= 0 ? index : schemes.Length == 1 ? 0 : -1;
                schemeBox.IsEnabled = !fixedScheme && schemes.Length > 0;
                targetLabel.Text = target == null ? UiText.L("请先选择一张有效的单页图纸。") :
                    UiText.LF($"目标图幅：{target.PaperId} · {target.VisibleWidthMm:0.#} × {target.VisibleHeightMm:0.#} mm");
                status.Text = schemes.Length == 0 ? UiText.L("请先保存一个图框样板方案。") : "";
            }
            catch (Exception error)
            {
                schemes = [];
                status.Text = describeError(error);
            }
            finally
            {
                updating = false;
            }
            UpdateSource();
        };
        schemeBox.SelectionChanged += (_, _) => { if (!updating) UpdateSource(); };
        sourceBox.SelectionChanged += (_, _) => { if (!updating) UpdateButton(); };
        apply.Click += (_, _) =>
        {
            if (target == null || Selected() is not { } scheme)
                return;
            try
            {
                string? sourceId = sourceBox.SelectedIndex >= 0 ? sources[sourceBox.SelectedIndex].Id : null;
                var result = store.SupplementPaper(scheme, target, sourceId);
                flyout.Hide();
                finished(result);
            }
            catch (Exception error)
            {
                status.Text = describeError(error);
            }
        };
        return flyout;

        DrawingTemplateStore.Scheme? Selected() => schemeBox.SelectedIndex >= 0 && schemeBox.SelectedIndex < schemes.Length
            ? schemes[schemeBox.SelectedIndex] : null;

        void UpdateSource()
        {
            var scheme = Selected();
            sources = scheme?.Layouts.Where(layout => layout.Paper != null && layout.Template != null).ToArray() ?? [];
            sourceBox.ItemsSource = sources.Select(layout => layout.Name + (layout.Orientation == "any" ? "" :
                " · " + UiText.L(layout.Orientation == "landscape" ? "横向" : "纵向"))).ToArray();
            sourceBox.SelectedIndex = -1;
            existing = null;
            sourceBox.IsEnabled = false;
            if (scheme != null && target != null)
            {
                try
                {
                    existing = DrawingTemplateStore.FindMatchingLayout(scheme, target);
                    sourceBox.IsEnabled = existing == null && sources.Length > 0;
                    status.Text = existing == null ? UiText.L("按毫米复制已有字段区域，保存后请核对目标图幅。") : UiText.L("此图幅已存在，可直接定位。");
                }
                catch (Exception error)
                {
                    status.Text = describeError(error);
                }
            }
            UpdateButton();
        }

        void UpdateButton()
        {
            apply.Content = UiText.L(existing != null ? "定位图幅" : "补充并复制坐标");
            apply.IsEnabled = target != null && (existing != null || (sourceBox.IsEnabled && sourceBox.SelectedIndex >= 0));
        }
    }
}
