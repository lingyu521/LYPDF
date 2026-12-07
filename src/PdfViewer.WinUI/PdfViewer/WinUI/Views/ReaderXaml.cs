using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Markup;

namespace PdfViewer.WinUI;

internal enum ReaderView
{
    DocumentTab,
    SaveProgress,
    SaveRecovery,
    ReplacePages
}

internal static class ReaderXaml
{
    // Only the authored markup is cached. Each use creates a fresh visual tree and name scope.
    private static readonly Dictionary<ReaderView, string> Markup = new();

    internal static T Load<T>(ReaderView view, ElementTheme theme) where T : FrameworkElement
    {
        if (!Markup.TryGetValue(view, out string? xaml))
        {
            string resource = $"PdfViewer.WinUI.Views.{view}.xaml";
            using Stream stream = typeof(ReaderXaml).Assembly.GetManifestResourceStream(resource)
                ?? throw new InvalidOperationException($"Embedded view is missing: {resource}");
            using var reader = new StreamReader(stream);
            xaml = reader.ReadToEnd();
            Markup.Add(view, xaml);
        }

        T root = (T)XamlReader.Load(xaml);
        root.RequestedTheme = theme;
        return root;
    }

    internal static T Element<T>(FrameworkElement view, string name) where T : FrameworkElement =>
        view.FindName(name) as T ?? throw new InvalidOperationException($"Missing {typeof(T).Name}: {name}");
}
