using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Localization;
using WinRT;
using WinRT.LYPDF_WinUIVtableClasses;
using Windows.UI;

namespace PdfViewer.WinUI.Dialogs;

[WinRTRuntimeClassName("Microsoft.UI.Xaml.IUIElementOverrides")]
[WinRTExposedType(typeof(PdfViewer_WinUI_Dialogs_GeneralSettingsDialogWinRTTypeDetails))]
public sealed partial class OverlaySettingsDialog : ContentDialog
{
	public sealed record OpenDocumentChoice(string Name, string Path, int PageCount, int CurrentPage);

	internal const int ExternalSourceIndex = 0;

	private sealed record ColorPreset(string Name, OverlayCompositor.DisplayMode Mode, uint ColorA, uint ColorB);

	private static readonly ColorPreset[] ColorPresets =
	[
		new("浅蓝 / 浅橙", OverlayCompositor.DisplayMode.Blend, 0xFF8FB7E7, 0xFFEBB892),
		new("浅红 / 浅绿", OverlayCompositor.DisplayMode.Blend, 0xFFE494B7, 0xFF94E4B8),
		new("浅紫 / 黄绿", OverlayCompositor.DisplayMode.Blend, 0xFFB088DC, 0xFF94BF76),
		new("深蓝 / 棕黄", OverlayCompositor.DisplayMode.Screen, 0xFF17427C, 0xFF785910),
		new("酒红 / 深绿", OverlayCompositor.DisplayMode.Screen, 0xFF78174E, 0xFF17784E),
		new("深紫 / 橄榄绿", OverlayCompositor.DisplayMode.Screen, 0xFF75378F, 0xFF4F8627)
	];

	private readonly ColorEditor _colorEditorA;
	private readonly ColorEditor _colorEditorB;
	private bool _applyingColorPreset;

	private readonly OverlayCompareStore _store;

	private readonly OverlayCompareConfig _mem;

	private readonly Window? _owner;

	private bool _settingSource;

	private bool _ready;

	private bool _closed;

	private readonly int[] _generation = new int[2];

	private readonly int[] _counts = new int[2];

	private readonly string[] _sourcePaths = new string[2] { "", "" };

	public OpenDocumentChoice? SelectedOpenDocument { get; private set; }

	public OpenDocumentChoice? SelectedOpenDocumentA { get; private set; }

	public string? BasePath { get; private set; }

	public string? ComparePath { get; private set; }

	public int PageA { get; private set; }

	public int PageB { get; private set; }

	public uint ColorA { get; private set; }

	public uint ColorB { get; private set; }

	public OverlayCompositor.AlignMode Align { get; private set; }

	public OverlayCompositor.DisplayMode Mode => CmbMode.SelectedIndex == 1
		? OverlayCompositor.DisplayMode.Screen : OverlayCompositor.DisplayMode.Blend;

	public double ToleranceMm { get; private set; }

	public bool Canceled { get; private set; } = true;

	internal Func<int, Task<string?>>? PickPathOverride { get; set; }

	internal MovableDialog.DragState DragState { get; }

	internal double ToleranceSliderValue => SldTol.Value;

	internal string PageBText => TxtPageB.Text;

	internal string HintText => TxtHintB.Text;

	public OverlaySettingsDialog(int pageA, int pageCountA, OverlayCompareStore? store = null, Window? owner = null, IReadOnlyList<OpenDocumentChoice>? opened = null, string? currentPath = null)
	{
		OverlaySettingsDialog overlaySettingsDialog = this;
		InitializeComponent();
		_store = store ?? OverlayCompareStore.Load();
		_mem = _store.Config;
		_owner = owner;
		DragState = MovableDialog.Enable(this, UiText.L("单张 PDF 对比"));
		PageA = (PageB = pageA);
		TxtPageA.Text = (TxtPageB.Text = (pageA + 1).ToString());
		ColorA = OverlayCompareStore.Unpack(_mem.ColorA, OverlayCompareStore.DefaultColorA);
		ColorB = OverlayCompareStore.Unpack(_mem.ColorB, OverlayCompareStore.DefaultColorB);
		AutomationProperties.SetName(BtnColorA, UiText.L("基准文档颜色"));
		AutomationProperties.SetName(BtnColorB, UiText.L("对比文档颜色"));
		_colorEditorA = CreateColorButton(BtnColorA, ColorA, color => ColorA = color);
		_colorEditorB = CreateColorButton(BtnColorB, ColorB, color => ColorB = color);
		ComboBox cmbAlign = CmbAlign;
		int align = _mem.Align;
		cmbAlign.SelectedIndex = (((uint)(align - 1) <= 1u) ? _mem.Align : 0);
		Align = AlignFromUi();
		CmbMode.SelectedIndex = DisplayModeIndex((OverlayCompositor.DisplayMode)_mem.DisplayMode);
		InitializeColorPresets();
		SldTol.Value = Math.Clamp(_mem.ToleranceMm, 0.0, 1.5) / 0.1;
		SyncTolerance();
		PopulateSources(CmbOpenDocumentA, opened);
		PopulateSources(CmbOpenDocument, opened);
		_ready = true;
		TxtHintA.Text = SourcePrompt(0);
		TxtHintB.Text = SourcePrompt(1);
		OpenDocumentChoice openDocumentChoice = opened?.FirstOrDefault((OpenDocumentChoice d) => string.Equals(d.Path, currentPath, StringComparison.OrdinalIgnoreCase));
		if (openDocumentChoice != null)
		{
			SetOpenedSource(0, openDocumentChoice);
		}
		else if (!string.IsNullOrWhiteSpace(currentPath))
		{
			SetPathText(0, currentPath);
			_ = SetExternalPathAsync(0, currentPath);
		}
		else if (opened?.Count is null or 0)
		{
			_ = SetExternalPathAsync(0, "");
		}
		OpenDocumentChoice openDocumentChoice2 = opened?.FirstOrDefault((OpenDocumentChoice d) => string.Equals(d.Path, overlaySettingsDialog._mem.ComparePath, StringComparison.OrdinalIgnoreCase));
		if (openDocumentChoice2 != null)
		{
			SetOpenedSource(1, openDocumentChoice2);
			PageB = Math.Clamp(_mem.PageB1 - 1, 0, openDocumentChoice2.PageCount - 1);
			TxtPageB.Text = (PageB + 1).ToString();
		}
		else if (File.Exists(_mem.ComparePath))
		{
			TxtPageB.Text = Math.Max(1, _mem.PageB1).ToString();
			SetPathText(1, _mem.ComparePath);
			_ = SetExternalPathAsync(1, _mem.ComparePath);
		}
		else
		{
			OpenDocumentChoice openDocumentChoice3 = opened?.FirstOrDefault((OpenDocumentChoice d) => !string.Equals(d.Path, currentPath, StringComparison.OrdinalIgnoreCase));
			if ((object)openDocumentChoice3 != null)
			{
				SetOpenedSource(1, openDocumentChoice3);
			}
			else
			{
				_ = SetExternalPathAsync(1, "");
			}
		}
		Closing += OnClosing;
		Closed += (ContentDialog _, ContentDialogClosedEventArgs _) =>
		{
			overlaySettingsDialog._closed = true;
			overlaySettingsDialog._generation[0]++;
			overlaySettingsDialog._generation[1]++;
		};
		TxtPageA.TextChanged += (object _, TextChangedEventArgs _) =>
		{
			overlaySettingsDialog.UpdateEnabled();
		};
		TxtPageB.TextChanged += (object _, TextChangedEventArgs _) =>
		{
			overlaySettingsDialog.UpdateEnabled();
		};
		UpdateEnabled();
	}

	private ColorEditor CreateColorButton(Button button, uint initial, Action<uint> changed)
	{
		Border swatch = CreateColorSwatch(initial);
		var hex = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
		button.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { swatch, hex } };
		SetHex(initial);
		var editor = new ColorEditor();
		editor.SetValue(initial);
		editor.ValueChanged += (_, _) =>
		{
			if (editor.IsValid)
			{
				uint color = editor.Value;
				changed(color);
				swatch.Background = CreateColorBrush(color);
				SetHex(color);
				UpdateColorPresetAfterEdit();
			}
		};
		button.Flyout = new Flyout
		{
			Content = editor,
			FlyoutPresenterStyle = ColorEditor.FlyoutStyle()
		};
		return editor;

		void SetHex(uint color)
		{
			hex.Text = $"#{color & 0xFFFFFF:X6}";
			AutomationProperties.SetHelpText(button, hex.Text);
		}
	}

	private static Border CreateColorSwatch(uint color) => new()
	{
		Width = 14,
		Height = 14,
		CornerRadius = new CornerRadius(2),
		VerticalAlignment = VerticalAlignment.Center,
		Background = CreateColorBrush(color)
	};

	private static SolidColorBrush CreateColorBrush(uint c) =>
		new(Color.FromArgb(byte.MaxValue, (byte)(c >> 16), (byte)(c >> 8), (byte)c));

	private static int DisplayModeIndex(OverlayCompositor.DisplayMode mode) =>
		mode == OverlayCompositor.DisplayMode.Screen ? 1 : 0;

	private void InitializeColorPresets()
	{
		CmbColorPreset.Items.Add(new ComboBoxItem { Content = UiText.L("自定义") });
		int selected = 0;
		foreach (ColorPreset preset in ColorPresets)
		{
			string label = UiText.L(preset.Name) + " · " + MainWindow.ModeName(preset.Mode);
			var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
			foreach (uint color in new[] { preset.ColorA, preset.ColorB })
				content.Children.Add(CreateColorSwatch(color));
			content.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
			var option = new ComboBoxItem { Content = content, Tag = preset };
			AutomationProperties.SetName(option, label);
			CmbColorPreset.Items.Add(option);
			if (MatchesColorPreset(preset))
				selected = CmbColorPreset.Items.Count - 1;
		}
		CmbColorPreset.SelectedIndex = selected;
	}

	private bool MatchesColorPreset(ColorPreset preset) =>
		Mode == preset.Mode && ColorA == preset.ColorA && ColorB == preset.ColorB;

	private void Preset_Changed(object sender, SelectionChangedEventArgs e)
	{
		if (!_ready || CmbColorPreset.SelectedItem is not ComboBoxItem { Tag: ColorPreset preset })
			return;

		_applyingColorPreset = true;
		try
		{
			CmbMode.SelectedIndex = DisplayModeIndex(preset.Mode);
			_colorEditorA.SetValue(preset.ColorA);
			_colorEditorB.SetValue(preset.ColorB);
		}
		finally
		{
			_applyingColorPreset = false;
		}
	}

	private void UpdateColorPresetAfterEdit()
	{
		if (_ready && !_applyingColorPreset &&
			CmbColorPreset.SelectedItem is ComboBoxItem { Tag: ColorPreset preset } && !MatchesColorPreset(preset))
		{
			CmbColorPreset.SelectedIndex = 0;
		}
	}

	private static void PopulateSources(ComboBox picker, IReadOnlyList<OpenDocumentChoice>? opened)
	{
		picker.Items.Add(new ComboBoxItem { Content = UiText.L("外部 PDF 文件") });
		foreach (OpenDocumentChoice document in opened ?? [])
		{
			string label = UiText.LF($"已打开 · {document.Name}");
			var option = new ComboBoxItem
			{
				Content = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis },
				Tag = document
			};
			AutomationProperties.SetName(option, label);
			ToolTipService.SetToolTip(option, document.Path);
			ToolTipService.SetToolTip((TextBlock)option.Content, document.Path);
			picker.Items.Add(option);
		}
	}

	private ComboBox SourcePicker(int side) => side == 0 ? CmbOpenDocumentA : CmbOpenDocument;

	private TextBox SourcePathField(int side) => side == 0 ? TxtPathA : TxtPath;

	private async void Source_Changed(object sender, SelectionChangedEventArgs e)
	{
		if (!_ready || _settingSource || sender is not ComboBox { SelectedItem: ComboBoxItem choice } picker)
			return;
		int side = picker == CmbOpenDocumentA ? 0 : 1;
		if (choice.Tag is OpenDocumentChoice document)
			SetOpenedSource(side, document);
		else
			await SetExternalPathAsync(side, SourcePathField(side).Text);
	}

	private void SetSourceSelection(int side, int selectedIndex)
	{
		ComboBox picker = SourcePicker(side);
		Grid pathRow = side == 0 ? ExternalPathRowA : ExternalPathRowB;
		Button browse = side == 0 ? BtnBrowseA : BtnBrowse;
		_settingSource = true;
		try
		{
			picker.SelectedIndex = selectedIndex;
			bool usingFile = selectedIndex == ExternalSourceIndex;
			if (!usingFile && (SourcePathField(side).FocusState != FocusState.Unfocused || browse.FocusState != FocusState.Unfocused))
				picker.Focus(FocusState.Keyboard);
			pathRow.Visibility = usingFile ? Visibility.Visible : Visibility.Collapsed;
		}
		finally
		{
			_settingSource = false;
		}
	}

	private void SetOpenedSource(int i, OpenDocumentChoice item, bool keepPage = false)
	{
		_generation[i]++;
		_counts[i] = item.PageCount;
		_sourcePaths[i] = item.Path;
		if (i == 0)
		{
			SelectedOpenDocumentA = item;
			BasePath = item.Path;
		}
		else
		{
			SelectedOpenDocument = item;
			ComparePath = item.Path;
		}
		ComboBox picker = SourcePicker(i);
		ComboBoxItem option = picker.Items.OfType<ComboBoxItem>().First(choice => ReferenceEquals(choice.Tag, item));
		SetSourceSelection(i, picker.Items.IndexOf(option));
		if (!keepPage)
		{
			if (i == 0)
			{
				PageA = item.CurrentPage;
				TxtPageA.Text = (PageA + 1).ToString();
			}
			else
			{
				PageB = item.CurrentPage;
				TxtPageB.Text = (PageB + 1).ToString();
			}
		}
		Hint(i).Text = UiText.LF($"共 {item.PageCount} 页 · 当前编辑内容");
		UpdateEnabled();
	}

	private void SetPathText(int i, string path)
	{
		_settingSource = true;
		try
		{
			SourcePathField(i).Text = path;
		}
		finally
		{
			_settingSource = false;
		}
	}

	private TextBlock Hint(int i)
	{
		if (i != 0)
		{
			return TxtHintB;
		}
		return TxtHintA;
	}

	private static string SourcePrompt(int index) =>
		index == 0 ? UiText.L("请选择基准文档") : UiText.L("请选择对比文档");

	private static string NormalizePath(string path)
	{
		path = path.Trim().Trim('"');
		if (!Uri.TryCreate(path, UriKind.Absolute, out Uri result) || !result.IsFile)
		{
			return path;
		}
		return result.LocalPath;
	}

	private bool SourcesReady() => SourceReady(0) && SourceReady(1);

	private bool SourceReady(int i) => _counts[i] > 0 && _sourcePaths[i].Length > 0 &&
		(SourcePicker(i).SelectedIndex != ExternalSourceIndex ||
			NormalizePath(SourcePathField(i).Text) == _sourcePaths[i]);

	private void UpdateEnabled()
	{
		bool validA = TryReadPage(TxtPageA, _counts[0], out _);
		bool validB = TryReadPage(TxtPageB, _counts[1], out _);
		ShowPageValidation(TxtPageA, TxtPageErrorA, _counts[0], validA);
		ShowPageValidation(TxtPageB, TxtPageErrorB, _counts[1], validB);
		IsPrimaryButtonEnabled = SourcesReady() && validA && validB;
	}

	private static bool TryReadPage(TextBox field, int pageCount, out int page) =>
		int.TryParse(field.Text, out page) && page >= 1 && page <= pageCount;

	private static void ShowPageValidation(TextBox field, TextBlock error, int pageCount, bool valid)
	{
		string message = pageCount > 0 && !valid ? UiText.LF($"请输入 1–{pageCount} 之间的页序号。") : "";
		if (error.Text == message)
			return;

		error.Text = message;
		error.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
		AutomationProperties.SetHelpText(field, message);
		if (error.Visibility == Visibility.Visible && error.IsLoaded && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
			FrameworkElementAutomationPeer.CreatePeerForElement(error)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
	}

	private async void Path_Changed(object sender, TextChangedEventArgs e)
	{
		if (_ready && !_settingSource)
		{
			int num = ReferenceEquals(sender, TxtPathA) ? 0 : 1;
			string text = NormalizePath(SourcePathField(num).Text);
			if (SourcePicker(num).SelectedIndex == ExternalSourceIndex && text != _sourcePaths[num])
			{
				await SetExternalPathAsync(num, text, debounce: true);
			}
		}
	}

	private async Task SetExternalPathAsync(int i, string path, bool debounce = false)
	{
		path = NormalizePath(path);
		_sourcePaths[i] = path;
		int gen = ++_generation[i];
		_counts[i] = 0;
		if (i == 0)
		{
			SelectedOpenDocumentA = null;
			BasePath = path;
		}
		else
		{
			SelectedOpenDocument = null;
			ComparePath = path;
		}
		SetSourceSelection(i, ExternalSourceIndex);
		TextBox page = i == 0 ? TxtPageA : TxtPageB;
		string initialPageText = page.Text;
		UpdateEnabled();
		if (path.Length == 0)
		{
			Hint(i).Text = SourcePrompt(i);
			return;
		}
		Hint(i).Text = UiText.L("读取页数…");
		try
		{
			if (debounce)
			{
				await Task.Delay(180);
			}
			if (_closed || gen != _generation[i])
			{
				return;
			}
			// The reader reuses an open tab when it becomes the baseline.
			if (i == 0 && CmbOpenDocumentA.Items.OfType<ComboBoxItem>().Select(item => item.Tag)
				.OfType<OpenDocumentChoice>().FirstOrDefault(document =>
					string.Equals(NormalizePath(document.Path), path, StringComparison.OrdinalIgnoreCase)) is { } openedBaseline)
			{
				SetOpenedSource(i, openedBaseline, keepPage: TryReadPage(page, openedBaseline.PageCount, out _));
				SetPathText(i, "");
				return;
			}
			if (!File.Exists(path))
			{
				throw new IOException(UiText.L("请选择存在的 PDF 文件。"));
			}
			await PdfiumGate.Instance.WaitAsync();
			int num;
			try
			{
				if (_closed || gen != _generation[i])
				{
					return;
				}
				num = await Task.Run(() =>
				{
					using PdfDocument pdfDocument = new PdfDocument(path);
					return pdfDocument.PageCount;
				});
			}
			finally
			{
				PdfiumGate.Instance.Release();
			}
			if (_closed || gen != _generation[i])
			{
				return;
			}
			_counts[i] = num;
			if (page.Text == initialPageText && !TryReadPage(page, num, out _))
				page.Text = "1";
			Hint(i).Text = UiText.LF($"共 {num} 页 · 磁盘文件");
		}
		catch (Exception ex)
		{
			if (_closed || gen != _generation[i])
			{
				return;
			}
			Hint(i).Text = UiText.L("无法读取 PDF：") + ex.Message;
		}
		UpdateEnabled();
	}

	private async void Browse_Click(object sender, RoutedEventArgs e)
	{
		if (!(_owner == null))
		{
			int i = ((!((sender as FrameworkElement)?.Tag?.ToString() == "A")) ? 1 : 0);
			string text = ((PickPathOverride == null) ? (await FilePickers.PickPdfAsync(_owner, FilePickers.DirOf((i == 0) ? BasePath : ComparePath))) : (await PickPathOverride(i)));
			string text2 = text;
			if (!_closed && !string.IsNullOrEmpty(text2))
			{
				SetPathText(i, text2);
				await SetExternalPathAsync(i, text2);
			}
		}
	}

	private void SldTol_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
	{
		if (TxtTol != null)
		{
			SyncTolerance();
		}
	}

	private void Mode_Changed(object sender, SelectionChangedEventArgs e) => UpdateColorPresetAfterEdit();

	private void SyncTolerance()
	{
		ToleranceMm = Math.Round(SldTol.Value) * 0.1;
		TxtTol.Text = ((ToleranceMm <= 0.0) ? UiText.L("未启用") : $"{ToleranceMm:0.0} mm");
	}

	private void OnClosing(ContentDialog sender, ContentDialogClosingEventArgs args)
	{
		if (args.Result == ContentDialogResult.Primary)
		{
			if (!SourcesReady() || !TryReadPage(TxtPageA, _counts[0], out int pageA) || !TryReadPage(TxtPageB, _counts[1], out int pageB))
			{
				args.Cancel = true;
				UpdateEnabled();
				return;
			}
			PageA = pageA - 1;
			PageB = pageB - 1;
			Align = AlignFromUi();
			Canceled = false;
			_store.Update(new OverlayCompareConfig
			{
				ComparePath = ComparePath,
				PageB1 = pageB,
				Align = (int)Align,
				ToleranceMm = ToleranceMm,
				ColorA = OverlayCompareStore.Pack(ColorA),
				ColorB = OverlayCompareStore.Pack(ColorB),
				DisplayMode = (int)Mode
			});
		}
	}

	internal OverlayCompositor.AlignMode AlignFromUi()
	{
		return (OverlayCompositor.AlignMode)Math.Max(0, CmbAlign.SelectedIndex);
	}

	internal string? LastCompareDir()
	{
		return FilePickers.FirstUsableDir(FilePickers.DirOf(ComparePath), FilePickers.DirOf(_mem.ComparePath));
	}

	internal void SetToleranceSlider(double value)
	{
		SldTol.Value = value;
	}
}
