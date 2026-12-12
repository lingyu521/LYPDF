using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.UI;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunComparisonGroupProbeAsync(string directory)
	{
		string proof = Path.Combine(directory, "comparison-groups.json");
		var previousSize = AppWindow.Size;
		int previousTheme = CmbTheme.SelectedIndex;
		OverlaySettingsDialog? dialog = null;
		Task<ContentDialogResult>? finished = null;
		try
		{
			string baseline = Path.Combine(directory, "annotation-markup.pdf");
			string target = Path.Combine(directory, "annotation-markup-original.pdf");
			string probePath = Path.Combine(directory, "comparison-preferences.json");
			File.WriteAllText(probePath, "{}");
			RegionCheck(OverlayCompareStore.Load(probePath).Config.DisplayMode == (int)OverlayCompositor.DisplayMode.Blend,
				"missing display mode uses Multiply");
			File.WriteAllText(probePath, """{"DisplayMode":99}""");
			RegionCheck(OverlayCompareStore.Load(probePath).Config.DisplayMode == (int)OverlayCompositor.DisplayMode.Blend,
				"unknown display mode uses Multiply");
			File.WriteAllText(probePath,
				"""{"DisplayMode":1,"OverlapColor":-3618616,"PageB1":2,"Align":1,"ToleranceMm":0.4,"ColorA":-15720400,"ColorB":-11259376}""");
			var legacyStore = OverlayCompareStore.Load(probePath);
			var legacy = legacyStore.Config;
			RegionCheck(legacy.DisplayMode == (int)OverlayCompositor.DisplayMode.Blend && legacy.PageB1 == 2 &&
				legacy.Align == 1 && legacy.ToleranceMm == .4 && legacy.ColorA == -15720400 && legacy.ColorB == -11259376,
				"legacy mode uses Multiply while keeping the other preferences");
			legacy.DisplayMode = (int)OverlayCompositor.DisplayMode.Screen;
			legacyStore.Update(legacy);
			using (var saved = JsonDocument.Parse(File.ReadAllText(probePath)))
				RegionCheck(saved.RootElement.GetProperty("DisplayMode").GetInt32() == 2 &&
					!saved.RootElement.TryGetProperty("OverlapColor", out _), "the saved preferences use the current mode schema");
			RegionCheck(OverlayCompareStore.Load(probePath).Config.DisplayMode == 2, "a saved Screen preference reopens as Screen");
			var results = new System.Collections.Generic.List<object>();
			foreach (var (themeIndex, theme, elementTheme) in new[]
				{ (1, "Light", ElementTheme.Light), (2, "Dark", ElementTheme.Dark), (3, "CoolGray", ElementTheme.Dark) })
			{
				ApplyThemeSelection(themeIndex);
				await RegionWaitAsync(() => RootGrid.ActualTheme == elementTheme && CmbTheme.SelectedIndex == themeIndex,
					"the owner uses the test theme");

				var store = new OverlayCompareStore(Path.Combine(directory, $"comparison-{theme}.json"));
				dialog = new OverlaySettingsDialog(0, 2, store, this, [new("基准图纸.pdf", baseline, 2, 0)], baseline);
				finished = DialogHost.ShowAsync(dialog, RootGrid);
				await RegionWaitAsync(() => dialog.IsLoaded && Control<Border>("CompareSourceGroupB").ActualHeight > 100,
					"comparison dialog and both document groups are on screen");
				var first = Control<Border>("CompareSourceGroupA");
				var second = Control<Border>("CompareSourceGroupB");
				var page = Control<TextBox>("TxtPageB");
				var path = Control<TextBox>("TxtPath");
				var combo = Control<ComboBox>("CmbOpenDocument");
				var comboA = Control<ComboBox>("CmbOpenDocumentA");
				var externalA = Control<Grid>("ExternalPathRowA");
				var externalB = Control<Grid>("ExternalPathRowB");
				var openA = (ComboBoxItem)comboA.SelectedItem;
				var openChoiceForB = combo.Items.OfType<ComboBoxItem>().Single(option =>
					option.Tag is OverlaySettingsDialog.OpenDocumentChoice);
				RegionCheck(openA.Tag is OverlaySettingsDialog.OpenDocumentChoice &&
					combo.SelectedIndex == OverlaySettingsDialog.ExternalSourceIndex &&
					Equals(((ComboBoxItem)combo.SelectedItem).Content, UiText.L("外部 PDF 文件")) &&
					externalA.Visibility == Visibility.Collapsed && externalB.Visibility == Visibility.Visible &&
					Control<TextBlock>("TxtHintA").Text == UiText.Format("共 {0} 页 · 当前编辑内容", 2),
					"open A shows its current edits, and external B shows a single file input");
				RegionCheck(first.Background is SolidColorBrush && second.Background is SolidColorBrush &&
					first.BorderBrush is SolidColorBrush && first.BorderThickness.Left == 1 &&
					Math.Abs(first.ActualWidth - second.ActualWidth) < 1,
					"both document groups are equally aligned with a theme background and border");
				RegionCheck(AutomationProperties.GetHeadingLevel(Control<TextBlock>("CompareSourceHeadingB")) == AutomationHeadingLevel.Level2 &&
					ReferenceEquals(AutomationProperties.GetLabeledBy(combo), Control<TextBlock>("CompareSourceHeadingB")) &&
					ReferenceEquals(AutomationProperties.GetLabeledBy(page), Control<TextBlock>("ComparePageLabelB")) &&
					AutomationProperties.GetName(path).Length > 0, "headings and fields have their accessible names");
				RegionCheck(dialog.Mode == OverlayCompositor.DisplayMode.Blend &&
					HasSupportedModes(Control<ComboBox>("CmbMode")), "fresh dialog defaults to Multiply and offers both current modes");
				RegionCheck(Equals(Control<TextBlock>("TxtHintB").Text, UiText.L("请选择对比文档")) &&
					!dialog.IsPrimaryButtonEnabled, "blank comparison has an inline prompt and disabled action");

				var colorA = Control<Button>("BtnColorA");
				var colorB = Control<Button>("BtnColorB");
				var mode = Control<ComboBox>("CmbMode");
				var alignment = Control<ComboBox>("CmbAlign");
				var palettes = Control<ComboBox>("CmbColorPreset");
				var contentScroll = (ScrollViewer)dialog.Content;
				double modeTop = mode.TransformToVisual(contentScroll).TransformPoint(default).Y;
				double alignmentTop = alignment.TransformToVisual(contentScroll).TransformPoint(default).Y;
				double paletteTop = palettes.TransformToVisual(contentScroll).TransformPoint(default).Y;
				RegionCheck(Math.Abs(modeTop - alignmentTop) < 2 && modeTop < paletteTop &&
					paletteTop < first.TransformToVisual(contentScroll).TransformPoint(default).Y,
					"display mode and page alignment share the top row above the presets and documents");
				RegionCheck(palettes.Items.Count == 7 && palettes.SelectedIndex == 0 &&
					Equals(((ComboBoxItem)palettes.Items[0]).Content, UiText.L("自定义")),
					"there are six palettes plus Custom");
				alignment.SelectedIndex = 1;
				dialog.SetToleranceSlider(4);
				(OverlayCompositor.DisplayMode Mode, uint A, uint B)[] expected =
				[
					(OverlayCompositor.DisplayMode.Blend, 0xFF8FB7E7, 0xFFEBB892),
					(OverlayCompositor.DisplayMode.Blend, 0xFFE494B7, 0xFF94E4B8),
					(OverlayCompositor.DisplayMode.Blend, 0xFFB088DC, 0xFF94BF76),
					(OverlayCompositor.DisplayMode.Screen, 0xFF17427C, 0xFF785910),
					(OverlayCompositor.DisplayMode.Screen, 0xFF78174E, 0xFF17784E),
					(OverlayCompositor.DisplayMode.Screen, 0xFF75378F, 0xFF4F8627)
				];
				for (int i = 0; i < expected.Length; i++)
				{
					palettes.SelectedIndex = i + 1;
					var values = expected[i];
					RegionCheck(dialog.Mode == values.Mode && dialog.ColorA == values.A && dialog.ColorB == values.B &&
						HasSwatch(colorA, values.A) && HasSwatch(colorB, values.B) &&
						alignment.SelectedIndex == 1 && dialog.ToleranceSliderValue == 4,
						"palette applies the exact colors and mode without touching alignment or tolerance: " + (i + 1));
				}
				palettes.SelectedIndex = 0;
				RegionCheck(dialog.ColorA == expected[^1].A && dialog.ColorB == expected[^1].B,
					"explicit Custom preserves the current colors");
				palettes.SelectedIndex = 1;
				mode.SelectedIndex = 1;
				RegionCheck(palettes.SelectedIndex == 0 && dialog.Mode == OverlayCompositor.DisplayMode.Screen,
					"editing the display mode releases the preset");
				palettes.SelectedIndex = 5;
				((ColorEditor)((Flyout)colorA.Flyout).Content).SetValue(0xFF3255AA);
				RegionCheck(palettes.SelectedIndex == 0 && dialog.ColorA == 0xFF3255AA && dialog.ColorB == expected[4].B &&
					dialog.Mode == OverlayCompositor.DisplayMode.Screen, "custom RGB updates the same editor and keeps the companion color");
				((ColorEditor)((Flyout)colorB.Flyout).Content).SetValue(0xFF808080);
				RegionCheck(dialog.ColorB == 0xFF808080 && HasSwatch(colorB, 0xFF808080),
					"custom gray keeps its patch, code and accessible description");
				var stateContrast = new System.Collections.Generic.Dictionary<string, double>();
				var presenter = TypographyVisuals(colorB).OfType<ContentPresenter>().Single(p => p.Content == colorB.Content);
				Color dialogBackground = dialog.DragState.Surface is Border { Background: SolidColorBrush background }
					? background.Color
					: ThemePalette.Color("PanelBg");
				foreach (string state in new[] { "Normal", "PointerOver", "Pressed" })
				{
					RegionCheck(VisualStateManager.GoToState(colorB, state, useTransitions: false), "the color button has state " + state);
					await Task.Delay(75);
					stateContrast.Add(state, ColorButtonContrast(presenter, second, dialogBackground));
					RegionCheck(stateContrast[state] >= 4.5 && HasSwatch(colorB, 0xFF808080),
						$"{theme} color code remains readable and the swatch retains its color in {state}");
				}
				VisualStateManager.GoToState(colorB, "Normal", useTransitions: false);
				RegionCheck(colorB.Focus(FocusState.Keyboard), "the color button can receive keyboard focus");
				await Task.Delay(75);
				stateContrast.Add("KeyboardFocus", ColorButtonContrast(presenter, second, dialogBackground));
				RegionCheck(stateContrast["KeyboardFocus"] >= 4.5, "the color code is readable with keyboard focus");
				await CaptureDialogAsync(dialog, Path.Combine(directory, $"comparison-{theme}-swatch.png"));
				if (theme == "Light")
					palettes.SelectedIndex = 2;

				var tabs = TypographyVisuals(dialog.Content as DependencyObject).OfType<Control>()
					.Where(control => control.IsTabStop).ToList();
				RegionCheck(tabs.IndexOf(mode) >= 0 && tabs.IndexOf(mode) < tabs.IndexOf(alignment) &&
					tabs.IndexOf(alignment) < tabs.IndexOf(palettes) && tabs.IndexOf(palettes) < tabs.IndexOf(colorA) &&
					tabs.IndexOf(colorA) < tabs.IndexOf(combo) && tabs.IndexOf(combo) < tabs.IndexOf(path),
					"focusable controls follow the visual and XAML order");
				foreach (var control in new Control[] { colorA, combo, path, page })
				{
					RegionCheck(control.Focus(FocusState.Keyboard) &&
						ReferenceEquals(FocusManager.GetFocusedElement(dialog.XamlRoot), control),
						"keyboard-visible focus reaches " + control.Name);
				}

				dialog.PickPathOverride = _ => Task.FromResult<string?>(target);
				InvokeRegionButton(Control<Button>("BtnBrowse"));
				await RegionWaitAsync(() => dialog.IsPrimaryButtonEnabled &&
					Control<TextBlock>("TxtHintB").Text == UiText.Format("共 {0} 页 · 磁盘文件", 2),
					"external comparison validates and states that it reads the file on disk");
				combo.SelectedItem = openChoiceForB;
				RegionCheck(externalB.Visibility == Visibility.Collapsed && dialog.SelectedOpenDocument?.Path == baseline &&
					dialog.PageBText == "1" && dialog.HintText == UiText.Format("共 {0} 页 · 当前编辑内容", 2),
					"switching to an open document hides the path and uses its current page");
				combo.SelectedIndex = OverlaySettingsDialog.ExternalSourceIndex;
				await RegionWaitAsync(() => dialog.IsPrimaryButtonEnabled && externalB.Visibility == Visibility.Visible &&
					dialog.SelectedOpenDocument == null && path.Text == target,
					"switching back restores the external path");
				path.Text = baseline;
				await RegionWaitAsync(() => dialog.IsPrimaryButtonEnabled && dialog.ComparePath == baseline &&
					dialog.SelectedOpenDocument == null, "B can use the on-disk version of the same file as A");
				path.Text = target;
				combo.SelectedItem = openChoiceForB;
				await Task.Delay(220);
				RegionCheck(dialog.SelectedOpenDocument?.Path == baseline && externalB.Visibility == Visibility.Collapsed,
					"a stale external read cannot overwrite the open selection");
				combo.SelectedIndex = OverlaySettingsDialog.ExternalSourceIndex;
				await RegionWaitAsync(() => dialog.IsPrimaryButtonEnabled && path.Text == target,
					"the external input recovers from a source switch while validating");

				var pathA = Control<TextBox>("TxtPathA");
				comboA.SelectedIndex = OverlaySettingsDialog.ExternalSourceIndex;
				pathA.Text = baseline;
				await RegionWaitAsync(() => ReferenceEquals(comboA.SelectedItem, openA) &&
					externalA.Visibility == Visibility.Collapsed && dialog.SelectedOpenDocumentA?.Path == baseline,
					"opening the same baseline from disk shows the existing tab as the active source");
				comboA.SelectedIndex = OverlaySettingsDialog.ExternalSourceIndex;
				RegionCheck(pathA.Text.Length == 0 && externalA.Visibility == Visibility.Visible,
					"A can switch to another disk file immediately after resolving an open baseline");
				pathA.Text = target;
				await RegionWaitAsync(() => dialog.IsPrimaryButtonEnabled && dialog.SelectedOpenDocumentA == null &&
					dialog.BasePath == target, "A can independently validate a different disk file");
				comboA.SelectedItem = openA;
				var pageA = Control<TextBox>("TxtPageA");
				var errorA = Control<TextBlock>("TxtPageErrorA");
				var errorB = Control<TextBlock>("TxtPageErrorB");
				string pageRange = UiText.Format("请输入 1–{0} 之间的页序号。", 2);
				page.Text = "99";
				await RegionWaitAsync(() => !dialog.IsPrimaryButtonEnabled && errorB.Visibility == Visibility.Visible &&
					errorB.Text == pageRange && AutomationProperties.GetHelpText(page) == pageRange && errorA.Visibility == Visibility.Collapsed,
					"an invalid B page shows its range next to the field and in its accessible help");
				RegionCheck(page.Text == "99" && path.Text == target && dialog.SelectedOpenDocumentA?.Path == baseline,
					"validation keeps the typed page and both document sources");
				pageA.Text = "0";
				page.Text = "2";
				await RegionWaitAsync(() => !dialog.IsPrimaryButtonEnabled && errorA.Visibility == Visibility.Visible &&
					errorA.Text == pageRange && AutomationProperties.GetHelpText(pageA) == pageRange &&
					errorB.Visibility == Visibility.Collapsed && AutomationProperties.GetHelpText(page).Length == 0,
					"correcting B clears its error while an invalid A page still blocks comparison");
				await CaptureDialogAsync(dialog, Path.Combine(directory, $"comparison-{theme}-invalid-page.png"));
				pageA.Text = "1";
				await RegionWaitAsync(() => dialog.IsPrimaryButtonEnabled && errorA.Visibility == Visibility.Collapsed &&
					AutomationProperties.GetHelpText(pageA).Length == 0, "correcting A clears the error and restores the action");

				await Task.Delay(140);
				await CaptureDialogAsync(dialog, Path.Combine(directory, $"comparison-{theme}.png"));
				var scroller = (ScrollViewer)dialog.Content;
				double scrollHeight = 0;
				if (theme == "Dark")
				{
					double scale = RootGrid.XamlRoot.RasterizationScale;
					AppWindow.Resize(new SizeInt32((int)(760 * scale), (int)(610 * scale)));
					await RegionWaitAsync(() => RootGrid.XamlRoot.Size.Height < 640 && scroller.ScrollableHeight > 10,
						"short window gives local scrolling");
					scrollHeight = scroller.ScrollableHeight;
					scroller.ChangeView(null, scrollHeight, null, disableAnimation: true);
					await RegionWaitAsync(() => scroller.VerticalOffset >= scrollHeight - 1,
						"short window scrolls to the last option");
					RegionCheck(Control<Button>("PrimaryButton").ActualHeight >= 24, "primary action remains accessible while scrolled");
					await CaptureDialogAsync(dialog, Path.Combine(directory, "comparison-Dark-compact.png"));
				}
				var surface = (SolidColorBrush)first.Background;
				results.Add(new { Theme = theme, CardArgb = surface.Color.ToString(),
					Width = first.ActualWidth, Height = first.ActualHeight, ScrollHeight = scrollHeight, ColorCodeContrast = stateContrast });
				InvokeRegionButton(Control<Button>("PrimaryButton"));
				RegionCheck(await finished == ContentDialogResult.Primary && dialog.PageB == 1 &&
					dialog.SelectedOpenDocumentA?.Path == baseline && dialog.ComparePath == target,
					"start returns the correct paths and page");
				uint chosenA = dialog.ColorA, chosenB = dialog.ColorB;
				var chosenMode = dialog.Mode;
				var reopened = new OverlaySettingsDialog(0, 2,
					OverlayCompareStore.Load(Path.Combine(directory, $"comparison-{theme}.json")), this,
					[new("基准图纸.pdf", baseline, 2, 0), new("对比图纸.pdf", target, 2, 1)], baseline);
				var reopenedPalettes = (ComboBox)reopened.FindName("CmbColorPreset");
				RegionCheck(reopenedPalettes.SelectedIndex == (theme == "Light" ? 2 : 0) &&
					reopened.ColorA == chosenA && reopened.ColorB == chosenB && reopened.Mode == chosenMode,
					"reopening restores the exact preset or the manually edited colors");
				dialog = null;
				finished = null;

				foreach (bool vector in new[] { true, false })
				{
					var settings = new ExportSettingsDialog(842, 595, 150, chosenMode, vector);
					var export = DialogHost.ShowAsync(settings, RootGrid);
					await RegionWaitAsync(() => settings.IsLoaded && settings.ActualWidth > 0, "export settings are visible");
					var exportModes = (ComboBox)settings.FindName("CmbMode");
					RegionCheck(HasSupportedModes(exportModes), "export offers Multiply and Screen");
					exportModes.SelectedIndex = 0;
					settings.CommitSelection();
					RegionCheck(settings.SelectedMode == OverlayCompositor.DisplayMode.Blend, "export selects Multiply");
					exportModes.SelectedIndex = 1;
					settings.CommitSelection();
					RegionCheck(settings.SelectedMode == OverlayCompositor.DisplayMode.Screen, "export selects Screen");
					var notice = TypographyVisuals(settings).OfType<InfoBar>().Single(bar => bar.Name == "VectorExportNotice");
					if (vector)
					{
						await RegionWaitAsync(() => notice.IsLoaded && notice.IsOpen && notice.Visibility == Visibility.Visible &&
							notice.ActualHeight > 0, $"{theme} vector warning is arranged");
						RegionCheck(notice.Severity == InfoBarSeverity.Warning && notice.Message ==
							UiText.L("矢量 PDF 可能较大，打开和渲染也可能较慢。建议导出位图 PDF。") &&
							settings.PrimaryButtonText == UiText.L("导出"), "the vector dialog shows the warning and its export action");
						await CaptureDialogAsync(settings, Path.Combine(directory, $"vector-export-{theme}.png"));
					}
					else
						RegionCheck(!notice.IsOpen && notice.Visibility == Visibility.Collapsed, "raster export has no vector warning");
					settings.Hide();
					RegionCheck(await export.WaitAsync(TimeSpan.FromSeconds(5)) == ContentDialogResult.None,
						"closing the export settings does not proceed to file selection");
				}
			}
			File.WriteAllText(proof, JsonSerializer.Serialize(new { Passed = true, Themes = results, Keyboard = true,
				AccessibleNames = true, EmptyHint = true, ValidatedFilesAndPages = true, PageErrorsForBothSources = true,
				SourceModeAndCurrentEditsVisible = true, SourceSwitchKeepsExternalPath = true, StaleSourceReadRejected = true,
				BaselineReusesVisibleOpenChoice = true, DiskVersionOfOpenComparison = true,
				DefaultsToMultiply = true, LegacyModeMigrates = true, SupportedModeCount = 2,
				ExactPalettes = 6, CustomRgb = true, SettingsAboveSources = true, RememberedColors = true, VectorWarning = true }));
			FinishSelfTest(null);
		}
		catch (Exception ex)
		{
			dialog?.Hide();
			if (finished != null)
				await finished;
			File.WriteAllText(proof, JsonSerializer.Serialize(new { Passed = false, Error = ex.ToString() }));
			FinishSelfTest(ex.ToString());
		}
		finally
		{
			ApplyThemeSelection(previousTheme);
			AppWindow.Resize(previousSize);
		}

		static bool HasSupportedModes(ComboBox picker) =>
			picker.Items.OfType<ComboBoxItem>().Select(option => option.Content?.ToString())
				.SequenceEqual(new[] { UiText.L("正片叠底"), UiText.L("滤色") });

		static bool HasSwatch(Button button, uint argb)
		{
			string text = $"#{argb & 0xFFFFFF:X6}";
			return button.Content is StackPanel { Children.Count: 2 } content &&
				content.Children[0] is Border { Background: SolidColorBrush brush } &&
				brush.Color.Equals(Color.FromArgb(255, (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb)) &&
				content.Children[1] is TextBlock label && label.Text == text &&
				AutomationProperties.GetHelpText(button) == text;
		}

		static double ColorButtonContrast(ContentPresenter presenter, Border card, Color dialogBackground)
		{
			var code = (TextBlock)((StackPanel)presenter.Content).Children[1];
			var foreground = ((SolidColorBrush)code.Foreground).Color;
			var button = ((SolidColorBrush)presenter.Background).Color;
			var surface = ((SolidColorBrush)card.Background).Color;
			Color background = Composite(button, Composite(surface, dialogBackground));
			double text = Luminance(Composite(foreground, background));
			double fill = Luminance(background);
			return (Math.Max(text, fill) + 0.05) / (Math.Min(text, fill) + 0.05);

			static Color Composite(Color front, Color back)
			{
				double alpha = front.A / 255.0;
				return Color.FromArgb(255, Channel(front.R, back.R), Channel(front.G, back.G), Channel(front.B, back.B));
				byte Channel(byte foreground, byte background) => (byte)Math.Round(foreground * alpha + background * (1 - alpha));
			}

			static double Luminance(Color color) => 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
			static double Linear(byte channel)
			{
				double value = channel / 255.0;
				return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
			}
		}

		T Control<T>(string name) where T : FrameworkElement =>
			TypographyVisuals(dialog!).OfType<T>().Single(element => element.Name == name);
	}

	private static async Task CaptureDialogAsync(FrameworkElement element, string path)
	{
		var rendered = new RenderTargetBitmap();
		await rendered.RenderAsync(element);
		byte[] pixels = (await rendered.GetPixelsAsync()).ToArray();
		using var output = File.Create(path);
		using var stream = output.AsRandomAccessStream();
		var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
		encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
			(uint)rendered.PixelWidth, (uint)rendered.PixelHeight, 96, 96, pixels);
		await encoder.FlushAsync();
	}
}

