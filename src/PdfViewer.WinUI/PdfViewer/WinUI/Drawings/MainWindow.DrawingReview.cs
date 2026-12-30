// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private enum ReviewMode { Split, Lens, Overlay }
	private DrawingReview? _review;

	private static string ReviewName(ReviewMode mode) => mode switch
	{
		ReviewMode.Split => DraftText("同步双窗", "Linked views"),
		ReviewMode.Lens => DraftText("局部透视", "Peek lens"),
		_ => DraftText("透明叠图", "Transparent overlay")
	};

	private static void NameReviewCommand(MenuFlyoutItem menu, Button button, ReviewMode mode)
	{
		string name = ReviewName(mode);
		menu.Text = name;
		AutomationProperties.SetName(button, name);
		ToolTipService.SetToolTip(button, mode == ReviewMode.Lens ? name + DraftText(" · 按住 V 查看另一张图", " · Hold V to peek") : name);
	}

	private void DrawingReview_Click(object sender, RoutedEventArgs e)
	{
		if (sender is FrameworkElement { Tag: string tag } && Enum.TryParse<ReviewMode>(tag, out var mode))
			RunWindowCommand(() => ShowDrawingReviewAsync(mode));
	}

	private async Task ShowDrawingReviewAsync(ReviewMode mode)
	{
		if (DialogHost.IsOpen || _shutdownRequested || _saveRunning || _layerEditBusy || _pageEditInFlight) return;
		if (_review != null) { _review.Switch(mode); return; }
		if (_doc==null)
		{
			var path=await FilePickers.PickPdfAsync(this, null);
			if (string.IsNullOrEmpty(path) || !await OpenPdfAsync(path)) return;
		}
		if (_overlayOn) await ExitOverlayAsync();
		FinishInlineText();
		if (_contentTextEditor != null && !await CompleteContentTextAsync()) return;
		if (_review != null || DialogHost.IsOpen) return;
		var work = _review = new DrawingReview(this, mode);
		try { await work.ShowAsync(); }
		finally
		{
			work.Close(true);
			if (ReferenceEquals(_review,work)) _review=null;
			await work.ReleaseAsync();
		}
	}

	private sealed partial class DrawingReview
	{
		internal sealed record Source(string Name, string Path, TabSession Session);
		internal sealed class Side(bool second)
		{
			internal readonly bool Second = second;
			internal readonly string Id = second ? "B" : "A";
			internal readonly ToggleButton Edit = Toggle(second ? DraftText("编辑 B","Edit B") : DraftText("编辑 A","Edit A"));
			internal readonly Dictionary<int,bool> Overrides = [];
			internal readonly Dictionary<int,bool> PendingLayers = [];
			internal bool UpdatingChecks;
			internal long Revision;
			internal int SnapshotPage;
			internal string? Fingerprint;
			internal int Version;
			internal PdfDocument? Original;
			internal readonly ComboBox Files = new() { HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 50,
				HorizontalContentAlignment = HorizontalAlignment.Stretch, FontSize = UiTypography.Compact };
			internal readonly NumberBox Page = new() { Minimum = 1, Maximum = 1, Value = 1, Width = 82, MinWidth = 0,
				SmallChange = 1, IsEnabled = false };
			internal readonly TextBlock Count = FlatLabel("/ —");
			internal readonly ScrollViewer LayerList = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
				VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
			internal readonly StackPanel Layers = new() { Spacing = 0, Padding = new Thickness(4,2,12,2) };
			internal readonly TextBox Filter = new() { Visibility = Visibility.Collapsed, MinHeight = 28,
				FontSize = UiTypography.Compact, Padding = new Thickness(7,3,7,3) };
			internal readonly TextBlock Empty = FlatLabel(DraftText("无匹配图层", "No matching layers"));
			internal readonly Dictionary<int,CheckBox> Checks = [];
			internal readonly CheckBox Show = FlatCheck(DraftText("显示图纸", "Show sheet"), true);
			internal readonly Slider Opacity = new() { Maximum = 100, Minimum = 0, Value = 85, StepFrequency = 1, MinWidth = 75 };
			internal readonly ColorEditor Ink = new();
			internal readonly StackPanel Style = new() { Spacing = 2 };
			internal readonly Canvas Host = new() { Background = BrushFromArgb(0xffffffff), IsTabStop = true };
			internal readonly ReviewGrid GuideGrid = new();
			internal readonly Image Image = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
			internal int Generation;
			internal int Index;
			internal bool Changing;
			internal bool ChangingSelection;
			internal bool EditingLayers;
			internal Sheet? Current;
			internal int LayerPage = -1;
			internal IReadOnlySet<int>? PageLayers;
			internal PdfDocument? LayerDocument;
			internal string? Error;
			internal ReviewInk Paint => new(Ink.Value, (int)Opacity.Value, Show.IsChecked == true);
		}

		private readonly MainWindow _owner;
		internal Grid Surface => _layout;
		internal readonly Side A = new(false), B = new(true);
		private readonly List<Source> _sources = [];
		private readonly Grid _layout = FlatGrid(-1);
		private readonly Grid _body = FlatGrid(-1, 0);
		private readonly Grid _panes = FlatGrid(-1, -1);
		private readonly TextBlock _status = FlatLabel("");
		private readonly TextBlock _zoom = FlatLabel("");
		private readonly ToggleButton _settings = Toggle(DraftText("图纸设置", "Sheets"));
		private readonly ToggleButton _align = Toggle(DraftText("点选对齐", "Align points"));

		private readonly NumberBox _ratio = new() { Minimum = 1, Maximum = 10000, Value = 100, Width = 97,
			SmallChange = 5 };
		private readonly Dictionary<ReviewMode, ToggleButton> _modes = [];
		private readonly Border _drawer;
		private readonly CancellationTokenSource _lifetime = new();
		private bool _closed;
		internal ReviewMode Mode;
		private bool Split => Mode == ReviewMode.Split || _align.IsChecked == true;
		internal bool Overlay => Mode == ReviewMode.Overlay && !Split;
		private bool Lens => Mode == ReviewMode.Lens && !Split;

		internal DrawingReview(MainWindow owner, ReviewMode initial)
		{
			_owner = owner;
			Mode = initial;
			FlatRows(_layout, 0, 0, 1, 0);
			_layout.RowSpacing = 6;
			var tools = Row();
			foreach (var mode in Enum.GetValues<ReviewMode>())
			{
				var button = _modes[mode] = Toggle(ReviewName(mode));
				button.Click += (_, _) => Switch(mode);
				tools.Children.Add(button);
			}
			tools.Children.Add(Gap());
			tools.Children.Add(FlatAction("−", () => Zoom(.8, 0, 0)));
			_zoom.MinWidth = 54;
			_zoom.TextAlignment = TextAlignment.Center;
			tools.Children.Add(_zoom);
			tools.Children.Add(FlatAction("+", () => Zoom(1.25, 0, 0)));
			tools.Children.Add(FlatAction(DraftText("适合窗口", "Fit"), Fit));
			tools.Children.Add(_align);
			tools.Children.Add(FlatAction(DraftText("重置对齐", "Reset alignment"), ResetAlignment));
			tools.Children.Add(_settings);
			var header=FlatGrid(-1,0);
			header.ColumnSpacing=5;
			FlatPut(_layout,header);
			FlatPut(header,FlatAction(DraftText("退出拍图","Exit review"),()=>Close()),1);
			FlatPut(header, new ScrollViewer { Content = new Border { Tag = "DialogScrollGutter", Child = tools, Padding = new Thickness(0,0,0,5) }, HorizontalScrollMode = ScrollMode.Enabled,
				VerticalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
				VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, ZoomMode = ZoomMode.Disabled });
			var sources = FlatGrid(-1, -1);
			sources.ColumnSpacing = 12;
			FlatPut(sources, SourceRow(A));
			FlatPut(sources, SourceRow(B), 1);
			FlatPut(_layout, sources, 0, 1);
			FlatPut(_layout, _body, 0, 2);
			var footer = AlignmentFooter();
			FlatPut(_layout, footer, 0, 3);
			foreach (var area in new[] { header, sources, footer }) StyleReviewControls(area);
			_body.ColumnSpacing = 6;
			_panes.ColumnSpacing = 4;
			_panes.Background = owner.ContractBrush("ReviewEdge");
			FlatPut(_body, _panes);
			foreach (var side in new[] { A, B })
			{
				FlatPut(_panes, side.Host, side.Second ? 1 : 0);
				side.Host.Children.Add(side.Image);
				ConnectInput(side);
			}
			A.Host.Children.Add(_lens);
			A.Host.Children.Add(A.GuideGrid.Layer);
			B.Host.Children.Add(B.GuideGrid.Layer);
			var options = FlatGrid(-1);
			FlatRows(options, 0, 1, 1);
			options.RowSpacing = 6;
			options.Padding = new Thickness(6);
			var scale = Row();
			scale.Children.Add(ReviewLabel(DraftText("B 相对比例 (%)", "B scale (%)")));
			scale.Children.Add(_ratio);
			FlatPut(options, scale);
			FlatPut(options, SideOptions(A), 0, 1);
			FlatPut(options, SideOptions(B), 0, 2);
			_drawer = FlatFrame(owner, new ScrollViewer { Content = options, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
				HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
			StyleReviewControls(options);
			_drawer.Background = owner.ContractBrush("ReviewDrawer");
			_drawer.BorderBrush = owner.ContractBrush("ReviewEdge");
			_drawer.Width = 255;
			// Divide remaining height between the two lists. Only very short
			// windows need to scroll the entire settings pane.
			_drawer.SizeChanged += (_, e) => options.Height = Math.Max(390, e.NewSize.Height - 2);
			FlatPut(_body, _drawer, 1);
			_settings.IsChecked = Mode == ReviewMode.Overlay;
			_settings.Click += (_, _) => LayoutMode();
			_align.Click += (_, _) => ToggleAlignment();
			_ratio.ValueChanged += (_, e) =>
			{
				if (!double.IsFinite(e.NewValue)) { _ratio.Value = 100; return; }
				if (Math.Abs(e.NewValue-Math.Round(_sheetScale*100,2))<1e-9) return;
				_sheetScale = e.NewValue/100;
				EndAlignment();
				_view = _view with { OffsetX = 0, OffsetY = 0 };
				_angle = 0;
				Fit();
			};
			_layout.Padding=new Thickness(6,4,6,3);
			_layout.Background = owner.ContractBrush("ReviewSurface");
			_focus.BorderBrush = _lens.Stroke = owner.ContractBrush("ReviewFocus");
			_status.Foreground = _zoom.Foreground = _progress.Foreground =
				A.Count.Foreground = B.Count.Foreground = owner.ContractBrush("ReviewInk");
			_layout.RowSpacing=3;
			LayoutMode();
		}

		// Only the review controls get local WinUI resources. The document
		// editor is mounted in _panes and must keep its own brushes.
		private void StyleReviewControls(FrameworkElement area)
		{
			// All three variants have light controls, even with a dark
			// shell. Keep native control details (arrows, caret, disabled states)
			// on the light theme; only the shell selects the actual palette.
			area.RequestedTheme = ElementTheme.Light;
			var resources = area.Resources;
			void Bind(string role, params string[] keys)
			{
				var brush = _owner.ContractBrush("Review" + role);
				foreach (var key in keys) resources[key] = brush;
			}
			foreach (var (state, surface, selected) in new[] {
				("", "Button", "Selected"), ("PointerOver", "Hover", "SelectedHover"),
				("Pressed", "Pressed", "SelectedPressed") })
			{
				Bind(surface, "ButtonBackground"+state, "ToggleButtonBackground"+state);
				Bind("Ink", "ButtonForeground"+state, "ToggleButtonForeground"+state, "ComboBoxForeground"+state,
					"CheckBoxForegroundChecked"+state, "CheckBoxForegroundUnchecked"+state,
					"ComboBoxItemForeground"+state, "ComboBoxItemForegroundSelected"+state);
				Bind("Edge", "ButtonBorderBrush"+state, "ToggleButtonBorderBrush"+state, "ComboBoxBorderBrush"+state);
				Bind(selected, "ToggleButtonBackgroundChecked"+state, "ToggleButtonBorderBrushChecked"+state,
					"CheckBoxCheckBackgroundFillChecked"+state, "CheckBoxCheckBackgroundStrokeChecked"+state,
					"SliderTrackValueFill"+state, "SliderThumbBackground"+state);
				Bind("OnSelected", "ToggleButtonForegroundChecked"+state, "CheckBoxCheckGlyphForegroundChecked"+state);
			}
			Bind("Ink", "TextFillColorPrimaryBrush", "ComboBoxDropDownGlyphForeground", "ComboBoxDropDownForeground",
				"ComboBoxItemForegroundSelectedUnfocused", "TextControlPlaceholderForeground",
				"TextControlPlaceholderForegroundPointerOver", "TextControlPlaceholderForegroundFocused", "TextControlButtonForeground");
			Bind("Hover", "ComboBoxItemBackgroundSelected", "ComboBoxItemBackgroundSelectedUnfocused", "ComboBoxItemBackgroundPointerOver");
			Bind("Pressed", "ComboBoxItemBackgroundSelectedPointerOver", "ComboBoxItemBackgroundSelectedPressed");
			Bind("Field", "ComboBoxBackground", "ComboBoxDropDownBackground", "TextControlBackground", "TextControlBackgroundFocused");
			Bind("Hover", "ComboBoxBackgroundPointerOver", "TextControlBackgroundPointerOver");
			Bind("Pressed", "ComboBoxBackgroundPressed");
			Bind("Ink", "TextControlForeground", "TextControlForegroundFocused", "TextControlForegroundPointerOver");
			Bind("Edge", "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "CheckBoxCheckBackgroundStrokeUnchecked");
			Bind("Selected", "TextControlBorderBrushFocused", "ComboBoxItemPillFillBrush");
			Bind("Edge", "SliderTrackFill", "SliderTrackFillPointerOver", "SliderTrackFillPressed");
		}

		private TextBlock ReviewLabel(string text)
		{
			var label = FlatLabel(text);
			label.Foreground = _owner.ContractBrush("ReviewInk");
			return label;
		}

		private static Border Gap() => new() { Width = 6 };
		private static StackPanel Row() => new() { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
		private static ToggleButton Toggle(string title) => new() { Content = title, FontSize = UiTypography.Compact,
			MinWidth = 0, MinHeight = 28, Padding = new Thickness(9,3,9,4), VerticalAlignment = VerticalAlignment.Center };

		private Grid SourceRow(Side side)
		{
			var row = FlatGrid(0,-1,0,0,0);
			row.ColumnSpacing = 5;
			FlatPut(row, side.Edit);
			side.Edit.Click += (_,_) => Activate(side);
			FlatPut(row, side.Files, 1);
			FlatPut(row, FlatAction(DraftText("打开…","Open…"), () => _ = BrowseAsync(side)), 2);
			FlatPut(row, side.Page, 3);
			FlatPut(row, side.Count, 4);
			AutomationProperties.SetName(side.Files, DraftText("图纸 ", "Sheet ") + side.Id);
			AutomationProperties.SetName(side.Page, side.Id + DraftText(" 页码", " page"));
			side.Files.PlaceholderText = DraftText("选择已打开的图纸或浏览文件", "Select an open PDF or browse");
			side.Files.SelectionChanged += (_, _) =>
			{
				if (side.ChangingSelection || side.Files.SelectedItem is not ComboBoxItem { Tag: Source source }) return;
				if (!CanHandoff())
				{
					side.ChangingSelection=true;
					side.Files.SelectedIndex=side.Current is { } sheet ? _sources.IndexOf(sheet.Source) : -1;
					side.ChangingSelection=false;
					return;
				}
				_ = SelectAsync(side, source);
			};
			side.Page.ValueChanged += (_, e) =>
			{
				if (side.Changing || side.Current == null) return;
				int page = double.IsFinite(e.NewValue) ? Math.Clamp((int)Math.Round(e.NewValue), 1, side.Current.Pages.Length) : side.Index + 1;
				if (side.Page.Value != page) side.Page.Value = page;
				if (page == side.Index + 1) return;
				if (!CanHandoff()) { side.Page.Value=side.Index+1; return; }
				side.Index = page - 1;
				ResetPageLayers(side);
				NewPair();
			};
			return row;
		}

		private Grid SideOptions(Side side)
		{
			var panel = FlatGrid(-1);
			FlatRows(panel, 0, 0, 0, 0, 1);
			panel.RowSpacing = 2;
			var paint = Row();
			var swatch = new Border { Width = 23, Height = 14, CornerRadius = new CornerRadius(2) };
			var hex = ReviewLabel("");
			var colors = Row();
			colors.Children.Add(swatch);
			colors.Children.Add(hex);
			side.Ink.SetValue(side.Second ? 0xff1265d6 : 0xffdc392e);
			var color = new Button { Content = colors, MinWidth = 0, MinHeight = 26, Padding = new Thickness(5,2,5,2),
				Flyout = new Flyout { Content = side.Ink, FlyoutPresenterStyle = ColorEditor.FlyoutStyle() } };
			AutomationProperties.SetName(color, side.Id + DraftText(" 染色", " tint"));
			paint.Children.Add(side.Show);
			paint.Children.Add(color);
			side.Style.Children.Add(paint);
			var opacity = FlatGrid(0,-1,0);
			opacity.ColumnSpacing = 6;
			FlatPut(opacity, ReviewLabel(DraftText("不透明度","Opacity")));
			FlatPut(opacity, side.Opacity, 1);
			var amount = ReviewLabel("85%");
			amount.MinWidth = 35;
			FlatPut(opacity, amount, 2);
			AutomationProperties.SetName(side.Opacity, side.Id + DraftText(" 不透明度", " opacity"));
			side.Style.Children.Add(opacity);
			var title = FlatLabel(side.Id + DraftText("  ·  图纸与图层", "  ·  Sheet and layers"), true);
			title.Foreground = _owner.ContractBrush("ReviewSelected");
			FlatPut(panel, title);
			FlatPut(panel, side.Style, 0, 1);
			AutomationProperties.SetName(side.Filter, side.Id + DraftText(" 搜索图层", " filter layers"));
			side.Filter.TextChanged += (_, _) => FilterLayers(side);
			FlatPut(panel, side.Filter, 0, 2);
			side.Empty.Foreground = _owner.ContractBrush("ReviewInk");
			side.Empty.Visibility = Visibility.Collapsed;
			FlatPut(panel, side.Empty, 0, 3);
			side.LayerList.Content = side.Layers;
			var well = FlatFrame(_owner, side.LayerList);
			well.Background = _owner.ContractBrush("ReviewField");
			well.BorderBrush = _owner.ContractBrush("ReviewEdge");
			FlatPut(panel, well, 0, 4);
			side.Show.Click += (_, _) => { EnsureVisibleTarget(); Request(); };
			side.Opacity.ValueChanged += (_, _) => { amount.Text = $"{side.Opacity.Value:0}%"; EnsureVisibleTarget(); Request(); };
			side.Ink.ValueChanged += (_, _) => { if (side.Ink.IsValid) { Update(); Request(); } };
			Update();
			return panel;
			void Update()
			{
				swatch.Background = BrushFromArgb(side.Ink.Value);
				hex.Text = $"#{side.Ink.Value & 0xffffff:X6}";
			}
		}

		private void ShowLayers(Side side, IReadOnlyList<PdfLayer> layers)
		{
			if (side.PageLayers is { } used) layers=layers.Where(l=>used.Contains(l.Index)).ToList();
			var duplicates=layers.GroupBy(l=>l.Name,StringComparer.OrdinalIgnoreCase)
				.Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
			string Label(PdfLayer layer) => duplicates.Contains(layer.Name) ? $"{layer.Name}  ·  #{layer.Index+1}" : layer.Name;
			if (layers.Count > 0 && side.Checks.Count == layers.Count && layers.All(l=>side.Checks.ContainsKey(l.Index)))
			{
				side.UpdatingChecks = true;
				try
				{
					foreach (var l in layers)
					{
						var check = side.Checks[l.Index];
						check.IsChecked = side.PendingLayers.GetValueOrDefault(l.Index, l.Visible);
						check.IsEnabled = !l.Locked && !l.ViewReadOnly;
						((TextBlock)check.Content).Text = Label(l);
						LayerTip(check, Label(l));
					}
				}
				finally { side.UpdatingChecks = false; }
				FilterLayers(side);
				return;
			}
			side.Layers.Children.Clear();
			side.Checks.Clear();
			if (layers.Count<=5) side.Filter.Text="";
			side.Filter.Visibility = layers.Count > 5 ? Visibility.Visible : Visibility.Collapsed;
			side.Filter.PlaceholderText = side.PageLayers == null
				? DraftText($"搜索全部图层（{layers.Count}）", $"Filter all {layers.Count} layers")
				: DraftText($"搜索本页图层（{layers.Count}）", $"Filter {layers.Count} page layers");
			if (layers.Count == 0) side.Layers.Children.Add(ReviewLabel(DraftText("本页未使用图层", "No layers on this page")));
			foreach (var item in layers)
			{
				var check = FlatCheck(item.Name, item.Visible);
				check.Tag = item.Index;
				check.IsEnabled = !item.Locked && !item.ViewReadOnly;
				check.Margin = new Thickness(Math.Min(36, item.Depth * 8),0,0,0);
				check.MinHeight = 0;
				check.Height = 22;
				check.Padding = new Thickness(4,0,0,0);
				check.Content = FlatLabel(Label(item));
				LayerTip(check, Label(item));
				check.Checked += OnVisibility;
				check.Unchecked += OnVisibility;
				void OnVisibility(object sender, RoutedEventArgs e)
				{
					if (!side.UpdatingChecks && side.Checks.GetValueOrDefault(item.Index) == check)
						_ = LayerAsync(side, item.Index, check.IsChecked == true);
				}
				side.Layers.Children.Add(check);
				side.Checks[item.Index] = check;
			}
			FilterLayers(side);
		}

		private static void LayerTip(CheckBox check, string name) =>
			ToolTipService.SetToolTip(check, name + (check.IsEnabled ? "" : DraftText(" · 锁定或只读", " · Locked or read-only")));

		private static void FilterLayers(Side side)
		{
			string query = side.Filter.Text.Trim();
			bool any = false;
			foreach (var check in side.Checks.Values)
			{
				bool match = query.Length == 0 || ((TextBlock)check.Content).Text.Contains(query,StringComparison.OrdinalIgnoreCase);
				check.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
				any |= match;
			}
			side.Empty.Visibility = !any && query.Length != 0 ? Visibility.Visible : Visibility.Collapsed;
		}

		private void Add(Source source)
		{
			_sources.Add(source);
			foreach (var side in new[] { A, B })
			{
				var item = new ComboBoxItem { Content = source.Name, Tag = source };
				ToolTipService.SetToolTip(item, source.Path);
				side.Files.Items.Add(item);
			}
		}

		private async Task BrowseAsync(Side side)
		{
			try
			{
				string? path = await FilePickers.PickPdfAsync(_owner, FilePickers.DirOf(side.Current?.Source.Path ?? _owner._s.FilePath));
				if (_closed || string.IsNullOrEmpty(path)) return;
				await ChooseFileAsync(side,path);
			}
			catch (Exception e) { Message(e.Message); }
		}

		private void Start()
		{
			foreach (var s in _owner._book.Sessions.Where(s => s.Doc is { IsDisposed: false }).OrderByDescending(s => s == _owner._s))
				Add(new Source(s.DisplayName, s.Doc!.FilePath, s));
			if (StartRevisionPair()) return;
			if (_sources.Count > 0) A.Files.SelectedIndex = 0;
			if (_sources.Count > 1) B.Files.SelectedIndex = 1;
			else if (_sources.FirstOrDefault()?.Session?.Doc?.PageCount > 1) B.Files.SelectedIndex = 0;
			ShowHint();
		}

		internal void Switch(ReviewMode mode)
		{
			if (!CanHandoff()) { LayoutMode(); return; }
			Mode = mode;
			EndAlignment();
			_settings.IsChecked = mode == ReviewMode.Overlay;
			LayoutMode();
		}

		private void LayoutMode()
		{
			_owner.HideCrosshair();
			HideLens();
			foreach (var (mode, button) in _modes) button.IsChecked = mode == Mode;
			_drawer.Visibility = _settings.IsChecked == true && !Aligning ? Visibility.Visible : Visibility.Collapsed;
			_settings.IsEnabled = !Aligning;
			if (!Lens) _held=false;
			A.Style.Visibility = B.Style.Visibility = Overlay ? Visibility.Visible : Visibility.Collapsed;
			B.Host.Visibility = Split ? Visibility.Visible : Visibility.Collapsed;
			_panes.ColumnDefinitions[1].Width = Split ? new GridLength(1,GridUnitType.Star) : new GridLength(0);
			_panes.ColumnSpacing = Split ? 4 : 0;
			Request();
			ShowHint();
		}

	}
}
