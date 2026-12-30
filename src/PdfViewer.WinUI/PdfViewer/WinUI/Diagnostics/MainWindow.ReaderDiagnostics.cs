using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.Windows.Storage.Pickers;
using PdfViewer.Annotations;
using PdfViewer.Automation;
using PdfViewer.Cad;
using PdfViewer.Drawings;
using PdfViewer.Localization;
using PdfViewer.Ocr;
using PdfViewer.Services;
using PdfViewer.Services.Annotations;
using PdfViewer.Services.App;
using PdfViewer.Services.Automation;
using PdfViewer.Services.Cad;
using PdfViewer.Services.Drawings;
using PdfViewer.Services.Ocr;
using PdfViewer.Services.Signatures;
using PdfViewer.Services.Theme;
using PdfViewer.UndoRedo;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;
using WinRT;
using WinRT.Interop;
using WinRT.LYPDF_WinUIVtableClasses;
using WinUI.TableView;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Text;
using Windows.UI.ViewManagement;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task VerifyGeneralSettingsAsync()
	{
		GeneralSettings state = CurrentGeneralSettings();
		SizeInt32 size = AppWindow.Size;
		ElementTheme theme = RootGrid.RequestedTheme;
		ViewerPreferences preferences = JsonSerializer.Deserialize<ViewerPreferences>(JsonSerializer.Serialize(_viewerPreferences));
		int version = _doc.ContentVersion;
		byte[] pdfBytes = File.ReadAllBytes(_doc.FilePath);
		string folder = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa", "settings");
		Directory.CreateDirectory(folder);
		string prefPath = System.IO.Path.Combine(folder, "preferences.json");
		string fontPath = System.IO.Path.Combine(folder, "font.json");
		string automationPath = System.IO.Path.Combine(folder, "automation.json");
		preferences.Save(prefPath);
		UiFonts.SavePreference(UiFonts.PreferSystem, fontPath);
		AutomationConfigurationStore.Save(new AutomationConfiguration(), automationPath);
		byte[] originalPref = File.ReadAllBytes(prefPath);
		byte[] originalFont = File.ReadAllBytes(fontPath);
		try
		{
			RegionCheck(MainMenu.Items.OfType<MenuBarItem>().Single((MenuBarItem m) => m.Title == "文件").Items.Contains(MenuSettings), "settings entry inside File menu");
			RegionCheck(!MainMenu.Items.OfType<MenuBarItem>().Single((MenuBarItem m) => m.Title == "视图").Items.OfType<MenuFlyoutItemBase>().Any((MenuFlyoutItemBase i) => i is ToggleMenuFlyoutItem toggleMenuFlyoutItem && toggleMenuFlyoutItem.Text.Contains("系统界面字体")), "font setting removed from View menu");
			MenuSettings_Click(null, new RoutedEventArgs());
			await RegionWaitAsync(() => _settingsDialog?.IsLoaded ?? false, "File settings handler opens dialog");
			_settingsDialog.SetValues(new GeneralSettings(2, 3, !state.SystemFont, 500.0, 240.0));
			_settingsDialog.Hide();
			await RegionWaitAsync(() => _settingsDialog == null, "menu dialog cancel");
			RegionCheck(CurrentGeneralSettings() == state, "cancel leaves live settings unchanged");
			ElementTheme[] array = new ElementTheme[2]
			{
				ElementTheme.Light,
				ElementTheme.Dark
			};
			foreach (ElementTheme current in array)
			{
				int[] array2 = new int[2] { 1280, 760 };
				foreach (int width in array2)
				{
					double num3 = RootGrid.XamlRoot?.RasterizationScale ?? 1.0;
					AppWindow.Resize(new SizeInt32((int)((double)width * num3), (int)((double)((width == 760) ? 640 : 820) * num3)));
					RootGrid.RequestedTheme = current;
					await Settle();
					Task pending = ShowGeneralSettingsAsync(prefPath, fontPath, automationPath);
					await RegionWaitAsync(() => _settingsDialog?.IsLoaded ?? false, "settings theme dialog");
					GeneralSettingsDialog dialog = _settingsDialog;
					await Settle();
					Button[] source = TypographyVisuals(dialog).OfType<Button>().ToArray();
					Button button = source.Single((Button b) => b.Name == "PrimaryButton");
					Windows.Foundation.Point point = button.TransformToVisual(RootGrid).TransformPoint(default);
					RegionCheck(point.X >= 0.0 && point.Y >= 0.0 && point.X + button.ActualWidth <= RootGrid.ActualWidth + 1.0 && point.Y + button.ActualHeight <= RootGrid.ActualHeight + 1.0, "settings footer fits window");
					dialog.SetValues(new GeneralSettings(2, 3, SystemFont: true, 600.0, 320.0));
					InvokeRegionButton(source.Single((Button b) => b.Name == "SettingsDefaults"));
					await RegionWaitAsync(() => dialog.TryGetValues(out GeneralSettings values2) && values2 == new GeneralSettings(2, 0, SystemFont: false, 340.0, 140.0), "defaults staged");
					RegionCheck(File.ReadAllBytes(prefPath).SequenceEqual(originalPref) && File.ReadAllBytes(fontPath).SequenceEqual(originalFont), "restore defaults does not save early");
					await SaveTypographyImageAsync(dialog, $"settings-{current}-{width}");
					dialog.Hide();
					await pending;
				}
			}
			Task saving = ShowGeneralSettingsAsync(prefPath, fontPath, automationPath);
			await RegionWaitAsync(() => _settingsDialog?.IsLoaded ?? false, "settings save dialog");
			GeneralSettingsDialog active = _settingsDialog;
			GeneralSettings target = new GeneralSettings(2, 2, !state.SystemFont, 420.0, 240.0);
			active.SetValues(target);
			active.SelectCategory("workspace");
			await Settle();
			TypographyVisuals(active).OfType<NumberBox>().Single((NumberBox b) => b.Name == "SettingsPanelWidth").Value = double.NaN;
			InvokeRegionButton(TypographyVisuals(active).OfType<Button>().Single((Button b) => b.Name == "PrimaryButton"));
			await Settle();
			RegionCheck(active.IsLoaded && !saving.IsCompleted && TypographyVisuals(active).OfType<TextBlock>().Single((TextBlock b) => b.Name == "SettingsError").Visibility == Visibility.Visible, "invalid setting keeps dialog open with error");
			active.SetValues(target);
			InvokeRegionButton(TypographyVisuals(active).OfType<Button>().Single((Button b) => b.Name == "PrimaryButton"));
			await saving;
			ViewerPreferences viewerPreferences = ViewerPreferences.Load(prefPath);
			RegionCheck(viewerPreferences.ThemeIndex == 2 && viewerPreferences.BackdropIndex == 2 && viewerPreferences.PanelWidth == 420.0 && viewerPreferences.ThumbnailSize == 140.0 && UiFonts.ReadPreference(fontPath) == target.SystemFont, "general and font preferences read back; thumbnail size remains session-only");
			RegionCheck(viewerPreferences.StampFolder == preferences.StampFolder && viewerPreferences.PanelLayoutVersion == preferences.PanelLayoutVersion && JsonSerializer.Serialize(viewerPreferences.Toolbars) == JsonSerializer.Serialize(preferences.Toolbars), "preserve unrelated preferences");
			RegionCheck(RootGrid.RequestedTheme == ElementTheme.Dark && BackdropKind == "Mica" && SidePanelColumn.Width.Value == 420.0 && _thumbSize == 240.0, "saved settings applied live except font");
			Task reopening = ShowGeneralSettingsAsync(prefPath, fontPath, automationPath);
			await RegionWaitAsync(() => _settingsDialog?.IsLoaded ?? false, "reopen saved settings");
			RegionCheck(_settingsDialog.TryGetValues(out GeneralSettings values) && values == target, "reopen shows saved options");
			_settingsDialog.Hide();
			await reopening;
			(int, string)[] array3 = new (int, string)[4]
			{
				(0, "None"),
				(1, "MicaAlt"),
				(2, "Mica"),
				(3, "Acrylic")
			};
			for (int num4 = 0; num4 < array3.Length; num4++)
			{
				var (backdrop, text) = array3[num4];
				SaveGeneralSettings(target with
				{
					Backdrop = backdrop
				}, prefPath, fontPath);
				RegionCheck(BackdropKind == text, "background label maps to actual material: " + backdrop);
			}
			GeneralSettings generalSettings = CurrentGeneralSettings(fontPath);
			byte[] array4 = File.ReadAllBytes(fontPath);
			string text2 = System.IO.Path.Combine(folder, "directory-not-a-file");
			Directory.CreateDirectory(text2);
			bool flag = false;
			try
			{
				SaveGeneralSettings(new GeneralSettings(1, 0, state.SystemFont, 500.0, 100.0), text2, fontPath);
			}
			catch (IOException)
			{
				flag = true;
			}
			catch (UnauthorizedAccessException)
			{
				flag = true;
			}
			RegionCheck(flag && CurrentGeneralSettings(fontPath) == generalSettings && File.ReadAllBytes(fontPath).SequenceEqual(array4), "failed write rolls back font and leaves live controls unchanged");
			RegionCheck(_doc.ContentVersion == version && File.ReadAllBytes(_doc.FilePath).SequenceEqual(pdfBytes), "UI settings leave PDF and annotations unchanged");
			_stLog.Add("GENERAL_SETTINGS_OK fileMenu+fontMoved+lightDark+narrowWindow+cancel+stagedDefaults+validation+saveReadback+liveApply+fontRestart+unrelatedPreferences+fourBackdropMappings+failedWriteRollback+pdfUnchanged");
		}
		finally
		{
			GeneralSettingsDialog settingsDialog = _settingsDialog;
			if ((object)settingsDialog != null && settingsDialog.IsLoaded)
			{
				_settingsDialog.Hide();
			}
			_viewerPreferences.ThemeIndex = preferences.ThemeIndex;
			_viewerPreferences.BackdropIndex = preferences.BackdropIndex;
			_viewerPreferences.PanelWidth = preferences.PanelWidth;
			_viewerPreferences.ThumbnailSize = preferences.ThumbnailSize;
			CmbTheme.SelectedIndex = state.Theme;
			CmbBackdrop.SelectedIndex = state.Backdrop;
			SetPanelWidth(state.PanelWidth);
			_thumbSize = state.ThumbnailSize;
			UpdateThumbnailDimensions();
			RootGrid.RequestedTheme = theme;
			AppWindow.Resize(size);
		}
		async Task Settle()
		{
			RootGrid.UpdateLayout();
			await Task.Delay(90);
			RootGrid.UpdateLayout();
		}
	}

	private async Task VerifyInteractionRefinementsAsync()
	{
		SetAnnotTool(null);
		GoToFitPage(0);
		_ = _s;
		_ = _doc;
		AnnotSpec text = new AnnotSpec
		{
			Type = "text",
			Text = "ABC中文\ntail",
			Pts = new List<PdfPoint>
			{
				new PdfPoint(50.0, 100.0),
				new PdfPoint(180.0, 160.0)
			}
		};
		RegenerateText(text);
		CommitSpec(text);
		BeginInlineText(text);
		RootGrid.UpdateLayout();
		await Task.Delay(30);
		Check(_inlineTextEditor.Background is SolidColorBrush { Color: { A: 0 } } && _inlineTextEditor.BorderThickness.Left == 0.0, "编辑器必须透明且默认无边框");
		Check(PropTextFont.Items.Count > 10 && PropTextFont.Items.Contains("Arial"), "字体列表必须来自安装字体");
		_inlineTextEditor.Document.Selection.SetRange(0, 3);
		PropTextFont.SelectedItem = "Arial";
		PropTextSize.Value = 28.0;
		List<TextFormatRun> source = ReadInlineRuns(GetInlineText());
		Check(source.Any((TextFormatRun r) => r.Start == 0 && r.Length == 3 && r.FontSize == 28.0 && r.FontFamily == "Arial") && source.Any((TextFormatRun r) => r.Start == 3 && r.FontSize == 14.0), "选段字体/字号立即生效，其他文字不变");
		PropTextAlignment.SelectedIndex = 1;
		PropTextFrame.IsChecked = true;
		int ok;
		if (_inlineTextEditor.Document.GetRange(0, 1).ParagraphFormat.Alignment == Microsoft.UI.Text.ParagraphAlignment.Center)
		{
			Polygon? inlineTextFrame = _inlineTextFrame;
			ok = (((object)inlineTextFrame != null && inlineTextFrame.Visibility == Visibility.Visible) ? 1 : 0);
		}
		else
		{
			ok = 0;
		}
		Check((byte)ok != 0, "居中和外框编辑中立即生效");
		FinishInlineText();
		Check(text.TextFrame && text.TextAlignment == 1 && text.TextRuns.Any((TextFormatRun r) => r.FontSize == 28.0), "选段格式完成编辑保留");
		UndoAnnot();
		Check(!text.TextFrame && text.TextRuns == null, "混合格式及外框整步撤销");
		RedoAnnot();
		double value = text.TextBoxWidth.Value;
		double textBoxHeight = text.TextBoxHeight;
		ApplyTextEdit(text, "A longer line of text\nsecond line\nthird line", "Arial", 24.0);
		Check(text.TextBoxWidth > value && text.TextBoxHeight > textBoxHeight, "外框必须随内容自动扩展");
		SelectAnnot(text);
		PropTextAlignment.SelectedIndex = 2;
		Check(text.TextAlignment == 2, "右对齐立即应用");
		PropTextAlignment.SelectedIndex = 0;
		Check(text.TextAlignment == 0, "左对齐立即应用");
		string qa = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa");
		Directory.CreateDirectory(qa);
		using (await PdfiumGate.EnterAsync())
		{
			using PdfDocument pdfDocument = new PdfDocument(Render(text, flatten: false));
			using PdfDocument pdfDocument2 = new PdfDocument(Render(text, flatten: true));
			Check(pdfDocument.RenderThumbnail(0, 600).Pixels.SequenceEqual(pdfDocument2.RenderThumbnail(0, 600).Pixels), "外框文字 flatten 前后像素");
			File.WriteAllBytes(System.IO.Path.Combine(qa, "framed-aligned-text.pdf"), pdfDocument.RawBytes);
			AnnotSpec annotSpec = AnnotPdfReader.Read(pdfDocument)[0].Single();
			Check(annotSpec.TextFrame && annotSpec.TextAlignment == 0 && annotSpec.TextBoxHeight == text.TextBoxHeight, "文本框和对齐保存读回");
			ArrowStyles[] array = new ArrowStyles[2]
			{
				ArrowStyles.FilledCircle,
				ArrowStyles.HollowCircle
			};
			foreach (ArrowStyles arrowStyles in array)
			{
				AnnotSpec spec = new AnnotSpec
				{
					Type = "line",
					Pts = new List<PdfPoint>
					{
						new PdfPoint(30.0, 30.0),
						new PdfPoint(100.0, 50.0)
					},
					Arrow = arrowStyles,
					ArrowTail = arrowStyles
				};
				using PdfDocument pdfDocument3 = new PdfDocument(Render(spec, flatten: false));
				using PdfDocument pdfDocument4 = new PdfDocument(Render(spec, flatten: true));
				Check(pdfDocument3.RenderThumbnail(0, 600).Pixels.SequenceEqual(pdfDocument4.RenderThumbnail(0, 600).Pixels), "圆点两端 flatten 外观");
			}
			byte[] vectorPdf = AnnotsHere.First((AnnotSpec s) => s.VectorPdf != null).VectorPdf;
			int vectorDocumentLoads = _vectorDocumentLoads;
			PdfDocument pdfDocument5 = CachedVectorDocument(vectorPdf);
			PdfDocument pdfDocument6 = CachedVectorDocument(vectorPdf);
			Check(pdfDocument5 == pdfDocument6 && _vectorDocumentLoads - vectorDocumentLoads <= 1, "快照必须复用解析文档");
			(double Width, double Height) pageSize = pdfDocument5.GetPageSize(0);
			double item = pageSize.Width;
			double item2 = pageSize.Height;
			RenderedBitmap renderedBitmap = pdfDocument5.RenderRegion(0, 72.0, 0.0, 0.0, Math.Min(item, 100.0), Math.Min(item2, 100.0), transparentBackground: true);
			using PdfDocument pdfDocument7 = new PdfDocument(vectorPdf);
			Check(renderedBitmap.Pixels.SequenceEqual(pdfDocument7.RenderRegion(0, 72.0, 0.0, 0.0, Math.Min(item, 100.0), Math.Min(item2, 100.0), transparentBackground: true).Pixels), "缓存不能改变矢量像素");
		}
		string[] source2 = StampFolderCatalog.Files(qa);
		Check(source2.Any((string p) => p.EndsWith(".pdf")) && source2.Any((string p) => p.EndsWith(".png")) && source2.Any((string p) => p.EndsWith(".jpg")) && source2.Any((string p) => p.EndsWith(".bmp")) && source2.All((string p) => !p.EndsWith(".gif")), "文件夹图章格式筛选");
		await UseFolderStampAsync(source2.First((string p) => p.EndsWith(".png")));
		Check(_customStampTemplate?.VectorPdf != null && _annotTool == "stamp", "文件夹图片可直接盖章");
		_customStampTemplate = null;
		SetAnnotTool(null);
		SetPanelWidth(410.0);
		RootGrid.UpdateLayout();
		Check(Math.Abs(SidePanel.ActualWidth - 410.0) < 1.0, "面板宽度真实布局");
		SetPanelWidth(900.0);
		Check(SidePanelColumn.Width.Value == 640.0, "面板宽度边界");
		SetPanelWidth(_viewerPreferences.PanelWidth);
		int count = AnnotsHere.Count;
		AnnotSpec snapshot = new AnnotSpec
		{
			Type = "snapshot",
			Pts = new List<PdfPoint>
			{
				new PdfPoint(20.0, 20.0),
				new PdfPoint(180.0, 80.0)
			}
		};
		await CommitSnapshotAsync(snapshot);
		Check(AnnotsHere.Count == count, "快照完成只复制，等待用户粘贴");
		Check(AnnotationClipboard.Decode(await NativeAnnotationClipboard.ReadAsync(WindowNative.GetWindowHandle(this))).Items.Single().Pts.SequenceEqual(snapshot.Pts), "快照复制保留原始位置");
		await PasteAnnotationsAsync(originalPosition: true);
		Check(AnnotsHere.Count == count + 1 && AnnotsHere.Last().Pts.SequenceEqual(snapshot.Pts), "用户原位粘贴保留位置");
		UndoAnnot();
		Check(AnnotsHere.Count == count, "用户粘贴一步撤销");
		RedoAnnot();
		Check(await SaveCurrentPdfAsync(), "本轮修改保存");
		_stLog.Add("INTERACTION_REFINEMENTS_OK transparentEditor=True installedFonts=True selectedRunsImmediate=True adaptiveFrame=True alignment=True folderStamps=True snapshotCopyOnly=True vectorDecodeReuse=True dotEndings=True panelResize=True");
		static void Check(bool flag, string reason)
		{
			if (!flag)
			{
				throw new InvalidOperationException("交互精简回归：" + reason);
			}
		}
		static byte[] Render(AnnotSpec a, bool flatten)
		{
			nint num2 = PdfiumNative.FPDF_CreateNewDocument();
			nint page = PdfiumNative.FPDFPage_New(num2, 0, 600.0, 800.0);
			try
			{
				AnnotPdfWriter.WriteAnnotation(page, a, 600.0, 800.0, 0, num2);
				if (flatten)
				{
					Check(FlattenAnnotation(page, num2, a, 600.0, 800.0, 0), "文本外框 flatten");
					PdfiumNative.FPDFPage_RemoveAnnot(page, 0);
					PdfiumNative.FPDFPage_GenerateContent(page);
				}
				using MemoryStream memoryStream = new MemoryStream();
				Check(PdfiumSave.SaveTo(num2, memoryStream).ok, "样本保存");
				return memoryStream.ToArray();
			}
			finally
			{
				PdfiumNative.FPDF_ClosePage(page);
				PdfiumNative.FPDF_CloseDocument(num2);
			}
		}
	}

	private async Task VerifyLayerPanelLayoutAsync()
	{
		SizeInt32 originalSize = AppWindow.Size;
		double originalWidth = SidePanelColumn.Width.Value;
		ElementTheme originalTheme = RootGrid.RequestedTheme;
		List<object> observations = new List<object>();
		AnnotSpec spec = null;
		try
		{
			if (AppWindow.Presenter is OverlappedPresenter overlappedPresenter)
			{
				overlappedPresenter.Restore();
			}
			double scale = RootGrid.XamlRoot?.RasterizationScale ?? 1.0;
			AppWindow.Resize(new SizeInt32((int)(1280.0 * scale), (int)(820.0 * scale)));
			await Settle();
			LayerPageOnly.IsOn = false;
			SelectPanelTab(4);
			await RegionWaitAsync(() => _panelLayers.Count == 43 && LayerRows.Children.Count == 43, "43 fixture layers");
			List<PdfLayer> native;
			using (await PdfiumGate.EnterAsync())
			{
				native = PdfLayers.Read(_doc);
			}
			PdfLayer[] source = _panelLayers.Where((PdfLayer l) => l.Depth == 0).ToArray();
			RegionCheck(source.Select((PdfLayer l) => l.Name).SequenceEqual(from l in source.OrderBy((PdfLayer l) => l.Name, StringComparer.CurrentCultureIgnoreCase)
				select l.Name), "default root name order");
			RegionCheck((from l in _panelLayers.Where((PdfLayer l) => l.Depth > 0).ToArray()
				select l.Name).SequenceEqual(new string[2] { "Child A", "Child Z" }), "sorted siblings retain nesting");
			RegionCheck(_panelLayers.Select((PdfLayer l) => l.Index).Order().SequenceEqual(native.Select((PdfLayer l) => l.Index).Order()), "stable native layer identities including duplicate names");
			int num = _panelLayers.FindIndex((PdfLayer l) => l.Index == 0);
			RegionCheck(_panelLayers[num + 1].Name == "Child A" && _panelLayers[num + 2].Name == "Child Z", "children follow original parent");
			SelectLayers("all");
			RegionCheck(_selectedLayerIndices.Count == 43, "select all");
			SelectLayers("invert");
			RegionCheck(_selectedLayerIndices.Count == 0, "invert");
			SelectLayers("all");
			InvokeRegionButton(LayerCommands.Children.OfType<Button>().Single((Button b) => object.Equals(b.Content, "清空")));
			await RegionWaitAsync(() => _selectedLayerIndices.Count == 0, "clear selection button");
			using (await PdfiumGate.EnterAsync())
			{
				RegionCheck(PdfLayers.Read(_doc).SequenceEqual(native), "sorting and selection do not rewrite PDF state or order");
			}
			RegionCheck(!TypographyVisuals(PanelLayersHost).OfType<Button>().Any((Button b) => object.Equals(b.Content, "统一颜色…")), "one color command only");
			_selectedLayerIndices.Add(0);
			InvokeRegionButton(LayerColorButton);
			await RegionWaitAsync(() =>
			{
				ContentDialog colorDialog2 = _colorDialog;
				return colorDialog2 is ColorProcessDialog && colorDialog2.IsLoaded;
			}, "remaining color button opens dialog");
			ColorProcessDialog colorProcessDialog = (ColorProcessDialog)_colorDialog;
			colorProcessDialog.SelectMode(3);
			RegionCheck(colorProcessDialog.TryBuildOptions(out ColorProcessingOptions options, out List<int> _, out string _) && options.Mode == ColorProcessMode.UnifiedColor && options.LayerIndices.SequenceEqual(new int[1] { 0 }), "unified color retained inside scoped dialog");
			colorProcessDialog.Hide();
			await RegionWaitAsync(() => !_colorWorkflowRunning, "cancel colors");
			RegionCheck(await EditLayerAsync(3, PdfLayerEdit.Name, value: false, "A first renamed"), "rename native index after sorting");
			await RegionWaitAsync(() => _panelLayers[0].Index == 3 && _panelLayers[0].Name == "A first renamed", "rename re-sorts list");
			InvokeRegionButton(LayerRows.Children.OfType<Grid>().Single((Grid r) => object.Equals(r.Tag, 3)).Children.OfType<Button>().Single((Button b) => b.Name == "LayerLockButton"));
			await RegionWaitAsync(() => !_layerEditBusy && _panelLayers.Single((PdfLayer l) => l.Index == 3).Locked, "lock original identity");
			using (await PdfiumGate.EnterAsync())
			{
				RegionCheck(PdfLayers.Read(_doc).Single((PdfLayer l) => l.Index == 3).Locked && !PdfLayers.Read(_doc).Single((PdfLayer l) => l.Index == 0).Locked, "lock changes correct original layer");
			}
			await _s.Undo.UndoAsync();
			await _s.Undo.UndoAsync();
			await RegionWaitAsync(() => !_panelLayers.Single((PdfLayer l) => l.Index == 3).Locked && _panelLayers.Single((PdfLayer l) => l.Index == 3).Name == native.Single((PdfLayer l) => l.Index == 3).Name, "undo lock and rename");
			_stLog.Add("LAYER_PANEL_ACTIONS_OK nameOrder+siblingHierarchy+nativeIndices+duplicates+selection+oneColorEntry+unifiedInsideDialog+renameResort+lock+undo");
			ElementTheme[] array = new ElementTheme[2]
			{
				ElementTheme.Light,
				ElementTheme.Dark
			};
			for (int num2 = 0; num2 < array.Length; num2++)
			{
				ElementTheme theme = array[num2];
				int[] array2 = new int[3] { 260, 340, 600 };
				foreach (int width in array2)
				{
					RootGrid.RequestedTheme = theme;
					SetPanelWidth(width);
					SelectPanelTab(4);
					await Settle();
					RegionCheck(LayerListScroll.ScrollableHeight > 300.0, "layer list actually scrolls");
					Button[] array3 = LayerCommands.Children.OfType<Button>().ToArray();
					Button[] array4 = array3;
					for (int num4 = 0; num4 < array4.Length; num4++)
					{
						RegionCheck(Right(array4[num4], LayerCommands) <= LayerCommands.ActualWidth + 1.0, "header command fits after wrapping");
					}
					if (width >= 340)
					{
						RegionCheck(array3.Select((Button b) => Math.Round(b.TransformToVisual(LayerCommands).TransformPoint(default).Y)).Distinct().Count() == 1, "import/export share row with selection");
					}
					double[] array5 = new double[2] { 0.0, LayerListScroll.ScrollableHeight };
					foreach (double target in array5)
					{
						LayerListScroll.ChangeView(null, target, null, disableAnimation: true);
						await RegionWaitAsync(() => Math.Abs(LayerListScroll.VerticalOffset - target) < 2.0, "layer scroll position");
						await Settle();
						CheckGutter(LayerListScroll, LayerRows.Children.OfType<Grid>().SelectMany((Grid r) => r.Children.OfType<Button>()));
					}
					await SaveTypographyImageAsync(SidePanel, $"layers-{theme}-{width}");
					SelectPanelTab(3);
					spec = new AnnotSpec
					{
						Type = "rect",
						Pts = new List<PdfPoint>(2)
						{
							new PdfPoint(40.0, 40.0),
							new PdfPoint(150.0, 150.0)
						},
						FillStyle = FillStyles.Hatch,
						FillOpacity = 0.5
					};
					AnnotsHere.Add(spec);
					SelectAnnot(spec);
					await Settle();
					RegionCheck(PropScroll.ScrollableHeight > 200.0, "properties actually scroll");
					CheckGutter(PropScroll, new FrameworkElement[11]
					{
						PropLineColor, PropLineStyle, PropFillColor, PropHatch, PropHatchColor, PropFillScale, PropFillLineWidth, PropNote, PropSetDefault, PropDelete,
						PropThicknessBox
					});
					PropHatch.StartBringIntoView();
					await Settle();
					IExpandCollapseProvider popup = (IExpandCollapseProvider)new ComboBoxAutomationPeer(PropHatch).GetPattern(PatternInterface.ExpandCollapse);
					popup.Expand();
					await Settle();
					RegionCheck(PropHatch.IsDropDownOpen, "pattern dropdown opens next to scrollbar");
					PropHatch.SelectedItem = PropHatch.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, (int)FillStyles.Grid));
					popup.Collapse();
					RegionCheck(spec.FillStyle == FillStyles.Grid, "pattern dropdown changes the selected annotation");
					await SaveTypographyImageAsync(SidePanel, $"properties-middle-{theme}-{width}");
					PropScroll.ChangeView(null, PropScroll.ScrollableHeight, null, disableAnimation: true);
					await Settle();
					CheckGutter(PropScroll, new FrameworkElement[3] { PropSetDefault, PropDelete, PropNote });
					Windows.Foundation.Point point = PropDelete.TransformToVisual(PropScroll).TransformPoint(default);
					RegionCheck(point.Y >= 0.0 && point.Y + PropDelete.ActualHeight <= PropScroll.ActualHeight + 1.0, "bottom buttons reachable by scrolling");
					await SaveTypographyImageAsync(SidePanel, $"properties-bottom-{theme}-{width}");
					observations.Add(new
					{
						Theme = theme.ToString(),
						PanelWidth = width,
						LayerGutter = LayerListScroll.ActualWidth - Right(LayerRows.Children.OfType<Grid>().First().Children.OfType<Button>().Last(), LayerListScroll),
						PropertyGutter = PropScroll.ActualWidth - Right(PropDelete, PropScroll),
						DpiScale = scale
					});
					AnnotsHere.Remove(spec);
					spec = null;
					SelectAnnot(null);
				}
			}
			await File.WriteAllTextAsync(System.IO.Path.Combine(AppContext.BaseDirectory, "_qa", "layer-panel-layout.json"), JsonSerializer.Serialize(observations, new JsonSerializerOptions
			{
				WriteIndented = true
			}));
			_stLog.Add("SIDE_PANEL_SCROLL_OK widths=260,340,600 lightDark+layerTopBottom+reservedGutter+compactHeader+propertyDropdown+propertyBottomButtons");
		}
		finally
		{
			ContentDialog colorDialog = _colorDialog;
			if ((object)colorDialog != null && colorDialog.IsLoaded)
			{
				_colorDialog.Hide();
			}
			if (spec != null)
			{
				AnnotsHere.Remove(spec);
			}
			SelectAnnot(null);
			RootGrid.RequestedTheme = originalTheme;
			SetPanelWidth(originalWidth);
			AppWindow.Resize(originalSize);
		}
		static void CheckGutter(ScrollViewer scroll, IEnumerable<FrameworkElement> controls)
		{
			foreach (FrameworkElement item in controls.Where((FrameworkElement c) => c.Visibility == Visibility.Visible && c.IsLoaded && c.ActualWidth > 0.0))
			{
				RegionCheck(Right(item, scroll) <= scroll.ActualWidth - 23.0, $"{scroll.Name}/{item.Name} must clear scrollbar: right={Right(item, scroll):F1} viewport={scroll.ActualWidth:F1}");
			}
		}
		static double Right(FrameworkElement item, FrameworkElement host)
		{
			return item.TransformToVisual(host).TransformPoint(default).X + item.ActualWidth;
		}
		async Task Settle()
		{
			RootGrid.UpdateLayout();
			await Task.Delay(90);
			RootGrid.UpdateLayout();
		}
	}

	private async Task VerifyLowZoomSharpnessAsync()
	{
		int checks = 0;
		double[] zooms = new double[4] { 0.25, 0.5, 0.75, 1.0 };
		double[] array = new double[4] { 1.0, 1.25, 1.5, 2.0 };
		foreach (double num in array)
		{
			double[] array2 = zooms;
			foreach (double num2 in array2)
			{
				Check(!RenderMath.ShouldUseRegion(720.0, num2, 0), "fixture width stays below legacy threshold");
				Check(NeedsBaseResolutionTiles(720.0, 18000.0, num2, num), $"tall page requires tiles at zoom {num2} DPI {num}");
				Check(NeedsBaseResolutionTiles(18000.0, 720.0, num2, num), $"long side is orientation independent at zoom {num2} DPI {num}");
				Check(!NeedsBaseResolutionTiles(720.0, 1000.0, num2, num), $"normal page keeps full-page path at zoom {num2} DPI {num}");
			}
		}
		Check(!NeedsBaseResolutionTiles(600.0, 3072.0, 1.0, 1.0), "exact 4096 pixel boundary remains uncapped");
		Check(NeedsBaseResolutionTiles(600.0, 3072.01, 1.0, 1.0), "just over the cap requires tiles");
		Check(!NeedsBaseResolutionTiles(600.0, 2000.0, 1.0, 1.0) && NeedsBaseResolutionTiles(600.0, 2000.0, 1.0, 2.0), "physical DPI affects the decision");
		TabSession original = _s;
		RegionViewport originalViewport = CaptureRegionViewport();
		bool originalFacing = _facingPages;
		string qa = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa", "low-zoom-sharpness");
		Directory.CreateDirectory(qa);
		string fixture = System.IO.Path.Combine(qa, "tall-vector-page.pdf");
		List<object> cases = new List<object>();
		using (await PdfiumGate.EnterAsync())
		{
			nint num3 = PdfiumNative.FPDF_CreateNewDocument();
			Check(num3 != IntPtr.Zero, "create synthetic document");
			try
			{
				int[] array3 = new int[2] { 0, 1 };
				foreach (int num4 in array3)
				{
					int num5 = ((num4 == 0) ? 18000 : 1000);
					nint num6 = PdfiumNative.FPDFPage_New(num3, num4, 720.0, num5);
					Check(num6 != IntPtr.Zero, "create synthetic page");
					try
					{
						nint num7 = PdfiumNative.FPDFPageObj_CreateNewPath(30f, 30f);
						Check(num7 != IntPtr.Zero, "create vector grid");
						for (int k = 30; k < num5; k += 90)
						{
							PdfiumNative.FPDFPath_MoveTo(num7, 30f, k);
							PdfiumNative.FPDFPath_LineTo(num7, 690f, k);
						}
						for (int l = 30; l <= 690; l += 60)
						{
							PdfiumNative.FPDFPath_MoveTo(num7, l, 30f);
							PdfiumNative.FPDFPath_LineTo(num7, l, num5 - 30);
						}
						PdfiumNative.FPDFPageObj_SetStrokeColor(num7, 20u, 60u, 130u, 255u);
						PdfiumNative.FPDFPageObj_SetStrokeWidth(num7, 0.5f);
						PdfiumNative.FPDFPath_SetDrawMode(num7, 0, stroke: true);
						PdfiumNative.FPDFPage_InsertObject(num6, num7);
						Check(PdfiumNative.FPDFPage_GenerateContent(num6) != 0, "generate vector page");
					}
					finally
					{
						PdfiumNative.FPDF_ClosePage(num6);
					}
				}
				using FileStream fs = File.Create(fixture);
				Check(PdfiumSave.SaveTo(num3, fs).ok, "save synthetic fixture");
			}
			finally
			{
				PdfiumNative.FPDF_CloseDocument(num3);
			}
		}
		try
		{
			Check(await OpenPdfAsync(fixture), "open synthetic document");
			SetFacingPages(value: false);
			_autoFit = false;
			GoToPage(0);
			double scale = Content?.XamlRoot?.RasterizationScale ?? 1.0;
			int[] array4 = new int[2] { 0, 90 };
			foreach (int rotation in array4)
			{
				double[] array5 = zooms;
				foreach (double zoom in array5)
				{
					SetZoom(zoom);
					SetRotation(rotation);
					RootGrid.UpdateLayout();
					CenterContentPoint(new Windows.Foundation.Point(ContentHost.Width / 2.0, ContentHost.Height / 2.0));
					await Task.Delay(80);
					RequestRender("VerifyLowZoomSharpnessAsync");
					await RegionWaitAsync(() => Settled && _tileImages.Count > 0 && Math.Abs(_lastZoom - zoom) < 1E-06, "low zoom tiles settle");
					var (pw, ph) = _doc.GetPageSize(0);
					Check(ComputeLayout(pw, ph, zoom).UseTiles && _layerTier == 1.0, "capped low zoom uses existing 100% tile tier");
					Check(Math.Abs(_layerTierK - zoom) < 1E-06, "low zoom tile scale equals zoom");
					Check(_lastBaseCapped, "base is capped in the reproduced scenario");
					Check(PageImage.Source is WriteableBitmap, "real base bitmap is presented");
					WriteableBitmap writeableBitmap = (WriteableBitmap)PageImage.Source;
					Check((double)Math.Max(writeableBitmap.PixelWidth, writeableBitmap.PixelHeight) <= 4097.0, "base retains existing allocation cap");
					double num8 = Math.Max(ContentHost.Width, ContentHost.Height) * scale;
					Check((double)Math.Max(writeableBitmap.PixelWidth, writeableBitmap.PixelHeight) < num8 - 1.0, "base alone is lower resolution than the screen");
					List<TileSpec> list = ComputeTiles(ContentHost.Width, ContentHost.Height, pw, ph, _layerTier, _layerTierK);
					Check(list.Count > 0 && list.All((TileSpec t) => _tileImages.ContainsKey((t.Col, t.Row))), "fresh tiles cover every required viewport cell");
					foreach (TileSpec item in list)
					{
						Microsoft.UI.Xaml.Controls.Image image = _tileImages[(item.Col, item.Row)];
						WriteableBitmap writeableBitmap2 = image.Source as WriteableBitmap;
						Check(writeableBitmap2 != null, "tile has a real bitmap");
						Check(Math.Abs((double)writeableBitmap2.PixelWidth - image.Width * scale) <= 2.0 && Math.Abs((double)writeableBitmap2.PixelHeight - image.Height * scale) <= 2.0, "tile pixels match tier DIP and actual DPI");
						Check((double)writeableBitmap2.PixelWidth / (image.Width * zoom) >= scale - 0.01, "tile physical density covers screen pixels");
						byte[] array6 = new byte[writeableBitmap2.PixelWidth * writeableBitmap2.PixelHeight * 4];
						PixelWriter.ReadBack(writeableBitmap2, array6);
						bool ok = false;
						for (int num9 = 0; num9 < array6.Length; num9 += 4)
						{
							if (array6[num9] < 245 || array6[num9 + 1] < 245 || array6[num9 + 2] < 245)
							{
								ok = true;
								break;
							}
						}
						Check(ok, "tile contains rendered vector ink");
					}
					Check(TileCoverage(_layerTierK).CenterCovered, "fresh tiles cover the visible page center");
					cases.Add(new
					{
						Zoom = zoom,
						Rotation = rotation,
						DpiScale = scale,
						BaseWidth = writeableBitmap.PixelWidth,
						BaseHeight = writeableBitmap.PixelHeight,
						Tiles = list.Count,
						Tier = _layerTier,
						TierScale = _layerTierK,
						ContentWidth = ContentHost.Width,
						ContentHeight = ContentHost.Height
					});
					if (zoom == 0.5)
					{
						await SaveTypographyImageAsync(RootGrid, $"low-zoom-sharpness-{rotation}");
					}
				}
			}
			int num10 = Volatile.Read(in _pageRasterGeneration);
			int tileGen = _tileGen;
			int warmGen = _warmGen;
			Check(_tileImages.Count > 0 && _tileCache.Count > 0, "DPI invalidation starts with presented and cached pixels");
			double scale2 = scale * 1.25;
			Check(InvalidatePageRasterScale(scale2), "new DPI input invalidates existing raster data");
			Check(_tileImages.Count == 0 && _tileCache.Count == 0 && _staleTiles.Count == 0, "DPI invalidation clears screen and cached tiles");
			Check(Volatile.Read(in _pageRasterGeneration) == num10 + 1 && _tileGen > tileGen && _warmGen > warmGen, "DPI invalidation cancels base tile and warm producers");
			Check(!IsPageRasterBatchCurrent(num10, scale), "old DPI producer cannot return its pixels");
			int num11 = Volatile.Read(in _pageRasterGeneration);
			int tileGen2 = _tileGen;
			int warmGen2 = _warmGen;
			Check(IsPageRasterBatchCurrent(num11, scale2), "fresh DPI producer identity is accepted");
			Check(!IsPageRasterBatchCurrent(num11, scale), "same generation with wrong DPI is rejected");
			Check(!InvalidatePageRasterScale(scale2) && _tileGen == tileGen2 && _warmGen == warmGen2 && Volatile.Read(in _pageRasterGeneration) == num11, "same DPI notification is idempotent");
			Check(!InvalidatePageRasterScale(0.0) && !InvalidatePageRasterScale(double.NaN), "invalid DPI inputs are ignored");
			Check(InvalidatePageRasterScale(scale), "restore actual DPI input without changing monitor settings");
			GoToPage(1);
			SetRotation(0);
			SetZoom(0.75);
			RequestRender("VerifyLowZoomSharpnessAsync");
			await RegionWaitAsync(() => Settled && _page == 1 && Math.Abs(_lastZoom - 0.75) < 1E-06, "normal page settles");
			Check(!ComputeLayout(720.0, 1000.0, 0.75).UseTiles && _layerTier < 0.0 && _tileImages.Count == 0, "normal page still uses one base bitmap");
			Check(!_lastBaseCapped, "normal page remains uncapped");
			Check(PageImage.Source is WriteableBitmap, "normal page has actual base pixels");
			WriteableBitmap writeableBitmap3 = (WriteableBitmap)PageImage.Source;
			Check(Math.Abs((double)writeableBitmap3.PixelWidth - ContentHost.Width * scale) <= 1.0 && Math.Abs((double)writeableBitmap3.PixelHeight - ContentHost.Height * scale) <= 1.0, "normal base preserves physical pixel 1:1 contract");
			File.WriteAllText(System.IO.Path.Combine(qa, "low-zoom-sharpness.json"), JsonSerializer.Serialize(new
			{
				Passed = true,
				Checks = checks,
				DpiScale = scale,
				Cases = cases,
				NormalPageOneToOne = true,
				DpiInvalidationHelper = true,
				RealMonitorDpiChanged = false
			}));
			_stLog.Add($"LOW_ZOOM_SHARPNESS_OK checks={checks} zoom25+50+75+100 rotations0+90 actualBitmap+tilePixels+viewportCoverage+normalBaseUnchanged DPI1+1.25+1.5+2 dpiInvalidationHelper+staleProducerRejected+idempotent");
		}
		finally
		{
			if (original != _s)
			{
				await CloseCurrentFileAsync(force: true);
			}
			PdfDocument doc = original.Doc;
			if (doc != null && !doc.IsDisposed)
			{
				await ActivateSessionAsync(original);
				SetFacingPages(originalFacing);
				RestoreRegionViewport(originalViewport);
			}
		}
		void Check(bool ok2, string reason)
		{
			RegionCheck(ok2, "low zoom sharpness: " + reason);
			checks++;
		}
	}

	private async Task VerifyMeasurementWorkflowAsync()
	{
		TabSession session = _s;
		bool perPage = _viewerPreferences.MeasurementScalePerPage;
		bool snap = MenuSnapContent.IsChecked;
		double zoom = _zoom;
		int rotation = _rotation;
		string folder = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa", "measurements");
		Directory.CreateDirectory(folder);
		string file = System.IO.Path.Combine(folder, "measurements-vector.pdf");
		MeasurementKind[] kinds = Enum.GetValues<MeasurementKind>();
		List<AnnotSpec> samples = kinds.Select((MeasurementKind kind2) => new AnnotSpec
		{
			Type = (MeasurementGeometry.Closed(kind2) ? "polygon" : "polyline"),
			Pts = Points(kind2).ToList(),
			FontSize = 10.0,
			Measurement = new MeasurementSpec
			{
				Kind = kind2,
				Scale = new MeasurementScale(10.0),
				Unit = "m"
			}
		}).ToList();
		foreach (AnnotSpec item in samples)
		{
			int condition;
			if (PrepareMeasurementLabel(item) != null)
			{
				List<List<PdfPoint>> labelOutline = item.Measurement.LabelOutline;
				condition = ((labelOutline != null && labelOutline.Count > 0) ? 1 : 0);
			}
			else
			{
				condition = 0;
			}
			Check((byte)condition != 0, "生成真实字体矢量轮廓");
		}
		try
		{
			_viewerPreferences.MeasurementScalePerPage = true;
			await VerifyMeasurementToolbarAsync(folder);
			await VerifyMeasurementLabelOrientationAsync(samples);
			MenuSnapContent.IsChecked = false;
			BeginMeasurementCalibration();
			await EnsureContentSnapAsync();
			Check(MenuSnapContent.IsChecked && TglContentSnap.IsChecked == true, "校准自动开启吸附并同步工具栏");
			AnnotPointerPressed((X: 20.1, Y: 200.1));
			Check(_polyPts.Count == 1 && Distance(_polyPts[0], new PdfPoint(20.0, 200.0)) < 0.01, "校准拾取必须实际捕捉夹具端点");
			CancelMultiPointAnnotation();
			for (int num = 0; num < 4; num++)
			{
				double[] array = new double[3] { 0.25, 1.0, 4.5 };
				foreach (double num3 in array)
				{
					_rotation = num * 90;
					_zoom = num3;
					ApplyGeometry();
					MeasurementKind[] array2 = kinds;
					foreach (MeasurementKind kind in array2)
					{
						MenuSnapContent.IsChecked = false;
						int count = AnnotsHere.Count;
						BeginMeasurementDrawing(kind, new MeasurementScale(10.0));
						Check(MenuSnapContent.IsChecked && TglContentSnap.IsChecked == true, "每类测量进入时自动开启吸附");
						Check((from v in MeasurementIconTargets()
							where v.Button is ToggleButton { IsChecked: var isChecked } && isChecked.HasValue && isChecked == true
							select v).Count() == 1, "测量工具栏恰好一个工具选中");
						MenuSnapContent.IsChecked = false;
						SyncViewToolbar();
						PdfPoint[] array3 = Points(kind);
						for (int num5 = 0; num5 < array3.Length; num5++)
						{
							PdfPoint pdfPoint = array3[num5];
							AnnotPointerPressed((X: pdfPoint.X, Y: pdfPoint.Y));
						}
						if (_measurementDrawing.HasValue)
						{
							AnnotMultiPointFinish();
						}
						int condition2;
						if (AnnotsHere.Count == count + 1)
						{
							List<AnnotSpec> annotsHere = AnnotsHere;
							MeasurementSpec? measurement = annotsHere[annotsHere.Count - 1].Measurement;
							condition2 = ((measurement != null && measurement.Kind == kind) ? 1 : 0);
						}
						else
						{
							condition2 = 0;
						}
						Check((byte)condition2 != 0, $"实际绘制确认 {kind} rotation={num} zoom={num3}");
						List<AnnotSpec> annotsHere2 = AnnotsHere;
						AnnotSpec annotSpec = annotsHere2[annotsHere2.Count - 1];
						MeasurementSpec measurementSpec = CopyMeasurement(samples.First((AnnotSpec s) => s.Measurement.Kind == kind).Measurement);
						measurementSpec.Unit = kind == MeasurementKind.Area ? DefaultMeasurementAreaUnit : DefaultMeasurementLengthUnit;
						if (MeasurementGeometry.IsProjection(kind))
						{
							measurementSpec.ProjectionRotation = CurrentMeasurementDisplayRotation();
						}
						Check(Math.Abs(MeasurementGeometry.Value(annotSpec.Pts, annotSpec.Measurement) - MeasurementGeometry.Value(Points(kind), measurementSpec)) < 1E-08, "结果依据创建时可见投影轴且不受缩放影响");
						PdfPoint pdfPoint2 = MeasurementGeometry.LabelPoint(annotSpec, new PdfPoint(1.0, 1.0), MeasurementLabelRotation(annotSpec));
						Check(HitTestOne(annotSpec, pdfPoint2.X, pdfPoint2.Y), "点击标签可以选中测量");
						UndoAnnot();
						Check(AnnotsHere.Count == count, "创建测量可一次撤销");
						RedoAnnot();
						Check(AnnotsHere.Count == count + 1, "创建测量可重做");
						UndoAnnot();
					}
				}
			}
			ApplyPageMeasurementScale(new MeasurementScale(10.0, "回归校准"));
			MeasurementScale currentMeasurementScale = CurrentMeasurementScale;
			ApplyPageMeasurementScale(new MeasurementScale(20.0, "回归校准2"));
			UndoAnnot();
			Check(CurrentMeasurementScale == currentMeasurementScale, "比例可撤销且与测量快照独立");
			UndoAnnot();
			BeginMeasurementDrawing(MeasurementKind.Area, new MeasurementScale(10.0));
			AnnotPointerPressed((X: 40.0, Y: 80.0));
			AnnotPointerPressed((X: 240.0, Y: 80.0));
			int count2 = AnnotsHere.Count;
			AnnotMultiPointFinish();
			Check(AnnotsHere.Count == count2 && _polyPts.Count == 2, "未完成区域不得落盘");
			CancelMultiPointAnnotation();
			using (await PdfiumGate.EnterAsync())
			{
				nint num6 = PdfiumNative.FPDF_CreateNewDocument();
				try
				{
					for (int num7 = 0; num7 < 4; num7++)
					{
						nint page = PdfiumNative.FPDFPage_New(num6, num7, 300.0, 400.0);
						try
						{
							PdfiumNative.FPDFPage_SetRotation(page, num7);
							foreach (AnnotSpec item2 in samples)
							{
								AnnotPdfWriter.WriteAnnotation(page, item2, 300.0, 400.0, 0, num6);
							}
							AnnotPdfWriter.WriteAnnotation(page, new AnnotSpec
							{
								Type = "text",
								PageMeasurementScale = new MeasurementScale(10.0, "回归校准")
							}, 300.0, 400.0, 0, num6);
							Check(PdfiumNative.FPDFPage_GenerateContent(page) != 0, "生成原生页面");
						}
						finally
						{
							PdfiumNative.FPDF_ClosePage(page);
						}
					}
					using FileStream fs = File.Create(file);
					Check(PdfiumSave.SaveTo(num6, fs).ok, "保存真实 PDF");
				}
				finally
				{
					PdfiumNative.FPDF_CloseDocument(num6);
				}
				using PdfDocument pdfDocument = new PdfDocument(file);
				Dictionary<int, List<AnnotSpec>> dictionary = AnnotPdfReader.Read(pdfDocument);
				Check(dictionary.Count == 4 && dictionary.Values.All((List<AnnotSpec> list) => Enumerable.Count(list, (AnnotSpec s) => s.Measurement != null) == 7 && Enumerable.Count(list, (AnnotSpec s) => s.PageMeasurementScale != null) == 1), "四种文档旋转下保存重开恢复全部测量及比例");
				for (int num8 = 0; num8 < 4; num8++)
				{
					nint page2 = PdfiumNative.FPDF_LoadPage(pdfDocument.DocPtr, num8);
					try
					{
						foreach (AnnotSpec item3 in dictionary[num8].Where((AnnotSpec s) => s.Measurement != null))
						{
							Check(MeasurementGeometry.Valid(item3.Pts, item3.Measurement.Kind), "重开节点有效");
							Check(FlattenAnnotation(page2, pdfDocument.DocPtr, item3, 300.0, 400.0, 0), "真实矢量外观扁平化成功");
							for (int num9 = PdfiumNative.FPDFPage_GetAnnotCount(page2) - 1; num9 >= 0; num9--)
							{
								nint annot = PdfiumNative.FPDFPage_GetAnnot(page2, num9);
								bool flag;
								try
								{
									flag = AnnotPdfReader.StringValue(annot, "NM") == item3.Id;
								}
								finally
								{
									PdfiumNative.FPDFPage_CloseAnnot(annot);
								}
								if (flag)
								{
									Check(PdfiumNative.FPDFPage_RemoveAnnot(page2, num9) != 0, "删除已烧录注释，防止原注释掩盖扁平化失败");
								}
							}
						}
						Check(!FlattenAnnotation(page2, pdfDocument.DocPtr, dictionary[num8].Single((AnnotSpec s) => s.PageMeasurementScale != null), 300.0, 400.0, 0), "比例记录不能被扁平化");
						Check(PdfiumNative.FPDFPage_GenerateContent(page2) != 0, "扁平化生成内容");
					}
					finally
					{
						PdfiumNative.FPDF_ClosePage(page2);
					}
					Check(pdfDocument.Render(num8, 1.0, 0).Pixels.Where((byte v, int i) => i % 4 != 3).Count((byte v) => v < 240) > 100, "删除全部原测量注释后，页面内容仍有真实矢量外观");
				}
				using FileStream fs2 = File.Create(System.IO.Path.Combine(folder, "measurements-flattened.pdf"));
				Check(PdfiumSave.SaveTo(pdfDocument.DocPtr, fs2).ok, "保存扁平化结果供独立验证");
			}
			File.WriteAllText(System.IO.Path.Combine(folder, "summary.json"), JsonSerializer.Serialize(new
			{
				tools = 7,
				viewCombinations = 12,
				gestures = 84,
				pdfRotations = 4,
				editableMeasurements = 28,
				vectorLabels = true,
				scaleUndo = true
			}, new JsonSerializerOptions
			{
				WriteIndented = true
			}));
			_stLog.Add("MEASUREMENT_WORKFLOW_OK tools=7 gestures=84 pdfRotations=4 editable=28 scaleUndo=True vectorFlatten=True labelHit=True autoSnap=True calibrationNativeSnap=True");
		}
		finally
		{
			_viewerPreferences.MeasurementScalePerPage = perPage;
			SetAnnotTool(null);
			MenuSnapContent.IsChecked = snap;
			_zoom = zoom;
			_rotation = rotation;
			if (session == _s)
			{
				ApplyGeometry();
				RebuildAnnotLayer();
			}
		}
		static void Check(bool flag2, string message)
		{
			if (!flag2)
			{
				throw new InvalidOperationException("测量回归：" + message);
			}
		}
		static PdfPoint[] Points(MeasurementKind measurementKind)
		{
			switch (measurementKind)
			{
			case MeasurementKind.Perimeter:
			case MeasurementKind.Area:
				return new PdfPoint[5]
				{
					new PdfPoint(40.0, 80.0),
					new PdfPoint(240.0, 80.0),
					new PdfPoint(240.0, 260.0),
					new PdfPoint(140.0, 170.0),
					new PdfPoint(40.0, 260.0)
				};
			case MeasurementKind.Angle:
				return new PdfPoint[3]
				{
					new PdfPoint(40.0, 80.0),
					new PdfPoint(40.0, 200.0),
					new PdfPoint(200.0, 200.0)
				};
			case MeasurementKind.Polylength:
				return new PdfPoint[3]
				{
					new PdfPoint(40.0, 80.0),
					new PdfPoint(140.0, 100.0),
					new PdfPoint(240.0, 200.0)
				};
			default:
				return new PdfPoint[2]
				{
					new PdfPoint(40.0, 80.0),
					new PdfPoint(240.0, 200.0)
				};
			}
		}
	}

	private async Task VerifyMeasurementLabelOrientationAsync(IEnumerable<AnnotSpec> samples)
	{
		PdfDocument doc = _doc;
		TabSession session = _s;
		int page = _page;
		int originalRotation = doc.GetPageRotation(page);
		int view = _rotation;
		double zoom = _zoom;
		int checks = 0;
		try
		{
			for (int document = 0; document < 4; document++)
			{
				int[] array = new int[4] { 0, 90, 180, 270 };
				foreach (int viewport in array)
				{
					double[] array2 = new double[2] { 0.75, 2.0 };
					foreach (double scale in array2)
					{
						using (await PdfiumGate.EnterAsync())
						{
							Check(doc == _doc && session == _s && !doc.IsDisposed, "取得门后文档身份有效");
							doc.SetPageRotation(page, document);
						}
						_rotation = viewport;
						_zoom = scale;
						UpdateAnnotGeometry();
						RootGrid.UpdateLayout();
						foreach (AnnotSpec spec in samples)
						{
							AnnotLayer.Children.Clear();
							DrawSpec(spec);
							PathFigure pathFigure = ((PathGeometry)AnnotLayer.Children.OfType<Microsoft.UI.Xaml.Shapes.Path>().Single((Microsoft.UI.Xaml.Shapes.Path p) => p.Tag as string == "hl-band:" + spec.Id).Data).Figures[0];
							Windows.Foundation.Point startPoint = pathFigure.StartPoint;
							Windows.Foundation.Point point = ((LineSegment)pathFigure.Segments[0]).Point;
							GeneralTransform generalTransform = AnnotLayer.TransformToVisual(ContentHost);
							Windows.Foundation.Point point2 = generalTransform.TransformPoint(startPoint);
							Windows.Foundation.Point point3 = generalTransform.TransformPoint(point);
							List<PdfPoint> list = spec.Measurement.LabelOutline[0];
							double num = 1.3333333333333333 * scale;
							PdfPoint pdfPoint = AnnotationPlacement.Rotate(new PdfPoint(list[1].X - list[0].X, list[1].Y - list[0].Y), new PdfPoint(0.0, 0.0), MeasurementLabelRotation(spec) + (double)(document * 90) + (double)viewport);
							Check(Math.Abs(point3.X - point2.X - pdfPoint.X * num) < 0.02 && Math.Abs(point3.Y - point2.Y - pdfPoint.Y * num) < 0.02, $"实际 XAML 字形方向 doc={document} view={viewport} zoom={scale}");
							PdfPoint pdfPoint2 = MeasurementGeometry.LabelPoint(spec, new PdfPoint(1.0, 1.0), MeasurementLabelRotation(spec));
							Check(HitTestOne(spec, pdfPoint2.X, pdfPoint2.Y), "旋转后的标签可点击选中");
							checks++;
						}
					}
				}
			}
			_stLog.Add($"MEASUREMENT_LABEL_ROTATION_OK documentRotations=4 viewRotations=4 zooms=2 actualGlyphTransforms={checks} rotatedHit=True");
		}
		finally
		{
			using (await PdfiumGate.EnterAsync())
			{
				if (doc == _doc && session == _s && !doc.IsDisposed)
				{
					doc.SetPageRotation(page, originalRotation);
				}
			}
			_rotation = view;
			_zoom = zoom;
			UpdateAnnotGeometry();
			RebuildAnnotLayer();
		}
		static void Check(bool ok, string why)
		{
			if (!ok)
			{
				throw new InvalidOperationException("测量标签旋转：" + why);
			}
		}
	}

	private async Task VerifyMeasurementToolbarAsync(string folder)
	{
		ElementTheme original = RootGrid.RequestedTheme;
		Dictionary<string, double> tones = new Dictionary<string, double>();
		try
		{
			ElementTheme[] array = new ElementTheme[2]
			{
				ElementTheme.Light,
				ElementTheme.Dark
			};
			foreach (ElementTheme theme in array)
			{
				RootGrid.RequestedTheme = theme;
				await Task.Delay(80);
				await ApplyMeasurementIconsAsync();
				RootGrid.UpdateLayout();
				await Task.Delay(120);
				RootGrid.UpdateLayout();
				Check(MeasurementToolbar.ActualHeight > 0.0 && MeasurementToolbarScroll.ActualHeight >= 32.0, "独立工具栏可见");
				(ButtonBase Button, string Icon)[] array2 = MeasurementIconTargets();
				for (int j = 0; j < array2.Length; j++)
				{
					var (buttonBase, key) = array2[j];
					Check(Icons.Exists(key) && buttonBase.Content is Microsoft.UI.Xaml.Controls.Image, "九个提供的 SVG 必须加载成功");
					Microsoft.UI.Xaml.Controls.Image image = (Microsoft.UI.Xaml.Controls.Image)buttonBase.Content;
					Check(buttonBase.ActualWidth - buttonBase.Padding.Left - buttonBase.Padding.Right - buttonBase.BorderThickness.Left - buttonBase.BorderThickness.Right >= image.Width && buttonBase.ActualHeight - buttonBase.Padding.Top - buttonBase.Padding.Bottom - buttonBase.BorderThickness.Top - buttonBase.BorderThickness.Bottom >= image.Height, "图标不得被按钮内边距裁切");
					RenderTargetBitmap bitmap = new RenderTargetBitmap();
					await bitmap.RenderAsync(image, 48, 48);
					byte[] array3 = (await bitmap.GetPixelsAsync()).ToArray();
					int num = 0;
					double num2 = 0.0;
					for (int k = 0; k + 3 < array3.Length; k += 4)
					{
						if (array3[k + 3] > 240)
						{
							num++;
							num2 += (double)(array3[k] + array3[k + 1] + array3[k + 2]) / 3.0;
						}
					}
					Check(num > 10, $"图标有真实可见像素 {key} {theme}");
					tones[$"{key}-{theme}"] = num2 / (double)num;
				}
				RenderTargetBitmap toolbar = new RenderTargetBitmap();
				await toolbar.RenderAsync(MeasurementToolbar);
				byte[] data = (await toolbar.GetPixelsAsync()).ToArray();
				using IRandomAccessStream stream = await (await (await StorageFolder.GetFolderFromPathAsync(folder)).CreateFileAsync($"toolbar-{theme}.png", CreationCollisionOption.ReplaceExisting)).OpenAsync(FileAccessMode.ReadWrite);
				BitmapEncoder bitmapEncoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
				bitmapEncoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)toolbar.PixelWidth, (uint)toolbar.PixelHeight, 96.0, 96.0, data);
				await bitmapEncoder.FlushAsync();
			}
			(ButtonBase, string)[] array4 = MeasurementIconTargets();
			for (int l = 0; l < array4.Length; l++)
			{
				string item = array4[l].Item2;
				Check(tones[item + "-Dark"] - tones[item + "-Light"] > 80.0, "深浅主题实际反色 " + item);
			}
			_stLog.Add("MEASUREMENT_TOOLBAR_OK icons=9 themes=2 actualPixels=True noClipping=True dedicatedRow=True");
		}
		finally
		{
			RootGrid.RequestedTheme = original;
			await Task.Delay(40);
			await ApplyMeasurementIconsAsync();
		}
		static void Check(bool value, string why)
		{
			if (!value)
			{
				throw new InvalidOperationException("测量工具栏：" + why);
			}
		}
	}

	private async Task VerifyMultiPointInteractionAsync()
	{
		bool previousSnap = MenuSnapContent.IsChecked;
		ContentSnapIndex originalIndex = _contentSnap;
		(PdfDocument? Doc, int Page, int Version) originalKey = _contentSnapKey;
		double zoomBefore = _zoom;
		int rotationBefore = _rotation;
		MenuSnapContent.IsChecked = false;
		try
		{
			int cases = 0;
			double[] array = new double[4] { 0.15, 1.0, 4.5, 16.0 };
			foreach (double zoom in array)
			{
				int[] array2 = new int[4] { 0, 90, 180, 270 };
				foreach (int rotation in array2)
				{
					string[] array3 = new string[2] { "polyline", "polygon" };
					foreach (string tool in array3)
					{
						_zoom = zoom;
						_rotation = rotation;
						ApplyGeometry();
						SetAnnotTool(tool);
						int before = AnnotsHere.Count;
						AnnotPointerPressed((X: 80.0, Y: 80.0));
						AnnotPointerPressed((X: 180.0, Y: 80.0));
						AnnotPointerPressed((X: 180.0, Y: 180.0));
						Check(Math.Abs(_multiPointPreview.Children.OfType<Ellipse>().First().Width * _zoom * Content.XamlRoot.RasterizationScale - 6.0) < 0.01, "节点物理像素大小恒定");
						AnnotPointerMoved((X: 130.0, Y: 170.0));
						RefreshMultiPointPreview();
						Check(_polyPts.Count == 3 && _polyHover.Equals(new PdfPoint(130.0, 170.0)), "悬停不能添加节点");
						Check(UndoMultiPointVertex() && _polyPts.Count == 2, "撤回上一点");
						AnnotPointerPressed((X: 180.0, Y: 180.0));
						AnnotMultiPointFinish();
						Check(AnnotsHere.Count == before + 1 && AnnotsHere[^1].Pts.Count == 3 &&
							_annotTool == null && _selSpec == AnnotsHere[^1] && CursorModeNow == CursorMode.Select, "确认只提交已选节点并返回选择");
						List<AnnotSpec> annotsHere3 = AnnotsHere;
						AnnotSpec spec = annotsHere3[annotsHere3.Count - 1];
						await _undo.UndoAsync();
						Check(AnnotsHere.Count == before && _selSpec == null, "整次绘制一次撤销，并清掉已删除对象的属性");
						await _undo.RedoAsync();
						int ok2;
						if (AnnotsHere.Count == before + 1)
						{
							List<AnnotSpec> annotsHere4 = AnnotsHere;
							ok2 = ((annotsHere4[annotsHere4.Count - 1].Id == spec.Id) ? 1 : 0);
						}
						else
						{
							ok2 = 0;
						}
						Check((byte)ok2 != 0, "一次重做");
						await _undo.UndoAsync();
						cases++;
					}
				}
			}
			_zoom = 1.0;
			_rotation = 0;
			ApplyGeometry();
			SetAnnotTool("polygon");
			int count = AnnotsHere.Count;
			AnnotPointerPressed((X: 80.0, Y: 80.0));
			AnnotMultiPointFinish();
			Check(_polyPts.Count == 1 && AnnotsHere.Count == count && _annotTool == "polygon", "不足节点草稿保留");
			AnnotPointerPressed((X: 80.0, Y: 80.0));
			Check(_polyPts.Count == 1, "重复点击不增加节点");
			AnnotPointerPressed((X: 180.0, Y: 80.0));
			AnnotPointerPressed((X: 220.0, Y: 80.0));
			AnnotMultiPointFinish();
			Check(_polyPts.Count == 3 && AnnotsHere.Count == count, "共线多边形不能提交");
			CancelMultiPointAnnotation();
			Check(_polyPts.Count == 0 && AnnotsHere.Count == count && CursorModeNow == CursorMode.Select, "取消不改文档");
			SetAnnotTool("polygon");
			AnnotPointerPressed((X: 80.0, Y: 80.0));
			AnnotPointerPressed((X: 180.0, Y: 80.0));
			AnnotPointerPressed((X: 180.0, Y: 180.0));
			AnnotPointerPressed((X: 81.0, Y: 81.0));
			Check(AnnotsHere.Count == count + 1 && AnnotsHere[^1].Pts.Count == 3 &&
				_annotTool == null, "起点闭合不重复记录节点");
			await _undo.UndoAsync();
			foreach (bool close in new[] { false, true })
			{
				SetAnnotTool("polyline");
				AnnotPointerPressed((80, 80));
				AnnotPointerPressed((180, 80));
				AnnotPointerPressed((180, 140));
				AnnotPointerMoved((80, 80));
				if (close) AnnotPointerPressed((80, 80));
				else AnnotMultiPointFinish();
				Check(AnnotsHere.Count == count + 1 && AnnotsHere[^1].Pts.Count == 3 &&
					AnnotsHere[^1].Type == (close ? "polygon" : "polyline"), "折线仅点回起点时闭合");
				await _undo.UndoAsync();
			}
			AnnotSpec spec2 = new AnnotSpec
			{
				Type = "line",
				Pts = new List<PdfPoint>
				{
					new PdfPoint(20.0, 20.0),
					new PdfPoint(40.0, 40.0)
				},
				Color = 4278190080u
			};
			CommitSpec(spec2);
			SetAnnotTool("polyline");
			AnnotPointerPressed((X: 80.0, Y: 80.0));
			UIElement[] source = AnnotLayer.Children.Where((UIElement x) => (object)x != _multiPointPreview).ToArray();
			for (int num2 = 0; num2 < 100; num2++)
			{
				AnnotPointerMoved((X: 90 + num2, Y: 120.0));
				RefreshMultiPointPreview();
			}
			Check(source.All(AnnotLayer.Children.Contains), "移动预览不能重建已有批注视觉");
			CancelMultiPointAnnotation();
			await _undo.UndoAsync();
			_contentSnap = new ContentSnapIndex(new ContentSnapIndex.Segment[3]
			{
				new ContentSnapIndex.Segment(new PdfPoint(20.0, 100.0), new PdfPoint(200.0, 100.0)),
				new ContentSnapIndex.Segment(new PdfPoint(100.0, 20.0), new PdfPoint(100.0, 200.0)),
				new ContentSnapIndex.Segment(new PdfPoint(102.0, 102.0), new PdfPoint(103.0, 102.0))
			});
			_contentSnapKey = (Doc: _doc, Page: _page, Version: _doc.ContentVersion);
			MenuSnapContent.IsChecked = true;
			SnapIntersections.IsChecked = true;
			SetAnnotTool("polyline");
			PdfPoint other = AssistDrawingPoint(new PdfPoint(102.0, 102.0), shift: false);
			Check(other.Equals(new PdfPoint(100.0, 100.0)) && _snapKind == "交点", "生产吸附交点优先");
			AnnotPointerPressed((X: 102.0, Y: 102.0));
			Check(_polyPts[0].Equals(other), "实际节点落在交点");
			SnapIntersections.IsChecked = false;
			other = AssistDrawingPoint(new PdfPoint(102.0, 102.0), shift: false);
			Check(_snapKind == "端点" && other.Equals(new PdfPoint(102.0, 102.0)), "关闭交点独立生效");
			CancelMultiPointAnnotation();
			_stLog.Add($"MULTIPOINT_INTERACTION_OK cases={cases} fixedPixelNodes=True hoverOnly=True backspace=True confirm=True cancel=True closeStart=True undoRedo=True previewOnly=True intersectionPriority=True");
		}
		finally
		{
			SetAnnotTool(null);
			_zoom = zoomBefore;
			_rotation = rotationBefore;
			_contentSnap = originalIndex;
			_contentSnapKey = originalKey;
			MenuSnapContent.IsChecked = previousSnap;
			SnapIntersections.IsChecked = true;
			ApplyGeometry();
			RebuildAnnotLayer();
			SyncViewToolbar();
		}
		static void Check(bool flag, string why)
		{
			if (!flag)
			{
				throw new InvalidOperationException("多点绘制：" + why);
			}
		}
	}

	private async void RunOcrProbe()
	{
		if (_ocrProbeStarted || _doc == null || PageImage.Source == null || Scroller.ViewportWidth <= 0.0)
		{
			return;
		}
		_ocrProbeStarted = true;
		_stTimer?.Stop();
		string error = null;
		try
		{
			string text = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa");
			Directory.CreateDirectory(text);
			_ocrModels = new OcrModelManager(System.IO.Path.Combine(text, "ocr-models"), System.IO.Path.Combine(AppContext.BaseDirectory, "Resources", "Ocr", "trusted-models.json"));
			RegionCheck(OcrMenu.Items.Count > 0 && OcrMenu.Title == "OCR", "OCR menu registered");
			PdfDocument document = _doc;
			int version = document.ContentVersion;
			await EnsureOcrModelAsync(CancellationToken.None);
			GoToPage(0);
			SetZoom(1.5);
			RootGrid.UpdateLayout();
			RegionViewport viewport = CaptureRegionViewport();
			StartOcr(pick: true);
			await RegionWaitAsync(() => _bookmarkPick != null, "OCR picker");
			Windows.Foundation.Point point = SelectionLayer.TransformToVisual(ContentHost).TransformPoint(new Windows.Foundation.Point(113.33333333333333, 193.33333333333331));
			Windows.Foundation.Point point2 = SelectionLayer.TransformToVisual(ContentHost).TransformPoint(new Windows.Foundation.Point(580.0, 333.3333333333333));
			RegionCheck(Math.Abs(_zoom - viewport.Zoom) < 0.001, "OCR selection preserves zoom");
			RegionCheck(BeginBookmarkPick(point) && MoveBookmarkPick(point2, finish: true), "OCR pointer route");
			await RegionWaitAsync(() => _ocrResultDialog?.IsLoaded ?? false, "OCR result dialog");
			ContentDialog dialog = _ocrResultDialog;
			TextBox editor = Walk(dialog).OfType<TextBox>().Single();
			ListView lines = Walk(dialog).OfType<ListView>().Single();
			RegionCheck(!editor.IsReadOnly && editor.Text.Contains("OCR-2026"), "OCR editable recognized result");
			RegionCheck(_ocrRegionResult && editor.Text == OcrParagraphComposer.Compose(_ocrView.Result.Lines, _ocrView.Frame), "region OCR displays composed paragraph text");
			RegionCheck(_ocrView.Result.Lines.All((OcrLine l) => l.Quad.All((PdfPoint p) => p.X >= 220.0 && p.X <= 580.0 && p.Y >= 220.0 && p.Y <= 335.0)), "OCR result coordinates include crop offset");
			ElementTheme[] array = new ElementTheme[2]
			{
				ElementTheme.Light,
				ElementTheme.Dark
			};
			for (int num = 0; num < array.Length; num++)
			{
				ElementTheme theme = (dialog.RequestedTheme = array[num]);
				await Task.Delay(120);
				await SaveTypographyImageAsync(dialog, "ocr-result-" + theme);
			}
			editor.Text = "人工修订 OCR-2026";
			InvokeRegionButton(Walk(dialog).OfType<Button>().First((Button b) => object.Equals(b.Content, "复制文字")));
			await Task.Delay(80);
			RegionCheck(await Clipboard.GetContent().GetTextAsync() == editor.Text, "OCR copy uses corrected text");
			lines.SelectedIndex = 0;
			InvokeRegionButton(Walk(dialog).OfType<Button>().First((Button b) => object.Equals(b.Content, "定位选中行")));
			await RegionWaitAsync(() => OcrResultLayer.Children.Count == 1 && _ocrCancel == null, "OCR line position overlay");
			int[] array2 = new int[4] { 0, 90, 180, 270 };
			foreach (int rotation in array2)
			{
				double[] array3 = new double[2] { 0.75, 2.0 };
				foreach (double target in array3)
				{
					SetRotation(rotation);
					SetZoom(target);
					RootGrid.UpdateLayout();
					UpdateSelectionGeometry();
					OcrPageFrame frame = _ocrView.Frame;
					PdfPoint point3 = _ocrView.Result.Lines[0].Quad[0];
					Windows.Foundation.Point point4 = SelectionLayer.TransformToVisual(ContentHost).TransformPoint(new Windows.Foundation.Point((point3.X - frame.VisibleRegion.X) * 1.3333333333333333, (point3.Y - frame.VisibleRegion.Y) * 1.3333333333333333));
					Windows.Foundation.Point point5 = OcrContentPoint(point3, frame);
					RegionCheck(Math.Abs(point4.X - point5.X) < 0.05 && Math.Abs(point4.Y - point5.Y) < 0.05, "OCR view rotation and zoom alignment");
				}
			}
			OcrResult recognized = _ocrView.Result;
			for (int num = 0; num < 4; num++)
			{
				GoToPage(num);
				OcrPageFrame ocrPageFrame;
				using (await PdfiumGate.EnterAsync())
				{
					ocrPageFrame = OcrPdfRenderer.Frame(document, num);
				}
				_ocrView = new OcrView(document, version, num, ocrPageFrame, recognized);
				_ocrSelectedLine = 0;
				array2 = new int[4] { 0, 90, 180, 270 };
				foreach (int rotation2 in array2)
				{
					double[] array3 = new double[2] { 0.75, 2.0 };
					foreach (double target2 in array3)
					{
						SetRotation(rotation2);
						SetZoom(target2);
						RootGrid.UpdateLayout();
						UpdateSelectionGeometry();
						PdfPoint point6 = recognized.Lines[0].Quad[0];
						Windows.Foundation.Point point7 = SelectionLayer.TransformToVisual(ContentHost).TransformPoint(new Windows.Foundation.Point((point6.X - ocrPageFrame.VisibleRegion.X) * 1.3333333333333333, (point6.Y - ocrPageFrame.VisibleRegion.Y) * 1.3333333333333333));
						Windows.Foundation.Point point8 = OcrContentPoint(point6, ocrPageFrame);
						RegionCheck(Math.Abs(point7.X - point8.X) < 0.05 && Math.Abs(point7.Y - point8.Y) < 0.05, "OCR document/view rotation crop alignment");
					}
				}
			}
			SetRotation(0);
			GoToPage(1);
			UpdateSelectionGeometry();
			RegionCheck(_ocrView == null && OcrResultLayer.Children.Count == 0, "page change clears stale OCR overlay");
			StartOcr(pick: true);
			await RegionWaitAsync(() => _bookmarkPick != null, "second OCR picker");
			CancelOcr();
			await RegionWaitAsync(() => _ocrCancel == null, "cancelled picker drains");
			RegionCheck(_bookmarkPick == null && !_ocrPicking, "OCR cancel restores cursor interaction");
			GoToPage(0);
			await RegionWaitAsync(() => _ocrTask == null, "cancelled OCR task completes");
			OcrPageFrame paragraphFrame;
			using (await PdfiumGate.EnterAsync())
			{
				paragraphFrame = OcrPdfRenderer.Frame(document, 0);
			}
			_ocrView = new OcrView(document, version, 0, paragraphFrame, new OcrResult([				ParagraphLine("第二行。", 25.0),				ParagraphLine("第一行，", 10.0)
], "OCR", "fixture"));
			_ocrRegionResult = true;
			Task paragraphTask = ShowOcrResultAsync();
			await RegionWaitAsync(() => _ocrResultDialog?.IsLoaded ?? false, "region paragraph result dialog");
			TextBox paragraphEditor = Walk(_ocrResultDialog).OfType<TextBox>().Single();
			RegionCheck(paragraphEditor.Text == "第一行，第二行。", "region multiline OCR appears as ordered editable paragraph");
			paragraphEditor.Text = "第一行，第二行（已复核）。";
			InvokeRegionButton(Walk(_ocrResultDialog).OfType<Button>().First((Button b) => object.Equals(b.Content, UiText.L("复制文字"))));
			await Task.Delay(80);
			RegionCheck(await Clipboard.GetContent().GetTextAsync() == paragraphEditor.Text, "paragraph copy uses edited text");
			_ocrResultDialog.Hide();
			await paragraphTask;
			_ocrRegionResult = false;
			_stLog.Add("OCR_PARAGRAPH_UI_OK ordering+editable+copy");
			Windows.Foundation.Point point9 = OcrContentPoint(paragraphFrame.FromDisplay(20.0, 15.0), paragraphFrame);
			RegionCheck(BeginOcrTextSelection(point9, 1) && EndOcrTextSelection() && HasOcrTextSelection, "existing OCR selection prepared before rerecognition");
			int beats = 0;
			Microsoft.UI.Dispatching.DispatcherQueueTimer heartbeat = DispatcherQueue.CreateTimer();
			heartbeat.Interval = TimeSpan.FromMilliseconds(15L);
			heartbeat.Tick += (Microsoft.UI.Dispatching.DispatcherQueueTimer _, object _) =>
			{
				beats++;
			};
			heartbeat.Start();
			StartOcr(pick: false);
			RegionCheck(!HasOcrTextSelection && _ocrTextAnchor < 0 && _ocrTextCursor < 0 && !BtnCopy.IsEnabled, "new recognition clears old OCR selection immediately");
			await RegionWaitAsync(() => _ocrTask == null, "whole page OCR command");
			heartbeat.Stop();
			RegionCheck(beats > 0 && _ocrView.Result.Text.Contains("OUTSIDE REGION"), "whole page OCR keeps dispatcher responsive");
			RegionCheck(!HasOcrTextSelection && _ocrTextAnchor < 0 && _ocrTextCursor < 0, "new OCR result does not inherit old selection");
			RegionCheck(_ocrProgressDialog == null && _ocrResultDialog == null, "whole page OCR closes without a result dialog");
			RegionCheck(CursorModeNow == CursorMode.Select, "whole page OCR enables selection pointer");
			GoToPage(1);
			StartOcr(pick: false);
			await Task.Delay(40);
			GoToPage(2);
			await RegionWaitAsync(() => _ocrTask == null, "page switch drains active OCR");
			RegionCheck(_ocrResultDialog == null && _ocrView == null, "page switch does not present stale result");
			GoToPage(0);
			await RegionWaitAsync(() => _textSnap is { PageIndex: 0, Count: > 0 }, "returning to recognized page restores searchable text");
			document = _doc;
			version = document.ContentVersion;
			List<RegionPreview> list = await ExtractBookmarkPreviewAsync(_s, _doc, version, 0, new PdfRect[1]
			{
				new PdfRect(85.0, 145.0, 350.0, 105.0)
			}, new int[1], "{区域1}", CancellationToken.None, null, null, OcrStrategy.PreferNative);
			RegionCheck(list[0].Title.Contains("OCR-2026") && list[0].Status.Contains("OCR"), "region bookmark fallback recognizes raster");
			List<RegionPreview> list2 = await ExtractBookmarkPreviewAsync(_s, _doc, version, 4, new PdfRect[1]
			{
				new PdfRect(85.0, 145.0, 350.0, 105.0)
			}, new int[1] { 4 }, "{区域1}", CancellationToken.None, null, null, OcrStrategy.PreferNative);
			RegionCheck(list2[0].Title == "NATIVE-2026" && list2[0].Status.Contains("原生"), "region bookmark prefers native");
			Task settingsTask = ShowOcrSettingsAsync();
			await RegionWaitAsync(() => _ocrSettingsDialog?.IsLoaded ?? false, "OCR settings dialog");
			array = new ElementTheme[2]
			{
				ElementTheme.Light,
				ElementTheme.Dark
			};
			for (int num = 0; num < array.Length; num++)
			{
				ElementTheme theme = array[num];
				_ocrSettingsDialog.RequestedTheme = theme;
				await Task.Delay(120);
				await SaveTypographyImageAsync(_ocrSettingsDialog, "ocr-settings-" + theme);
			}
			StackPanel settings = _ocrSettingsPanel;
			RegionCheck(settings.Children.OfType<TextBlock>().Any((TextBlock t) => t.Text.Contains("随 LYPDF 整体升级")), "settings describe whole application upgrades");
			RegionCheck(!settings.Children.OfType<Button>().Any((Button b) =>
			{
				object content = b.Content;
				return content != null && content.ToString()?.Contains("检查更新") == true;
			}), "no automatic update controls");
			RegionCheck(settings.Children.OfType<TextBlock>().Count(t => Equals(t.Tag, "ocrBundledModelName")) == 1,
				"settings show one bundled model");
			InvokeRegionButton(settings.Children.OfType<Button>().Single(b => Equals(b.Tag, "ocrInstallBundledModel")));
			await RegionWaitAsync(() => !_ocrModelChanging && OcrModels.Current?.Manifest.ModelName ==
				OcrModelManager.RecommendedModelName, "the bundled trained model installs offline");
			_ocrSettingsDialog.Hide();
			await settingsTask;
			RegionCheck(document.ContentVersion == version, "OCR snapshot remains stable during read-only checks");
			_stLog.Add("OCR_UI_OK picker+edit+copy+position+crop+viewRotation+cancel+nativeFallback");
			OcrLine ParagraphLine(string text2, double y)
			{
				return new OcrLine(text2, 0.99, [					paragraphFrame.FromDisplay(10.0, y),					paragraphFrame.FromDisplay(100.0, y),					paragraphFrame.FromDisplay(100.0, y + 10.0),					paragraphFrame.FromDisplay(10.0, y + 10.0)
]);
			}
		}
		catch (Exception ex)
		{
			error = ex.ToString();
		}
		FinishSelfTest(error);
		static IEnumerable<DependencyObject> Walk(DependencyObject parent)
		{
			yield return parent;
			for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
			{
				foreach (DependencyObject item in Walk(VisualTreeHelper.GetChild(parent, i)))
				{
					yield return item;
				}
			}
		}
	}

	private async Task VerifyOctober15FixesAsync()
	{
		double originalZoom = _zoom;
		int originalRot = _rotation;
		bool originalSnap = MenuSnapContent.IsChecked;
		bool originalFit = _autoFit;
		try
		{
			_autoFit = false;
			_anchorPending = false;
			MenuSnapContent.IsChecked = false;
			_zoom = 1.0;
			_rotation = 0;
			ApplyGeometry();
			AnnotSpec s = new AnnotSpec
			{
				Type = "polygon",
				Pts = new List<PdfPoint>
				{
					new PdfPoint(40.0, 40.0),
					new PdfPoint(160.0, 40.0),
					new PdfPoint(160.0, 160.0),
					new PdfPoint(100.0, 100.0),
					new PdfPoint(40.0, 160.0)
				},
				FillStyle = FillStyles.Hatch,
				HatchColor = 4294901760u,
				FillColor = 0u,
				FillOpacity = 1.0
			};
			double[] array = new double[3] { 0.5, 1.0, 4.0 };
			foreach (double dpiScale in array)
			{
				Microsoft.UI.Xaml.Controls.Image obj = HatchRenderer.Build(s, 160.0, 160.0, 1.0, ellipseClip: false, dpiScale) as Microsoft.UI.Xaml.Controls.Image;
				Check(obj?.Source is WriteableBitmap, "图案位图实际生成");
				WriteableBitmap writeableBitmap = (WriteableBitmap)obj.Source;
				byte[] array2 = new byte[writeableBitmap.PixelWidth * writeableBitmap.PixelHeight * 4];
				PixelWriter.ReadBack(writeableBitmap, array2);
				bool ok = false;
				for (int j = 0; j < array2.Length; j += 4)
				{
					if (array2[j + 3] > 0)
					{
						ok = true;
					}
					else
					{
						Check(array2[j] == 0 && array2[j + 1] == 0 && array2[j + 2] == 0, "边界外透明像素必须清掉 RGB");
					}
				}
				Check(ok, "裁剪不能清空整个图案");
			}
			DrawSpec(s);
			Check(AnnotLayer.Children.Last() is Polyline, "多边形边线必须叠在图案上");
			RebuildAnnotLayer(includeDraft: false, refreshPanels: false);
			SetAnnotTool("ellipse");
			_annotRawFrom = (_annotFrom = new PdfPoint(80.0, 80.0));
			_annotDragging = true;
			ResolveDrawingDrag(new PdfPoint(160.0, 120.0), new PdfPoint(160.0, 120.0), true);
			Check(Math.Abs(_annotTo.X - _annotFrom.X) == Math.Abs(_annotTo.Y - _annotFrom.Y), "Shift 在生产绘制路径形成正圆");
			Check(BuildSpec("ellipse", _annotFrom, _annotTo) != null, "正圆可以提交");
			SetAnnotTool(null);
			SetAnnotTool("rect");
			foreach (int dx in new[] { -60, 60 })
			foreach (int dy in new[] { -30, 30 })
			{
				_annotRawFrom = _annotFrom = new PdfPoint(120, 120);
				var corner = new PdfPoint(120 + dx, 120 + dy);
				ResolveDrawingDrag(corner, corner, true);
				Check(_annotTo.Equals(new PdfPoint(120 + dx, 120 + 2 * dy)), "Shift 矩形保持四向等边");
				ResolveDrawingDrag(corner, corner, false);
				Check(_annotTo.Equals(corner), "松开 Shift 恢复矩形原始对角");
			}
			SetAnnotTool(null);
			PdfPoint[] array3 = new PdfPoint[4]
			{
				new PdfPoint(80.0, 0.0),
				new PdfPoint(-80.0, 0.0),
				new PdfPoint(0.0, 80.0),
				new PdfPoint(0.0, -80.0)
			};
			for (int i = 0; i < array3.Length; i++)
			{
				PdfPoint pdfPoint = array3[i];
				SetAnnotTool("ellipse");
				_annotRawFrom = (_annotFrom = new PdfPoint(120.0, 120.0));
				_annotDragging = true;
				PdfPoint pdfPoint2 = new PdfPoint(120.0 + pdfPoint.X, 120.0 + pdfPoint.Y);
				ResolveDrawingDrag(pdfPoint2, pdfPoint2, true);
				Check(BuildSpec("ellipse", _annotFrom, _annotTo) != null && Math.Abs(_annotTo.X - _annotFrom.X) == Math.Abs(_annotTo.Y - _annotFrom.Y), "Shift 纯水平/垂直手势必须能绘制正圆");
				SetAnnotTool(null);
			}
			Pivot about = (Pivot)BuildAboutContent();
			TextBlock textBlock = AboutProjectTextBlock(about);
			Check(textBlock.Text.Contains("作者：王凌宇Lucian") && textBlock.Text.Contains("© 2026 王凌宇。") &&
				textBlock.Text.Contains("270350257@qq.com") &&
				textBlock.Text.Contains("第三方开源代码声明") && textBlock.Text.Contains("GPL-3.0-only") &&
				textBlock.Text.Contains("可免费用于个人、单位、组织及商业用途"), "作者、邮件、第三方及项目许可声明");
			Grid aboutLicense = (Grid)((PivotItem)about.Items[1]).Content;
			ComboBox licenseSelector = aboutLicense.Children.OfType<ComboBox>().Single();
			TextBox licenseDocument = aboutLicense.Children.OfType<TextBox>().Single();
			List<string> localDocuments = ["licenses/EULA.md", "licenses/EULA.en.md", "LICENSE", "licenses/SOURCE-AVAILABILITY.md"];
			const string sourceBuildDocument = "licenses/SOURCE-BUILD.json";
			if (File.Exists(System.IO.Path.Combine(AppContext.BaseDirectory, sourceBuildDocument)))
				localDocuments.Add(sourceBuildDocument);
			localDocuments.Add("NOTICE");
			Check(licenseSelector.Items.Count == localDocuments.Count, "许可说明和原文可选");
			for (int i = 0; i < localDocuments.Count; i++)
			{
				licenseSelector.SelectedIndex = i;
				string localText = File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory, localDocuments[i]));
				Check(licenseDocument.Text.ReplaceLineEndings("\n") == localText.ReplaceLineEndings("\n"), "关于显示完整离线许可文本");
			}
			MenuFlyoutItem[] source = MainMenu.Items.SelectMany((MenuBarItem m) => m.Items).OfType<MenuFlyoutItem>().ToArray();
			Check(source.Count((MenuFlyoutItem m) => m.Text == "染色…") == 1 && !source.Any((MenuFlyoutItem m) => m.Text == "统一颜色…"), "合并颜色菜单入口");
			ColorProcessDialog colorProcessDialog = new ColorProcessDialog(_page, _doc.PageCount, null);
			colorProcessDialog.SelectMode(3);
			Check(((RadioButton)colorProcessDialog.FindName("RdoUnified")).IsChecked == true, "统一颜色模式仍可使用");
			SetAnnotTool("pen");
			AnnotPointerPressed((X: 80.0, Y: 80.0));
			UIElement[] source2 = AnnotLayer.Children.Where((UIElement e) => (object)e != _penPreview).ToArray();
			for (int num = 1; num <= 60; num++)
			{
				AnnotPointerMoved((X: 80 + num, Y: 80.0 + Math.Sin(num) * 0.4));
			}
			PenPreviewFrame(null, new object());
			Check(source2.All(AnnotLayer.Children.Contains), "自由笔不能每次移动重建其他批注");
			Check(BuildPenSpec()?.Pts[0].Equals(new PdfPoint(80.0, 80.0)) ?? false, "平滑保留落笔位置");
			SetAnnotTool(null);
			_zoom = 4.0;
			ApplyGeometry();
			Check(ContentHost.Margin.Left > Scroller.ViewportWidth / 2.0 && ContentHost.Margin.Top > Scroller.ViewportHeight / 2.0, "四周留足视口冗余");
			Check(WorkspaceHost.Width > ContentHost.Width + Scroller.ViewportWidth, "工作区扩展不能改变 PDF 页面尺寸");
			RootGrid.UpdateLayout();
			await Task.Delay(50);
			_anchorPending = false;
			double value = ContentHost.Margin.Left + 16.0 - Scroller.ViewportWidth / 2.0;
			double value2 = ContentHost.Margin.Top + 16.0 - Scroller.ViewportHeight / 2.0;
			Scroller.ChangeView(value, value2, null, disableAnimation: true);
			await Task.Delay(100);
			Windows.Foundation.Point value3 = ContentHost.TransformToVisual(Scroller).TransformPoint(new Windows.Foundation.Point(0f, 0f));
			Check(Math.Abs(value3.X - Scroller.ViewportWidth / 2.0) < 3.0 && Math.Abs(value3.Y - Scroller.ViewportHeight / 2.0) < 3.0, $"页面左上角可移到视口中心 actual={value3} viewport={Scroller.ViewportWidth},{Scroller.ViewportHeight}");
			_stLog.Add("OCTOBER15_FIXES_OK polygonBgraClip=True circleShift=True author=True licenses=True penPreviewOnly=True panMargins=True pageGeometryUnchanged=True");
		}
		finally
		{
			SetAnnotTool(null);
			_zoom = originalZoom;
			_rotation = originalRot;
			_autoFit = originalFit;
			MenuSnapContent.IsChecked = originalSnap;
			ApplyGeometry();
			RequestRender("VerifyOctober15FixesAsync");
		}
		static void Check(bool flag, string why)
		{
			if (!flag)
			{
				throw new InvalidOperationException("10月15日修复：" + why);
			}
		}
	}

	private async Task VerifyPolygonFillAsync()
	{
		string folder = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa", "polygon-fill");
		Directory.CreateDirectory(folder);
		string file = System.IO.Path.Combine(folder, "base.pdf");
		TabSession original = _s;
		AnnotSpec spec = new AnnotSpec
		{
			Type = "polygon",
			Pts = new List<PdfPoint>
			{
				new PdfPoint(50.0, 80.0),
				new PdfPoint(250.0, 80.0),
				new PdfPoint(150.0, 240.0)
			},
			Color = 4278190335u,
			FillColor = 4294967040u,
			FillStyle = FillStyles.None,
			FillOpacity = 1.0,
			Thickness = 1.0
		};
		using (await PdfiumGate.EnterAsync())
		{
			nint num = PdfiumNative.FPDF_CreateNewDocument();
			try
			{
				for (int i = 0; i < 4; i++)
				{
					nint page = PdfiumNative.FPDFPage_New(num, i, 300.0, 300.0);
					try
					{
						nint num2 = PdfiumNative.FPDFPageObj_CreateNewRect(50f, 150f, 200f, 10f);
						PdfiumNative.FPDFPageObj_SetFillColor(num2, 0u, 0u, 0u, 255u);
						PdfiumNative.FPDFPath_SetDrawMode(num2, 1, stroke: false);
						PdfiumNative.FPDFPage_InsertObject(page, num2);
						Check(PdfiumNative.FPDFPage_GenerateContent(page) != 0, "背景生成");
						PdfiumNative.FPDFPage_SetRotation(page, i);
					}
					finally
					{
						PdfiumNative.FPDF_ClosePage(page);
					}
				}
				using MemoryStream memoryStream = new MemoryStream();
				Check(PdfiumSave.SaveTo(num, memoryStream).ok, "夹具保存");
				File.WriteAllBytes(file, memoryStream.ToArray());
			}
			finally
			{
				PdfiumNative.FPDF_CloseDocument(num);
			}
		}
		try
		{
			Check(await OpenPdfAsync(file, forceReload: true), "夹具打开");
			GoToPage(0);
			SetAnnotTool(null);
			CommitSpec(spec);
			SelectAnnot(spec);
			PropFillHighlight.IsChecked = true;
			Check(spec.IsFillHighlight, "属性高亮真实变更");
			for (int j = 0; j < 4; j++)
			{
				if (j != 0)
				{
					GoToPage(j);
					CommitSpec(Copy());
				}
				int[] array = new int[4] { 0, 90, 180, 270 };
				foreach (int rotation in array)
				{
					_zoom = 1.0;
					SetRotation(rotation);
					RequestRender("VerifyPolygonFillAsync");
					_mulBdPixels = null;
					_mulBdBmp = null;
					_mulBdPxPerPt = 0.0;
					_mulBdFailUntil = DateTime.MinValue;
					EnsureMulBackdrop();
					DateTime deadline = DateTime.UtcNow.AddSeconds(15.0);
					while (_pendingRender || _mulBdPending || _mulBdPixels == null)
					{
						if (DateTime.UtcNow > deadline)
						{
							throw new TimeoutException("多边形叠底就绪超时");
						}
						await Task.Delay(20);
					}
					WriteableBitmap image = BuildMultiplyImage(spec, ellipse: false, 1.0);
					Check(image != null, "全部文档/视图旋转必须有叠底图");
					byte[] array2 = new byte[image.PixelWidth * image.PixelHeight * 4];
					PixelWriter.ReadBack(image, array2);
					int num3 = Offset(150.0, 145.0);
					int num4 = Offset(150.0, 100.0);
					int num5 = Offset(55.0, 225.0);
					Check(array2[num3] < 15 && array2[num3 + 1] < 15 && array2[num3 + 2] < 15, "高亮必须保留黑线");
					Check(array2[num4] < 15 && array2[num4 + 1] > 240 && array2[num4 + 2] > 240, "白底变黄");
					Check(array2[num5 + 3] == 0, "多边形外不能染色");
					Windows.Foundation.Point contentPt = SelectionLayer.TransformToVisual(ContentHost).TransformPoint(new Windows.Foundation.Point(200.0, 193.33333333333331));
					AnnotSpec? annotSpec = HitTestAnnot(contentPt);
					List<AnnotSpec> annotsHere = AnnotsHere;
					Check(annotSpec == annotsHere[annotsHere.Count - 1], "仅背景色、无图案时点击内部应命中");
					int Offset(double x, double y)
					{
						return ((int)((y - 80.0) / 160.0 * (double)image.PixelHeight) * image.PixelWidth + (int)((x - 50.0) / 200.0 * (double)image.PixelWidth)) * 4;
					}
				}
			}
			using (await PdfiumGate.EnterAsync())
			{
				bool[] array3 = new bool[2] { false, true };
				foreach (bool flag in array3)
				{
					bool[] array4 = new bool[2] { false, true };
					foreach (bool flag2 in array4)
					{
						bool[] array5 = new bool[2] { false, true };
						foreach (bool flag3 in array5)
						{
							using PdfDocument pdfDocument = new PdfDocument(file);
							AnnotSpec annotSpec2 = Copy();
							annotSpec2.IsFillHighlight = flag2;
							annotSpec2.FillStyle = (flag ? FillStyles.Hatch : FillStyles.None);
							annotSpec2.HatchColor = 4294901760u;
							nint page2 = pdfDocument.OpenPage(0);
							try
							{
								AnnotPdfWriter.WriteAnnotation(page2, annotSpec2, 300.0, 300.0, 0, pdfDocument.DocPtr);
								if (flag3)
								{
									Check(FlattenAnnotation(page2, pdfDocument.DocPtr, annotSpec2, 300.0, 300.0, 0), "扁平化");
									Check(PdfiumNative.FPDFPage_RemoveAnnot(page2, 0) != 0 && PdfiumNative.FPDFPage_GenerateContent(page2) != 0, "移除批注并写入页面");
								}
								using MemoryStream memoryStream2 = new MemoryStream();
								Check(PdfiumSave.SaveTo(pdfDocument.DocPtr, memoryStream2).ok, "保存");
								File.WriteAllBytes(System.IO.Path.Combine(folder, $"{flag}-{flag2}-{flag3}.pdf"), memoryStream2.ToArray());
								using PdfDocument pdfDocument2 = new PdfDocument(memoryStream2.ToArray());
								nint page3 = pdfDocument2.OpenPage(0);
								nint bitmap = PdfiumNative.FPDFBitmap_CreateEx(300, 300, 4, IntPtr.Zero, 0);
								try
								{
									PdfiumNative.FPDFBitmap_FillRect(bitmap, 0, 0, 300, 300, uint.MaxValue);
									PdfiumNative.FPDF_RenderPageBitmap(bitmap, page3, 0, 0, 300, 300, 0, PdfiumNative.RenderFlags | 1);
									byte[] array6 = new byte[360000];
									Marshal.Copy(PdfiumNative.FPDFBitmap_GetBuffer(bitmap), array6, 0, array6.Length);
									int num6 = 174600;
									Check((!flag2) ? (array6[num6 + 2] > 200) : (array6[num6] < 20 && array6[num6 + 1] < 20 && array6[num6 + 2] < 20), "保存/扁平化后的高亮与普通填充效果");
									Check(array6[270222] > 240, "区域外保留白底");
								}
								finally
								{
									PdfiumNative.FPDFBitmap_Destroy(bitmap);
									PdfiumNative.FPDF_ClosePage(page3);
								}
							}
							finally
							{
								PdfiumNative.FPDF_ClosePage(page2);
							}
						}
					}
				}
			}
			_stLog.Add("POLYGON_FILL_OK highlightPixels=True outsideTransparent=True interiorHit=True rotations=16 saveReopen=True flatten=True patterns=True");
		}
		finally
		{
			SetAnnotTool(null);
			if (original != null)
			{
				await ActivateSessionAsync(original);
			}
		}
		static void Check(bool ok, string why)
		{
			if (!ok)
			{
				throw new InvalidOperationException("多边形填充：" + why);
			}
		}
		AnnotSpec Copy()
		{
			AnnotSpec? annotSpec3 = JsonSerializer.Deserialize<AnnotSpec>(JsonSerializer.Serialize(spec, AnnotPdfReader.JsonOptions), AnnotPdfReader.JsonOptions);
			annotSpec3.Id = Guid.NewGuid().ToString("N");
			return annotSpec3;
		}
	}

	private Task VerifyProductIconAsync(string? evidenceDirectory = null)
	{
		string baseDirectory = AppContext.BaseDirectory;
		string path = System.IO.Path.Combine(baseDirectory, "app.ico");
		string path2 = System.IO.Path.Combine(baseDirectory, "pdf.ico");
		RegionCheck(File.Exists(path) && File.Exists(path2), "product icons exist beside executable");
		byte[] array = File.ReadAllBytes(path);
		byte[] array2 = File.ReadAllBytes(path2);
		RegionCheck(!array.SequenceEqual(array2), "PDF file icon is distinct from application icon");
		int[] applicationSizes = Sizes(array);
		int[] documentSizes = Sizes(array2);
		RegionCheck(applicationSizes.SequenceEqual(new[] { 16, 20, 24, 32, 40, 48, 64, 128, 256 }), "application icon includes nine DPI sizes");
		RegionCheck(documentSizes.SequenceEqual(new[] { 16, 20, 24, 32, 40, 48, 64, 96, 128, 256 }), "PDF file icon includes ten DPI sizes");
		nint windowHandle = WindowNative.GetWindowHandle(this);
		nint num = SendMessageW(windowHandle, 127u, IntPtr.Zero, IntPtr.Zero);
		nint num2 = SendMessageW(windowHandle, 127u, new IntPtr(1), IntPtr.Zero);
		RegionCheck(num != IntPtr.Zero && num2 != IntPtr.Zero, "AppWindow.SetIcon installed real small and large native window icons");
		string text = evidenceDirectory ?? System.IO.Path.Combine(baseDirectory, "_qa");
		Directory.CreateDirectory(text);
		File.WriteAllText(System.IO.Path.Combine(text, "product-icon-window.json"), JsonSerializer.Serialize(new
		{
			ApplicationSha256 = Convert.ToHexString(SHA256.HashData(array)),
			PdfSha256 = Convert.ToHexString(SHA256.HashData(array2)),
			ApplicationSizes = applicationSizes,
			PdfSizes = documentSizes,
			SmallWindowIcon = ((IntPtr)num).ToInt64(),
			LargeWindowIcon = ((IntPtr)num2).ToInt64(),
			RegistryModified = false
		}, new JsonSerializerOptions
		{
			WriteIndented = true
		}));
		_stLog.Add("PRODUCT_ICON_WINDOW_OK app+pdfDistinct+9AppSizes+10PdfSizes+WM_GETICONSmallAndLarge+noRegistryMutation");
		return Task.CompletedTask;
		static int[] Sizes(byte[] bytes)
		{
			using BinaryReader binaryReader = new BinaryReader(new MemoryStream(bytes));
			RegionCheck(binaryReader.ReadUInt16() == 0 && binaryReader.ReadUInt16() == 1, "product icon valid Windows ICO header");
			int num3 = binaryReader.ReadUInt16();
			List<int> list = new List<int>();
			for (int i = 0; i < num3; i++)
			{
				int num4 = binaryReader.ReadByte();
				int num5 = binaryReader.ReadByte();
				RegionCheck(num4 == num5, "product icon frame square");
				list.Add((num4 == 0) ? 256 : num4);
				binaryReader.BaseStream.Seek(14L, SeekOrigin.Current);
			}
			return list.Order().ToArray();
		}
	}

	private async void RunReaderEditingProbe()
	{
		if (_readerEditingStarted || _doc == null || PageImage.Source == null || Scroller.ViewportWidth <= 0.0)
		{
			return;
		}
		_readerEditingStarted = true;
		_stTimer?.Stop();
		string error = null;
		try
		{
			string text = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa");
			Directory.CreateDirectory(text);
			string text2 = System.IO.Path.Combine(text, "reader-editing.pdf");
			File.Copy(_doc.FilePath, text2, overwrite: true);
			RegionCheck(await OpenPdfAsync(text2), "open isolated fixture");
			await RegionWaitAsync(() => PageImage.Source != null && !_pendingRender, "fixture render");
			await VerifyReaderPagingAsync();
			await VerifyReaderLayersAsync();
			await VerifyReaderFallbackAsync();
			await VerifyReaderDensityAsync();
			await VerifyReaderColorAsync();
			ElementTheme[] array = new ElementTheme[2]
			{
				ElementTheme.Light,
				ElementTheme.Dark
			};
			for (int num = 0; num < array.Length; num++)
			{
				ElementTheme theme = array[num];
				RootGrid.RequestedTheme = theme;
				SelectPanelTab(4);
				await Task.Delay(100);
				await SaveTypographyImageAsync(RootGrid, "reader-editing-" + theme);
			}
		}
		catch (Exception ex)
		{
			error = ex.ToString();
		}
		FinishSelfTest(error);
	}

	private async Task VerifyReaderPagingAsync()
	{
		GoToPage(0);
		RootGrid.UpdateLayout();
		await Task.Delay(30);
		RegionCheck(PageNavigationBar.TransformToVisual(Scroller).TransformPoint(new Windows.Foundation.Point(0f, 0f)).Y >= Scroller.ActualHeight - 1.0 && PageNavigationBar.ActualHeight <= 38.0, "small controls below renderer");
		PageJumpBox.Text = "2";
		RegionCheck(JumpToEnteredPage() && _page == 1, "page entry jumps");
		string[] array = new string[4] { "0", "4", "abc", "999999999999" };
		foreach (string text in array)
		{
			PageJumpBox.Text = text;
			RegionCheck(!JumpToEnteredPage() && _page == 1, "invalid page stays put " + text);
		}
		PageJumpBox.Text = "1";
		RegionCheck(JumpToEnteredPage(), "jump first");
		BtnPrev_Click(null, null);
		RegionCheck(_page == 0, "first boundary");
		BtnNext_Click(null, null);
		RegionCheck(_page == 1, "next click");
		BtnPrev_Click(null, null);
		RegionCheck(_page == 0, "previous click");
		_stLog.Add("PAGING_OK footer+small+numeric+invalidBounds+previous+next");
	}

	private async Task VerifyReaderLayersAsync()
	{
		LayerPageOnly.IsOn = false;
		SelectPanelTab(4);
		await RegionWaitAsync(() => LayerRows.Children.Count == 5, "layers populated");
		PdfDocument doc = _doc;
		TabSession session = _s;
		((IToggleProvider)new CheckBoxAutomationPeer(RegionControls<CheckBox>(LayerRows).Single((CheckBox c) => object.Equals(c.Tag, 1))).GetPattern(PatternInterface.Toggle)).Toggle();
		await RegionWaitAsync(() => !_layerEditBusy && session.Undo.NextUndoDescription == "图层显隐", "real layer checkbox");
		using (await PdfiumGate.EnterAsync())
		{
			RegionCheck(PdfLayers.Read(doc).Single((PdfLayer l) => l.Index == 1).Visible, "checkbox changes native layer");
		}
		await session.Undo.UndoAsync();
		using (await PdfiumGate.EnterAsync())
		{
			RegionCheck(!PdfLayers.Read(doc).Single((PdfLayer l) => l.Index == 1).Visible, "layer undo");
		}
		await session.Undo.RedoAsync();
		RegionCheck(await EditLayerAsync(1, PdfLayerEdit.Name, value: false, "结构 A-100"), "rename layer");
		RegionCheck(await EditLayerAsync(1, PdfLayerEdit.Locked, value: true), "lock layer");
		RegionCheck(await SaveCurrentPdfAsync(), "save layers actual Ctrl+S path");
		using (await PdfiumGate.EnterAsync())
		{
			PdfLayer pdfLayer = PdfLayers.Read(_doc).Single((PdfLayer l) => l.Index == 1);
			RegionCheck((object)pdfLayer != null && pdfLayer.Locked && pdfLayer.Name == "结构 A-100" && pdfLayer.Visible, "saved layer state");
		}
		await session.Undo.UndoAsync();
		using (await PdfiumGate.EnterAsync())
		{
			RegionCheck(!PdfLayers.Read(_doc).Single((PdfLayer l) => l.Index == 1).Locked, "undo survives save reload");
		}
		await session.Undo.RedoAsync();
		RegionCheck(!session.HasUnsavedAnnotations, "redo to saved state");
		_stLog.Add("LAYERS_UI_OK nativeCheckbox+radio+rename+lock+save+undoAfterSave+redo");
	}

	private async Task VerifyReaderFallbackAsync()
	{
		await LoadBookmarksForDocAsync();
		GoToPage(0);
		int originalCount = _bookmarks.Count;
		BtnBmRegion_Click(null, null);
		await RegionWaitAsync(() => _bookmarkDialog?.IsLoaded ?? false, "region dialog");
		ContentDialog dialog = _bookmarkDialog;
		StackPanel body = (StackPanel)((ScrollViewer)dialog.Content).Content;
		_bookmarkRegions.Add(new PdfRect(50.0, 50.0, 100.0, 30.0));
		RegionControls<ComboBox>(body).Single((ComboBox c) => object.Equals(c.Header, "文字提取方式")).SelectedIndex = 1;
		RegionControls<TextBox>(body).Single((TextBox t) => object.Equals(t.Header, "名称模板")).Text = "{区域1}";
		Button primary = TypographyVisuals(dialog).OfType<Button>().Single((Button b) => b.Name == "PrimaryButton");
		ElementTheme[] array = new ElementTheme[2]
		{
			ElementTheme.Light,
			ElementTheme.Dark
		};
		for (int num = 0; num < array.Length; num++)
		{
			ElementTheme theme = array[num];
			dialog.RequestedTheme = theme;
			await Task.Delay(80);
			RootGrid.UpdateLayout();
			Button button = RegionControls<Button>(body.Children[0]).First();
			RegionCheck(button.Style != null && primary.ActualHeight > 0.0, "accent and primary command");
			RegionCheck(button.FontSize == UiTypography.Compact && button.FontFamily.Source == ((Microsoft.UI.Xaml.Media.FontFamily)Application.Current.Resources["UiFontFamily"]).Source, "accent button uses central UI font");
			ComboBox[] array2 = (from c in RegionControls<ComboBox>(body)
				where object.Equals(c.Header, "文字提取方式") || object.Equals(c.Header, "应用页面")
				select c).ToArray();
			RegionCheck(Math.Abs(array2[0].TransformToVisual(body).TransformPoint(new Windows.Foundation.Point(0f, 0f)).Y - array2[1].TransformToVisual(body).TransformPoint(new Windows.Foundation.Point(0f, 0f)).Y) < 1.0, "inline compact controls");
			await SaveTypographyImageAsync(dialog, "reader-region-" + theme);
		}
		InvokeRegionButton(primary);
		await RegionWaitAsync(() => dialog.IsPrimaryButtonEnabled && RegionControls<TextBox>(body).Count((TextBox t) => t.PlaceholderText == "填写名称") == 3, "blank preview without fallback");
		RegionCheck(_regionDialogOpen && (from t in RegionControls<TextBox>(body)
			where t.PlaceholderText == "填写名称"
			select t).All((TextBox t) => t.Text == ""), "blank pages do not silently generate");
		RegionControls<CheckBox>(body).Single((CheckBox c) =>
		{
			object content = c.Content;
			return content != null && content.ToString()?.StartsWith("无文字时") == true;
		}).IsChecked = true;
		InvokeRegionButton(primary);
		await RegionWaitAsync(() => !_regionDialogOpen, "direct fallback generated");
		RegionCheck((from b in _bookmarks.Skip(originalCount)
			select b.Title).SequenceEqual(new string[3] { "第 1 页", "第 2 页", "第 3 页" }), "all blank page fallback names");
		UndoAnnot();
		RegionCheck(_bookmarks.Count == originalCount, "fallback batch undo");
		_stLog.Add("REGION_UI_OK light+dark+compact+accent+directGenerate+blankFallback+undo");
	}

	private async Task VerifyReaderDensityAsync()
	{
		SelectPanelTab(3);
		GoToPage(0);
		SetZoom(2.5);
		await Task.Delay(100);
		int count = 0;
		int reentry = PropPanelReentryDropped;
		string[] array = new string[3] { "rect", "ellipse", "polygon" };
		foreach (string type in array)
		{
			AnnotSpec spec = new AnnotSpec
			{
				Type = type,
				Pts = ((type == "polygon") ? new List<PdfPoint>(4)
				{
					new PdfPoint(50.0, 60.0),
					new PdfPoint(240.0, 80.0),
					new PdfPoint(220.0, 220.0),
					new PdfPoint(100.0, 200.0)
				} : new List<PdfPoint>(2)
				{
					new PdfPoint(50.0, 60.0),
					new PdfPoint(240.0, 220.0)
				}),
				FillStyle = FillStyles.Hatch,
				FillOpacity = 0.5,
				HatchColor = 4278216396u
			};
			AnnotsHere.Add(spec);
			SelectAnnot(spec);
			RootGrid.UpdateLayout();
			FillStyles[] array2 = new FillStyles[4]
			{
				FillStyles.Hatch,
				FillStyles.Dots,
				FillStyles.Concrete,
				FillStyles.Cross
			};
			for (int j = 0; j < array2.Length; j++)
			{
				FillStyles fill = array2[j];
				PropHatch.SelectedItem = PropHatch.Items.OfType<ComboBoxItem>().Single((ComboBoxItem comboBoxItem) => object.Equals(comboBoxItem.Tag, (int)fill));
				await Task.Delay(35);
				bool isDot = fill == FillStyles.Dots;
				object? first = isDot ? PropDotDensity.Items[0] : null;
				for (int i2 = 0; i2 < 12; i2++)
				{
					if (isDot)
					{
						PropDotDensity.StartBringIntoView();
						RootGrid.UpdateLayout();
						IExpandCollapseProvider popup = (IExpandCollapseProvider)new ComboBoxAutomationPeer(PropDotDensity).GetPattern(PatternInterface.ExpandCollapse);
						popup.Expand();
						PropDotDensity.SelectedIndex = PropDotDensity.SelectedIndex == 0 ? 1 : 0;
						popup.Collapse();
						double scale = HatchLibrary.DotDensityScale((DotDensity)(int)((ComboBoxItem)PropDotDensity.SelectedItem).Tag);
						RegionCheck(first == PropDotDensity.Items[0] && Math.Abs(spec.EffectiveFillScale - scale) < 1E-05,
							"density choice reaches the annotation model");
					}
					else
					{
						PropFillScale.StartBringIntoView();
						RootGrid.UpdateLayout();
						double percent = i2 % 2 == 0 ? 137 : 75;
						PropFillScale.Value = percent;
						RegionCheck(Math.Abs(spec.FillScaleRatio * 100 - percent) < 1E-05, "percentage reaches the annotation model");
					}
					await Task.Delay(30);
					count++;
				}
			}
			StyleSnapshot edited = CaptureStyle(spec);
			await _undo.UndoAsync();
			await Task.Delay(35);
			RegionCheck(!CaptureStyle(spec).Equals(edited), "density undo");
			await _undo.RedoAsync();
			await Task.Delay(35);
			RegionCheck(CaptureStyle(spec).Equals(edited), "density redo");
			if (type == "polygon")
			{
				PropHatch.SelectedItem = PropHatch.Items.OfType<ComboBoxItem>().Single((ComboBoxItem comboBoxItem) => object.Equals(comboBoxItem.Tag, 10));
				await Task.Delay(35);
				RegionCheck(HatchRenderer.Build(spec, 3000.0, 2500.0, 0.5, ellipseClip: false, 20.0) is Microsoft.UI.Xaml.Controls.Image { Source: WriteableBitmap source } && (long)source.PixelWidth * (long)source.PixelHeight <= 4194304, "high zoom hatch has area budget");
				SetZoom(16.0);
				await Task.Delay(100);
				for (int j = 0; j < 8; j++)
				{
					PropDotDensity.SelectedIndex = j % 2;
					await Task.Delay(35);
					count++;
				}
				SetZoom(2.5);
				await Task.Delay(100);
			}
			AnnotsHere.Remove(spec);
			SelectAnnot(null);
		}
		await Task.Delay(60);
		RegionCheck(PropPanelReentryDropped == reentry, "no property panel reentry");
		_stLog.Add($"HATCH_DENSITY_OK popupSwitches={count} shapes=3 patterns=4 itemIdentity=True areaBounded=True");
	}

	private async Task VerifyReaderColorAsync()
	{
		TabSession session = _s;
		PdfDocument doc = _doc;
		int version = doc.ContentVersion;
		ColorPreviewSnapshot source = new ColorPreviewSnapshot();
		ColorProcessingOptions options = new ColorProcessingOptions
		{
			Mode = ColorProcessMode.UnifiedColor,
			Rules = new List<ColorReplaceRule>(1)
			{
				new ColorReplaceRule
				{
					TargetR = 0,
					TargetG = 0,
					TargetB = byte.MaxValue
				}
			}
		};
		Stopwatch clock = Stopwatch.StartNew();
		ColorProcessDialog.PreviewFrames first = await CreateColorPreviewAsync(session, doc, version, 0, options, CancellationToken.None, source);
		double cold = clock.Elapsed.TotalMilliseconds;
		options.Rules[0].TargetR = byte.MaxValue;
		clock.Restart();
		ColorProcessDialog.PreviewFrames second = await CreateColorPreviewAsync(session, doc, version, 0, options, CancellationToken.None, source);
		double warm = clock.Elapsed.TotalMilliseconds;
		RegionCheck(first.Original.Pixels == second.Original.Pixels, "original pixels cached");
		using (await PdfiumGate.EnterAsync())
		{
			using PdfDocument pdfDocument = new PdfDocument(source.Bytes);
			new ColorProcessingEngine(pdfDocument).Process([0], options);
			using MemoryStream memoryStream = new MemoryStream();
			RegionCheck(PdfiumSave.SaveTo(pdfDocument.DocPtr, memoryStream).ok, "preview comparison save");
			using PdfDocument pdfDocument2 = new PdfDocument(memoryStream.ToArray());
			RegionCheck(pdfDocument2.Render(0, second.Zoom, 0).Pixels.SequenceEqual(second.Processed.Pixels), "preview equals saved PDF");
		}
		using (CancellationTokenSource cancelled = new CancellationTokenSource())
		{
			cancelled.Cancel();
			try
			{
				await CreateColorPreviewAsync(session, doc, version, 0, options, cancelled.Token, source);
				throw new Exception("cancel not honored");
			}
			catch (OperationCanceledException)
			{
			}
		}
		ColorProcessDialog dialog = new ColorProcessDialog(0, doc.PageCount, null);
		dialog.SelectMode(3);
		int calls = 0;
		ColorProcessDialog.PreviewFrames last = null;
		dialog.PreviewProvider = async (int p, ColorProcessingOptions o, CancellationToken t) =>
		{
			calls++;
			last = await CreateColorPreviewAsync(session, doc, version, p, o, t, source);
			return last;
		};
		Task<ContentDialogResult> shown = DialogHost.ShowAsync(dialog, RootGrid);
		await RegionWaitAsync(() => dialog.IsLoaded && dialog.HasPreview, "live color preview");
		for (int num = 0; num < 20; num++)
		{
			dialog.TestTargetEditor.SetValue((num % 2 == 0) ? 4278233600u : 4289331200u);
		}
		await RegionWaitAsync(() => dialog.PreviewStatus.StartsWith("第 "), "last color preview");
		RegionCheck(last != null && dialog.DisplayedPreviewPixels.SequenceEqual(last.Processed.Pixels) && calls <= 3, "coalesced latest preview");
		dialog.Hide();
		await shown;
		_stLog.Add($"COLOR_PREVIEW_OK cache+savePixels+cancel+latest coldMs={cold:F1} warmMs={warm:F1} calls={calls}");
	}

	private async void RunReaderUxProbe()
	{
		if (!_readerUxStarted && _doc != null && !(PageImage.Source == null) && !(Scroller.ViewportWidth <= 0.0))
		{
			_readerUxStarted = true;
			_stTimer?.Stop();
			string error = null;
			try
			{
				string fixture = await CreateAdaptiveRegionFixtureAsync();
				await VerifyAdaptiveRegionInteractionAsync(fixture, typography: false);
				await VerifyReaderThumbnailGridAsync(fixture);
				await VerifyReaderSaveAndOpenAsync();
			}
			catch (Exception ex)
			{
				error = ex.ToString();
			}
			FinishSelfTest(error);
		}
	}

	private async Task VerifyReaderThumbnailGridAsync(string path)
	{
		TabSession original = _s;
		double panelWidth = SidePanelColumn.Width.Value;
		double size = _thumbSize;
		try
		{
			RegionCheck(await OpenPdfAsync(path), "thumbnail fixture open");
			VerifyRegionNumberOrientation();
			SelectPanelTab(0);
			SetPanelWidth(RootGrid.ActualWidth * 0.6);
			RootGrid.UpdateLayout();
			await Task.Delay(100);
			RegionCheck(SidePanel.ActualWidth >= RootGrid.ActualWidth * 0.5, "side panel reaches over half window");
			_thumbSize = 160.0;
			UpdateThumbnailDimensions();
			ThumbList.UpdateLayout();
			QueueVisibleThumbRender();
			await RegionWaitAsync(() => _thumbs?.Take(3).All((ThumbItem t) => t.Image != null) ?? false, "visible thumbnails rendered");
			RegionCheck(VisibleThumbnails().Columns > 1, "thumbnail column count");
			GridViewItem gridViewItem = (GridViewItem)ThumbList.ContainerFromIndex(0);
			GridViewItem gridViewItem2 = (GridViewItem)ThumbList.ContainerFromIndex(1);
			Windows.Foundation.Point point = gridViewItem.TransformToVisual(ThumbList).TransformPoint(default);
			Windows.Foundation.Point point2 = gridViewItem2.TransformToVisual(ThumbList).TransformPoint(default);
			RegionCheck(point2.X > point.X + 100.0 && Math.Abs(point2.Y - point.Y) < 1.0, "thumbnails form multiple columns");
			for (int num = 0; num < 3; num++)
			{
				Microsoft.UI.Xaml.Controls.Image image = FindDescendant<Microsoft.UI.Xaml.Controls.Image>((GridViewItem)ThumbList.ContainerFromIndex(num));
				Border border = (Border)image.Parent;
				var (num2, num3) = _doc.GetPageSize(num);
				RegionCheck(Math.Abs(image.ActualHeight / image.ActualWidth - num3 / num2) < 0.02, "thumbnail page aspect");
				RegionCheck(Math.Abs(border.ActualWidth - image.ActualWidth - 2.0) < 1.5 && Math.Abs(border.ActualHeight - image.ActualHeight - 2.0) < 1.5, "paper hugs thumbnail");
			}
			ThumbList.SelectedIndex = 1;
			await Task.Delay(100);
			int page = _page;
			double displayWidth = _thumbs[0].DisplayWidth;
			WriteableBitmap image2 = _thumbs[0].Image;
			ResizeThumbnails(120);
			RegionCheck(_thumbs[0].DisplayWidth > displayWidth && (object)image2 == _thumbs[0].Image && _page == page && ThumbList.SelectedIndex == page, "wheel scales immediately without losing cached image or selection");
			ResizeThumbnails(-12000);
			RegionCheck(_thumbSize == 80.0, "minimum thumbnail size");
			ResizeThumbnails(12000);
			RegionCheck(_thumbSize == 400.0, "maximum thumbnail size");
			_thumbSize = 200.0;
			SetPanelWidth(300.0);
			RootGrid.UpdateLayout();
			UpdateThumbnailDimensions();
			ThumbList.UpdateLayout();
			RegionCheck(VisibleThumbnails().Columns == 1, "narrow panel forms one column");
			SetPanelWidth(RootGrid.ActualWidth * 0.7);
			RootGrid.UpdateLayout();
			UpdateThumbnailDimensions();
			ThumbList.UpdateLayout();
			RegionCheck(VisibleThumbnails().Columns > 1, "widening panel restores multiple columns");
			GridView thumbList = ThumbList;
			ObservableCollection<ThumbItem>? thumbs = _thumbs;
			thumbList.ScrollIntoView(thumbs[thumbs.Count - 1], ScrollIntoViewAlignment.Leading);
			QueueVisibleThumbRender();
			await RegionWaitAsync(() =>
			{
				ObservableCollection<ThumbItem>? thumbs2 = _thumbs;
				return thumbs2[thumbs2.Count - 1].Image != null;
			}, "scrolling loads last thumbnail");
			await SaveTypographyImageAsync(RootGrid, "reader-ux-thumbnail-grid");
			_stLog.Add("THUMBNAIL_GRID_OK ctrlWheel=True cacheRetained=True size80to400=True multiColumn=True autoWrap=True aspect=True scrollLazy=True selectionStable=True panelOverHalf=True");
		}
		finally
		{
			_thumbSize = size;
			_viewerPreferences.ThumbnailSize = size;
			_viewerPreferences.Save();
			SetPanelWidth(panelWidth);
			if (_s != original)
			{
				await CloseCurrentFileAsync(force: true);
			}
			if (original.Doc != null)
			{
				await ActivateSessionAsync(original);
			}
			SelectPanelTab(3);
		}
	}

	private void VerifyRegionNumberOrientation()
	{
		int num = 0;
		try
		{
			int[] array = new int[3] { 0, 2, 3 };
			foreach (int num2 in array)
			{
				GoToPage(num2);
				(double Width, double Height) mediaBox = _doc.GetMediaBox(num2);
				double item = mediaBox.Width;
				double item2 = mediaBox.Height;
				RegionBookmarkPage regionBookmarkPage = new RegionBookmarkPage(item, item2, _doc.GetPageRotation(num2));
				_bookmarkReferenceFrame = regionBookmarkPage;
				List<PdfRect> list = [RegionBookmarkLayout.FromDisplay(new PdfRect(40.0, 60.0, 90.0, 35.0), regionBookmarkPage)];
				_bookmarkRegions = list;
				int[] array2 = new int[4] { 0, 90, 180, 270 };
				foreach (int rotation in array2)
				{
					double[] array3 = new double[2] { 0.75, 2.0 };
					foreach (double target in array3)
					{
						SetRotation(rotation);
						SetZoom(target);
						UpdateSelectionGeometry();
						RootGrid.UpdateLayout();
						GeneralTransform generalTransform = BookmarkRegionLayer.Children.OfType<Canvas>().Single().Children.OfType<Border>().Single().TransformToVisual(RootGrid);
						Windows.Foundation.Point point = generalTransform.TransformPoint(default);
						Windows.Foundation.Point point2 = generalTransform.TransformPoint(new Windows.Foundation.Point(1f, 0f));
						RegionCheck(Math.Abs(point2.X - point.X - 1.0) < 0.01 && Math.Abs(point2.Y - point.Y) < 0.01, "number remains upright and at constant screen size");
						num++;
					}
				}
			}
			_stLog.Add($"REGION_NUMBER_ORIENTATION_OK cases={num} documentRotations=3 viewRotations=4 zooms=2 upright=True constantSize=True");
		}
		finally
		{
			_bookmarkRegions.Clear();
			_bookmarkReferenceFrame = null;
			DrawBookmarkRegions();
			SetRotation(0);
			GoToPage(0);
		}
	}

	private async Task VerifyReaderSaveAndOpenAsync()
	{
		TabSession original = _s;
		string source = original.Doc.FilePath;
		byte[] originalHash = SHA256.HashData(File.ReadAllBytes(source));
		string path = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa", "reader-performance-copy.pdf");
		File.Copy(source, path, overwrite: true);
		Stopwatch timer = Stopwatch.StartNew();
		ImageSource previousImage = PageImage.Source;
		try
		{
			SelectPanelTab(3);
			RegionCheck(await OpenPdfAsync(path), "performance copy open");
			double openMs = timer.Elapsed.TotalMilliseconds;
			await RegionWaitAsync(() => PageImage.Source != null && (object)PageImage.Source != previousImage, "new document first paint");
			double paintMs = timer.Elapsed.TotalMilliseconds;
			await LoadBookmarksForDocAsync();
			RegionCheck(_thumbs.All((ThumbItem t) => t.Image == null), "hidden thumbnails do not parse all page contents");
			AnnotSpec annotation = new AnnotSpec
			{
				Type = "rect",
				Pts = new List<PdfPoint>(2)
				{
					new PdfPoint(60.0, 80.0),
					new PdfPoint(240.0, 200.0)
				},
				Color = 4294901760u,
				Thickness = 1.5
			};
			CommitSpec(annotation);
			ApplyBookmarkEdit(() =>
			{
				_bookmarks.Add(new BmItem
				{
					Title = "Reader performance save",
					Page = 1
				});
				return true;
			}, "测试追加书签");
			int beats = 0;
			Microsoft.UI.Dispatching.DispatcherQueueTimer beat = DispatcherQueue.CreateTimer();
			beat.Interval = TimeSpan.FromMilliseconds(15L);
			beat.Tick += (Microsoft.UI.Dispatching.DispatcherQueueTimer _, object _) =>
			{
				beats++;
			};
			beat.Start();
			PdfDocument oldDoc = _doc;
			timer.Restart();
			RegionCheck(await SaveCurrentPdfAsync(), "ordinary save with annotation and bookmarks");
			double saveMs = timer.Elapsed.TotalMilliseconds;
			beat.Stop();
			RegionCheck(oldDoc.IsDisposed && oldDoc != _doc && SaveWindowIsEnabled(WindowNative.GetWindowHandle(this)), "save swaps document and restores input");
			RegionCheck(beats > 0, "background save keeps dispatcher responsive");
			using (await PdfiumGate.EnterAsync())
			{
				using PdfDocument pdfDocument = new PdfDocument(File.ReadAllBytes(path));
				RegionCheck(AnnotPdfReader.Read(pdfDocument)[0].Any((AnnotSpec a) => a.Id == annotation.Id), "annotation survives save and metadata read");
				RegionCheck(pdfDocument.GetBookmarksTree().Any((PdfDocument.PdfBookmark b) => b.Title == "Reader performance save" && b.Page == 1), "bookmark survives ordinary save");
			}
			ApplyBookmarkEdit(() =>
			{
				List<BmItem> bookmarks = _bookmarks;
				bookmarks[bookmarks.Count - 1].Title = "Reader bookmark button";
				return true;
			}, "测试改名", forceRefresh: true);
			timer.Restart();
			RegionCheck(await SaveBookmarksToPdfAsync(preserveBookmarkUndo: true), "bookmark button save");
			double bookmarkMs = timer.Elapsed.TotalMilliseconds;
			byte[] disk = File.ReadAllBytes(path);
			PdfDocument active = _doc;
			ApplyBookmarkEdit(() =>
			{
				List<BmItem> bookmarks = _bookmarks;
				bookmarks[bookmarks.Count - 1].Title = "retry after locked file";
				return true;
			}, "测试占用回滚", forceRefresh: true);
			using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
			{
				RegionCheck(!(await SaveBookmarksToPdfAsync(preserveBookmarkUndo: true)), "file lock rejects transaction");
			}
			RegionCheck(active == _doc && !active.IsDisposed && disk.SequenceEqual(File.ReadAllBytes(path)) && _s.HasUnsavedAnnotations, "failed save retains document, disk and edits");
			RegionCheck(await SaveBookmarksToPdfAsync(preserveBookmarkUndo: true), "failed save retries");
			using (await PdfiumGate.EnterAsync())
			{
				using PdfDocument pdfDocument2 = new PdfDocument(File.ReadAllBytes(path));
				RegionCheck(pdfDocument2.GetBookmarksTree().Any((PdfDocument.PdfBookmark b) => b.Title == "retry after locked file"), "retry writes desired bookmark");
				RegionCheck(Enumerable.Count(AnnotPdfReader.Read(pdfDocument2)[0], (AnnotSpec a) => a.Id == annotation.Id) == 1, "unchanged annotation is neither lost nor duplicated");
			}
			SelectPanelTab(0);
			await Task.Delay(900);
			RegionCheck(_thumbs.Any((ThumbItem t) => t.Image != null) && Enumerable.Count(_thumbs, (ThumbItem t) => t.Image != null) < _doc.PageCount, "only visible thumbnails and nearby rows render");
			RegionCheck(originalHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(source))), "original sample unchanged");
			var value = new
			{
				pages = _doc.PageCount,
				openMs = openMs,
				firstPaintMs = paintMs,
				ordinarySaveMs = saveMs,
				bookmarkSaveMs = bookmarkMs,
				dispatcherTicks = beats,
				renderedThumbnails = Enumerable.Count(_thumbs, (ThumbItem t) => t.Image != null),
				originalUnchanged = true
			};
			File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "_qa", "reader-performance.json"), JsonSerializer.Serialize(value, new JsonSerializerOptions
			{
				WriteIndented = true
			}));
			_stLog.Add($"READER_PERFORMANCE_OK openMs={openMs:F1} firstPaintMs={paintMs:F1} saveMs={saveMs:F1} bookmarkMs={bookmarkMs:F1} dispatcherTicks={beats} rollback=True retry=True unchangedAnnotation=True sourceUnchanged=True");
		}
		finally
		{
			if (_s != original)
			{
				await CloseCurrentFileAsync(force: true);
			}
			if (original.Doc != null)
			{
				await ActivateSessionAsync(original);
			}
			SelectPanelTab(3);
		}
	}

	private async void RunRegionAdaptiveProbe()
	{
		if (!_regionAdaptiveStarted && _doc != null && !(PageImage.Source == null) && !(Scroller.ViewportWidth <= 0.0))
		{
			_regionAdaptiveStarted = true;
			_stTimer?.Stop();
			string error = null;
			try
			{
				string fixture = await CreateAdaptiveRegionFixtureAsync();
				await VerifyAdaptiveRegionInteractionAsync(fixture);
				await VerifyRegionBookmarkWorkflowAsync();
				await VerifyAdaptiveFileDropAsync(fixture);
				await VerifyAdaptiveUserSampleAsync();
			}
			catch (Exception ex)
			{
				error = ex.ToString();
			}
			FinishSelfTest(error);
		}
	}

	private static void RegionCheck(bool ok, string reason)
	{
		if (!ok)
		{
			throw new InvalidOperationException("区域适配：" + reason);
		}
	}

	private async Task RegionWaitAsync(Func<bool> condition, string reason)
	{
		for (int i = 0; i < 600; i++)
		{
			if (condition())
			{
				break;
			}
			await Task.Delay(25);
		}
		RegionCheck(condition(), reason);
	}

	private static void InvokeRegionButton(Button button)
	{
		((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
	}

	private async Task<string> CreateAdaptiveRegionFixtureAsync()
	{
		string text = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa");
		Directory.CreateDirectory(text);
		string path = System.IO.Path.Combine(text, "region-adaptive.pdf");
		using (await PdfiumGate.EnterAsync())
		{
			nint native = PdfiumNative.FPDF_CreateNewDocument();
			try
			{
				nint font = PdfiumNative.FPDFText_LoadStandardFont(native, "Helvetica");
				try
				{
					RegionBookmarkPage[] array = new RegionBookmarkPage[6]
					{
						new RegionBookmarkPage(600.0, 800.0),
						new RegionBookmarkPage(800.0, 1000.0),
						new RegionBookmarkPage(1000.0, 800.0, 1),
						new RegionBookmarkPage(800.0, 600.0, 3),
						new RegionBookmarkPage(1200.0, 1600.0),
						new RegionBookmarkPage(600.0, 800.0)
					};
					for (int i = 0; i < array.Length; i++)
					{
						RegionBookmarkPage frame = array[i];
						nint page = PdfiumNative.FPDFPage_New(native, i, frame.Width, frame.Height);
						try
						{
							if (i < 5)
							{
								Text($"FIX-{i + 1}", frame.DisplayWidth - 145.0, frame.DisplayHeight - 85.0);
							}
							if (i == 4)
							{
								Text("SCALE-5", 910.0, 1430.0);
							}
							PdfiumNative.FPDFPage_SetRotation(page, frame.Turns);
							RegionCheck(PdfiumNative.FPDFPage_GenerateContent(page) != 0, "fixture content");
						}
						finally
						{
							PdfiumNative.FPDF_ClosePage(page);
						}
						void Text(string text2, double x, double y)
						{
							nint num = PdfiumNative.FPDFPageObj_CreateTextObj(native, font, 14f);
							RegionCheck(PdfiumNative.FPDFText_SetText(num, text2) != 0, "fixture text");
							(double, double, double, double, double, double) tuple = frame.Turns switch
							{
								1 => (0.0, 1.0, -1.0, 0.0, y, x), 
								2 => (-1.0, 0.0, 0.0, -1.0, frame.Width - x, y), 
								3 => (0.0, -1.0, 1.0, 0.0, frame.Width - y, frame.Height - x), 
								_ => (1.0, 0.0, 0.0, 1.0, x, frame.Height - y), 
							};
							PdfiumNative.FPDFPageObj_Transform(num, tuple.Item1, tuple.Item2, tuple.Item3, tuple.Item4, tuple.Item5, tuple.Item6);
							PdfiumNative.FPDFPage_InsertObject(page, num);
						}
					}
					using FileStream fs = File.Create(path);
					RegionCheck(PdfiumSave.SaveTo(native, fs).ok, "fixture save");
					return path;
				}
				finally
				{
					PdfiumNative.FPDFFont_Close(font);
				}
			}
			finally
			{
				PdfiumNative.FPDF_CloseDocument(native);
			}
		}
	}

	private async Task VerifyAdaptiveRegionInteractionAsync(string path, bool typography = true)
	{
		TabSession original = _s;
		try
		{
			RegionCheck(await OpenPdfAsync(path), "open fixture");
			TabSession session = _s;
			PdfDocument doc = _doc;
			await LoadBookmarksForDocAsync();
			if (typography)
			{
				await VerifyUiTypographyAsync();
			}
			PdfRect region = new PdfRect(450.0, 700.0, 100.0, 35.0);
			int[] pages = Enumerable.Range(0, 6).ToArray();
			List<RegionPreview> list = await ExtractBookmarkPreviewAsync(session, doc, doc.ContentVersion, 0, new PdfRect[1] { region }, pages, "{区域1}", CancellationToken.None, null, new RegionBookmarkPlacement());
			for (int i = 0; i < 5; i++)
			{
				RegionCheck(list[i].Title == $"FIX-{i + 1}", $"corner text on page {i + 1}: {list[i].Title}");
			}
			RegionCheck(list[5].Title == "" && !list[5].Status.Contains("需重选"), "empty page remains eligible for fallback");
			RegionCheck((await ExtractBookmarkPreviewAsync(session, doc, doc.ContentVersion, 0, new PdfRect[1] { region }, new int[1] { 4 }, "{区域1}", CancellationToken.None, null, new RegionBookmarkPlacement(RegionBookmarkAnchor.BottomRight, ScaleWithPage: true))).Single().Title == "SCALE-5", "scaled size and margins");
			GoToPage(0);
			SetZoom(2.0);
			RootGrid.UpdateLayout();
			await Task.Delay(80);
			CenterContentPoint(ToDip(new PdfPoint(500.0, 720.0)));
			await Task.Delay(80);
			RegionViewport expected = CaptureRegionViewport();
			_autoFit = true;
			_autoFitVw = (_autoFitVh = -1.0);
			BtnBmRegion_Click(null, null);
			await RegionWaitAsync(() => _bookmarkDialog?.IsLoaded ?? false, "dialog open");
			ContentDialog dialog = _bookmarkDialog;
			StackPanel body = (StackPanel)((ScrollViewer)dialog.Content).Content;
			ComboBox alignment = RegionControls<ComboBox>(body).Single((ComboBox c) => object.Equals(c.Header, "区域对齐原点"));
			CheckBox scale = RegionControls<CheckBox>(body).Single((CheckBox c) => object.Equals(c.Tag, "scale"));
			RegionCheck(alignment.SelectedIndex == 3 && scale.IsChecked == false, "right-bottom default and scale checkbox");
			bool flag = FileDropBlocked;
			if (flag)
			{
				flag = await OpenDroppedPdfsAsync([path]) == 0;
			}
			RegionCheck(flag, "modal drop cannot switch document");
			await SaveTypographyImageAsync(dialog, "region-dialog");
			Button add = RegionControls<Button>(body.Children[0]).First();
			InvokeRegionButton(add);
			await RegionWaitAsync(() => _bookmarkPick != null, "first pick start");
			await Task.Delay(40);
			RegionCheck(Math.Abs(_zoom - expected.Zoom) < 0.0001 && Math.Abs(Scroller.HorizontalOffset - expected.H) < 1.0 && Math.Abs(Scroller.VerticalOffset - expected.V) < 1.0, "first pick must retain viewport despite pending automatic fit");
			Task<PdfRect?> pending = _bookmarkPick.Task;
			RegionViewport panBefore = CaptureRegionViewport();
			double x = ((Scroller.HorizontalOffset > 50.0) ? 250 : 150);
			double y = ((Scroller.VerticalOffset > 30.0) ? 230 : 170);
			BeginReadingPan(new Windows.Foundation.Point(200f, 200f));
			MoveReadingPan(new Windows.Foundation.Point(x, y));
			await RegionWaitAsync(() => Math.Abs(Scroller.HorizontalOffset - panBefore.H) > 10.0 || Math.Abs(Scroller.VerticalOffset - panBefore.V) > 10.0, "middle-pan scroll must move after view completion");
			_stLog.Add($"REGION_PAN_OK from={panBefore.H:F1},{panBefore.V:F1} to={Scroller.HorizontalOffset:F1},{Scroller.VerticalOffset:F1} range={Scroller.ScrollableWidth:F1},{Scroller.ScrollableHeight:F1}");
			RegionCheck(!pending.IsCompleted && !_bookmarkPickStart.HasValue, "panning must not finish pick");
			EndReadingPan(middlePressed: false, leftPressed: false);
			RegionCheck(_bookmarkPick != null && !pending.IsCompleted, "middle release keeps pick active");
			RegionCheck(BeginBookmarkPick(ToDip(new PdfPoint(450.0, 700.0))), "begin range");
			(double X, double Y)? anchor = _bookmarkPickStart;
			RegionViewport during = CaptureRegionViewport();
			BeginReadingPan(new Windows.Foundation.Point(200f, 200f));
			MoveReadingPan(new Windows.Foundation.Point((during.H > 20.0) ? 220 : 180, (during.V > 15.0) ? 215 : 185));
			await RegionWaitAsync(() => Math.Abs(Scroller.HorizontalOffset - during.H) > 5.0 || Math.Abs(Scroller.VerticalOffset - during.V) > 5.0, "pan during left selection must move");
			EndReadingPan(middlePressed: false, leftPressed: true);
			(double, double)? bookmarkPickStart = _bookmarkPickStart;
			(double, double)? tuple = anchor;
			flag = bookmarkPickStart.HasValue;
			int num;
			if (flag != tuple.HasValue)
			{
				num = 0;
			}
			else if (!flag)
			{
				num = 1;
			}
			else
			{
				(double, double) valueOrDefault = bookmarkPickStart.GetValueOrDefault();
				(double, double) valueOrDefault2 = tuple.GetValueOrDefault();
				num = ((valueOrDefault.Item1 == valueOrDefault2.Item1 && valueOrDefault.Item2 == valueOrDefault2.Item2) ? 1 : 0);
			}
			RegionCheck(num != 0 && !pending.IsCompleted, "middle-pan during left selection retains its anchor");
			RegionCheck(MoveBookmarkPick(ToDip(new PdfPoint(550.0, 735.0)), finish: true), "finish range");
			RegionViewport captured = CaptureRegionViewport();
			await RegionWaitAsync(() => dialog.IsLoaded && _bookmarkPick == null, "dialog returns after first range");
			Canvas canvas = BookmarkRegionLayer.Children.OfType<Canvas>().Single();
			Microsoft.UI.Xaml.Shapes.Rectangle rectangle = canvas.Children.OfType<Microsoft.UI.Xaml.Shapes.Rectangle>().Single();
			RegionCheck(canvas.Children.OfType<Line>().Count() == 2 && rectangle.StrokeDashArray.SequenceEqual(new double[2] { 4.0, 3.0 }), "dashed border plus crossed diagonals");
			RegionCheck(canvas.Children.OfType<Line>().All((Line l) => l.StrokeDashArray.SequenceEqual(new double[2] { 4.0, 3.0 })), "both diagonals are dashed");
			RegionCheck(canvas.Children.OfType<Border>().Single().Child is TextBlock textBlock && textBlock.Text == "1", "first region number");
			Windows.UI.Color color = ((SolidColorBrush)rectangle.Stroke).Color;
			RegionCheck(color.R == 0 && color.G == 120 && color.B == 215 && Math.Abs(rectangle.StrokeThickness * _zoom - 1.0) < 0.01, "blue 1 DIP overlay");
			InvokeRegionButton(add);
			await RegionWaitAsync(() => _bookmarkPick != null, "second pick start");
			await Task.Delay(40);
			RegionCheck(Math.Abs(_zoom - captured.Zoom) < 0.0001 && Math.Abs(Scroller.HorizontalOffset - captured.H) < 1.0 && Math.Abs(Scroller.VerticalOffset - captured.V) < 1.0, $"second pick retains pan and zoom expected {captured.Zoom:F3}/{captured.H:F1}/{captured.V:F1}, actual {_zoom:F3}/{Scroller.HorizontalOffset:F1}/{Scroller.VerticalOffset:F1}");
			List<PdfRect> savedRegions = _bookmarkRegions.ToList();
			_bookmarkRegions.Add(new PdfRect(455.0, 745.0, 90.0, 30.0));
			DrawBookmarkRegions();
			RegionCheck((from c in BookmarkRegionLayer.Children.OfType<Canvas>()
				select (TextBlock)c.Children.OfType<Border>().Single().Child into t
				select t.Text).ToArray().SequenceEqual(new ReadOnlySpan<string>(new string[2] { "1", "2" })), "region sequence numbers");
			await SaveTypographyImageAsync(RootGrid, "reader-region-numbers");
			_bookmarkRegions.RemoveAt(0);
			DrawBookmarkRegions();
			RegionCheck(((TextBlock)BookmarkRegionLayer.Children.OfType<Canvas>().Single().Children.OfType<Border>().Single().Child).Text == "1", "region number updates after removal");
			_bookmarkRegions = savedRegions;
			DrawBookmarkRegions();
			CancelBookmarkPick();
			await RegionWaitAsync(() => dialog.IsLoaded, "cancel range returns dialog");
			scale.IsChecked = true;
			RegionCheck(_bookmarkPlacement.ScaleWithPage, "checkbox wired into mapping");
			alignment.SelectedIndex = 0;
			RegionCheck(_bookmarkPlacement.Anchor == RegionBookmarkAnchor.TopLeft, "origin choice wired");
			dialog.Hide();
			await RegionWaitAsync(() => !_regionDialogOpen, "dialog cleanup");
			_stLog.Add("REGION_ADAPTIVE_INTERACTION_OK cornerMappedPages=5 rotatedText=True scaledText=True repeatViewport=True middlePan=True resumeLeftDrag=True blueDashCross=True dashedDiagonals=True sequenceNumbers=True screenStroke1=True settings=True modalDropBlocked=True");
		}
		finally
		{
			ContentDialog bookmarkDialog = _bookmarkDialog;
			if ((object)bookmarkDialog != null && bookmarkDialog.IsLoaded)
			{
				_bookmarkDialog.Hide();
			}
			CancelBookmarkPick();
			if (original != _s)
			{
				await CloseCurrentFileAsync(force: true);
			}
			if (original.Doc != null)
			{
				await ActivateSessionAsync(original);
			}
		}
	}

	[DllImport("kernel32.dll")]
	private static extern nint GlobalAlloc(uint flags, nuint bytes);

	[DllImport("kernel32.dll")]
	private static extern nint GlobalLock(nint memory);

	[DllImport("kernel32.dll")]
	private static extern bool GlobalUnlock(nint memory);

	[DllImport("user32.dll")]
	private static extern nint SendMessageW(nint window, uint message, nint wParam, nint lParam);

	private async Task VerifyAdaptiveFileDropAsync(string path)
	{
		TabSession original = _s;
		string copy = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path), "区域拖入测试.PDF");
		File.Copy(path, copy, overwrite: true);
		string[] paths = new string[4] { path, copy, path, "ignore.txt" };
		int before = _book.Count;
		try
		{
			RegionCheck(_shellFileDrop?.IsAttached ?? false, "Windows shell drop hook attached");
			RegionCheck(RootGrid.AllowDrop && Scroller.AllowDrop && ContentHost.AllowDrop && SidePanel.AllowDrop && StartPage.AllowDrop, "all client surfaces accept files");
			DataPackage package = new DataPackage();
			DataPackage dataPackage = package;
			StorageFile storageFile = await StorageFile.GetFileFromPathAsync(path);
			StorageFile storageFile2 = await StorageFile.GetFileFromPathAsync(copy);
			dataPackage.SetStorageItems(new StorageFile[2] { storageFile, storageFile2 });
			string[] storage = await DroppedFilePathsAsync(package.GetView());
			RegionCheck(storage.Length == 2, "XAML storage item format");
			byte[] bytes = Encoding.Unicode.GetBytes(string.Join('\0', paths) + "\0\0");
			nint num = GlobalAlloc(66u, (nuint)(20 + bytes.Length));
			RegionCheck(num != IntPtr.Zero, "allocate shell packet");
			nint num2 = GlobalLock(num);
			RegionCheck(num2 != IntPtr.Zero, "lock shell packet");
			Marshal.WriteInt32(num2, 0, 20);
			Marshal.WriteInt32(num2, 16, 1);
			Marshal.Copy(bytes, 0, num2 + 20, bytes.Length);
			GlobalUnlock(num);
			SendMessageW(WindowNative.GetWindowHandle(this), 563u, num, IntPtr.Zero);
			await RegionWaitAsync(() => _book.Count == before + 2 && _pendingOpenRequests == 0, "shell drop opens multiple documents");
			RegionCheck(await OpenDroppedPdfsAsync(storage) == 2 && _book.Count == before + 2, "XAML route deduplicates already-open tabs");
			_stLog.Add("FILE_DROP_OK xamlStorage=True windowShellMessage=True unicode=True multiFile=True uppercasePdf=True duplicateTabsPrevented=True nonPdfIgnored=True clientSurfaces=True");
		}
		finally
		{
			string[] storage = new string[2] { path, copy };
			foreach (string path2 in storage)
			{
				TabSession tabSession = _book.FindByPath(path2);
				if (tabSession != null)
				{
					await ActivateSessionAsync(tabSession);
					await CloseCurrentFileAsync(force: true);
				}
			}
			if (original.Doc != null)
			{
				await ActivateSessionAsync(original);
			}
		}
	}

	private async Task VerifyAdaptiveUserSampleAsync()
	{
		TabSession original = _s;
		PdfDocument input = original.Doc;
		int pageCount = input.PageCount;
		(double Width, double Height) mediaBox = input.GetMediaBox(0);
		double item = mediaBox.Width;
		double item2 = mediaBox.Height;
		RegionBookmarkPage page = new RegionBookmarkPage(item, item2, input.GetPageRotation(0));
		PdfRect pdfRect = RegionBookmarkLayout.FromDisplay(new PdfRect(page.DisplayWidth - 450.0, page.DisplayHeight - 200.0, 430.0, 180.0), page);
		List<RegionPreview> rows = await ExtractBookmarkPreviewAsync(original, input, input.ContentVersion, 0, new PdfRect[1] { pdfRect }, Enumerable.Range(0, pageCount).ToArray(), "{区域1}", CancellationToken.None);
		RegionCheck(rows.Count == pageCount && rows.All((RegionPreview r) => !r.Status.Contains("需重选")), "all sample pages mapped despite document rotations");
		int readable = Enumerable.Count(rows, (RegionPreview r) => r.Title.Length > 0);
		RegionCheck(readable > 0, "sample has title-block text");
		UpdateStatus();
		RegionCheck(StPaperType.Text == "A1", "sample paper size is A1");
		input.GetPageRotation(0);
		SetRotation(90);
		UpdateStatus();
		RegionCheck(StPaperType.Text == "A1", "paper name invariant under view rotation");
		SetRotation(0);
		string text = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa", "region-sample-bookmarks.pdf");
		File.Copy(input.FilePath, text, overwrite: true);
		try
		{
			RegionCheck(await OpenPdfAsync(text), "open sample copy");
			await LoadBookmarksForDocAsync();
			List<OutlineItem> before = _bookmarks.Select((BmItem x) => x.ToOutlineItem()).ToList();
			List<OutlineItem> list = RegionBookmarkText.CloneTree(before);
			list.AddRange(rows.Select((RegionPreview r) => new OutlineItem
			{
				Title = ((r.Title.Length > 0) ? r.Title : $"第 {r.Page + 1} 页"),
				Page = r.Page
			}));
			CommitRegionBookmarks(_s, before, list);
			RegionCheck(await SaveCurrentPdfAsync(), "save real multipage sample copy");
			using (await PdfiumGate.EnterAsync())
			{
				List<PdfDocument.PdfBookmark> bookmarksTree = _doc.GetBookmarksTree();
				RegionCheck(bookmarksTree.Count == before.Count + pageCount, "read back generated sample bookmark count");
				for (int num = 0; num < pageCount; num++)
				{
					RegionCheck(bookmarksTree[before.Count + num].Page == num, "saved sample page targets");
				}
			}
			_stLog.Add($"REGION_USER_SAMPLE_OK pages={pageCount} mapped={rows.Count} readable={readable} emptyFallback={pageCount - readable} saveReopen=True paperSize=A1 sourceCopyOnly=True");
		}
		finally
		{
			if (_s != original)
			{
				await CloseCurrentFileAsync(force: true);
			}
			if (original.Doc != null)
			{
				await ActivateSessionAsync(original);
			}
		}
	}

	private async void RunRegionBookmarkProbe()
	{
		if (!_regionProbeStarted)
		{
			_regionProbeStarted = true;
			_stTimer?.Stop();
			string error = null;
			try
			{
				await VerifyPolygonFillAsync();
				await VerifyRegionBookmarkWorkflowAsync();
				await VerifyClipboardColorWorkflowAsync();
				await VerifyContentSnapInputAsync(actualSample: true);
			}
			catch (Exception ex)
			{
				error = "功能回归：" + ex;
			}
			FinishSelfTest(error);
		}
	}

	private async Task VerifyRegionBookmarkWorkflowAsync()
	{
		TabSession original = _s;
		string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"lypdf-region-test-{Guid.NewGuid():N}.pdf");
		TabSession session = null;
		try
		{
			Check(BtnBmRegion != null && BookmarkRegionLayer != null && BuildBookmarkContextMenu(_s).Items.OfType<MenuFlyoutItem>().Any((MenuFlyoutItem menuFlyoutItem) => menuFlyoutItem.Text == UiText.L("添加书签…")), "书签入口未接入 XAML");
			using (await PdfiumGate.EnterAsync())
			{
				nint num = PdfiumNative.FPDF_CreateNewDocument();
				if (num == IntPtr.Zero)
				{
					throw new IOException("fixture document");
				}
				try
				{
					nint font = PdfiumNative.FPDFText_LoadStandardFont(num, "Helvetica");
					try
					{
						for (int num2 = 0; num2 < 3; num2++)
						{
							nint page = PdfiumNative.FPDFPage_New(num, num2, (num2 == 2) ? 400 : 600, 800.0);
							try
							{
								(string, double, double)[] array = new (string, double, double)[3]
								{
									($"A-10{num2 + 1}", 50.0, 700.0),
									((num2 == 0) ? "Ground Floor" : "Upper Floor", 200.0, 700.0),
									("OUTSIDE", 50.0, 300.0)
								};
								for (int num3 = 0; num3 < array.Length; num3++)
								{
									(string, double, double) tuple = array[num3];
									string item = tuple.Item1;
									double item2 = tuple.Item2;
									double item3 = tuple.Item3;
									nint num4 = PdfiumNative.FPDFPageObj_CreateTextObj(num, font, 14f);
									Check(num4 != IntPtr.Zero && PdfiumNative.FPDFText_SetText(num4, item) != 0, "fixture text");
									PdfiumNative.FPDFPageObj_Transform(num4, 1.0, 0.0, 0.0, 1.0, item2, item3);
									PdfiumNative.FPDFPage_InsertObject(page, num4);
								}
								Check(PdfiumNative.FPDFPage_GenerateContent(page) != 0, "fixture generate");
							}
							finally
							{
								PdfiumNative.FPDF_ClosePage(page);
							}
						}
						using MemoryStream memoryStream = new MemoryStream();
						Check(PdfiumSave.SaveTo(num, memoryStream).ok, "fixture save");
						File.WriteAllBytes(path, memoryStream.ToArray());
					}
					finally
					{
						PdfiumNative.FPDFFont_Close(font);
					}
				}
				finally
				{
					PdfiumNative.FPDF_CloseDocument(num);
				}
				Check(PdfOutlineWriter.WriteOutlines(path, new List<OutlineItem>
				{
					new OutlineItem
					{
						Title = "原目录",
						Page = 0,
						Children = new List<OutlineItem>
						{
							new OutlineItem
							{
								Title = "原子项",
								Page = 1
							}
						}
					}
				}, 3), "fixture outline");
			}
			Check(await OpenPdfAsync(path), "fixture open");
			session = _s;
			PdfDocument doc = _doc;
			await LoadBookmarksForDocAsync();
			BtnBmRegion_Click(null, null);
			for (int tick = 0; tick < 120; tick++)
			{
				if (!(_bookmarkDialog == null) && _bookmarkDialog.IsLoaded)
				{
					break;
				}
				await Task.Delay(25);
			}
			ContentDialog bookmarkDialog = _bookmarkDialog;
			Check((object)bookmarkDialog != null && bookmarkDialog.IsLoaded && _bookmarkDialog.ActualHeight > 0.0, "区域配置对话框未布局");
			Check(_bookmarkDialog.PrimaryButtonText == "生成书签" && !_bookmarkDialog.IsPrimaryButtonEnabled, "无框选区域却允许生成");
			StackPanel stackPanel = (StackPanel)((ScrollViewer)_bookmarkDialog.Content).Content;
			Check(RegionControls<Button>(stackPanel.Children[0]).Any((Button b) => object.Equals(b.Content, "＋ 添加区域")), "添加区域必须位于对话框顶部");
			ComboBox[] source = RegionControls<ComboBox>(stackPanel).ToArray();
			Check(source.Single((ComboBox c) => object.Equals(c.Header, "应用页面")).SelectedIndex == 1 && source.Single((ComboBox c) => object.Equals(c.Header, "追加位置")).SelectedIndex == 0, "默认必须全部页面、根目录");
			_bookmarkDialog.Hide();
			for (int tick = 0; tick < 120; tick++)
			{
				if (!_regionDialogOpen)
				{
					break;
				}
				await Task.Delay(25);
			}
			Check(!_regionDialogOpen && session.PendingBookmarks == null, "取消对话框改变书签或没有收尾");
			PdfRect[] regions = new PdfRect[2]
			{
				new PdfRect(45.0, 80.0, 100.0, 35.0),
				new PdfRect(195.0, 80.0, 160.0, 35.0)
			};
			GoToFitPage(0);
			Check((object)BookmarkRegionLayer.RenderTransform == SelectionLayer.RenderTransform, "框选层未绑定页面变换");
			int[] array2 = new int[4] { 0, 90, 180, 270 };
			foreach (int rotation in array2)
			{
				double[] array3 = new double[2] { 0.75, 2.0 };
				foreach (double zoom in array3)
				{
					SetRotation(rotation);
					SetZoom(zoom);
					RootGrid.UpdateLayout();
					_bookmarkRegions.Clear();
					_bookmarkPickSession = session;
					_bookmarkPickDocument = doc;
					_bookmarkPickPage = 0;
					_bookmarkPickVersion = doc.ContentVersion;
					_bookmarkPick = new TaskCompletionSource<PdfRect?>(TaskCreationOptions.RunContinuationsAsynchronously);
					Task<PdfRect?> task = _bookmarkPick.Task;
					Windows.Foundation.Point point = SelectionLayer.TransformToVisual(ContentHost).TransformPoint(new Windows.Foundation.Point(193.33333333333331, 153.33333333333331));
					Windows.Foundation.Point point2 = SelectionLayer.TransformToVisual(ContentHost).TransformPoint(new Windows.Foundation.Point(60.0, 106.66666666666666));
					UpdatePickCursor(point);
					Check(PickCursorLayer.Children.Count == 1 && _pickCross.Data != null, "自定义十字必须可渲染");
					Windows.Foundation.Point point3 = ContentHost.TransformToVisual(RootGrid).TransformPoint(point);
					Check(Math.Abs(Canvas.GetLeft(_pickCross) + 12.0 - point3.X) < 0.01, "十字中心必须跟随指针");
					Check(BeginBookmarkPick(point) && MoveBookmarkPick(point2, finish: true), "pick route");
					PdfRect? pdfRect = await task;
					Check(pdfRect.HasValue && Math.Abs(pdfRect.Value.X - 45.0) < 0.1 && Math.Abs(pdfRect.Value.Width - 100.0) < 0.1 && Math.Abs(pdfRect.Value.Y - 80.0) < 0.1 && Math.Abs(pdfRect.Value.Height - 35.0) < 0.1, $"pick coordinates: rotation={rotation} zoom={zoom}");
					Check(BookmarkRegionLayer.Children.Count == 1, "pick overlay");
					CancelBookmarkPick();
				}
			}
			SetRotation(0);
			GoToFitPage(0);
			List<RegionPreview> list = await ExtractBookmarkPreviewAsync(session, doc, doc.ContentVersion, 0, regions, new int[3] { 0, 1, 2 }, "{区域1} - {区域2}", CancellationToken.None);
			Check(list[0].Title == "A-101 - Ground Floor" && list[1].Title == "A-102 - Upper Floor", "区域排序、拼接或隔离失败：" + string.Join(" / ", list.Select((RegionPreview r) => r.Title)));
			Check(list[2].Title == "" && list[2].Status.Contains("需重选"), "不同尺寸页未拒绝");
			List<OutlineItem> list2 = _bookmarks.Select((BmItem b) => b.ToOutlineItem()).ToList();
			List<OutlineItem> list3 = RegionBookmarkText.CloneTree(list2);
			list3[0].Children.AddRange(from r in list.Take(2)
				select new OutlineItem
				{
					Title = r.Title,
					Page = r.Page
				});
			byte[] unchanged = File.ReadAllBytes(path);
			CommitRegionBookmarks(session, list2, list3);
			Check(session.HasUnsavedAnnotations && unchanged.SequenceEqual(File.ReadAllBytes(path)), "生成提前写盘或没有脏状态");
			UndoAnnot();
			Check(_bookmarks[0].Children.Count == 1 && !session.HasUnsavedAnnotations, "整批撤销失败");
			RedoAnnot();
			Check(_bookmarks[0].Children.Count == 3, "整批重做失败");
			using (MemoryStream bytes = new MemoryStream())
			{
				Check((await WriteAnnotsToStreamAsync(bytes)).Item2, "另存书签导出失败");
				using (await PdfiumGate.EnterAsync())
				{
					using PdfDocument pdfDocument = new PdfDocument(bytes.ToArray());
					Check(pdfDocument.GetBookmarksTree()[0].Children.Count == 3, "另存没有待保存书签");
				}
			}
			using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
			{
				Check(!(await SaveBookmarksToPdfAsync(preserveBookmarkUndo: true)), "文件占用却提交成功");
			}
			Check(unchanged.SequenceEqual(File.ReadAllBytes(path)) && session.HasUnsavedAnnotations && session.PendingBookmarks != null, "失败破坏原文件或待保存树");
			Check(await SaveBookmarksToPdfAsync(preserveBookmarkUndo: true), "保存重试失败");
			await LoadBookmarksForDocAsync();
			Check(_bookmarks[0].Children.Count == 3 && _bookmarks[0].Children[2].Page == 1, "保存读回目标或层级失败");
			Check(session.Undo.ContainsCommand<BookmarkTreeCommand>(), "保存后区域撤销被清空");
			UndoAnnot();
			Check(session.HasUnsavedAnnotations && _bookmarks[0].Children.Count == 1, "保存后撤销失败");
			RedoAnnot();
			Check(!session.HasUnsavedAnnotations && _bookmarks[0].Children.Count == 3, "保存后重做脏状态失败");
			doc = _doc;
			byte[] directBefore = File.ReadAllBytes(path);
			BtnBmRegion_Click(null, null);
			for (int tick = 0; tick < 120; tick++)
			{
				if (!(_bookmarkDialog == null) && _bookmarkDialog.IsLoaded)
				{
					break;
				}
				await Task.Delay(25);
			}
			Check(_bookmarkDialog?.IsLoaded ?? false, "直接生成对话框未打开");
			StackPanel directBody = (StackPanel)((ScrollViewer)_bookmarkDialog.Content).Content;
			_bookmarkRegions.Add(regions[0]);
			RegionControls<TextBox>(directBody).First((TextBox t) => object.Equals(t.Header, "名称模板")).Text = "{区域1}";
			for (int tick = 0; tick < 120; tick++)
			{
				if (_bookmarkDialog.IsPrimaryButtonEnabled)
				{
					break;
				}
				await Task.Delay(25);
			}
			Check(_bookmarkDialog.IsPrimaryButtonEnabled, $"有区域后应允许直接生成 regions={_bookmarkRegions.Count} template={RegionControls<TextBox>(directBody).First((TextBox t) => object.Equals(t.Header, "名称模板")).Text}");
			((IInvokeProvider)new ButtonAutomationPeer(Walk(_bookmarkDialog).OfType<Button>().First((Button b) => object.Equals(b.Content, "生成书签"))).GetPattern(PatternInterface.Invoke)).Invoke();
			for (int tick = 0; tick < 200; tick++)
			{
				if (!_regionDialogOpen)
				{
					break;
				}
				await Task.Delay(25);
			}
			Check(!_regionDialogOpen && _bookmarks.Count == 3 && _bookmarks[1].Title == "A-101" && _bookmarks[2].Title == "A-102", "首次点击生成应识别全部同规格页并追加根目录");
			Check(directBefore.SequenceEqual(File.ReadAllBytes(path)), "直接生成不能提前改写文件");
			UndoAnnot();
			Check(_bookmarks.Count == 1, "直接生成整批撤销");
			using CancellationTokenSource cancelled = new CancellationTokenSource();
			cancelled.Cancel();
			try
			{
				await ExtractBookmarkPreviewAsync(session, doc, doc.ContentVersion, 0, regions, new int[1], "{区域1}", cancelled.Token);
				throw new Exception("取消未生效");
			}
			catch (OperationCanceledException)
			{
			}
			try
			{
				await ExtractBookmarkPreviewAsync(session, doc, doc.ContentVersion - 1, 0, regions, new int[1], "{区域1}", CancellationToken.None);
				throw new Exception("过期版本未拒绝");
			}
			catch (OperationCanceledException)
			{
			}
			await ActivateSessionAsync(original);
			try
			{
				await ExtractBookmarkPreviewAsync(session, doc, doc.ContentVersion, 0, regions, new int[1], "{区域1}", CancellationToken.None);
				throw new Exception("切档后未拒绝");
			}
			catch (OperationCanceledException)
			{
			}
			_stLog.Add("REGION_BOOKMARK_OK dialogLayout=True rotationAndZoom=True nativeText=True multiRegion=True mixedSizeSkip=True previewNoWrite=True tree=True undoRedo=True export=True rollback=True saveReadback=True staleAndCancel=True directGenerate=True allPagesDefault=True rootDefault=True");
		}
		finally
		{
			if (session != null)
			{
				using (await PdfiumGate.EnterAsync())
				{
					session.Doc?.Dispose();
					session.Doc = null;
					_book.Close(session);
				}
			}
			if (_s != original && original.Doc != null)
			{
				await ActivateSessionAsync(original);
			}
			if (File.Exists(path))
			{
				File.Delete(path);
			}
		}
		static void Check(bool ok, string reason)
		{
			if (!ok)
			{
				throw new InvalidOperationException(reason);
			}
		}
		static IEnumerable<DependencyObject> Walk(DependencyObject parent)
		{
			yield return parent;
			for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
			{
				foreach (DependencyObject item4 in Walk(VisualTreeHelper.GetChild(parent, i)))
				{
					yield return item4;
				}
			}
		}
	}

	private async Task VerifyRotatedAnnotationWorkflowAsync()
	{
		GoToPage(0);
		SetAnnotTool(null);
		PdfDocument doc = _doc;
		int originalRotation = doc.GetPageRotation(0);
		int view = NormRot();
		double zoom = _zoom;
		try
		{
			int[] array = new int[4] { 0, 1, 2, 3 };
			foreach (int rotation in array)
			{
				int[] array2 = new int[4] { 0, 90, 180, 270 };
				foreach (int viewport in array2)
				{
					double[] array3 = new double[2] { 0.75, 2.0 };
					foreach (double scale in array3)
					{
						using (await PdfiumGate.EnterAsync())
						{
							doc.SetPageRotation(0, rotation);
						}
						SetRotation(viewport);
						SetZoom(scale);
						UpdateSelectionGeometry();
						UpdateAnnotGeometry();
						RootGrid.UpdateLayout();
						PdfPoint p = new PdfPoint(250.0, 350.0);
						double num = 1.3333333333333333;
						Windows.Foundation.Point click = SelectionLayer.TransformToVisual(ContentHost).TransformPoint(new Windows.Foundation.Point(p.X * num, p.Y * num));
						(double X, double Y) picked = ToPagePt(click);
						Check(Math.Abs(picked.X - p.X) < 0.01 && Math.Abs(picked.Y - p.Y) < 0.01, "点击映射");
						SetAnnotTool("stamp");
						AnnotPointerPressed(picked);
						List<AnnotSpec> annotsHere = AnnotsHere;
						AnnotSpec stamp = annotsHere[annotsHere.Count - 1];
						Windows.Foundation.Point point = SelectionLayer.TransformToVisual(ContentHost).TransformPoint(new Windows.Foundation.Point(stamp.StampBox.X * num, stamp.StampBox.Y * num));
						Windows.Foundation.Point point2 = SelectionLayer.TransformToVisual(ContentHost).TransformPoint(new Windows.Foundation.Point((stamp.StampBox.X + stamp.StampBox.Width) * num, (stamp.StampBox.Y + stamp.StampBox.Height) * num));
						Check(Math.Abs(Math.Abs(point2.X - point.X) - 120.0 * num * scale) < 0.1 && Math.Abs(Math.Abs(point2.Y - point.Y) - 42.0 * num * scale) < 0.1, $"图章朝向/尺寸 {rotation}/{viewport}/{scale}");
						Check(Math.Abs((point.X + point2.X) / 2.0 - click.X) < 0.1 && Math.Abs((point.Y + point2.Y) / 2.0 - click.Y) < 0.1, "图章必须以点击处为中心");
						AnnotSpec annotSpec = BuildStampSpec(p, new PdfPoint(p.X + 120.0, p.Y + 42.0), _stampLabel);
						PdfPoint pdfPoint = stamp.StampOutline[0][0];
						PdfPoint pdfPoint2 = stamp.StampOutline[0][1];
						Windows.Foundation.Point point3 = SelectionLayer.TransformToVisual(ContentHost).TransformPoint(new Windows.Foundation.Point(pdfPoint.X * num, pdfPoint.Y * num));
						Check(Math.Abs(SelectionLayer.TransformToVisual(ContentHost).TransformPoint(new Windows.Foundation.Point(pdfPoint2.X * num, pdfPoint2.Y * num)).X - point3.X - (annotSpec.StampOutline[0][1].X - annotSpec.StampOutline[0][0].X) * num * scale) < 0.1, "图章文字旋转");
						AnnotsHere.Remove(stamp);
						SetAnnotTool("text");
						AnnotPointerPressed(picked);
						RootGrid.UpdateLayout();
						await Task.Delay(25);
						Check(ReferenceEquals(FocusManager.GetFocusedElement(RootGrid.XamlRoot), _inlineTextEditor), "原位输入自动获取键盘焦点");
						Check(_inlineTextEditor?.RenderTransform is RotateTransform rotateTransform && Math.Abs(rotateTransform.Angle + (double)(rotation * 90) + (double)viewport) < 0.01, "输入框旋转补偿");
						SetInlineText("旋转输入\nText");
						FinishDrawingAndSelect();
						List<AnnotSpec> annotsHere2 = AnnotsHere;
						AnnotSpec text = annotsHere2[annotsHere2.Count - 1];
						FrameworkElement textBlock = AnnotLayer.Children.OfType<FrameworkElement>().First(t => t.Name == "TextAnnotationGlyphs" && t.Tag as string == "hl-band:" + text.Id);
						Windows.Foundation.Point point4 = textBlock.TransformToVisual(ContentHost).TransformPoint(new Windows.Foundation.Point(0f, 0f));
						Windows.Foundation.Point point5 = textBlock.TransformToVisual(ContentHost).TransformPoint(new Windows.Foundation.Point(100f, 0f));
						Check(Math.Abs(point4.X - click.X) < 0.1 && Math.Abs(point4.Y - click.Y) < 0.1 && Math.Abs(point5.Y - point4.Y) < 0.1 && point5.X > point4.X, "原位文字位置及朝向");
						if (viewport == 0 && scale == 0.75)
						{
							AnnotsHere.Add(stamp);
							try
							{
								using MemoryStream output = new MemoryStream();
								Check((await WriteAnnotsToStreamAsync(output)).Item2, "旋转样本导出");
								string text2 = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa");
								Directory.CreateDirectory(text2);
								File.WriteAllBytes(System.IO.Path.Combine(text2, $"rotated-annotations-{rotation * 90}.pdf"), output.ToArray());
							}
							finally
							{
								AnnotsHere.Remove(stamp);
							}
						}
						AnnotsHere.Remove(text);
						SetAnnotTool("snapshot");
						AnnotPointerPressed(picked);
						AnnotPointerMoved((X: p.X + 100.0, Y: p.Y + 60.0));
						Check(AnnotLayer.Children.OfType<Microsoft.UI.Xaml.Shapes.Rectangle>().Any((Microsoft.UI.Xaml.Shapes.Rectangle r) => r.Tag as string == "SNAPSHOT_DRAFT" && r.Width > 0.0 && r.Height > 0.0), "快照可见框选预览");
						_annotDragging = false;
						SetAnnotTool(null);
						if (rotation == 1 && viewport == 0)
						{
							SetAnnotTool("text");
							AnnotPointerPressed((X: 100.0, Y: 700.0));
							RootGrid.UpdateLayout();
							await Task.Delay(25);
							Check(ReferenceEquals(FocusManager.GetFocusedElement(RootGrid.XamlRoot), _inlineTextEditor), "旋转页边缘输入焦点/未旋转图层边界");
							FinishDrawingAndSelect();
						}
					}
				}
			}
		}
		finally
		{
			using (await PdfiumGate.EnterAsync())
			{
				doc.SetPageRotation(0, originalRotation);
			}
			SetRotation(view);
			SetZoom(zoom);
			UpdateSelectionGeometry();
			UpdateAnnotGeometry();
		}
		AnnotSpec line = new AnnotSpec
		{
			Type = "line",
			Pts = new List<PdfPoint>
			{
				new PdfPoint(300.0, 300.0),
				new PdfPoint(450.0, 300.0)
			}
		};
		CommitSpec(line);
		SelectAnnot(line);
		SelectArrowItem(PropArrow, ArrowStyles.Filled45);
		SelectArrowItem(PropArrowTail, ArrowStyles.Hollow);
		Check(line.ArrowTail == ArrowStyles.Hollow && AnnotLayer.Children.OfType<Polygon>().Count((Polygon polygon) => polygon.Tag as string == "hl-band:" + line.Id) == 2, "起点及终点箭头");
		UndoAnnot();
		Check(line.ArrowTail == ArrowStyles.None, "箭尾撤销");
		RedoAnnot();
		Check(line.ArrowTail == ArrowStyles.Hollow, "箭尾重做");
		string[] textMarkupTools = TextMarkupTools;
		foreach (string text3 in textMarkupTools)
		{
			SetAnnotTool(text3);
			UpdatePageCursor();
			Check((object)_pendingCursor == CurIBeam, text3 + " 文本选择指针");
		}
		SetAnnotTool(null);
		AnnotSpec poly = new AnnotSpec
		{
			Type = "polygon",
			Pts = new List<PdfPoint>
			{
				new PdfPoint(300.0, 400.0),
				new PdfPoint(460.0, 400.0),
				new PdfPoint(300.0, 560.0)
			},
			FillStyle = FillStyles.Hatch,
			HatchColor = 4294901760u,
			FillScaleOverride = 1.0
		};
		CommitSpec(poly);
		Check(AnnotLayer.Children.OfType<Microsoft.UI.Xaml.Controls.Image>().Any((Microsoft.UI.Xaml.Controls.Image image) => image.Tag as string == "hl-band:" + poly.Id), "多边形图案未上屏");
		WriteableBitmap writeableBitmap = (WriteableBitmap)((Microsoft.UI.Xaml.Controls.Image)HatchRenderer.Build(poly, 160.0, 160.0, 1.0, ellipseClip: false, 1.0)).Source;
		byte[] array4 = new byte[writeableBitmap.PixelWidth * writeableBitmap.PixelHeight * 4];
		PixelWriter.ReadBack(writeableBitmap, array4);
		Check(array4.Where((byte _, int num3) => num3 % 4 == 3).Any((byte alpha) => alpha > 0) && array4[(writeableBitmap.PixelWidth * writeableBitmap.PixelHeight - 1) * 4 + 3] == 0, "图案像素/多边形边界裁剪");
		using (await PdfiumGate.EnterAsync())
		{
			AnnotSpec annotSpec2 = new AnnotSpec
			{
				Type = "stamp",
				Pts = new List<PdfPoint>
				{
					new PdfPoint(100.0, 100.0),
					new PdfPoint(240.0, 170.0)
				},
				StampBox = new PdfRect(100.0, 100.0, 140.0, 70.0),
				StampFrameEllipse = false,
				StampFrameFill = 1509949184u
			};
			AnnotSpec annotSpec3 = new AnnotSpec
			{
				Type = "highlight",
				Pts = new List<PdfPoint>
				{
					new PdfPoint(100.0, 100.0),
					new PdfPoint(240.0, 170.0)
				},
				QuadRects = new List<PdfRect>
				{
					new PdfRect(100.0, 100.0, 140.0, 70.0)
				},
				FillColor = 4294967040u,
				FillOpacity = 1.0
			};
			AnnotSpec[] array5 = new AnnotSpec[4] { annotSpec2, annotSpec3, poly, line };
			foreach (AnnotSpec annotSpec4 in array5)
			{
				byte[] array6 = Render(annotSpec4, flatten: false);
				byte[] array7 = Render(annotSpec4, flatten: true);
				Check(array6.SequenceEqual(array7), annotSpec4.Type + " flatten 外观/透明度不一致");
				string type = annotSpec4.Type;
				if ((type == "stamp" || type == "highlight"))
				{
					byte b = array6[312600];
					Check(b > 130 && b < 230, annotSpec4.Type + " 必须半透明");
				}
			}
		}
		Check(await SaveCurrentPdfAsync(), "新增箭尾/图案保存");
		string text4 = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa");
		Directory.CreateDirectory(text4);
		File.Copy(_s.FilePath, System.IO.Path.Combine(text4, "rotation-alpha-workflow.pdf"), overwrite: true);
		using (await PdfiumGate.EnterAsync())
		{
			using PdfDocument doc2 = new PdfDocument(File.ReadAllBytes(_s.FilePath));
			List<AnnotSpec> source = AnnotPdfReader.Read(doc2)[0];
			Check(source.Any((AnnotSpec a) => a.Id == line.Id && a.ArrowTail == ArrowStyles.Hollow) && source.Any((AnnotSpec a) => a.Id == poly.Id && a.FillStyle == FillStyles.Hatch), "箭尾及图案读回");
		}
		_stLog.Add("ROTATED_ANNOTATION_OK docRotations=4 viewRotations=4 zooms=2 stampUpright=True textUpright=True snapshotDraft=True tailUndoRedo=True patternClipped=True highlightIBeam=True stampAlpha=True flattenPixels=True saveReadback=True");
		static void Check(bool ok, string reason)
		{
			if (!ok)
			{
				throw new InvalidOperationException("旋转及透明度回归：" + reason);
			}
		}
		static byte[] Render(AnnotSpec spec, bool flatten)
		{
			nint num3 = PdfiumNative.FPDF_CreateNewDocument();
			nint page = PdfiumNative.FPDFPage_New(num3, 0, 600.0, 800.0);
			try
			{
				AnnotPdfWriter.WriteAnnotation(page, spec, 600.0, 800.0, 0, num3);
				if (flatten)
				{
					Check(FlattenAnnotation(page, num3, spec, 600.0, 800.0, 0), "产品 flatten 失败");
					Check(PdfiumNative.FPDFPage_RemoveAnnot(page, 0) != 0 && PdfiumNative.FPDFPage_GenerateContent(page) != 0, "flatten 内容生成");
				}
				using MemoryStream memoryStream = new MemoryStream();
				Check(PdfiumSave.SaveTo(num3, memoryStream).ok, "外观保存");
				using PdfDocument pdfDocument = new PdfDocument(memoryStream.ToArray());
				return pdfDocument.RenderThumbnail(0, 600).Pixels;
			}
			finally
			{
				PdfiumNative.FPDF_ClosePage(page);
				PdfiumNative.FPDF_CloseDocument(num3);
			}
		}
	}

	private async Task<bool> CancelSaveFailureForProbeAsync(Task<bool> saving)
	{
		await RegionWaitAsync(() => _saveFailureDialog?.IsLoaded ?? false, "save recovery prompt");
		((IInvokeProvider)new ButtonAutomationPeer(TypographyVisuals(_saveFailureDialog).OfType<Button>().Single((Button b) => b.Name == "CloseButton")).GetPattern(PatternInterface.Invoke)).Invoke();
		return await saving;
	}

	private async Task VerifySettingsDragAndHomeAsync()
	{
		SizeInt32 size = AppWindow.Size;
		ElementTheme theme = RootGrid.RequestedTheme;
		GeneralSettings state = CurrentGeneralSettings();
		RecentFilesStore store = _recentStore;
		object source = RecentList.ItemsSource;
		string hint = StartPageHint.Text;
		string countText = RecentCount.Text;
		Visibility startVisibility = StartPage.Visibility;
		Visibility listVisibility = RecentList.Visibility;
		Visibility emptyVisibility = RecentEmptyState.Visibility;
		List<object> observations = new List<object>();
		try
		{
			ElementTheme[] array = new ElementTheme[2]
			{
				ElementTheme.Light,
				ElementTheme.Dark
			};
			for (int i = 0; i < array.Length; i++)
			{
				ElementTheme current = array[i];
				int[] array2 = new int[2] { 1280, 760 };
				foreach (int width in array2)
				{
					RootGrid.RequestedTheme = current;
					await Resize(width, (width == 760) ? 640 : 950);
					Task pending = ShowGeneralSettingsAsync();
					await RegionWaitAsync(() => _settingsDialog?.IsLoaded ?? false, "movable settings opens");
					GeneralSettingsDialog dialog = _settingsDialog;
					await Task.Delay(200);
					await Settle();
					MovableDialog.DragState drag = dialog.DragState;
					RegionCheck(drag.Surface?.Name == "BackgroundElement", "drag targets visible chrome rather than modal root");
					await RegionWaitAsync(() => drag.Header.ActualWidth >= drag.Surface.ActualWidth - 64.0, "title strip layout settles");
					RegionCheck(drag.Header.ActualWidth >= drag.Surface.ActualWidth - 64.0, $"whole title strip accepts drag: header={drag.Header.ActualWidth:F1}, surface={drag.Surface.ActualWidth:F1}");
					Rect before = drag.Bounds;
					Rect rect = drag.Header.TransformToVisual(null).TransformBounds(new Rect(0.0, 0.0, drag.Header.ActualWidth, drag.Header.ActualHeight));
					RegionCheck(VisualTreeHelper.FindElementsInHostCoordinates(new Windows.Foundation.Point(rect.Right - 12.0, rect.Y + rect.Height / 2.0), dialog).Contains(drag.Header), "transparent title strip is hit-testable far from text");
					double dx = Math.Min(65.0, (RootGrid.ActualWidth - before.Right) / 2.0);
					double dy = Math.Min(25.0, (RootGrid.ActualHeight - before.Bottom) / 2.0);
					drag.Begin(new Windows.Foundation.Point(200f, 200f));
					drag.Move(new Windows.Foundation.Point(200.0 + dx, 200.0 + dy));
					drag.End();
					await Settle();
					Rect moved = drag.Bounds;
					RegionCheck(dx > 3.0 && dy > 3.0 && Math.Abs(moved.X - before.X - dx) < 1.0 && Math.Abs(moved.Y - before.Y - dy) < 1.0, $"visible settings moved: before={before}, after={moved}, delta={dx},{dy}");
					drag.Begin(new Windows.Foundation.Point(300f, 300f));
					drag.Move(new Windows.Foundation.Point(285f, 290f));
					drag.End();
					await Settle();
					Rect bounds = drag.Bounds;
					RegionCheck(Math.Abs(bounds.X - moved.X + 15.0) < 1.0 && Math.Abs(bounds.Y - moved.Y + 10.0) < 1.0, "second drag continues without jumping");
					await SaveTypographyImageAsync(RootGrid, $"settings-drag-{current}-{width}");
					drag.Begin(new Windows.Foundation.Point(0f, 0f));
					drag.Move(new Windows.Foundation.Point(-10000f, -10000f));
					drag.End();
					await Settle();
					RegionCheck(drag.Bounds.X >= -0.5 && drag.Bounds.Y >= -0.5, "top and left clamp to viewport");
					drag.Begin(new Windows.Foundation.Point(0f, 0f));
					drag.Move(new Windows.Foundation.Point(10000f, 10000f));
					drag.End();
					await Settle();
					RegionCheck(drag.Bounds.Right <= RootGrid.ActualWidth + 0.5 && drag.Bounds.Bottom <= RootGrid.ActualHeight + 0.5, "bottom and right clamp visible chrome");
					RegionCheck(dialog.Translation == Vector3.Zero, "modal overlay is not translated");
					Button button = TypographyVisuals(dialog).OfType<Button>().Single((Button b) => b.Name == "PrimaryButton");
					Windows.Foundation.Point point = button.TransformToVisual(null).TransformPoint(default);
					RegionCheck(point.X >= 0.0 && point.Y >= 0.0 && point.X + button.ActualWidth <= RootGrid.ActualWidth + 1.0 && point.Y + button.ActualHeight <= RootGrid.ActualHeight + 1.0, "save button remains reachable at drag limit");
					ComboBox combo = TypographyVisuals(dialog).OfType<ComboBox>().First();
					IExpandCollapseProvider expansion = FrameworkElementAutomationPeer.CreatePeerForElement(combo)?.GetPattern(PatternInterface.ExpandCollapse) as IExpandCollapseProvider;
					RegionCheck(expansion != null, "settings combo exposes its framework automation peer");
					TaskCompletionSource closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
					EventHandler<object> dropdownClosed = (object? _, object _) =>
					{
						closed.TrySetResult();
					};
					combo.DropDownClosed += dropdownClosed;
					expansion.Expand();
					await Settle();
					RegionCheck(combo.IsDropDownOpen, "settings controls remain operable after drag");
					expansion.Collapse();
					await closed.Task.WaitAsync(TimeSpan.FromSeconds(3L));
					combo.DropDownClosed -= dropdownClosed;
					await Settle();
					observations.Add(new
					{
						Theme = current.ToString(),
						WindowWidth = width,
						Before = new { before.X, before.Y },
						After = new { moved.X, moved.Y },
						TitleWidth = drag.Header.ActualWidth,
						SurfaceWidth = drag.Surface.ActualWidth
					});
					dialog.Hide();
					await pending;
					RegionCheck(CurrentGeneralSettings() == state, "drag and cancel do not alter preferences");
					int updates = drag.PresentationUpdates;
					await Settle();
					RegionCheck(drag.PresentationUpdates == updates && drag.Surface == null, "closed dialog unsubscribes global layout event and releases template references");
				}
			}
			ContentDialog simple = new ContentDialog
			{
				Content = new TextBlock
				{
					Text = "选择文件后可调整合并顺序。",
					MinWidth = 360.0
				},
				CloseButtonText = "取消"
			};
			MovableDialog.DragState otherDrag = MovableDialog.Enable(simple, "合并 PDF");
			Task<ContentDialogResult> shown = DialogHost.ShowAsync(simple, RootGrid);
			await RegionWaitAsync(() => simple.IsLoaded && otherDrag.Surface != null, "shared movable dialog");
			await Settle();
			otherDrag.Begin(new Windows.Foundation.Point(100f, 100f));
			otherDrag.Move(new Windows.Foundation.Point(130f, 110f));
			otherDrag.End();
			RegionCheck(otherDrag.Offset.X > 0.0, "shared merge/measure helper remains movable");
			simple.Hide();
			await shown;
			shown = DialogHost.ShowAsync(simple, RootGrid);
			await RegionWaitAsync(() => simple.IsLoaded && otherDrag.Surface != null, "reused dialog reopens");
			await Settle();
			RegionCheck(Math.Abs(otherDrag.Offset.X) < 0.01 && Math.Abs(otherDrag.Offset.Y) < 0.01, "reused dialog resets position only after reentering the live tree");
			simple.Hide();
			await shown;
			_stLog.Add("SETTINGS_DRAG_OK visibleSurface+fullWidthHitTarget+twoConsecutiveDrags+fourEdges+stationaryOverlay+controls+sharedHelper+closeUnsubscribes+lightDark+narrow");
			string text = System.IO.Path.Combine((ReadOnlySpan<string>)[AppContext.BaseDirectory, "_qa", "home-fixtures", "建筑施工图", "归档资料与项目设计记录"]);
			Directory.CreateDirectory(text);
			string filePath = _doc.FilePath;
			_recentStore = new RecentFilesStore(System.IO.Path.Combine(AppContext.BaseDirectory, "_qa", "home-recent.json"));
			for (int num = 0; num < RecentFilesStore.Capacity + 1; num++)
			{
				string path = ((num % 3 == 0) ? "平面图.pdf" : $"A-{100 + num} 施工图设计与节点详图.pdf");
				string text2 = System.IO.Path.Combine(text, $"项目-{num + 1:00}");
				Directory.CreateDirectory(text2);
				string text3 = System.IO.Path.Combine(text2, path);
				File.Copy(filePath, text3, overwrite: true);
				_recentStore.Push(text3);
			}
			_recentStore.Save();
			object recentSource = null;
			array = new ElementTheme[2]
			{
				ElementTheme.Light,
				ElementTheme.Dark
			};
			foreach (ElementTheme current in array)
			{
				int[] array2 = new int[3] { 1440, 760, 520 };
				foreach (int width in array2)
				{
					RootGrid.RequestedTheme = current;
					await Resize(width, (width == 520) ? 640 : 950);
					ShowStartPage();
					await Settle();
					RecentItemVm[] array3 = ((IEnumerable<RecentItemVm>)RecentList.ItemsSource).ToArray();
					if (recentSource == null)
					{
						recentSource = RecentList.ItemsSource;
					}
					RegionCheck(recentSource == RecentList.ItemsSource && RecentList.ItemsPanelRoot is StackPanel, "unchanged recent list retains rows across width and theme changes");
					RegionCheck(array3.Length == RecentFilesStore.Capacity && array3[0].Path.Contains($"项目-{RecentFilesStore.Capacity + 1:00}") && array3[^1].Path.Contains("项目-02"), "latest 30 in MRU order");
					RegionCheck(RecentCount.Text == $"{RecentFilesStore.Capacity} 项" && RecentEmptyState.Visibility == Visibility.Collapsed, "header count matches list");
					double? alignedName = null;
					double? alignedPath = null;
					RecentItemVm[] array4 = array3;
					foreach (RecentItemVm item in array4)
					{
						FrameworkElement container = (FrameworkElement)RecentList.ContainerFromItem(item);
						container.StartBringIntoView(new BringIntoViewOptions
						{
							AnimationDesired = false
						});
						await Settle();
						ScrollViewer scrollViewer = TypographyVisuals(RecentList).OfType<ScrollViewer>().First();
						double y = container.TransformToVisual(scrollViewer).TransformPoint(default).Y;
						RegionCheck(y < scrollViewer.ActualHeight && y + container.ActualHeight > 0.0, "every recent row is reachable in the scroll viewport");
						TextBlock[] source2 = TypographyVisuals(container).OfType<TextBlock>().ToArray();
						TextBlock textBlock = source2.Single((TextBlock t) => t.Name == "RecentFileName");
						TextBlock textBlock2 = source2.Single((TextBlock t) => t.Name == "RecentFullPath");
						TextBlock textBlock3 = source2.Single((TextBlock t) => t.Name == "RecentTime");
						RegionCheck(textBlock.Text == item.FileName && textBlock2.Text == item.Path && textBlock3.Text == item.TimeText, "name, complete path and relative time bindings");
						RegionCheck(textBlock2.TextTrimming == TextTrimming.None && textBlock2.TextWrapping == TextWrapping.Wrap && textBlock2.MaxLines == 0 && textBlock2.ActualHeight + 1.0 >= textBlock2.DesiredSize.Height, "full path wraps without clipping");
						RegionCheck(textBlock.FontSize == 13.0 && textBlock2.FontSize == 12.0 && textBlock2.Foreground is SolidColorBrush solidColorBrush && textBlock.Foreground is SolidColorBrush solidColorBrush2 && solidColorBrush.Color != solidColorBrush2.Color, "filename and path typography hierarchy");
						double x = textBlock.TransformToVisual(RecentList).TransformPoint(default).X;
						double x2 = textBlock2.TransformToVisual(RecentList).TransformPoint(default).X;
						alignedName.GetValueOrDefault();
						if (!alignedName.HasValue)
						{
							double value = x;
							alignedName = value;
						}
						alignedPath.GetValueOrDefault();
						if (!alignedPath.HasValue)
						{
							double value = x2;
							alignedPath = value;
						}
						RegionCheck(Math.Abs(x - alignedName.Value) < 1.0 && Math.Abs(x2 - alignedPath.Value) < 1.0 && Math.Abs(x - x2) < 1.0, "uniform filename/path alignment");
						Windows.Foundation.Point point2 = textBlock.TransformToVisual(container).TransformPoint(default);
						Windows.Foundation.Point point3 = textBlock3.TransformToVisual(container).TransformPoint(default);
						RegionCheck(point2.X + textBlock.ActualWidth <= point3.X + 1.0, "file title does not overlap timestamp");
					}
					TypographyVisuals(RecentList).OfType<ScrollViewer>().First().ChangeView(null, 0.0, null, disableAnimation: true);
					await Settle();
					await SaveTypographyImageAsync(StartPage, $"home-{current}-{width}");
				}
			}
			_recentStore = new RecentFilesStore(System.IO.Path.Combine(AppContext.BaseDirectory, "_qa", "home-empty.json"));
			ShowStartPage();
			await Settle();
			RegionCheck(RecentList.Items.Count == 0 && RecentList.Visibility == Visibility.Collapsed && RecentEmptyState.Visibility == Visibility.Visible && RecentCount.Text == "0 项", "empty state and count");
			await SaveTypographyImageAsync(StartPage, "home-empty");
			_recentStore = RecentFilesStore.Load(System.IO.Path.Combine(AppContext.BaseDirectory, "_qa", "home-recent.json"));
			ShowStartPage();
			await Settle();
			RecentItemVm first = ((IEnumerable<RecentItemVm>)RecentList.ItemsSource).First();
			RecentList.ScrollIntoView(first);
			await Settle();
			AutomationPeer automationPeer = FrameworkElementAutomationPeer.CreatePeerForElement((FrameworkElement)RecentList.ContainerFromItem(first));
			RegionCheck(automationPeer.GetPattern(PatternInterface.Invoke) is IInvokeProvider, "recent item supports real activation");
			((IInvokeProvider)automationPeer.GetPattern(PatternInterface.Invoke)).Invoke();
			await RegionWaitAsync(() => _doc?.FilePath == first.Path && StartPage.Visibility == Visibility.Collapsed && !_pendingRender, "click recent item opens document and hides home");
			_stLog.Add("RECENT_HOME_REDESIGN_OK widths=1440,760,520 lightDark+thirtyNewest+stableNonRecycledRows+uniformAlignment+fullPath+font13And12+timeColumn+scrollAllThirty+empty+actualItemActivation");
			await File.WriteAllTextAsync(System.IO.Path.Combine(AppContext.BaseDirectory, "_qa", "settings-drag.json"), JsonSerializer.Serialize(observations, new JsonSerializerOptions
			{
				WriteIndented = true
			}));
		}
		finally
		{
			GeneralSettingsDialog settingsDialog = _settingsDialog;
			if ((object)settingsDialog != null && settingsDialog.IsLoaded)
			{
				_settingsDialog.Hide();
			}
			_recentStore = store;
			RecentList.ItemsSource = source;
			StartPageHint.Text = hint;
			RecentCount.Text = countText;
			StartPage.Visibility = startVisibility;
			RecentList.Visibility = listVisibility;
			RecentEmptyState.Visibility = emptyVisibility;
			RootGrid.RequestedTheme = theme;
			AppWindow.Resize(size);
		}
		async Task Resize(int num3, int height)
		{
			if (AppWindow.Presenter is OverlappedPresenter overlappedPresenter)
			{
				overlappedPresenter.Restore();
			}
			double num2 = RootGrid.XamlRoot?.RasterizationScale ?? 1.0;
			AppWindow.Resize(new SizeInt32((int)((double)num3 * num2), (int)((double)height * num2)));
			await Settle();
		}
		async Task Settle()
		{
			RootGrid.UpdateLayout();
			await Task.Delay(110);
			RootGrid.UpdateLayout();
		}
	}

	private async Task VerifySignatureOutputsAsync(PdfDocument document, string qa)
	{
		Directory.CreateDirectory(qa);
		string prefix = System.IO.Path.Combine(qa, "certificate-output");
		List<object> observations = new List<object>();
		int checks = 0;
		byte[] original = document.GetOriginalBytes();
		using (await PdfiumGate.EnterAsync())
		{
			Check(document.HasSignatures && document.SignatureCount == 4, "test fixture has four signatures");
			(double, double) pageSize = document.GetPageSize(0);
			string text = prefix + "-forbidden-vector.pdf";
			if (File.Exists(text))
			{
				File.Delete(text);
			}
			Check(!OverlayVectorExport.Export(text, document.DocPtr, 0, (W: pageSize.Item1, H: pageSize.Item2), document.DocPtr, 0, (W: pageSize.Item1, H: pageSize.Item2), new byte[3] { 255, 0, 0 }, new byte[3] { 0, 0, 255 }, pageSize.Item1, pageSize.Item2).Ok && !File.Exists(text), "vector comparison cannot silently omit signature Widgets");
			try
			{
				PdfAssembly.Combine([new PdfAssemblyInput(document, new int[1], "signed")]);
				throw new IOException("signed assembly was accepted");
			}
			catch (SignedDocumentProtectedException)
			{
				Check(value: true, "signed assembly requires a checked static source");
			}
			nint page = document.OpenPage(0);
			try
			{
				int[] array = new int[4] { 0, 90, 180, 270 };
				for (int i = 0; i < array.Length; i++)
				{
					int num = array[i];
					bool flag = num % 180 != 0;
					int num2 = (flag ? 848 : 1200);
					int num3 = (flag ? 1200 : 848);
					RasterPagePlan plan = new RasterPagePlan(0, num2, num3, pageSize.Item1, pageSize.Item2);
					byte[] pixels = RasterExport.RenderBlock(page, plan, 0, 0, num2, num3, RasterColor.Color, num);
					byte[] array2 = RasterExport.RenderBlock(page, plan, 0, 0, num2, num3, RasterColor.Color, num, document);
					Check(Red(array2) > Red(pixels) + 500, "export includes signature appearances at " + num);
					observations.Add(new
					{
						Kind = "raster-render",
						Rotation = num,
						BaseRedPixels = Red(pixels),
						WithSignatureRedPixels = Red(array2)
					});
					bool flag2 = ((num == 0 || num == 270));
					int num4 = (flag2 ? (num2 / 2) : 0);
					flag2 = ((num == 0 || num == 90));
					int num5 = (flag2 ? (num3 / 2) : 0);
					int num6 = num2 / 2;
					int num7 = num3 / 2;
					byte[] array3 = RasterExport.RenderBlock(page, plan, num4, num5, num6, num7, RasterColor.Color, num, document);
					byte[] array4 = new byte[array3.Length];
					long num8 = 0L;
					for (int j = 0; j < num7; j++)
					{
						array2.AsSpan(((num5 + j) * num2 + num4) * 4, num6 * 4).CopyTo(array4.AsSpan(j * num6 * 4));
					}
					for (int k = 0; k < array3.Length; k++)
					{
						if (k % 4 != 3)
						{
							num8 += Math.Abs(array3[k] - array4[k]);
						}
					}
					double num9 = (double)num8 / ((double)num6 * (double)num7 * 3.0);
					Check(num9 < 0.75 && (double)Math.Abs(Red(array3) - Red(array4)) <= Math.Max(20.0, (double)Red(array4) * 0.05), "export block aligns with full-page crop at " + num + "; mean error=" + num9);
					observations.Add(new
					{
						Kind = "raster-block",
						Rotation = num,
						MeanError = num9,
						CropRedPixels = Red(array4),
						BlockRedPixels = Red(array3)
					});
				}
				RenderedBitmap renderedBitmap = WindowsPdfPrinter.Preview(document, 0, annotations: false, gray: false);
				byte[] pixels2 = RasterExport.RenderBlock(page, new RasterPagePlan(0, renderedBitmap.Width, renderedBitmap.Height, pageSize.Item1, pageSize.Item2), 0, 0, renderedBitmap.Width, renderedBitmap.Height, RasterColor.Color);
				Check(Red(renderedBitmap.Pixels) > Red(pixels2) + 300, "print preview includes signatures when ordinary annotations disabled");
				observations.Add(new
				{
					Kind = "print-preview",
					BaseRedPixels = Red(pixels2),
					WithSignatureRedPixels = Red(renderedBitmap.Pixels)
				});
				RenderedBitmap grayPreview = WindowsPdfPrinter.Preview(document, 0, annotations: false, gray: true);
				Check(Red(grayPreview.Pixels) == 0 && Enumerable.Range(0, grayPreview.Width * grayPreview.Height).All((int num10) => grayPreview.Pixels[num10 * 4] == grayPreview.Pixels[num10 * 4 + 1] && grayPreview.Pixels[num10 * 4 + 1] == grayPreview.Pixels[num10 * 4 + 2]), "grayscale print preview also converts Widget appearances");
			}
			finally
			{
				document.ClosePage(page);
			}
			RasterPagePlan item = RasterExport.Plan(0, pageSize.Item1, pageSize.Item2, 72, 1);
			string text2 = prefix + ".png";
			if (File.Exists(text2))
			{
				File.Delete(text2);
			}
			RasterImageEncoder.Write(text2, document, [item], joined: false, RasterFormat.Png, RasterColor.Color, 72);
			Check(File.Exists(text2) && new FileInfo(text2).Length > 1000, "actual WIC PNG export created");
			string path = prefix + "-raster.pdf";
			using (FileStream output = File.Create(path))
			{
				RasterExport.WritePdf(output, document, [item], RasterColor.Color);
			}
			using PdfDocument pdfDocument = new PdfDocument(path);
			Check(pdfDocument.PageCount == 1 && !pdfDocument.HasSignatures, "pure raster PDF is derived and carries no certificate validity");
			Check(Red(pdfDocument.Render(0, 0.5, 0).Pixels) > 500, "derived PDF includes visible red signature imagery");
			Check(document.GetOriginalBytes().SequenceEqual(original), "PNG/PDF/preview preserve original bytes");
		}
		string print = prefix + "-printed.pdf";
		bool flag3 = false;
		if (WindowsPdfPrinter.Names().Contains("Microsoft Print to PDF", StringComparer.OrdinalIgnoreCase))
		{
			if (File.Exists(print))
			{
				File.Delete(print);
			}
			using CancellationTokenSource cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(70L));
			using WindowsPdfPrinter printer = new WindowsPdfPrinter("Microsoft Print to PDF");
			await printer.PrintAsync(document, new int[1], fit: true, 100.0, rotate: true, center: true, annotations: false, gray: false, 1, collate: false, "LYPDF certificate rendering test", print, cancellation.Token, (int _, int _) =>
			{
			});
			for (int attempt = 0; attempt < 100; attempt++)
			{
				if (File.Exists(print) && new FileInfo(print).Length != 0L)
				{
					break;
				}
				await Task.Delay(100);
			}
			using (await PdfiumGate.EnterAsync())
			{
				using PdfDocument pdfDocument2 = new PdfDocument(print);
				Check(pdfDocument2.PageCount == 1 && !pdfDocument2.HasSignatures, "actual Print-to-PDF output is derived");
				RenderedBitmap renderedBitmap2 = pdfDocument2.Render(0, 1.0, 0);
				Check(Red(renderedBitmap2.Pixels) > 100, "actual printer output includes red imagery");
				(double, double) pageSize2 = document.GetPageSize(0);
				observations.Add(new
				{
					Kind = "actual-print-to-pdf",
					RedPixels = Red(renderedBitmap2.Pixels),
					Paper = printer.Paper,
					Placement = PdfPrintLayout.Place(pageSize2.Item1, pageSize2.Item2, printer.Paper, fit: true)
				});
			}
			flag3 = true;
		}
		Check(document.GetOriginalBytes().SequenceEqual(original), "actual printing preserves original bytes");
		File.WriteAllText(System.IO.Path.Combine(qa, "signature-outputs.json"), JsonSerializer.Serialize(new
		{
			Passed = true,
			Checks = checks,
			OriginalSha256 = Convert.ToHexString(SHA256.HashData(original)),
			ActualPrintToPdf = flag3,
			Observations = observations
		}, new JsonSerializerOptions
		{
			WriteIndented = true
		}));
		_stLog.Add($"SIGNATURE_OUTPUTS_OK checks={checks} png+rasterPdf+fourRotations+tileCrop+printPreview actualPrintToPdf={flag3}");
		void Check(bool value, string reason)
		{
			checks++;
			RegionCheck(value, "signature output: " + reason);
		}
		static int Red(byte[] array5)
		{
			int num10 = 0;
			for (int l = 0; l < array5.Length; l += 4)
			{
				if (array5[l + 2] > 130 && array5[l + 2] > array5[l] + 35 && array5[l + 2] > array5[l + 1] + 35)
				{
					num10++;
				}
			}
			return num10;
		}
	}

	private async Task VerifyContentSnapInputAsync(bool actualSample)
	{
		MenuSnapContent.IsChecked = true;
		await EnsureContentSnapAsync();
		int ok;
		if (_contentSnap != null && _contentSnap.SegmentCount > 0)
		{
			(PdfDocument? Doc, int Page, int Version) contentSnapKey = _contentSnapKey;
			PdfDocument item = contentSnapKey.Doc;
			int item2 = contentSnapKey.Page;
			int item3 = contentSnapKey.Version;
			PdfDocument doc = _doc;
			int page = _page;
			int contentVersion = _doc.ContentVersion;
			ok = ((item == doc && item2 == page && item3 == contentVersion) ? 1 : 0);
		}
		else
		{
			ok = 0;
		}
		Check((byte)ok != 0, "真实输入样本的完整吸附索引已建立");
		PdfPoint? samplePoint = null;
		double num = 0.0;
		double num2 = 0.0;
		using (await PdfiumGate.EnterAsync())
		{
			nint page2 = _doc.OpenPage(_page);
			try
			{
				var (left, bottom, right, top) = PdfPageBox.ReadVisible(page2);
				num = right - left;
				num2 = top - bottom;
				for (int i = 0; i < PdfiumNative.FPDFPage_CountObjects(page2); i++)
				{
					if (samplePoint.HasValue)
					{
						break;
					}
					nint num3 = PdfiumNative.FPDFPage_GetObject(page2, i);
					if (PdfiumNative.FPDFPageObj_GetType(num3) == 2 && PdfiumNative.FPDFPath_CountSegments(num3) >= 2)
					{
						PdfiumNative.FPDFPathSegment_GetPoint(PdfiumNative.FPDFPath_GetPathSegment(num3, 0), out var x, out var y);
						PdfiumNative.FPDFPageObj_GetMatrix(num3, out var matrix);
						samplePoint = new PdfPoint(matrix.a * x + matrix.c * y + matrix.e - left, top - (matrix.b * x + matrix.d * y + matrix.f));
					}
				}
			}
			finally
			{
				PdfiumNative.FPDF_ClosePage(page2);
			}
		}
		if (samplePoint.HasValue)
		{
			PdfPoint valueOrDefault = samplePoint.GetValueOrDefault();
			string kind;
			if (actualSample)
			{
				List<double> list = new List<double>();
				Stopwatch stopwatch = new Stopwatch();
				double[] array = new double[3] { 0.5, 7.5, 50.0 };
				foreach (double num4 in array)
				{
					for (int j = 0; j < 60; j++)
					{
						PdfPoint point = ((j < 30) ? new PdfPoint(valueOrDefault.X + Math.Sin((double)j * 1.7) * num4, valueOrDefault.Y + Math.Cos((double)j * 2.3) * num4) : new PdfPoint((double)j * 0.61803398875 % 1.0 * num, (double)j * 0.41421356237 % 1.0 * num2));
						stopwatch.Restart();
						_contentSnap.TrySnap(point, num4, out PdfPoint _, out kind);
						stopwatch.Stop();
						list.Add(stopwatch.Elapsed.TotalMilliseconds);
					}
				}
				list.Sort();
				Check(list[list.Count - 1] < 500.0, "交点捕捉局部查询不得阻塞半秒");
				_stLog.Add($"SNAP_INTERSECTION_PERF_OK queries={list.Count} segments={_contentSnap.SegmentCount} medianMs={list[list.Count / 2]:F3} p95Ms={list[(int)(list.Count * 0.95)]:F3} maxMs={list[^1]:F3}");
			}
			Check(_contentSnap.TrySnap(valueOrDefault, 0.01, out PdfPoint snapped2, out kind) && Distance(snapped2, valueOrDefault) < 0.01, "真实原生路径坐标与索引一致");
			SetAnnotTool("line");
			AnnotPointerMoved((X: valueOrDefault.X + 0.1, Y: valueOrDefault.Y + 0.1));
			UpdatePageCursor();
			Check((object)_pendingCursor == CurRangeCross, "吸附绘制十字必须使用中心热点");
			Check(_snapIndicator.HasValue, "绘制前悬停提示真实吸附");
			AnnotPointerPressed((X: valueOrDefault.X + 0.1, Y: valueOrDefault.Y + 0.1));
			Check(Distance(_polyPts.Single(), valueOrDefault) < 1.0, "生产按下路径使用吸附点");
			SetAnnotTool(null);
		}
		_stLog.Add($"{(actualSample ? "SNAP_NATIVE_SAMPLE_OK" : "SNAP_FIXTURE_OK")} sample={System.IO.Path.GetFileName(_docPath)} segments={_contentSnap.SegmentCount} hover=True press=True origin=True");
		MenuSnapContent.IsChecked = false;
		static void Check(bool flag, string reason)
		{
			if (!flag)
			{
				throw new InvalidOperationException("吸附验证：" + reason);
			}
		}
	}

	private async Task VerifyStampHistoryFixesAsync()
	{
		string root = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa");
		Directory.CreateDirectory(root);
		string path = System.IO.Path.Combine(root, "stamp-history-editable.pdf");
		using (await PdfiumGate.EnterAsync())
		{
			byte[] vectorPdf = CreatePdf((nint _, nint page) =>
			{
				Rectangle(page, 10f, 200f, 80f, 40f, 4294901760u);
			});
			AnnotSpec annotSpec = BuildStampSpec(new PdfPoint(20.0, 20.0), new PdfPoint(140.0, 65.0), "已审核");
			annotSpec.FillOpacity = 0.5;
			byte[] array = new byte[64];
			for (int num = 0; num < array.Length; num += 4)
			{
				array[num + 2] = byte.MaxValue;
				array[num + 3] = (byte)((num >= 32) ? byte.MaxValue : 0);
			}
			AnnotSpec[] array2 = new AnnotSpec[3]
			{
				annotSpec,
				new AnnotSpec
				{
					Type = "stamp",
					VectorPdf = vectorPdf,
					FillOpacity = 0.5,
					Pts = new List<PdfPoint>
					{
						new PdfPoint(20.0, 20.0),
						new PdfPoint(140.0, 180.0)
					}
				},
				new AnnotSpec
				{
					Type = "stamp",
					RasterBgra = array,
					RasterW = 4,
					RasterH = 4,
					FillOpacity = 0.5,
					Pts = new List<PdfPoint>
					{
						new PdfPoint(20.0, 20.0),
						new PdfPoint(140.0, 180.0)
					}
				}
			};
			for (int num2 = 0; num2 < array2.Length; num2++)
			{
				AnnotSpec spec = array2[num2];
				byte[] bytes = CreatePdf((nint native, nint page) =>
				{
					AnnotPdfWriter.WriteAnnotation(page, spec, 300.0, 400.0, 0, native);
				});
				byte[] bytes2 = CreatePdf((nint native, nint page) =>
				{
					Check(FlattenAnnotation(page, native, spec, 300.0, 400.0, 0), "透明图章 flatten");
				});
				byte[] source = Pixels(bytes, transparent: true).Where((byte _, int i) => i % 4 == 3).ToArray();
				Check(source.Max() >= 100 && source.Max() <= ((num2 == 0) ? 151 : 130), $"图章半透明 {num2} max={source.Max()}");
				Check(Pixels(bytes, transparent: false).SequenceEqual(Pixels(bytes2, transparent: false)), "图章保存/flatten 像素一致 " + num2);
				File.WriteAllBytes(System.IO.Path.Combine(root, $"stamp-opacity-{num2}-annot.pdf"), bytes);
				File.WriteAllBytes(System.IO.Path.Combine(root, $"stamp-opacity-{num2}-flat.pdf"), bytes2);
				using PdfDocument doc = new PdfDocument(bytes);
				Check(AnnotPdfReader.Read(doc)[0].Single().FillOpacity == 0.5, "图章透明度读回");
			}
			byte[] paper = CreatePdf((nint _, nint page) =>
			{
				Rectangle(page, 0f, 0f, 300f, 400f, uint.MaxValue);
				Rectangle(page, 10f, 200f, 80f, 4f, 4278190080u);
				Rectangle(page, 30f, 180f, 5f, 5f, uint.MaxValue);
			});
			using PdfDocument source2 = new PdfDocument(CreatePdf((nint native, nint page) =>
			{
				AnnotSpec spec2 = new AnnotSpec
				{
					VectorPdf = paper,
					Pts = new List<PdfPoint>
					{
						new PdfPoint(50.0, 50.0),
						new PdfPoint(250.0, 350.0)
					}
				};
				nint page_object = VectorSnapshot.CreateObject(native, spec2, 300.0, 400.0);
				PdfiumNative.FPDFPage_InsertObject(page, page_object);
			}));
			byte[] bytes3 = VectorSnapshot.Capture(source2, 0, new PdfRect(50.0, 50.0, 200.0, 300.0));
			using PdfDocument pdfDocument = new PdfDocument(bytes3);
			RenderedBitmap renderedBitmap = pdfDocument.RenderRegion(0, 72.0, 0.0, 0.0, 200.0, 300.0, transparentBackground: true);
			Check((double)renderedBitmap.Pixels.Where((byte _, int i) => i % 4 == 3).Count((byte a) => a == 0) > 54000.0, "嵌套 Form 白底应透明");
			Check(renderedBitmap.Pixels.Where((byte _, int i) => i % 4 == 3).Any((byte a) => a == byte.MaxValue), "快照内容仍保留");
			File.WriteAllBytes(System.IO.Path.Combine(root, "snapshot-transparent-nested.pdf"), bytes3);
			File.WriteAllBytes(path, CreatePdf((nint _, nint _) =>
			{
			}, 2));
		}
		TabSession original = _s;
		try
		{
			Check(await OpenPdfAsync(path), "打开历史夹具");
			TabSession session = _s;
			GoToFitPage(0);
			SelectPanelTab(3);
			AnnotSpec stamp = BuildStampSpec(new PdfPoint(30.0, 30.0), new PdfPoint(150.0, 72.0), "审核");
			CommitSpec(stamp);
			SelectAnnot(stamp);
			PropFillOpacity.Value = 50.0;
			Check(PropOpacityGroup.Visibility == Visibility.Visible && stamp.FillOpacity == 0.5, "图章属性入口立即生效");
			AnnotSpec line = new AnnotSpec
			{
				Type = "line",
				Arrow = ArrowStyles.Filled45,
				ArrowTail = ArrowStyles.Filled30,
				Pts = new List<PdfPoint>
				{
					new PdfPoint(30.0, 100.0),
					new PdfPoint(200.0, 100.0)
				}
			};
			CommitSpec(line);
			byte[] before = await HistoryPixelsAsync();
			int count = AnnotsHere.Count;
			Check((await ExecuteFlattenAsync(null, new HashSet<string> { stamp.Id })).Item2 == 1, "单章 flatten 数量");
			Check(await PersistAndReloadAsync("可撤销扁平化验证"), "flatten 提交");
			byte[] disk = File.ReadAllBytes(path);
			Check(AnnotsHere.Count == count - 1 && _undo.NextUndoDescription == "扁平化注释", "flatten 进入统一历史");
			byte[] array3 = await HistoryPixelsAsync();
			Check(before.SequenceEqual(array3), "flatten 页面像素");
			await _undo.UndoAsync();
			Check(AnnotsHere.Contains(stamp) && AnnotsHere.Contains(line) && session.HasUnsavedAnnotations, "撤销恢复原对象及脏状态");
			byte[] array4 = await HistoryPixelsAsync();
			Check(before.SequenceEqual(array4), "撤销像素还原");
			Check(disk.SequenceEqual(File.ReadAllBytes(path)), "撤销不可提前改写文件");
			await _undo.RedoAsync();
			Check(!AnnotsHere.Contains(stamp) && !session.HasUnsavedAnnotations, "重做恢复保存点");
			await _undo.UndoAsync();
			await _undo.UndoAsync();
			Check(!AnnotsHere.Contains(line), "可继续撤销 flatten 之前的批注");
			await _undo.RedoAsync();
			await _undo.RedoAsync();
			bool flag = (await ExecuteFlattenAsync()).Item2 == 1;
			if (flag)
			{
				flag = await PersistAndReloadAsync("第二步扁平化验证");
			}
			Check(flag, "连续 flatten");
			await _undo.UndoAsync();
			await _undo.UndoAsync();
			Check(AnnotsHere.Count == count, "连续两次 flatten 撤销");
			await _undo.RedoAsync();
			await _undo.RedoAsync();
			Check(AnnotsHere.Count == 0, "连续两次 flatten 重做");
			await _undo.UndoAsync();
			Check(await SaveCurrentPdfAsync(), "撤销状态可保存");
			using (await PdfiumGate.EnterAsync())
			{
				using PdfDocument doc2 = new PdfDocument(path);
				Check(AnnotPdfReader.Read(doc2)[0].Any((AnnotSpec a) => a.Id == line.Id), "保存重开恢复可编辑批注");
			}
			_bookmarks = new List<BmItem>
			{
				new BmItem
				{
					Title = "第二页",
					Page = 1
				}
			};
			RefreshBookmarkList();
			SelectPanelTab(1);
			RootGrid.UpdateLayout();
			await Task.Delay(30);
			ListViewItem obj = BookmarksList.ContainerFromItem(_bookmarks[0]) as ListViewItem;
			Check(obj != null, "真实书签项布局");
			ListViewItemAutomationPeer listViewItemAutomationPeer = new ListViewItemAutomationPeer(obj);
			IInvokeProvider invoke = listViewItemAutomationPeer.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
			Check(invoke != null, "书签支持真实单击调用");
			invoke.Invoke();
			await Task.Delay(30);
			Check(_page == 1, "单击书签跳页");
			GoToFitPage(0);
			invoke.Invoke();
			await Task.Delay(30);
			Check(_page == 1, "重复单击同一书签跳页");
			SelectPanelTab(3);
			SetPanelWidth(340.0);
			RootGrid.UpdateLayout();
			Check(VisualTreeHelper.FindElementsInHostCoordinates(SplitLine.TransformToVisual(RootGrid).TransformPoint(new Windows.Foundation.Point(5f, 50f)), RootGrid).Contains(SplitLine), "拖拽条真实命中");
			_panelResizeWidth = SidePanel.ActualWidth;
			ResizePanelBy(100.0);
			RootGrid.UpdateLayout();
			Check(Math.Abs(SidePanel.ActualWidth - 440.0) < 1.0 && PropArrow.FontSize == 13.0, "拖拽变化和缩小字体");
			SetPanelWidth(_viewerPreferences.PanelWidth);
			_stLog.Add("STAMP_HISTORY_FIXES_OK opacityUi=True vectorAlpha=True rasterMask=True outlineAlpha=True flattenPixels=True nestedSnapshotTransparent=True asyncUndoRedo=True priorHistory=True multipleFlatten=True saveAfterUndo=True bookmarkSingleClick=True repeatBookmarkClick=True resizeHit=True font13=True");
		}
		finally
		{
			if (original != _s)
			{
				await CloseCurrentFileAsync(force: true);
			}
			if (original.Doc != null)
			{
				await ActivateSessionAsync(original);
			}
		}
		static void Check(bool ok, string reason)
		{
			if (!ok)
			{
				throw new InvalidOperationException("图章/扁平化/面板回归：" + reason);
			}
		}
		static byte[] CreatePdf(Action<nint, nint> paint, int pages = 1)
		{
			nint num3 = PdfiumNative.FPDF_CreateNewDocument();
			try
			{
				for (int i = 0; i < pages; i++)
				{
					nint num4 = PdfiumNative.FPDFPage_New(num3, i, 300.0, 400.0);
					try
					{
						paint(num3, num4);
						Check(PdfiumNative.FPDFPage_GenerateContent(num4) != 0, "夹具生成");
					}
					finally
					{
						PdfiumNative.FPDF_ClosePage(num4);
					}
				}
				using MemoryStream memoryStream = new MemoryStream();
				Check(PdfiumSave.SaveTo(num3, memoryStream).ok, "夹具保存");
				return memoryStream.ToArray();
			}
			finally
			{
				PdfiumNative.FPDF_CloseDocument(num3);
			}
		}
		static byte[] Pixels(byte[] bytes4, bool transparent)
		{
			using PdfDocument pdfDocument2 = new PdfDocument(bytes4);
			nint page = pdfDocument2.OpenPage(0);
			nint bitmap = PdfiumNative.FPDFBitmap_CreateEx(300, 400, 4, IntPtr.Zero, 0);
			try
			{
				PdfiumNative.FPDFBitmap_FillRect(bitmap, 0, 0, 300, 400, (!transparent) ? uint.MaxValue : 0u);
				PdfiumNative.FPDF_RenderPageBitmap(bitmap, page, 0, 0, 300, 400, 0, PdfiumNative.RenderFlags | 1);
				byte[] array5 = new byte[480000];
				Marshal.Copy(PdfiumNative.FPDFBitmap_GetBuffer(bitmap), array5, 0, array5.Length);
				return array5;
			}
			finally
			{
				PdfiumNative.FPDFBitmap_Destroy(bitmap);
				PdfiumNative.FPDF_ClosePage(page);
			}
		}
		static void Rectangle(nint page, float x, float y, float w, float h, uint color)
		{
			nint num3 = PdfiumNative.FPDFPageObj_CreateNewRect(x, y, w, h);
			PdfiumNative.FPDFPageObj_SetFillColor(num3, PdfContentOps.R(color), PdfContentOps.G(color), PdfContentOps.B(color), PdfContentOps.A(color));
			PdfiumNative.FPDFPath_SetDrawMode(num3, 2, stroke: false);
			PdfiumNative.FPDFPage_InsertObject(page, num3);
		}
	}

	private async Task<byte[]> HistoryPixelsAsync()
	{
		using (await PdfiumGate.EnterAsync())
		{
			using PdfDocument pdfDocument = EditableSnapshot(_doc, _s);
			return pdfDocument.RenderThumbnail(0, 300).Pixels;
		}
	}

	private async Task VerifyTabCloseIconAsync(string fixturePath, string qa)
	{
		Directory.CreateDirectory(qa);
		TabSession active = _book.Active ?? throw new InvalidOperationException("Tab-close probe requires an active fixture.");
		PdfDocument activeDocument = active.Doc;
		int count = _book.Count;
		int themeIndex = CmbTheme.SelectedIndex;
		ElementTheme requestedTheme = RootGrid.RequestedTheme;
		ResourceDictionary resources = Application.Current.Resources;
		int typographyIndex = Enumerable.Range(0, resources.MergedDictionaries.Count).Single((int i) => resources.MergedDictionaries[i].ContainsKey("UiBodyFontSize"));
		ResourceDictionary originalTypography = resources.MergedDictionaries[typographyIndex];
		object originalFamily = resources["UiFontFamily"];
		byte[] sourceHash = SHA256.HashData(File.ReadAllBytes(fixturePath));
		string secondaryPath = System.IO.Path.Combine(qa, "tab-close-secondary-" + Guid.NewGuid().ToString("N") + ".pdf");
		TabSession secondary = null;
		List<object> evidence = new List<object>();
		try
		{
			File.Copy(fixturePath, secondaryPath);
			RegionCheck(await OpenPdfAsync(secondaryPath), "tab close opens isolated second fixture");
			secondary = _book.FindByPath(secondaryPath) ?? throw new InvalidOperationException("Second tab fixture was not registered.");
			RegionCheck(_book.Count == count + 1 && !secondary.HasUnsavedAnnotations, "tab close second fixture clean and independently registered");
			await ActivateSessionAsync(active);
			await LoadBookmarksForDocAsync();
			bool[] array = new bool[2] { true, false };
			foreach (bool bundled in array)
			{
				UseFont(bundled);
				RegionCheck(((Microsoft.UI.Xaml.Media.FontFamily)resources["UiFontFamily"]).Source == (bundled ? "ms-appx:///Resources/Fonts/SarasaFixedSC.ttc#Sarasa Fixed SC, XamlAutoFontFamily" : new Microsoft.UI.Xaml.Media.FontFamily("XamlAutoFontFamily").Source), "tab close switches process-only typography resource for " + (bundled ? "bundled" : "system") + " font environment");
				int[] array2 = new int[3] { 1, 2, 3 };
				foreach (int theme in array2)
				{
					CmbTheme.SelectedIndex = theme;
					ApplyUiTheme();
					SyncTabs();
					RootGrid.UpdateLayout();
					await Task.Delay(100);
					RootGrid.UpdateLayout();
					string description = (bundled ? "bundled" : "system") + "-" + (new string[4] { "", "light", "dark", "cool-gray" })[theme];
					TabSession[] array3 = new TabSession[2] { active, secondary };
					foreach (TabSession tabSession in array3)
					{
						List<object> list = evidence;
						list.Add(await VerifyActualXAsync(CloseButton(tabSession), description + ((tabSession == active) ? "-active" : "-inactive")));
					}
					await SaveTypographyImageAsync(TabBarArea, "tab-close-" + description + "-" + UiText.CurrentLanguage);
				}
			}
			RegionCheck(_book.Active == active && _doc == activeDocument, "tab close original document remains active before real button invocation");
			InvokeRegionButton(CloseButton(secondary));
			await RegionWaitAsync(() => !_book.Sessions.Contains(secondary) && secondary.Doc == null, "tab close actual inactive X button completes");
			RegionCheck(_book.Count == count && _book.Active == active && _doc == activeDocument && activeDocument != null && !activeDocument.IsDisposed, "tab close inactive X closes only its own document without activating it or disposing active document");
			RegionCheck(sourceHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(fixturePath))), "tab close leaves fixture file unchanged");
			File.WriteAllText(System.IO.Path.Combine(qa, "tab-close-vector.json"), JsonSerializer.Serialize(new
			{
				FontModes = new string[2] { "bundled", "system" },
				Themes = new string[3] { "light", "dark", "cool-gray" },
				Cases = evidence,
				InactiveButtonInvoked = true,
				ActiveSessionPreserved = true,
				SourceUnchanged = true
			}, new JsonSerializerOptions
			{
				WriteIndented = true
			}));
			_stLog.Add("TAB_CLOSE_VECTOR_OK actualPath+pixelX+20DipTarget+centered+2Fonts+3Themes+activeAndInactive+accessible+realInactiveInvoke+activePreserved+sourceUnchanged");
		}
		finally
		{
			resources.MergedDictionaries[typographyIndex] = originalTypography;
			resources["UiFontFamily"] = originalFamily;
			CmbTheme.SelectedIndex = themeIndex;
			ApplyUiTheme();
			RootGrid.RequestedTheme = requestedTheme;
			if (secondary != null && _book.Sessions.Contains(secondary))
			{
				await CloseSessionAsync(secondary, activateAfter: false, force: true);
			}
			if (_book.Sessions.Contains(active) && _book.Active != active)
			{
				await ActivateSessionAsync(active);
			}
			SyncTabs();
			if (File.Exists(secondaryPath))
			{
				File.Delete(secondaryPath);
			}
		}
		Button CloseButton(TabSession session)
		{
			return TypographyVisuals(_tabHosts.Single(((TabSession Session, Border Host) tab) => tab.Session == session).Host).OfType<Button>().Single();
		}
		void UseFont(bool flag)
		{
			XDocument xDocument = XDocument.Load(System.IO.Path.Combine(AppContext.BaseDirectory, "Resources", "UiTypography.source.xml"));
			XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
			xDocument.Descendants().Single((XElement element) => element.Name.LocalName == "FontFamily" && (string?)element.Attribute(xaml + "Key") == "UiFontFamily").Value = (flag ? "ms-appx:///Resources/Fonts/SarasaFixedSC.ttc#Sarasa Fixed SC, XamlAutoFontFamily" : "XamlAutoFontFamily");
			ResourceDictionary resourceDictionary = (ResourceDictionary)XamlReader.Load(xDocument.ToString());
			resources.MergedDictionaries[typographyIndex] = resourceDictionary;
			resources["UiFontFamily"] = resourceDictionary["UiFontFamily"];
			SyncTabs();
		}
		async Task<object> VerifyActualXAsync(Button button, string text)
		{
			PathIcon icon = (button.Content as PathIcon) ?? throw new InvalidOperationException("Close content is not a vector PathIcon: " + text);
			RegionCheck(icon.Data != null && !icon.IsHitTestVisible, "tab close has vector geometry and button owns hit target: " + text);
			string selectedUiFont = ((Microsoft.UI.Xaml.Media.FontFamily)resources["UiFontFamily"]).Source;
			string actualButtonFont = button.FontFamily.Source;
			string[] actualTitleFonts = (from textBlock in TypographyVisuals(TabStrip).OfType<TextBlock>()
				where _book.Sessions.Any((TabSession session) => textBlock.Text == session.DisplayName)
				select textBlock.FontFamily.Source).Distinct().ToArray();
			RegionCheck(Math.Abs(button.ActualWidth - 20.0) < 0.1 && Math.Abs(button.ActualHeight - 20.0) < 0.1 && Math.Abs(icon.ActualWidth - 10.0) < 0.1 && Math.Abs(icon.ActualHeight - 10.0) < 0.1, "tab close keeps 20 DIP hit target and 10 DIP X: " + text);
			Windows.Foundation.Point origin = icon.TransformToVisual(button).TransformPoint(default);
			RegionCheck(Math.Abs(origin.X - 5.0) < 0.6 && Math.Abs(origin.Y - 5.0) < 0.6, "tab close vector X centered: " + text);
			RegionCheck(!string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)) && ToolTipService.GetToolTip(button) is string text2 && text2.Length > 0, "tab close accessible name and tooltip: " + text);
			RegionCheck(TypographyVisuals(icon).OfType<Microsoft.UI.Xaml.Shapes.Path>().ToArray().Any((Microsoft.UI.Xaml.Shapes.Path path) => path.Data != null && path.ActualWidth > 0.0 && path.ActualHeight > 0.0 && path.Fill is SolidColorBrush { Color: var color } && color.A > 0), "tab close live template has a visible filled path: " + text);
			RenderTargetBitmap bitmap = new RenderTargetBitmap();
			await bitmap.RenderAsync(icon);
			byte[] array4 = (await bitmap.GetPixelsAsync()).ToArray();
			int num4 = 0;
			int num5 = 0;
			int num6 = 0;
			for (int num7 = 0; num7 < bitmap.PixelHeight; num7++)
			{
				for (int num8 = 0; num8 < bitmap.PixelWidth; num8++)
				{
					if (array4[(num7 * bitmap.PixelWidth + num8) * 4 + 3] > 32)
					{
						num4++;
						double num9 = ((double)num8 + 0.5) / (double)bitmap.PixelWidth;
						double num10 = ((double)num7 + 0.5) / (double)bitmap.PixelHeight;
						if (Math.Min(Math.Abs(num9 - num10), Math.Abs(num9 + num10 - 1.0)) < 0.2)
						{
							num5++;
						}
						if (Math.Abs(num9 - 0.5) < 0.18 && Math.Abs(num10 - 0.5) < 0.18)
						{
							num6++;
						}
					}
				}
			}
			double num11 = (double)num4 / (double)(bitmap.PixelWidth * bitmap.PixelHeight);
			RegionCheck(num4 > 0 && num11 > 0.1 && num11 < 0.8 && num6 > 0 && (double)num5 >= (double)num4 * 0.8, $"tab close actual pixels form X: {text} size={bitmap.PixelWidth}x{bitmap.PixelHeight} ink={num4} diagonal={num5} center={num6}");
			return new
			{
				Description = text,
				ButtonWidth = button.ActualWidth,
				ButtonHeight = button.ActualHeight,
				IconWidth = icon.ActualWidth,
				IconHeight = icon.ActualHeight,
				X = origin.X,
				Y = origin.Y,
				SelectedUiFont = selectedUiFont,
				ActualButtonFont = actualButtonFont,
				ActualTitleFonts = actualTitleFonts,
				PixelWidth = bitmap.PixelWidth,
				PixelHeight = bitmap.PixelHeight,
				Ink = num4,
				DiagonalInk = num5,
				CenterInk = num6
			};
		}
	}

	private async Task VerifyThemePreferencesAsync()
	{
		int checks = 0;
		ViewerPreferences original = JsonSerializer.Deserialize<ViewerPreferences>(JsonSerializer.Serialize(_viewerPreferences));
		int originalTheme = CmbTheme.SelectedIndex;
		int originalBackdrop = CmbBackdrop.SelectedIndex;
		double originalWidth = SidePanelColumn.Width.Value;
		double originalThumbnail = _thumbSize;
		ElementTheme originalRequestedTheme = RootGrid.RequestedTheme;
		string personal = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LYPDF", "viewer-preferences.json");
		byte[] personalBefore = ReadExisting(personal);
		string personalFont = UiFonts.PreferencePath;
		byte[] personalFontBefore = ReadExisting(personalFont);
		string qa = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa");
		Directory.CreateDirectory(qa);
		string folder = System.IO.Path.Combine(qa, "theme-preferences", Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(folder);
		string preferences = System.IO.Path.Combine(folder, "viewer.json");
		string font = System.IO.Path.Combine(folder, "font.json");
		string automation = System.IO.Path.Combine(folder, "automation.json");
		List<object> roundtrips = new List<object>();
		try
		{
			Check(ToolbarProbeProcess, "probe is isolated from personal preference writes");
			Check(new ViewerPreferences().ThemeIndex == 2, "new preferences default to dark");
			string path = System.IO.Path.Combine(folder, "missing.json");
			Check(ViewerPreferences.Load(path).ThemeIndex == 2 && !File.Exists(path), "missing preferences default to dark without creating a file");
			(string, string)[] array = new (string, string)[5]
			{
				("malformed", "{ broken JSON"),
				("null", "null"),
				("missing-theme", "{\"PanelWidth\":460}"),
				("negative-theme", "{\"ThemeIndex\":-1,\"PanelWidth\":460}"),
				("large-theme", "{\"ThemeIndex\":4,\"PanelWidth\":460}")
			};
			for (int i = 0; i < array.Length; i++)
			{
				(string, string) tuple = array[i];
				string item = tuple.Item1;
				string item2 = tuple.Item2;
				string path2 = System.IO.Path.Combine(folder, item + ".json");
				File.WriteAllText(path2, item2);
				byte[] array2 = File.ReadAllBytes(path2);
				ViewerPreferences viewerPreferences = ViewerPreferences.Load(path2);
				Check(viewerPreferences.ThemeIndex == 2, item + " defaults to dark");
				Check(array2.SequenceEqual(File.ReadAllBytes(path2)), "loading never rewrites " + item);
				bool flag;
				switch (item)
				{
				case "missing-theme":
				case "negative-theme":
				case "large-theme":
					flag = true;
					break;
				default:
					flag = false;
					break;
				}
				if (flag)
				{
					Check(viewerPreferences.PanelWidth == 460.0, "theme normalization preserves other fields: " + item);
				}
			}
			for (int j = 0; j < 4; j++)
			{
				string path3 = System.IO.Path.Combine(folder, $"explicit-{j}.json");
				File.WriteAllText(path3, JsonSerializer.Serialize(new
				{
					ThemeIndex = j,
					PanelWidth = 460
				}));
				Check(ViewerPreferences.Load(path3).ThemeIndex == j, $"explicit stored theme {j} is retained");
			}
			_viewerPreferences.ThemeIndex = 3;
			_viewerPreferences.Save(preferences);
			ApplyThemeSelection(3);
			UiFonts.SavePreference(UiFonts.PreferSystem, font);
			AutomationConfigurationStore.Save(new AutomationConfiguration(), automation);
			for (int index = 0; index < 4; index++)
			{
				CmbTheme.SelectedIndex = index;
				Check(ApplyAndRememberThemeSelection(preferences), $"selector theme {index} saves to isolated store");
				await Settle();
				Check(ViewerPreferences.Load(preferences).ThemeIndex == index && _viewerPreferences.ThemeIndex == index, $"theme {index} survives preference reload");
				Check(RootGrid.RequestedTheme == ExpectedTheme(index), $"theme {index} applies the expected requested theme");
				Check(Unchanged(personal, personalBefore), "selector did not write personal settings");
				roundtrips.Add(new
				{
					Index = index,
					RequestedTheme = RootGrid.RequestedTheme.ToString()
				});
			}
			byte[] sameBytes = File.ReadAllBytes(preferences);
			DateTime lastWriteTimeUtc = new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);
			File.SetLastWriteTimeUtc(preferences, lastWriteTimeUtc);
			DateTime sameTimestamp = File.GetLastWriteTimeUtc(preferences);
			Check(ApplyAndRememberThemeSelection(preferences), "same selection succeeds");
			ApplyUiTheme();
			await Settle();
			Check(sameBytes.SequenceEqual(File.ReadAllBytes(preferences)) && File.GetLastWriteTimeUtc(preferences) == sameTimestamp, "same theme and display refresh perform no write");
			int savedIndex = _viewerPreferences.ThemeIndex;
			ApplyThemeSelection(2);
			ApplyAndRememberThemeSelection();
			await Settle();
			Check(_viewerPreferences.ThemeIndex == savedIndex && sameBytes.SequenceEqual(File.ReadAllBytes(preferences)) && Unchanged(personal, personalBefore), "self-test selection without injected path only changes display");
			ApplyThemeSelection(savedIndex);
			byte[] stagedPreferences = File.ReadAllBytes(preferences);
			byte[] stagedFont = File.ReadAllBytes(font);
			byte[] stagedAutomation = File.ReadAllBytes(automation);
			Task cancelling = ShowGeneralSettingsAsync(preferences, font, automation);
			await RegionWaitAsync(() => _settingsDialog?.IsLoaded ?? false, "theme defaults dialog opens");
			GeneralSettingsDialog dialog = _settingsDialog;
			dialog.SetValues(CurrentGeneralSettings(font) with
			{
				Theme = 1
			});
			InvokeRegionButton(ButtonIn(dialog, "SettingsDefaults"));
			Check(dialog.TryGetValues(out GeneralSettings values) && values.Theme == 2, "actual Restore Defaults stages dark theme");
			Check(stagedPreferences.SequenceEqual(File.ReadAllBytes(preferences)) && stagedFont.SequenceEqual(File.ReadAllBytes(font)) && stagedAutomation.SequenceEqual(File.ReadAllBytes(automation)), "Restore Defaults does not save early");
			await SaveTypographyImageAsync(dialog, "theme-defaults-dark-staged");
			InvokeRegionButton(ButtonIn(dialog, "CloseButton"));
			await cancelling;
			Check(CmbTheme.SelectedIndex == savedIndex && _viewerPreferences.ThemeIndex == savedIndex && stagedPreferences.SequenceEqual(File.ReadAllBytes(preferences)), "Cancel discards staged dark defaults");
			GeneralSettings target = CurrentGeneralSettings(font) with
			{
				Theme = 1
			};
			Task saving = ShowGeneralSettingsAsync(preferences, font, automation);
			await RegionWaitAsync(() => _settingsDialog?.IsLoaded ?? false, "isolated theme save dialog opens");
			_settingsDialog.SetValues(target);
			InvokeRegionButton(ButtonIn(_settingsDialog, "PrimaryButton"));
			await saving;
			await Settle();
			Check(ViewerPreferences.Load(preferences).ThemeIndex == 1 && CmbTheme.SelectedIndex == 1 && RootGrid.RequestedTheme == ElementTheme.Light, "settings Save persists and applies light theme");
			Check(Unchanged(personal, personalBefore), "settings transaction caused no second personal preference write");
			Task reopening = ShowGeneralSettingsAsync(preferences, font, automation);
			await RegionWaitAsync(() => _settingsDialog?.IsLoaded ?? false, "saved theme dialog reopens");
			Check(_settingsDialog.TryGetValues(out GeneralSettings values2) && values2.Theme == 1, "reopened settings retains saved theme");
			InvokeRegionButton(ButtonIn(_settingsDialog, "CloseButton"));
			await reopening;
			string text = System.IO.Path.Combine(folder, "not-a-directory");
			File.WriteAllText(text, "isolated write failure");
			int themeIndex = _viewerPreferences.ThemeIndex;
			byte[] array3 = File.ReadAllBytes(preferences);
			ApplyThemeSelection(2);
			Check(!ApplyAndRememberThemeSelection(System.IO.Path.Combine(text, "viewer.json")), "blocked selector save returns failure");
			Check(_viewerPreferences.ThemeIndex == themeIndex && CmbTheme.SelectedIndex == themeIndex && RootGrid.RequestedTheme == ExpectedTheme(themeIndex), "failed selector save restores memory and live theme");
			Check(array3.SequenceEqual(File.ReadAllBytes(preferences)) && Unchanged(personal, personalBefore), "theme rollback causes no second write");
			Check(Unchanged(personalFont, personalFontBefore), "theme-only changes do not touch the user's font preference");
			byte[] array4 = File.ReadAllBytes(font);
			GeneralSettings generalSettings = CurrentGeneralSettings(font);
			bool flag2 = false;
			try
			{
				SaveGeneralSettings(generalSettings with
				{
					Theme = 3
				}, preferences, System.IO.Path.Combine(text, "font.json"));
			}
			catch (IOException)
			{
				flag2 = true;
			}
			catch (UnauthorizedAccessException)
			{
				flag2 = true;
			}
			Check(flag2 && CurrentGeneralSettings(font) == generalSettings && array3.SequenceEqual(File.ReadAllBytes(preferences)), "font-store failure leaves theme transaction unchanged");
			ApplyThemeSelection(2);
			Check(ApplyAndRememberThemeSelection(preferences) && ViewerPreferences.Load(preferences).ThemeIndex == 2, "theme-only save remains independent of the blocked font store");
			Check(array4.SequenceEqual(File.ReadAllBytes(font)), "theme-only save leaves isolated font preference unchanged");
			Check(Unchanged(personal, personalBefore) && Unchanged(personalFont, personalFontBefore), "all tests preserve actual personal preference stores");
			File.WriteAllText(System.IO.Path.Combine(qa, "theme-preferences.json"), JsonSerializer.Serialize(new
			{
				Passed = true,
				Checks = checks,
				Language = UiText.CurrentLanguage,
				DefaultThemeIndex = 2,
				Roundtrips = roundtrips,
				StagedDefaults = true,
				CancelNoWrite = true,
				SettingsSaveReopen = true,
				FailureRollback = true,
				FontIndependent = true,
				PersonalPreferencesUnchanged = true,
				PersonalFontUnchanged = true,
				PersonalPreferencesSha256 = ((personalBefore == null) ? null : Convert.ToHexString(SHA256.HashData(personalBefore)))
			}));
			_stLog.Add($"THEME_PREFERENCES_OK checks={checks} language={UiText.CurrentLanguage} darkDefault+missingMalformedOutOfRange+explicit0to3+selectorRoundtrip+noDuplicateWrites+defaultsCancel+settingsSaveReopen+rollback+fontIndependent+personalStoresUnchanged");
		}
		finally
		{
			GeneralSettingsDialog settingsDialog = _settingsDialog;
			if ((object)settingsDialog != null && settingsDialog.IsLoaded)
			{
				_settingsDialog.Hide();
			}
			_viewerPreferences.ThemeIndex = original.ThemeIndex;
			_viewerPreferences.BackdropIndex = original.BackdropIndex;
			_viewerPreferences.PanelWidth = original.PanelWidth;
			_viewerPreferences.ThumbnailSize = original.ThumbnailSize;
			_viewerPreferences.UiLanguage = original.UiLanguage;
			ApplyThemeSelection(originalTheme);
			CmbBackdrop.SelectedIndex = originalBackdrop;
			SetPanelWidth(originalWidth);
			_thumbSize = originalThumbnail;
			UpdateThumbnailDimensions();
			RootGrid.RequestedTheme = originalRequestedTheme;
			Check(Unchanged(personal, personalBefore) && Unchanged(personalFont, personalFontBefore), "cleanup performs no personal preference write");
		}
		static Button ButtonIn(ContentDialog root, string name)
		{
			return TypographyVisuals(root).OfType<Button>().Single((Button button) => button.Name == name);
		}
		void Check(bool ok, string reason)
		{
			RegionCheck(ok, "theme preferences: " + reason);
			checks++;
		}
		static ElementTheme ExpectedTheme(int num)
		{
			bool flag3;
			switch (num)
			{
			case 1:
				return ElementTheme.Light;
			case 2:
			case 3:
				flag3 = true;
				break;
			default:
				flag3 = false;
				break;
			}
			return flag3 ? ElementTheme.Dark : ElementTheme.Default;
		}
		static byte[]? ReadExisting(string path4)
		{
			if (!File.Exists(path4))
			{
				return null;
			}
			return File.ReadAllBytes(path4);
		}
		async Task Settle()
		{
			RootGrid.UpdateLayout();
			await Task.Delay(100);
			RootGrid.UpdateLayout();
		}
		static bool Unchanged(string path4, byte[]? before)
		{
			if (before != null)
			{
				if (File.Exists(path4))
				{
					return before.SequenceEqual(File.ReadAllBytes(path4));
				}
				return false;
			}
			return !File.Exists(path4);
		}
	}

	private async Task VerifyThumbnailClipboardAsync()
	{
		string fixture = _doc.FilePath;
		byte[] sourceHash = SHA256.HashData(File.ReadAllBytes(fixture));
		string qa = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa", "thumbnail-clipboard");
		Directory.CreateDirectory(qa);
		string text = System.IO.Path.Combine(qa, "source.pdf");
		string target = System.IO.Path.Combine(qa, "target.pdf");
		File.Copy(fixture, text, overwrite: true);
		File.Copy(fixture, target, overwrite: true);
		int checks = 0;
		_copiedThumbnailPages = null;
		Check(await OpenPdfAsync(text), "open source copy");
		SelectPanelTab(0);
		TabSession from = _s;
		Check(from.Doc.PageCount >= 3, "fixture supports noncontiguous selection");
		int[] sourceRotations = new int[2]
		{
			from.Doc.GetPageRotation(0),
			from.Doc.GetPageRotation(2)
		};
		(double Width, double Height)[] sourceSizes = new (double, double)[2]
		{
			from.Doc.GetPageSize(0),
			from.Doc.GetPageSize(2)
		};
		using (await PdfiumGate.EnterAsync())
		{
			from.PendingBookmarks = (from b in @from.Doc.GetBookmarksTree()
				select b.Clone()).ToList();
		}
		Check(from.PendingBookmarks.Count == 1, "source has one precise bookmark");
		from.PendingBookmarks[0].Title = "Source-only bookmark";
		from.AnnotsByPage[0] = new List<AnnotSpec>(1)
		{
			new AnnotSpec
			{
				Id = "copy-annotation-source",
				Type = "rect",
				Pts = new List<PdfPoint>(2)
				{
					new PdfPoint(30.0, 40.0),
					new PdfPoint(100.0, 90.0)
				},
				Note = "unsaved before copy"
			}
		};
		RestoreThumbnailSelection(from, new int[2] { 0, 2 });
		MenuFlyout copyMenu = BuildThumbnailContextMenu(from, 2);
		MenuFlyoutItem copyItem = copyMenu.Items.OfType<MenuFlyoutItem>().Single((MenuFlyoutItem i) => i.Text == UiText.L("复制页面"));
		copyMenu.ShowAt(ThumbList);
		try
		{
			await RegionWaitAsync(() => copyItem.IsLoaded, "copy menu visible");
			((IInvokeProvider)new MenuFlyoutItemAutomationPeer(copyItem).GetPattern(PatternInterface.Invoke)).Invoke();
			await RegionWaitAsync(() => _copiedThumbnailPages != null && !_pageEditInFlight, "copy menu completed");
		}
		finally
		{
			copyMenu.Hide();
		}
		Check(_copiedThumbnailPages.Pages.SequenceEqual(new int[2] { 0, 2 }), "copied selected pages in page order");
		from.AnnotsByPage[0][0].Note = "changed after copy";
		Check(await OpenPdfAsync(target), "open target copy");
		TabSession to = _s;
		int originalCount = to.Doc.PageCount;
		OutlineItem originalBookmark;
		using (await PdfiumGate.EnterAsync())
		{
			originalBookmark = to.Doc.GetBookmarksTree().Single().Clone();
		}
		int value;
		if (originalBookmark.Title == "Original styled bookmark" && originalBookmark.Page == 2)
		{
			BookmarkDestination? destination = originalBookmark.Destination;
			value = ((destination != null && destination.View == BookmarkView.XYZ) ? 1 : 0);
		}
		else
		{
			value = 0;
		}
		Check((byte)value != 0, "fixture includes styled precise target bookmark");
		await CloseSessionAsync(from, activateAfter: false, force: true);
		Check(from.Doc == null && _s == to, "source closed; target remains active");
		MenuFlyout pasteMenu = BuildThumbnailContextMenu(to, 0);
		MenuFlyoutItem pasteItem = pasteMenu.Items.OfType<MenuFlyoutItem>().Single((MenuFlyoutItem i) => i.Text == UiText.L("在此页之前粘贴页面"));
		PdfDocument originalDocument = to.Doc;
		pasteMenu.ShowAt(ThumbList);
		try
		{
			await RegionWaitAsync(() => pasteItem.IsLoaded, "paste menu visible");
			((IInvokeProvider)new MenuFlyoutItemAutomationPeer(pasteItem).GetPattern(PatternInterface.Invoke)).Invoke();
			await RegionWaitAsync(() => !_pageEditInFlight && originalDocument != to.Doc, "paste menu completed: " + TxtStatus.Text);
		}
		finally
		{
			pasteMenu.Hide();
		}
		Check(to.Doc.PageCount == originalCount + 2, "pastes both pages");
		using (await PdfiumGate.EnterAsync())
		{
			CheckTargetBookmark(to.Doc, "pasted document");
		}
		for (int num = 0; num < 2; num++)
		{
			Check(to.Doc.GetPageRotation(num) == sourceRotations[num], "copied rotation " + num);
			(double, double) pageSize = to.Doc.GetPageSize(num);
			Check(Math.Abs(pageSize.Item1 - sourceSizes[num].Width) < 0.01 && Math.Abs(pageSize.Item2 - sourceSizes[num].Height) < 0.01, "copied dimensions " + num);
		}
		AnnotSpec pasted = to.AnnotsByPage[0].Single((AnnotSpec a) => a.Note == "unsaved before copy");
		Check(pasted.Id != "copy-annotation-source", "unsaved copy captured at copy time with independent annotation ID");
		Check(to.Undo.IsDirty, "paste marks target dirty");
		await to.Undo.UndoAsync();
		Check(to.Doc.PageCount == originalCount, "undo removes pasted pages");
		await to.Undo.RedoAsync();
		Check(to.Doc.PageCount == originalCount + 2, "redo restores pasted pages");
		Check(await CopyThumbnailPagesAsync(to, new int[1]), "copy a page of the target itself");
		Check(await PasteThumbnailPagesAsync(to, to.Doc.PageCount), "paste into the same document");
		AnnotSpec annotSpec = to.AnnotsByPage[to.Doc.PageCount - 1].Single((AnnotSpec a) => a.Note == "unsaved before copy");
		Check(annotSpec.Id != pasted.Id && to.AnnotsByPage[0].Any((AnnotSpec a) => a.Id == pasted.Id), "same-document paste creates an independent annotation");
		await to.Undo.UndoAsync();
		Check(to.Doc.PageCount == originalCount + 2, "undo same-document paste preserves earlier copied pages");
		Check(await SaveCurrentPdfAsync(), "save pasted pages");
		using (await PdfiumGate.EnterAsync())
		{
			using PdfDocument pdfDocument = new PdfDocument(target);
			Check(pdfDocument.PageCount == originalCount + 2, "saved PDF reopens with both pages");
			Check(AnnotPdfReader.Read(pdfDocument)[0].Any((AnnotSpec a) => a.Note == "unsaved before copy"), "saved PDF contains copied unsaved annotation");
			CheckTargetBookmark(pdfDocument, "saved document");
		}
		string[] array = new string[2] { "layers", "form" };
		foreach (string kind in array)
		{
			string path = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(fixture), "external-" + kind + ".pdf");
			if (File.Exists(path))
			{
				_copiedThumbnailPages = new CopiedThumbnailPages(File.ReadAllBytes(path), new int[1]);
				PdfDocument unchanged = to.Doc;
				int undo = to.Undo.UndoCount;
				Check(!(await PasteThumbnailPagesAsync(to, 0)) && to.Doc == unchanged && to.Undo.UndoCount == undo, "unsupported " + kind + " source rejected without edit");
				string value2 = ((kind == "layers") ? UiText.L("源 PDF 含可选内容图层，当前插页尚不支持无损迁移其图层配置。请先使用确认过外观的无图层副本。") : UiText.L("源页含交互表单或签名域，不能无损插入；请先准备静态副本。"));
				Check(TxtStatus.Text.Contains(value2), "unsupported " + kind + " reason shown");
			}
		}
		Check(sourceHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(fixture))), "original fixture unchanged");
		_copiedThumbnailPages = null;
		File.WriteAllText(System.IO.Path.Combine(qa, "validation.json"), JsonSerializer.Serialize(new
		{
			Passed = true,
			Checks = checks,
			OriginalSha256 = Convert.ToHexString(sourceHash),
			SourceClosed = true,
			Noncontiguous = true,
			Output = System.IO.Path.GetFileName(target)
		}));
		_stLog.Add($"THUMBNAIL_CLIPBOARD_OK checks={checks} menu+snapshot+multiple+sourceClosed+undoRedo+saved");
		void Check(bool ok, string name)
		{
			RegionCheck(ok, name);
			checks++;
		}
		void CheckTargetBookmark(PdfDocument doc, string stage)
		{
			List<OutlineItem> list = ((IEnumerable<PdfDocument.PdfBookmark>)doc.GetBookmarksTree()).Select((Func<PdfDocument.PdfBookmark, OutlineItem>)((PdfDocument.PdfBookmark b) => b)).ToList();
			Check(list.Count == 1 && list[0].Title == originalBookmark.Title, stage + " keeps only target bookmark; no source bookmark");
			OutlineItem outlineItem = list.Single();
			Check(outlineItem.Page == originalBookmark.Page + 2, stage + " bookmark follows original page after front insertion");
			Check(outlineItem.StyleFlags == originalBookmark.StyleFlags && outlineItem.Color != null && originalBookmark.Color != null && outlineItem.Color.SequenceEqual(originalBookmark.Color), stage + " bookmark style and color preserved");
			BookmarkDestination destination2 = originalBookmark.Destination;
			BookmarkDestination destination3 = outlineItem.Destination;
			Check(destination2 != null && destination3 != null && destination3.View == destination2.View && destination3.X == destination2.X && destination3.Y == destination2.Y && destination3.Zoom == destination2.Zoom, stage + " bookmark precise view preserved");
		}
	}

	private async Task VerifyThumbnailSelectionFixAsync()
	{
		string fixture = _doc.FilePath;
		byte[] sourceHash = SHA256.HashData(File.ReadAllBytes(fixture));
		string qa = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa", "thumbnail-selection");
		Directory.CreateDirectory(qa);
		string working = System.IO.Path.Combine(qa, "rotated-pages.pdf");
		File.Copy(fixture, working, overwrite: true);
		RegionCheck(await OpenPdfAsync(working), "open isolated rotation fixture");
		SelectPanelTab(0);
		await LoadBookmarksForDocAsync();
		TabSession session = _s;
		int checks = 0;
		Check(_doc.PageCount == 4, "rotation fixture has four pages");
		int[] expected = Enumerable.Range(0, 4).Select(_doc.GetPageRotation).ToArray();
		string[] labels = Enumerable.Range(0, 4).Select(_doc.GetPageLabel).ToArray();
		(double Width, double Height)[] originalSizes = Enumerable.Range(0, 4).Select(_doc.GetPageSize).ToArray();
		int[] initial = expected.ToArray();
		Check(initial.SequenceEqual(new int[4] { 0, 1, 2, 3 }), "fixture covers all document rotations");
		using (await PdfiumGate.EnterAsync())
		{
			session.PendingBookmarks = ((IEnumerable<PdfDocument.PdfBookmark>)_doc.GetBookmarksTree()).Select((Func<PdfDocument.PdfBookmark, OutlineItem>)((PdfDocument.PdfBookmark b) => b)).ToList();
		}
		Check(session.PendingBookmarks.Count == 1, "fixture precise bookmark");
		session.PendingBookmarks[0].Title = "Pending rotation bookmark";
		for (int num = 0; num < 4; num++)
		{
			session.AnnotsByPage[num] = new List<AnnotSpec>(1)
			{
				new AnnotSpec
				{
					Id = $"rotation-annotation-{num}",
					Type = "rect",
					Pts = new List<PdfPoint>(2)
					{
						new PdfPoint(35.0, 55.0),
						new PdfPoint(145.0, 120.0)
					},
					Note = $"Unsaved page {num + 1}"
				}
			};
		}
		SetRotation(90);
		int originalView = session.Rotation;
		GoToPage(0);
		_thumbSuppress = true;
		try
		{
			ThumbList.SelectAll();
		}
		finally
		{
			_thumbSuppress = false;
		}
		Check(Selection().SequenceEqual(new int[4] { 0, 1, 2, 3 }), "actual thumbnail SelectAll");
		int undo = session.Undo.UndoCount;
		await InvokeMenu(2, 0);
		expected = initial.Select((int r) => (r + 1) % 4).ToArray();
		CheckRotations("all selected pages clockwise");
		Check(session.Undo.UndoCount == undo + 1, "one undo entry for entire selection");
		Check(Selection().Length == 4, "all selection survives refresh");
		await session.Undo.UndoAsync();
		expected = initial.ToArray();
		CheckRotations("one undo restores every page");
		Check(Selection().Length == 4, "undo restores all selection");
		await session.Undo.RedoAsync();
		expected = initial.Select((int r) => (r + 1) % 4).ToArray();
		CheckRotations("one redo reapplies every page");
		await InvokeMenu(1, 0);
		expected = expected.Select((int r) => (r + 1) % 4).ToArray();
		CheckRotations("consecutive clockwise preserves selection");
		Check(Selection().Length == 4, "consecutive selection remains all");
		GoToPage(0);
		Select(new int[2] { 0, 2 });
		await InvokeMenu(2, 1);
		int[] array = new int[2] { 0, 2 };
		foreach (int num3 in array)
		{
			expected[num3] = (expected[num3] + 3) % 4;
		}
		CheckRotations("noncontiguous selection counterclockwise");
		Check(Selection().SequenceEqual(new int[2] { 0, 2 }), "partial selection survives refresh");
		int[] beforeSingle = expected.ToArray();
		await InvokeMenu(1, 2);
		expected[1] = (expected[1] + 2) % 4;
		CheckRotations("unselected context rotates only clicked page 180");
		Check(Selection().SequenceEqual(new int[1] { 1 }), "unselected context displays its target selection");
		await session.Undo.UndoAsync();
		expected = beforeSingle.ToArray();
		CheckRotations("single context undo");
		Check(Selection().SequenceEqual(new int[2] { 0, 2 }), "undo restores previous partial selection");
		await session.Undo.RedoAsync();
		expected[1] = (expected[1] + 2) % 4;
		CheckRotations("single context redo");
		Select(new int[4] { 0, 1, 2, 3 });
		await InvokeMenu(0, 0, () =>
		{
			Select(new int[1] { 1 });
		});
		expected = expected.Select((int r) => (r + 1) % 4).ToArray();
		CheckRotations("menu keeps selection captured when created");
		Check(Selection().Length == 4, "captured selection restored after apply");
		undo = session.Undo.UndoCount;
		bool flag = !(await RotateThumbnailPagesAsync(Array.Empty<int>(), 1));
		if (flag)
		{
			flag = !(await RotateThumbnailPagesAsync(new int[1], 0));
		}
		bool flag2 = flag;
		if (flag2)
		{
			flag2 = !(await RotateThumbnailPagesAsync(new int[1] { 4 }, 1));
		}
		Check(flag2, "empty zero and invalid rotation rejected");
		Check(session.Undo.UndoCount == undo, "invalid rotation has no undo entry");
		MenuFlyout stale = BuildThumbnailContextMenu(session, 0);
		await session.Undo.UndoAsync();
		expected = expected.Select((int r) => (r + 3) % 4).ToArray();
		PdfDocument stable = _doc;
		undo = session.Undo.UndoCount;
		MenuFlyoutItem staleItem = stale.Items.OfType<MenuFlyoutItem>().First();
		stale.ShowAt(ThumbList);
		try
		{
			await RegionWaitAsync(() => staleItem.IsLoaded, "stale menu visible");
			((IInvokeProvider)new MenuFlyoutItemAutomationPeer(staleItem).GetPattern(PatternInterface.Invoke)).Invoke();
			await Task.Delay(80);
			Check(stable == _doc && session.Undo.UndoCount == undo && !_pageEditInFlight, "stale document menu rejected");
		}
		finally
		{
			stale.Hide();
		}
		CheckRotations("stale menu leaves document unchanged");
		Check(await SaveCurrentPdfAsync(), "save selected rotations with annotations and bookmark");
		using (await PdfiumGate.EnterAsync())
		{
			using PdfDocument pdfDocument = new PdfDocument(working);
			Check(Enumerable.Range(0, 4).Select(pdfDocument.GetPageRotation).SequenceEqual(expected), "saved rotations reopen");
			Check(Enumerable.Range(0, 4).Select(pdfDocument.GetPageLabel).SequenceEqual(labels), "saved page labels unchanged");
			Check(AnnotPdfReader.Read(pdfDocument).Values.Sum((List<AnnotSpec> a) => a.Count) == 4, "saved annotations retained");
			PdfDocument.PdfBookmark pdfBookmark = pdfDocument.GetBookmarksTree().Single();
			int ok;
			if (pdfBookmark.Title == "Pending rotation bookmark" && pdfBookmark.Page == 2)
			{
				BookmarkDestination? destination = pdfBookmark.Destination;
				ok = ((destination != null && destination.View == BookmarkView.XYZ) ? 1 : 0);
			}
			else
			{
				ok = 0;
			}
			Check((byte)ok != 0, "saved precise bookmark retained");
		}
		Check(sourceHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(fixture))), "original fixture unchanged");
		File.WriteAllText(System.IO.Path.Combine(qa, "thumbnail-rotation.json"), JsonSerializer.Serialize(new
		{
			Passed = true,
			Checks = checks,
			SourceSha256 = Convert.ToHexString(sourceHash),
			InitialRotations = initial,
			ExpectedRotations = expected,
			Labels = labels,
			Output = System.IO.Path.GetFileName(working),
			Annotations = 4
		}));
		_stLog.Add($"THUMB_SELECTION_ROTATION_OK checks={checks} all+partial+context+captured+undoRedo+saveReopen+dimensions+annotations+bookmark");
		await VerifyTabCloseIconAsync(working, qa);
		void Check(bool ok2, string label)
		{
			RegionCheck(ok2, label);
			checks++;
		}
		void CheckRotations(string label)
		{
			Check(Enumerable.Range(0, 4).Select(_doc.GetPageRotation).SequenceEqual(expected), label);
			Check(session.Rotation == originalView, "view rotation unchanged");
			Check(session.AnnotsByPage.Values.Sum((List<AnnotSpec> a) => a.Count) == 4, "unsaved annotations preserved");
			List<OutlineItem> pendingBookmarks = session.PendingBookmarks;
			Check(pendingBookmarks != null && pendingBookmarks.Count == 1 && session.PendingBookmarks[0].Title == "Pending rotation bookmark", "pending bookmark preserved");
			for (int num4 = 0; num4 < 4; num4++)
			{
				(double, double) pageSize = _doc.GetPageSize(num4);
				(double, double) tuple = originalSizes[num4];
				bool flag3 = expected[num4] % 2 != initial[num4] % 2;
				var (num5, _) = pageSize;
				double num6;
				if (!flag3)
				{
					(num6, _) = tuple;
				}
				else
				{
					num6 = tuple.Item2;
				}
				int ok2;
				if (Math.Abs(num5 - num6) < 0.01)
				{
					double item = pageSize.Item2;
					double num7;
					if (flag3)
					{
						(num7, _) = tuple;
					}
					else
					{
						num7 = tuple.Item2;
					}
					ok2 = ((Math.Abs(item - num7) < 0.01) ? 1 : 0);
				}
				else
				{
					ok2 = 0;
				}
				Check((byte)ok2 != 0, $"rotated page {num4 + 1} display size");
			}
		}
		async Task InvokeMenu(int context, int itemIndex, Action? afterCreate = null)
		{
			PdfDocument before = _doc;
			MenuFlyout menu = BuildThumbnailContextMenu(session, context);
			afterCreate?.Invoke();
			MenuFlyoutItem item = menu.Items.OfType<MenuFlyoutItem>().ElementAt(itemIndex);
			menu.ShowAt(ThumbList);
			try
			{
				await RegionWaitAsync(() => item.IsLoaded, "rotation menu visible");
				((IInvokeProvider)new MenuFlyoutItemAutomationPeer(item).GetPattern(PatternInterface.Invoke)).Invoke();
				await RegionWaitAsync(() => !_pageEditInFlight && before != _doc, "rotation menu completed: " + TxtStatus.Text);
			}
			finally
			{
				menu.Hide();
			}
		}
		void Select(params int[] pages)
		{
			RestoreThumbnailSelection(session, pages);
		}
		int[] Selection()
		{
			return (from t in ThumbList.SelectedItems.OfType<ThumbItem>()
				select t.Page).Order().ToArray();
		}
	}
}
