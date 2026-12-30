using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace PdfViewer.WinUI;

internal sealed class UiThemePalette
{
	private static readonly ConditionalWeakTable<Panel, UiThemePalette> Palettes = new();
	private static readonly string[] SemanticKeys =
	[
		"AppBg", "PanelBg", "PanelFg", "HeaderBg", "HeaderFg", "PageAreaBg", "CardBg",
		"Accent", "MutedFg", "DangerFg", "OnAccentFg", "ControlHoverBg", "ControlPressedBg",
		"DrawingSelectionBg", "DrawingSelectionFg", "DrawingSelectionBorder",
		"DrawingFieldAddBg", "DrawingFieldAddFg", "DrawingFieldAddBorder", "DrawingFieldAddHover", "DrawingFieldAddPressed",
		"ReviewSurface", "ReviewDrawer", "ReviewField", "ReviewButton",
		"ReviewHover", "ReviewPressed", "ReviewEdge", "ReviewInk",
		"ReviewSelected", "ReviewSelectedHover", "ReviewSelectedPressed", "ReviewOnSelected",
		"ReviewFocus"
	];

	private readonly Dictionary<string, (Border Source, SolidColorBrush Brush)> _entries;
	private ResourceDictionary? _overrides;

	private UiThemePalette(Panel owner)
	{
		string sources = string.Join("", SemanticKeys.Select(key =>
			$"<Border Tag='{key}' Background='{{ThemeResource {key}}}'/>"));
		var anchor = (Grid)XamlReader.Load("<Grid xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
			"Width='0' Height='0' Opacity='0' IsHitTestVisible='False'>" + sources + "</Grid>");
		_entries = anchor.Children.Cast<Border>().ToDictionary(source => (string)source.Tag,
			source => (source, new SolidColorBrush()), StringComparer.Ordinal);
		foreach (var (key, entry) in _entries)
			entry.Source.RegisterPropertyChangedCallback(Border.BackgroundProperty, (_, _) => Refresh(key, entry));
		anchor.Loaded += (_, _) => Refresh();
		anchor.ActualThemeChanged += (_, _) =>
		{
			Refresh();
			anchor.DispatcherQueue.TryEnqueue(Refresh);
		};
		owner.Children.Insert(0, anchor);
		Refresh();
	}

	internal static UiThemePalette For(FrameworkElement owner)
	{
		var root = owner.XamlRoot?.Content as Panel ?? owner as Panel
			?? throw new InvalidOperationException("The owner has no XAML theme root.");
		return Palettes.GetValue(root, static panel => new UiThemePalette(panel));
	}

	internal void SetOverrides(ResourceDictionary? overrides)
	{
		_overrides = overrides;
		Refresh();
	}

	internal SolidColorBrush Brush(string key)
	{
		var entry = _entries[key];
		Refresh(key, entry);
		return entry.Brush;
	}

	internal Color Color(string key) => Brush(key).Color;

	private void Refresh()
	{
		foreach (var (key, entry) in _entries)
			Refresh(key, entry);
	}

	private void Refresh(string key, (Border Source, SolidColorBrush Brush) entry)
	{
		SolidColorBrush? source = null;
		if (_overrides?.TryGetValue(key, out var overrideBrush) == true)
			source = overrideBrush as SolidColorBrush;
		source ??= entry.Source.Background as SolidColorBrush;
		if (source != null && !entry.Brush.Color.Equals(source.Color))
			entry.Brush.Color = source.Color;
	}
}
