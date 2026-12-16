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
	private async Task VerifyAciColorsAsync()
	{
		await RegionWaitAsync(() => _doc != null && PageImage.Source != null, "ACI fixture ready");
		string filePath = _doc.FilePath;
		string qa = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa");
		int key;
		foreach (KeyValuePair<int, uint> item in JsonSerializer.Deserialize<Dictionary<int, uint>>(File.ReadAllText(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(filePath), "cad-reference.json"))))
		{
			item.Deconstruct(out key, out var value);
			int num = key;
			uint num2 = value;
			RegionCheck(AciPalette.GetRgb(num) == num2, $"CAD screenshot reference ACI {num}: actual={AciPalette.GetRgb(num):X6} expected={num2:X6}");
		}
		_stLog.Add("ACI_REFERENCE_OK all240ChromaticCellsMatchUserCadScreenshot+basicColors+250to255Gray");
		ElementTheme[] array = new ElementTheme[2]
		{
			ElementTheme.Light,
			ElementTheme.Dark
		};
		int? selectedIndex;
		for (int num3 = 0; num3 < array.Length; num3++)
		{
			ElementTheme theme = array[num3];
			RootGrid.RequestedTheme = theme;
			RgbColorDialog dialog = new RgbColorDialog(4279383126u);
			Task<ContentDialogResult> pending = DialogHost.ShowAsync(dialog, RootGrid);
			await RegionWaitAsync(() => dialog.IsLoaded, "CAD color dialog loaded");
			ColorEditor editor = dialog.TestEditor;
			AciColorGrid aciGrid = editor.AciGrid;
			RootGrid.UpdateLayout();
			RegionCheck(aciGrid.PaletteCells.Count == 255 && editor.Value == 4279383126u && !aciGrid.SelectedIndex.HasValue, "RGB restored without nearest-ACI quantization");
			using (IEnumerator<KeyValuePair<int, (Button, int, int)>> enumerator2 = aciGrid.PaletteCells.GetEnumerator())
			{
				int ok;
				int num4;
				for (; enumerator2.MoveNext(); RegionCheck((byte)ok != 0, "ACI swatch index " + num4))
				{
					enumerator2.Current.Deconstruct(out key, out var value2);
					num4 = key;
					(Button, int, int) tuple = value2;
					RegionCheck(tuple.Item1.ActualWidth >= 16.0 && tuple.Item1.ActualHeight >= 12.0, "ACI cell visible " + num4);
					InvokeRegionButton(tuple.Item1);
					if (editor.Value == (0xFF000000u | AciPalette.GetRgb(num4)))
					{
						selectedIndex = aciGrid.SelectedIndex;
						key = num4;
						if (selectedIndex == key)
						{
							ok = (editor.IsValid ? 1 : 0);
							continue;
						}
					}
					ok = 0;
				}
			}
			aciGrid.SetIndexText("250");
			RegionCheck(editor.Value == 4281545523u && editor.HexText == "#333333" && editor.TryCommit(), "ACI numeric input sync");
			string[] array2 = new string[4] { "0", "256", "999", "" };
			for (key = 0; key < array2.Length; key++)
			{
				string text = array2[key];
				uint value3 = editor.Value;
				aciGrid.SetIndexText(text);
				RegionCheck(!editor.IsValid && !editor.TryCommit() && editor.Value == value3, "invalid ACI must not apply " + text);
			}
			aciGrid.SetIndexText("255");
			RegionCheck(editor.Value == uint.MaxValue && editor.TryCommit(), "white is a real color");
			editor.SelectAci(10);
			RegionCheck(aciGrid.SelectedIndex == 10, "duplicate red retains explicit ACI 10");
			editor.SelectAci(250);
			await SaveTypographyImageAsync(dialog, "aci-picker-" + theme);
			editor.SelectTrueColor(trueColor: true);
			editor.SetHex("#2468AC");
			RegionCheck(editor.TryCommit() && editor.Value == 4280576172u, "true color exact hex retained");
			editor.SetTextInputs("7", "8", "9");
			RegionCheck(editor.TryCommit() && editor.Value == 4278650889u, "RGB channels retained");
			await SaveTypographyImageAsync(dialog, "true-color-" + theme);
			dialog.Hide();
			await pending;
		}
		_stLog.Add("ACI_EDITOR_OK 255buttons+numeric+invalidGuard+duplicateIndices+RGBHEX+twoThemes+cancel");
		TabSession owner = _s;
		MainWindow mainWindow = this;
		selectedIndex = 3;
		Task processing = mainWindow.ColorProcessAsync(null, null, selectedIndex);
		await RegionWaitAsync(() =>
		{
			ContentDialog colorDialog = _colorDialog;
			return colorDialog is ColorProcessDialog colorProcessDialog && colorDialog.IsLoaded && colorProcessDialog.HasPreview;
		}, "uniform color preview");
		ColorProcessDialog color = (ColorProcessDialog)_colorDialog;
		color.TestTargetEditor.AciGrid.SetIndexText("256");
		RegionCheck(!color.IsPrimaryButtonEnabled, "invalid ACI disables processing without callback recursion");
		color.TestTargetEditor.SelectAci(250);
		await RegionWaitAsync(() => color.PreviewStatus.StartsWith("第 "), "ACI 250 processing preview");
		RegionCheck(color.TryBuildOptions(out ColorProcessingOptions options, out List<int> _, out string _) && options.Rules.Single().TargetHex == "#333333", "uniform target uses exact ACI RGB");
		await SaveTypographyImageAsync(color, "aci-color-processing");
		InvokeRegionButton(TypographyVisuals(color).OfType<Button>().Single((Button b) => b.Name == "PrimaryButton"));
		await processing;
		RegionCheck(LastColorSummary.StartsWith("OK"), "uniform ACI apply " + LastColorSummary);
		using (await PdfiumGate.EnterAsync())
		{
			AtomicFile.Write(System.IO.Path.Combine(qa, "aci250-uniform.pdf"), SnapshotBytes(_doc));
			byte[] pixels = _doc.RenderThumbnail(0, 500).Pixels;
			bool ok2 = false;
			for (int num5 = 0; num5 < pixels.Length; num5 += 4)
			{
				if (pixels[num5] == 51 && pixels[num5 + 1] == 51 && pixels[num5 + 2] == 51)
				{
					ok2 = true;
					break;
				}
			}
			RegionCheck(ok2, "processed PDF contains exact ACI250 pixels");
		}
		await owner.Undo.UndoAsync();
		AnnotSpec spec = new AnnotSpec
		{
			Type = "rect",
			Pts = new List<PdfPoint>(2)
			{
				new PdfPoint(100.0, 100.0),
				new PdfPoint(200.0, 180.0)
			},
			Color = 4279383126u,
			FillColor = 4293980400u
		};
		CommitSpec(spec);
		SelectAnnot(spec);
		PropLineColor.SelectedItem = PropLineColor.Items.OfType<ComboBoxItem>().Single((ComboBoxItem i) => i.Tag is uint num6 && num6 == uint.MaxValue);
		RegionCheck(spec.Color == uint.MaxValue && !DialogHost.IsOpen, "ACI255 white must not open custom dialog");
		PropFillColor.SelectedItem = PropFillColor.Items.OfType<ComboBoxItem>().Single((ComboBoxItem i) => i.Tag is uint num6 && num6 == uint.MaxValue);
		RegionCheck(spec.FillColor == uint.MaxValue, "white fill separate from no fill");
		PropLineColor.SelectedItem = PropLineColor.Items.OfType<ComboBoxItem>().Single((ComboBoxItem i) => i.Tag is uint num6 && num6 == 33554431);
		await RegionWaitAsync(() => _propertyColorDialog?.IsLoaded ?? false, "annotation CAD picker");
		RgbColorDialog? propertyColorDialog = _propertyColorDialog;
		propertyColorDialog.TestEditor.SelectAci(22);
		InvokeRegionButton(TypographyVisuals(propertyColorDialog).OfType<Button>().Single((Button b) => b.Name == "PrimaryButton"));
		await RegionWaitAsync(() => !DialogHost.IsOpen && spec.Color == (0xFF000000u | AciPalette.GetRgb(22)), "ACI annotation property apply");
		_stLog.Add("ACI_PROCESSING_PROPS_OK uniformApply+actualPDFPixels+undo+whiteSentinelFixed+propertyDialog");
		OverlayCompareStore store = new OverlayCompareStore(System.IO.Path.Combine(qa, "aci-compare.json"));
		Task comparison = ShowOverlaySettingsAndEnterAsync(store);
		await RegionWaitAsync(() => _overlaySettingsDialog?.IsLoaded ?? false, "compare CAD selectors");
		OverlaySettingsDialog overlay = _overlaySettingsDialog;
		(string, int)[] array3 = new (string, int)[2]
		{
			("BtnColorA", 14),
			("BtnColorB", 94)
		};
		for (int num3 = 0; num3 < array3.Length; num3++)
		{
			(string, int) tuple2 = array3[num3];
			string name = tuple2.Item1;
			int index = tuple2.Item2;
			Button button = TypographyVisuals(overlay).OfType<Button>().Single((Button b) => b.Name == name);
			Flyout flyout = (Flyout)button.Flyout;
			flyout.ShowAt(button);
			await Task.Delay(80);
			((ColorEditor)flyout.Content).SelectAci(index);
			await SaveTypographyImageAsync((FrameworkElement)flyout.Content, "aci-compare-" + name);
			flyout.Hide();
			await Task.Delay(80);
		}
		RegionCheck(overlay.ColorA == 4288217088u && overlay.ColorB == 4278229248u, "comparison A B ACI colors");
		overlay.Hide();
		await comparison;
		RegionCheck(!_overlayOn, "cancel comparison preserves viewer mode");
		_stLog.Add("ACI_COMPARISON_OK sharedCADPicker+base+compare+cancel");
	}

	private async Task VerifyAnnotationEditingWorkflowAsync()
	{
		GoToPage(0);
		SetAnnotTool(null);
		PdfDocument doc = _doc;
		TabSession session = _s;
		int count = AnnotsHere.Count;
		AnnotSpec text = new AnnotSpec
		{
			Type = "text",
			Pts = new List<PdfPoint>
			{
				new PdfPoint(80.0, 350.0),
				new PdfPoint(260.0, 390.0)
			},
			Text = "原文本",
			TextBoxWidth = 180.0
		};
		CommitSpec(text);
		BeginInlineText(text);
		RootGrid.UpdateLayout();
		await Task.Delay(25);
		Check(_inlineTextExisting && GetInlineText() == "原文本", "已有文本打开编辑器");
		SetInlineText("已修改中文\nEditable text");
		FinishInlineText();
		Check(AnnotsHere.Count == count + 1 && text.Text.Contains("已修改中文"), "编辑不能新增重复批注");
		UndoAnnot();
		Check(text.Text == "原文本", "内容修改撤销");
		RedoAnnot();
		Check(text.Text.Contains("已修改中文"), "内容修改重做");
		string installedFont = FormattedTextOutlineProvider.InstalledName("Microsoft YaHei");
		SelectAnnot(text);
		PropTextFont.SelectedItem = installedFont;
		PropTextSize.Value = 24.0;
		int ok;
		if (text.FontFamily == installedFont && text.FontSize == 24.0)
		{
			List<List<PdfPoint>> textOutline = text.TextOutline;
			ok = ((textOutline != null && textOutline.Count > 0) ? 1 : 0);
		}
		else
		{
			ok = 0;
		}
		Check((byte)ok != 0, "字体/字号重新生成外观");
		UndoAnnot();
		Check(text.FontSize == 14.0, "字号修改撤销");
		RedoAnnot();
		Check(text.FontSize == 24.0, "字号修改重做");
		Check(BtnCopy.Visibility == Visibility.Collapsed && RootGrid.AllowDrop, "复制按钮及文件拖入入口");
		await EnsureTextSnapshotAsync();
		TxtFind.Text = "O";
		DoFind();
		Check(_findHits.Count >= 2, "查找夹具必须有重复字符");
		int hits = _findHits.Count;
		await NavigateFindAsync(1);
		Check(_findIndex == 1 && TxtFindHits.Text == $"2/{hits}", "下一处定位");
		await NavigateFindAsync(-1);
		Check(_findIndex == 0, "上一处定位");
		await NavigateFindAsync(-1);
		Check(_findIndex == hits - 1, "查找循环定位");
		SetFindHits(null);
		SetAnnotTool("stamp");
		UpdateStampGhost(new PdfPoint(320.0, 350.0));
		RootGrid.UpdateLayout();
		Check(_stampGhost != null && StampGhostLayer.Children.Count > 0 && Math.Abs(_stampGhost.StampBox.X + _stampGhost.StampBox.Width / 2.0 - 320.0) < 0.01 && StampGhostLayer.ActualWidth > 0.0, "居中跟随预览");
		await Task.Delay(25);
		RenderTargetBitmap ghostBitmap = new RenderTargetBitmap();
		await ghostBitmap.RenderAsync(StampGhostLayer, 400, 533);
		Check((await ghostBitmap.GetPixelsAsync()).ToArray().Where((byte _, int i) => i % 4 == 3).Any((byte a) => a > 0), "图章幽灵必须实际可见");
		SetAnnotTool(null);
		string evidence = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa");
		Directory.CreateDirectory(evidence);
		using (await PdfiumGate.EnterAsync())
		{
			string[] array = new string[3] { "rect", "ellipse", "polygon" };
			foreach (string text2 in array)
			{
				bool[] array2 = new bool[2] { false, true };
				foreach (bool flag in array2)
				{
					AnnotSpec s = new AnnotSpec
					{
						Type = text2,
						Pts = ((text2 == "polygon") ? new List<PdfPoint>
						{
							new PdfPoint(100.0, 120.0),
							new PdfPoint(240.0, 120.0),
							new PdfPoint(130.0, 230.0)
						} : new List<PdfPoint>
						{
							new PdfPoint(100.0, 120.0),
							new PdfPoint(240.0, 230.0)
						}),
						FillStyle = FillStyles.Hatch,
						HatchColor = 4294901760u,
						FillColor = 1509949184u,
						FillOpacity = 0.65,
						IsFillHighlight = flag,
						FillScaleOverride = 3.0
					};
					using PdfDocument pdfDocument = new PdfDocument(Output(s, flatten: false));
					using PdfDocument pdfDocument2 = new PdfDocument(Output(s, flatten: true, $"vector-pattern-{text2}-{flag}.pdf"));
					Check(pdfDocument.RenderThumbnail(0, 600).Pixels.SequenceEqual(pdfDocument2.RenderThumbnail(0, 600).Pixels), text2 + " 图案 flatten 外观");
					nint page = pdfDocument2.OpenPage(0);
					try
					{
						Check(PdfiumNative.FPDFPage_GetAnnotCount(page) == 0, "flatten 未移除注释");
						int num3 = 0;
						for (int num4 = 0; num4 < PdfiumNative.FPDFPage_CountObjects(page); num4++)
						{
							num3 += Images(PdfiumNative.FPDFPage_GetObject(page, num4));
						}
						Check(num3 == 0, text2 + " 图案必须仍是矢量");
					}
					finally
					{
						PdfiumNative.FPDF_ClosePage(page);
					}
				}
			}
			AnnotSpec s2 = new AnnotSpec
			{
				Type = "rect",
				Pts = new List<PdfPoint>
				{
					new PdfPoint(20.0, 20.0),
					new PdfPoint(180.0, 80.0)
				},
				FillColor = 1509883904u
			};
			using (PdfDocument pdfDocument3 = new PdfDocument(Output(s2, flatten: false)))
			{
				using PdfDocument pdfDocument4 = new PdfDocument(Output(s2, flatten: true));
				Check(pdfDocument3.RenderThumbnail(0, 600).Pixels.SequenceEqual(pdfDocument4.RenderThumbnail(0, 600).Pixels), "仅背景色、无图案的 flatten 填充不能丢失");
			}
			using PdfDocument source = new PdfDocument(Output(s2, flatten: true));
			byte[] vectorPdf = VectorSnapshot.Capture(source, 0, new PdfRect(0.0, 0.0, 200.0, 100.0));
			_customStampTemplate = new AnnotSpec
			{
				Type = "stamp",
				StampLabel = "测试 PDF 图章",
				VectorPdf = vectorPdf,
				Pts = new List<PdfPoint>
				{
					new PdfPoint(0.0, 0.0),
					new PdfPoint(120.0, 60.0)
				}
			};
			int[] array3 = new int[4] { 0, 1, 2, 3 };
			foreach (int num5 in array3)
			{
				doc.SetPageRotation(0, num5);
				SetRotation(0);
				AnnotSpec annotSpec = StampAt(new PdfPoint(300.0, 300.0));
				Check(Math.Abs((annotSpec.Pts[0].X + annotSpec.Pts[1].X) / 2.0 - 300.0) < 0.01, "PDF 图章居中");
				using PdfDocument pdfDocument5 = new PdfDocument(Output(annotSpec, flatten: false));
				using PdfDocument pdfDocument6 = new PdfDocument(Output(annotSpec, flatten: true, $"custom-vector-stamp-{num5}.pdf"));
				Check(pdfDocument5.RenderThumbnail(0, 600).Pixels.SequenceEqual(pdfDocument6.RenderThumbnail(0, 600).Pixels), "PDF 图章旋转/flatten 外观");
				nint page2 = pdfDocument6.OpenPage(0);
				try
				{
					Check(Images(PdfiumNative.FPDFPage_GetObject(page2, 0)) == 0, "PDF 图章不能位图化");
				}
				finally
				{
					PdfiumNative.FPDF_ClosePage(page2);
				}
			}
			doc.SetPageRotation(0, 0);
			_customStampTemplate = null;
			byte[] array4 = VectorSnapshot.FromImage(new byte[16]
			{
				0, 0, 255, 255, 0, 0, 0, 0, 0, 255,
				0, 128, 255, 0, 0, 255
			}, 2, 2, 60.0, 60.0);
			using (PdfDocument pdfDocument7 = new PdfDocument(array4))
			{
				Check(pdfDocument7.RenderRegion(0, 72.0, 0.0, 0.0, 60.0, 60.0, transparentBackground: true).Pixels.Where((byte _, int i) => i % 4 == 3).Any((byte a) => a == 0), "图片图章透明通道");
			}
			_customStampTemplate = new AnnotSpec
			{
				Type = "stamp",
				VectorPdf = array4,
				Pts = new List<PdfPoint>
				{
					new PdfPoint(0.0, 0.0),
					new PdfPoint(60.0, 60.0)
				}
			};
			AnnotSpec spec = StampAt(new PdfPoint(400.0, 400.0));
			CommitSpec(spec);
			_customStampTemplate = null;
		}
		ImageFormat[] array5 = new ImageFormat[5]
		{
			ImageFormat.Png,
			ImageFormat.Jpeg,
			ImageFormat.Bmp,
			ImageFormat.Gif,
			ImageFormat.Tiff
		};
		foreach (ImageFormat imageFormat in array5)
		{
			string extension;
			if (imageFormat.Equals(ImageFormat.Jpeg))
			{
				extension = "jpg";
			}
			else
			{
				extension = (imageFormat.Equals(ImageFormat.Tiff) ? "tif" : imageFormat.ToString().ToLowerInvariant());
			}
			string text3 = System.IO.Path.Combine(evidence, "import-fixture." + extension);
			using (Bitmap bitmap = new Bitmap(4, 2))
			{
				bitmap.SetPixel(0, 0, System.Drawing.Color.Red);
				bitmap.SetPixel(3, 1, System.Drawing.Color.FromArgb(128, 0, 255, 0));
				bitmap.Save(text3, imageFormat);
			}
			AnnotSpec annotSpec2 = await ReadCustomStampFileAsync(text3, 0, 120.0, "图片导入测试");
			Check(annotSpec2 is { RasterW: 4, RasterH: 2, VectorPdf.Length: > 0 } &&
				annotSpec2.Pts[1].Y == 60.0, "常用图片导入 " + extension);
			if (extension == "png")
			{
				Check(annotSpec2.RasterBgra.Where((byte _, int i) => i % 4 == 3).Any((byte a) => a == 0), "PNG 透明背景导入");
			}
		}
		AnnotSpec importedPdf = await ReadCustomStampFileAsync(System.IO.Path.Combine(evidence, "custom-vector-stamp-1.pdf"), 0, 120.0, "PDF 导入测试");
		byte[]? vectorPdf3 = importedPdf.VectorPdf;
		Check(vectorPdf3 != null && vectorPdf3.Length != 0 && importedPdf.RasterW > 0, "外部 PDF 文件导入");
		string folder = System.IO.Path.Combine(evidence, "stamp-library");
		CustomStampStore.Save(importedPdf, folder);
		Check(CustomStampStore.Load(folder).Any((AnnotSpec annotSpec3) => annotSpec3.StampLabel == importedPdf.StampLabel && annotSpec3.VectorPdf.SequenceEqual(importedPdf.VectorPdf) && annotSpec3.RasterBgra.SequenceEqual(importedPdf.RasterBgra)), "自定义图章库持久化");
		ScheduleThumbRegen();
		int generation = _thumbGen;
		for (int num6 = 0; num6 < 200; num6++)
		{
			if (_thumbGen != generation && !(_thumbs?[0].Image == null))
			{
				break;
			}
			await Task.Delay(25);
		}
		Check(_thumbs?[0].Image != null, "未保存批注缩略图没有生成");
		ThumbItem thumbnail = _thumbs[0];
		Check(thumbnail.DisplayWidth > 0.0 && thumbnail.Image.PixelWidth > 0 && Math.Abs(thumbnail.DisplayHeight - thumbnail.DisplayWidth * (double)thumbnail.Image.PixelHeight / (double)thumbnail.Image.PixelWidth) <= thumbnail.DisplayWidth / (double)thumbnail.Image.PixelWidth + 0.01, "缩略图尺寸比例");
		using (await PdfiumGate.EnterAsync())
		{
			using PdfDocument pdfDocument8 = EditableSnapshot(doc, session);
			RenderedBitmap renderedBitmap = pdfDocument8.RenderThumbnail(0, _thumbRenderW);
			byte[] array6 = new byte[renderedBitmap.Width * renderedBitmap.Height * 4];
			PixelWriter.ReadBack(thumbnail.Image, array6);
			Check(array6.SequenceEqual(renderedBitmap.Pixels), "缩略图缺少未保存批注");
		}
		Check(await SaveCurrentPdfAsync(), "文本编辑保存");
		using (await PdfiumGate.EnterAsync())
		{
			using PdfDocument doc2 = new PdfDocument(File.ReadAllBytes(session.FilePath));
			Check(AnnotPdfReader.Read(doc2)[0].Any((AnnotSpec a) => a.Id == text.Id && a.Text == text.Text && a.FontFamily == installedFont && a.FontSize == 24.0), "文本字体/内容保存重开");
		}
		AnnotSpec snapshot = AnnotsHere.First((AnnotSpec a) => a.Type == "snapshot" && a.VectorPdf != null);
		SetZoom(8.0);
		ApplyGeometry(rebuildAnnotations: false);
		RootGrid.UpdateLayout();
		Windows.Foundation.Point point = SelectionLayer.TransformToVisual(ContentHost).TransformPoint(new Windows.Foundation.Point((snapshot.Pts[0].X + snapshot.Pts[1].X) / 2.0 * 1.3333333333333333, (snapshot.Pts[0].Y + snapshot.Pts[1].Y) / 2.0 * 1.3333333333333333));
		CenterContentPoint(point);
		await Task.Delay(500);
		RebuildAnnotLayer();
		for (int num6 = 0; num6 < 100; num6++)
		{
			if (_snapshotTiles.Keys.Any((string key) => key.StartsWith(snapshot.Id + ":")))
			{
				break;
			}
			await Task.Delay(25);
		}
		Check(_snapshotTiles.Keys.Any((string key) => key.StartsWith(snapshot.Id + ":")), $"高倍必须使用可视矢量瓦片 zoom={_zoom} offset={Scroller.HorizontalOffset},{Scroller.VerticalOffset} extent={Scroller.ExtentWidth},{Scroller.ExtentHeight} pending={_snapshotTilePending.Count} cache={_snapshotTiles.Count}");
		Check(_vectorSnapshotPending.Count > 0 || _snapshotTilePending.Count > 0 || _snapshotTiles.Count > 0 || (_vectorSnapshotCache.TryGetValue(snapshot.Id, out (byte[], int, int, WriteableBitmap) value) && value.Item2 > snapshot.RasterW), "缩放必须请求高清矢量预览");
		SetZoom(1.0);
		string droppedPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"lypdf-drop-{Guid.NewGuid():N}.pdf");
		TabSession dropped = null;
		try
		{
			File.Copy(session.FilePath, droppedPath);
			int tabs = _book.Count;
			DataPackage transfer = new DataPackage();
			DataPackage dataPackage = transfer;
			StorageFile storageFile = await StorageFile.GetFileFromPathAsync(session.FilePath);
			StorageFile storageFile2 = await StorageFile.GetFileFromPathAsync(droppedPath);
			dataPackage.SetStorageItems(new StorageFile[2] { storageFile, storageFile2 });
			string[] array7 = await DroppedFilePathsAsync(transfer.GetView());
			Check(array7.Length == 2, "Windows StorageItems 文件拖放格式");
			Check(await OpenDroppedPdfsAsync(array7.Concat(new string[2] { droppedPath, "ignore.txt" })) == 2 && _book.Count == tabs + 1, "拖入多文件、重复文件去重及格式过滤");
			dropped = _book.FindByPath(droppedPath);
			Check(dropped != null, "拖入未创建页签");
		}
		finally
		{
			if (dropped != null)
			{
				using (await PdfiumGate.EnterAsync())
				{
					dropped.Doc?.Dispose();
					dropped.Doc = null;
					_book.Close(dropped);
				}
			}
			await ActivateSessionAsync(session);
			if (File.Exists(droppedPath))
			{
				File.Delete(droppedPath);
			}
		}
		_stLog.Add("ANNOTATION_EDITING_OK textEditUndoRedo=True fontSave=True stampGhostCentered=True customPdfVector=True imageAlpha=True importFormats=PDF_PNG_JPG_BMP_GIF_TIFF vectorPatternFlatten=True findNavigation=True thumbnailUnsavedPixels=True thumbnailAspect=True dropEnabled=True multiFileDrop=True storageItemsDrop=True zoomRefresh=True visibleVectorTiles=True");
		static void Check(bool flag2, string reason)
		{
			if (!flag2)
			{
				throw new InvalidOperationException("文本/图章/矢量回归：" + reason);
			}
		}
		static int Images(nint obj)
		{
			switch (PdfiumNative.FPDFPageObj_GetType(obj))
			{
			case 3:
				return 1;
			default:
				return 0;
			case 5:
			{
				int num7 = 0;
				for (ulong num8 = 0uL; num8 < (ulong)PdfiumNative.FPDFFormObj_CountObjects(obj); num8++)
				{
					num7 += Images(PdfiumNative.FPDFFormObj_GetObject(obj, num8));
				}
				return num7;
			}
			}
		}
		byte[] Output(AnnotSpec annotSpec3, bool flatten, string? name = null)
		{
			nint num7 = PdfiumNative.FPDF_CreateNewDocument();
			nint page3 = PdfiumNative.FPDFPage_New(num7, 0, 600.0, 800.0);
			try
			{
				AnnotPdfWriter.WriteAnnotation(page3, annotSpec3, 600.0, 800.0, 0, num7);
				if (flatten)
				{
					Check(FlattenAnnotation(page3, num7, annotSpec3, 600.0, 800.0, 0), "flatten " + annotSpec3.Type);
					Check(PdfiumNative.FPDFPage_RemoveAnnot(page3, 0) != 0 && PdfiumNative.FPDFPage_GenerateContent(page3) != 0, "flatten 更新内容");
				}
				using MemoryStream memoryStream = new MemoryStream();
				Check(PdfiumSave.SaveTo(num7, memoryStream).ok, "保存矢量证据");
				byte[] array8 = memoryStream.ToArray();
				if (name != null)
				{
					File.WriteAllBytes(System.IO.Path.Combine(evidence, name), array8);
				}
				return array8;
			}
			finally
			{
				PdfiumNative.FPDF_ClosePage(page3);
				PdfiumNative.FPDF_CloseDocument(num7);
			}
		}
	}

	private async Task VerifyAnnotationWorkflowAsync()
	{
		GoToPage(0);
		SetAnnotTool(null);
		ClearSelection();
		string[] array = new string[9] { "line", "polyline", "pen", "text", "stamp", "snapshot", "highlight", "underline", "strikeout" };
		foreach (string text in array)
		{
			AnnotSpec annotSpec = new AnnotSpec
			{
				Type = text,
				Pts = new List<PdfPoint>
				{
					new PdfPoint(300.0, 300.0),
					new PdfPoint(450.0, 350.0)
				}
			};
			AnnotsHere.Add(annotSpec);
			SelectAnnot(annotSpec);
			Check(PropFillGroup.Visibility == Visibility.Collapsed, text + " 不应显示填充属性");
			AnnotsHere.Remove(annotSpec);
		}
		array = new string[2] { "line", "polyline" };
		foreach (string text2 in array)
		{
			AnnotSpec annotSpec2 = new AnnotSpec
			{
				Type = text2,
				Pts = new List<PdfPoint>
				{
					new PdfPoint(300.0, 300.0),
					new PdfPoint(450.0, 350.0)
				},
				Thickness = 3.0
			};
			CommitSpec(annotSpec2);
			SelectAnnot(annotSpec2);
			ArrowStyles[] array2 = new ArrowStyles[3]
			{
				ArrowStyles.Filled45,
				ArrowStyles.Hollow,
				ArrowStyles.Half
			};
			foreach (ArrowStyles arrowStyles in array2)
			{
				SelectArrowItem(PropArrow, arrowStyles);
				Check(annotSpec2.Arrow == arrowStyles && AnnotLayer.Children.OfType<Polygon>().Any((Polygon p) => p.Points.Count == 3), text2 + " 箭头属性/画面");
			}
			PropLineStyle.SelectedIndex = 5;
			Check(annotSpec2.LineStyle == LineStyles.Wavy && AnnotLayer.Children.OfType<Polyline>().Any((Polyline p) => p.Points.Count > 10), text2 + " 波浪线画面");
		}
		array = new string[3] { "rect", "ellipse", "polygon" };
		foreach (string text3 in array)
		{
			AnnotSpec spec = new AnnotSpec
			{
				Type = text3,
				Pts = ((text3 == "polygon") ? new List<PdfPoint>
				{
					new PdfPoint(300.0, 400.0),
					new PdfPoint(450.0, 400.0),
					new PdfPoint(400.0, 460.0)
				} : new List<PdfPoint>
				{
					new PdfPoint(300.0, 400.0),
					new PdfPoint(450.0, 460.0)
				}),
				Thickness = 2.0
			};
			CommitSpec(spec);
			SelectAnnot(spec);
			Check(PropFillGroup.Visibility == Visibility.Visible, text3 + " 填充属性缺失");
			PropLineStyle.SelectedIndex = 5;
			Check(AnnotLayer.Children.OfType<Polyline>().Any((Polyline p) => p.Points.Count > 10), text3 + " 波浪轮廓");
		}
		SetAnnotTool("line");
		int beforeLine = AnnotsHere.Count;
		AnnotPointerPressed((300, 500));
		AnnotPointerReleased((300, 500));
		AnnotPointerMoved((450, 520));
		FinishDrawingAndSelect();
		Check(_annotTool == null && !_annotDragging && _polyPts.Count == 0 && CursorModeNow == CursorMode.Select &&
			AnnotsHere.Count == beforeLine, "Esc 放弃直线起点并返回选择模式");
		SetAnnotTool("line");
		AnnotPointerPressed((300, 500));
		AnnotPointerReleased((300, 500));
		AnnotPointerMoved((450, 520));
		AnnotPointerPressed((450, 520));
		Check(AnnotsHere.Count == beforeLine + 1 && AnnotsHere[^1].Type == "line" && _selSpec == AnnotsHere[^1],
			"单击第二点后提交并选中直线");
		SetAnnotTool("polyline");
		AnnotPointerPressed((X: 300.0, Y: 550.0));
		AnnotPointerPressed((X: 450.0, Y: 550.0));
		FinishDrawingAndSelect();
		Check(_annotTool == null && _polyPts.Count == 0 && CursorModeNow == CursorMode.Select, "Esc 多点收尾");
		int before = AnnotsHere.Count;
		SetAnnotTool("text");
		AnnotPointerPressed((X: 300.0, Y: 600.0));
		Check(_inlineTextEditor != null && AnnotsHere.Count == before, "文本必须原位输入而非弹窗");
		SetInlineText("原位文字测试\nInline text");
		FinishDrawingAndSelect();
		List<AnnotSpec> annotsHere2 = AnnotsHere;
		int ok2;
		if (annotsHere2[annotsHere2.Count - 1].Text == "原位文字测试\nInline text")
		{
			List<AnnotSpec> annotsHere3 = AnnotsHere;
			ok2 = (annotsHere3[annotsHere3.Count - 1].Pts[0].Equals(new PdfPoint(300.0, 600.0)) ? 1 : 0);
		}
		else
		{
			ok2 = 0;
		}
		Check((byte)ok2 != 0, "原位文字位置及多行");
		SetAnnotTool("stamp");
		AnnotPointerPressed((X: 300.0, Y: 680.0));
		List<AnnotSpec> annotsHere4 = AnnotsHere;
		int ok3;
		if (annotsHere4[annotsHere4.Count - 1].Type == "stamp")
		{
			List<AnnotSpec> annotsHere5 = AnnotsHere;
			List<List<PdfPoint>>? stampOutline = annotsHere5[annotsHere5.Count - 1].StampOutline;
			ok3 = ((stampOutline != null && stampOutline.Count > 0) ? 1 : 0);
		}
		else
		{
			ok3 = 0;
		}
		Check((byte)ok3 != 0, "图章单击放置");
		string[] array3 = new string[4] { "highlight", "underline", "strikeout", "squiggly" };
		foreach (string type in array3)
		{
			SetAnnotTool(type);
			await EnsureTextSnapshotAsync();
			before = AnnotsHere.Count;
			AnnotPointerPressed((X: 550.0, Y: 740.0));
			AnnotPointerMoved((X: 570.0, Y: 750.0));
			AnnotPointerReleased((X: 570.0, Y: 750.0));
			Check(AnnotsHere.Count == before, type + " 空白处不得产生矩形标记");
			AnnotPointerPressed((X: 52.0, Y: 43.0));
			AnnotPointerMoved((X: 150.0, Y: 43.0));
			AnnotPointerReleased((X: 150.0, Y: 43.0));
			Check(AnnotsHere.Count == before + 1 && AnnotsHere[^1].Type == type &&
				AnnotsHere[^1].QuadRects is { Count: > 0 }, type + " 直接拾取文字");
			if (type == "highlight")
			{
				MainWindow mainWindow = this;
				List<AnnotSpec> annotsHere8 = AnnotsHere;
				mainWindow.SelectAnnot(annotsHere8[annotsHere8.Count - 1]);
				SelectAciItem(PropLineColor, 4294901760u);
				List<AnnotSpec> annotsHere9 = AnnotsHere;
				Check(annotsHere9[annotsHere9.Count - 1].FillColor == 4294901760u, "高亮颜色属性");
			}
		}
		SetAnnotTool(null);
		AnnotSpec snapshot = new AnnotSpec
		{
			Type = "snapshot",
			Pts = new List<PdfPoint>
			{
				new PdfPoint(40.0, 90.0),
				new PdfPoint(270.0, 210.0)
			}
		};
		Check(await CaptureForSnapshotAsync(snapshot), "矢量快照生成");
		byte[]? vectorPdf = snapshot.VectorPdf;
		Check(vectorPdf != null && vectorPdf.Length != 0 && snapshot.RasterBgra != null && Enumerable.Range(0, snapshot.RasterW * snapshot.RasterH).Any((int num2) => snapshot.RasterBgra[num2 * 4 + 3] == 0), "矢量快照透明背景");
		using (await PdfiumGate.EnterAsync())
		{
			using PdfDocument pdfDocument = new PdfDocument(snapshot.VectorPdf);
			nint page = pdfDocument.OpenPage(0);
			try
			{
				Check(PdfiumNative.FPDFPage_CountObjects(page) > 0, "快照丢失矢量对象");
				(double, double) pageSize = pdfDocument.GetPageSize(0);
				Check(pageSize.Item1 == 230.0 && pageSize.Item2 == 120.0, "快照裁剪尺寸");
			}
			finally
			{
				PdfiumNative.FPDF_ClosePage(page);
			}
		}
		string json = AnnotationClipboard.Encode(new AnnotSpec[1] { snapshot });
		await NativeAnnotationClipboard.WriteAsync(WindowNative.GetWindowHandle(this), json);
		before = AnnotsHere.Count;
		await PasteAnnotationsAsync();
		int ok5;
		if (AnnotsHere.Count == before + 1)
		{
			List<AnnotSpec> annotsHere10 = AnnotsHere;
			byte[]? vectorPdf2 = annotsHere10[annotsHere10.Count - 1].VectorPdf;
			ok5 = ((vectorPdf2 != null && vectorPdf2.SequenceEqual(snapshot.VectorPdf)) ? 1 : 0);
		}
		else
		{
			ok5 = 0;
		}
		Check((byte)ok5 != 0, "矢量快照剪贴板粘贴");
		HashSet<string> expected = AnnotsHere.Select((AnnotSpec a) => a.Id).ToHashSet();
		Check(await SaveCurrentPdfAsync(), "正常保存失败：" + TxtStatus.Text);
		using (await PdfiumGate.EnterAsync())
		{
			using PdfDocument pdfDocument2 = new PdfDocument(File.ReadAllBytes(_s.FilePath));
			List<AnnotSpec> source = AnnotPdfReader.Read(pdfDocument2)[0];
			Check(expected.SetEquals(source.Select((AnnotSpec a) => a.Id)), "正常保存批注丢失/重复");
			Check(source.Any((AnnotSpec a) =>
			{
				byte[]? vectorPdf3 = a.VectorPdf;
				return vectorPdf3 != null && vectorPdf3.SequenceEqual(snapshot.VectorPdf);
			}), "保存丢失矢量快照");
			Check(source.Any((AnnotSpec a) => a.Text == "原位文字测试\nInline text"), "保存丢失原位文字");
			Check(source.Any((AnnotSpec a) => a.Type == "line" && a.Arrow == ArrowStyles.Half && a.LineStyle == LineStyles.Wavy), "箭头线型保存");
			array = new string[6] { "line", "pen", "polyline", "polygon", "rect", "ellipse" };
			foreach (string type2 in array)
			{
				byte[] solid = Appearance(LineStyles.Solid, ArrowStyles.None, flatten: false);
				Check(Enumerable.Range(0, solid.Length / 4).Count((int num2) => solid[num2 * 4] < 230 || solid[num2 * 4 + 1] < 230 || solid[num2 * 4 + 2] < 230) > 40, type2 + " 实线原生外观为空");
				byte[] array4 = Appearance(LineStyles.Wavy, ArrowStyles.None, flatten: false);
				Check(!solid.SequenceEqual(array4), type2 + " 原生波浪线外观未变化");
				Check(array4.SequenceEqual(Appearance(LineStyles.Wavy, ArrowStyles.None, flatten: true)), type2 + " 波浪线 flatten 改变外观");
				string text4 = type2;
				if ((text4 == "line" || text4 == "polyline"))
				{
					byte[] array5 = Appearance(LineStyles.Solid, ArrowStyles.Full, flatten: false);
					byte[] array6 = Appearance(LineStyles.Solid, ArrowStyles.Half, flatten: false);
					byte[] array7 = Appearance(LineStyles.Solid, ArrowStyles.Hollow, flatten: false);
					Check(!array5.SequenceEqual(solid) && !array6.SequenceEqual(array5) && !array7.SequenceEqual(array5), type2 + " 三种箭头原生外观");
				}
				byte[] Appearance(LineStyles style, ArrowStyles arrow, bool flatten)
				{
					nint num2 = PdfiumNative.FPDF_CreateNewDocument();
					try
					{
						nint page2 = PdfiumNative.FPDFPage_New(num2, 0, 600.0, 800.0);
						try
						{
							AnnotSpec a = new AnnotSpec
							{
								Type = type2,
								LineStyle = style,
								Arrow = arrow,
								Thickness = 3.0,
								Pts = ((type2 == "polygon") ? new List<PdfPoint>
								{
									new PdfPoint(50.0, 50.0),
									new PdfPoint(200.0, 50.0),
									new PdfPoint(180.0, 150.0)
								} : new List<PdfPoint>
								{
									new PdfPoint(50.0, 50.0),
									new PdfPoint(200.0, 150.0)
								})
							};
							AnnotPdfWriter.WriteAnnotation(page2, a, 600.0, 800.0, 0, num2);
							if (flatten)
							{
								Check(PdfiumNative.FPDFPage_Flatten(page2, 0) == 1, type2 + " 原生 flatten");
							}
						}
						finally
						{
							PdfiumNative.FPDF_ClosePage(page2);
						}
						using MemoryStream memoryStream = new MemoryStream();
						Check(PdfiumSave.SaveTo(num2, memoryStream).ok, type2 + " AP 保存");
						using PdfDocument pdf = new PdfDocument(memoryStream.ToArray());
						return NativeAppearance(pdf, 20, 20, 220, 180);
					}
					finally
					{
						PdfiumNative.FPDF_CloseDocument(num2);
					}
				}
			}
			byte[] nativeText = NativeAppearance(pdfDocument2, 300, 600, 180, 40);
			Check(Enumerable.Range(0, nativeText.Length / 4).Count((int num2) => nativeText[num2 * 4] < 230 || nativeText[num2 * 4 + 1] < 230 || nativeText[num2 * 4 + 2] < 230) > 40, "原位中英文文字原生渲染为空");
		}
		Check(await SaveCurrentPdfAsync(), "重复正常保存失败");
		string text5 = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa");
		Directory.CreateDirectory(text5);
		File.Copy(_s.FilePath, System.IO.Path.Combine(text5, "annotation-workflow.pdf"), overwrite: true);
		_stLog.Add("ANNOTATION_WORKFLOW_OK arrows=True fillVisibility=True escape=True inlineText=True textPicking=True wavy=True stamp=True vectorSnapshot=True transparent=True clipboard=True normalSave=True repeatSave=True");
		static void Check(bool flag, string message)
		{
			if (!flag)
			{
				throw new InvalidOperationException("九项批注回归：" + message);
			}
		}
		static byte[] NativeAppearance(PdfDocument pdf, int x, int y, int width, int height)
		{
			nint num2 = pdf.OpenPage(0);
			nint num3 = PdfiumNative.FPDFBitmap_CreateEx(width * 2, height * 2, 4, IntPtr.Zero, 0);
			try
			{
				Check(num2 != IntPtr.Zero && num3 != IntPtr.Zero, "原生外观资源");
				PdfiumNative.FPDFBitmap_FillRect(num3, 0, 0, width * 2, height * 2, uint.MaxValue);
				PdfiumNative.FPDF_RenderPageBitmap(num3, num2, -x * 2, -y * 2, 1200, 1600, 0, PdfiumNative.RenderFlags | 1);
				byte[] array8 = new byte[width * height * 16];
				Marshal.Copy(PdfiumNative.FPDFBitmap_GetBuffer(num3), array8, 0, array8.Length);
				return array8;
			}
			finally
			{
				if (num3 != IntPtr.Zero)
				{
					PdfiumNative.FPDFBitmap_Destroy(num3);
				}
				if (num2 != IntPtr.Zero)
				{
					PdfiumNative.FPDF_ClosePage(num2);
				}
			}
		}
	}

	private async Task<string?> VerifyNoneFillBackdropAsync()
	{
		PdfDocument doc = _doc;
		if (doc == null)
		{
			return "无文档";
		}
		(double, double) mediaBox = doc.GetMediaBox(_page);
		double pw = mediaBox.Item1;
		double ph = mediaBox.Item2;
		string withBg = await RenderAsync(PdfContentOps.Pack(byte.MaxValue, byte.MaxValue, byte.MaxValue));
		string pdfLatin = await RenderAsync(0u);
		string s = Decompressed(withBg);
		string s2 = Decompressed(pdfLatin);
		HashSet<string> withBgLines = Lines(s);
		HashSet<string> noBgLines = Lines(s2);
		List<string> list = withBgLines.Where((string l) => !noBgLines.Contains(l)).ToList();
		bool flag = list.Any((string l) => HasFillOp(l));
		bool flag2 = noBgLines.Any((string l) => HasFillOp(l) && !withBgLines.Contains(l));
		_stLog.Add($"NONEFILL 白底独有行 {list.Count} 条，样例：" + string.Join(" ‖ ", from x in list.Take(3)
			select (x.Length <= 90) ? x : x.Substring(0, 90)));
		_stLog.Add($"NONEFILL 填充=背景语义 · None+白底 新增填充算子={flag}（期望 True） · None+无底色 新增填充算子={flag2}（期望 False）");
		if (!flag)
		{
			return "`None` + 不透明白底色时**没有新增**填充算子 ⇒ 背景被丢弃（`None` 又被当成「不填充」了）";
		}
		if (flag2)
		{
			return "`None` + `FillColor.A=0` 时仍新增了填充算子 ⇒ 空白色没被当作「不填充」";
		}
		string polyWithBgOps = Decompressed(await RenderPolyAsync(PdfContentOps.Pack(byte.MaxValue, byte.MaxValue, byte.MaxValue)));
		string s3 = Decompressed(await RenderPolyAsync(0u));
		HashSet<string> source = Lines(polyWithBgOps);
		HashSet<string> polyNoBgLines = Lines(s3);
		bool flag3 = source.Any((string l) => !polyNoBgLines.Contains(l) && HasFillOp(l));
		_stLog.Add($"NONEFILL polygon 对照 · None+白底 新增填充算子={flag3}（期望 True，与 rect 同结论）");
		if (!flag3)
		{
			return "polygon「`None` + 不透明白底色」没有新增填充算子 ⇒ polygon 的背景判据与 rect 不同源（语义分层在多边形上失效）";
		}
		AnnotSpec a = new AnnotSpec
		{
			Type = "rect",
			Pts = 
			{
				new PdfPoint(60.0, 60.0),
				new PdfPoint(260.0, 180.0)
			},
			Color = 4278190080u,
			Thickness = 1.0,
			FillColor = PdfContentOps.Pack(byte.MaxValue, byte.MaxValue, byte.MaxValue),
			FillOpacity = 1.0,
			FillStyle = FillStyles.Solid,
			HatchColor = PdfContentOps.Pack(0, 0, byte.MaxValue),
			IsFillHighlight = false
		};
		using (PdfDocument pdfDocument = new PdfDocument(_docPath))
		{
			nint num = PdfiumNative.FPDF_LoadPage(pdfDocument.DocPtr, _page);
			if (num == IntPtr.Zero)
			{
				return "正交性验证：LoadPage 失败";
			}
			try
			{
				AnnotPdfWriter.WriteAnnotation(num, a, pw, ph, 0, pdfDocument.DocPtr);
			}
			finally
			{
				PdfiumNative.FPDF_ClosePage(num);
			}
			using MemoryStream memoryStream = new MemoryStream();
			PdfiumSave.SaveTo(pdfDocument.DocPtr, memoryStream);
			bool flag4 = Lines(Decompressed(Encoding.Latin1.GetString(memoryStream.ToArray()))).Any((string l) => HasFillOp(l) && !noBgLines.Contains(l));
			_stLog.Add($"NONEFILL 前景图案与背景正交 · Solid+白底 有新增填充算子={flag4}（期望 True）");
			if (!flag4)
			{
				return "`Solid` 前景 + 有底线色时没写填充算子 ⇒ 前景/背景互相顶掉了";
			}
		}
		return null;
		static string Decompressed(string input)
		{
			StringBuilder stringBuilder = new StringBuilder();
			foreach (Match item in new Regex("(?<![a-zA-Z])stream\\r?\\n(?<body>.*?)endstream", RegexOptions.Singleline).Matches(input))
			{
				byte[] bytes = Encoding.Latin1.GetBytes(item.Groups["body"].Value);
				int[] array = new int[2] { 0, 2 };
				foreach (int num2 in array)
				{
					if (bytes.Length > num2)
					{
						try
						{
							using MemoryStream stream = new MemoryStream(bytes, num2, bytes.Length - num2);
							using DeflateStream deflateStream = new DeflateStream(stream, CompressionMode.Decompress);
							using MemoryStream memoryStream2 = new MemoryStream();
							deflateStream.CopyTo(memoryStream2);
							if (memoryStream2.Length > 0)
							{
								stringBuilder.Append(Encoding.Latin1.GetString(memoryStream2.ToArray())).Append('\n');
								break;
							}
						}
						catch
						{
						}
					}
				}
			}
			return stringBuilder.ToString();
		}
		static bool HasFillOp(string content)
		{
			return Regex.IsMatch(content, "(?<![\\w/*])f\\*?(?![\\w])", RegexOptions.None);
		}
		static HashSet<string> Lines(string text)
		{
			return (from x in text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
				select x.Trim() into x
				where x.Length > 0
				select x).ToHashSet();
		}
		async Task<string> RenderAsync(uint fill)
		{
			AnnotSpec a2 = new AnnotSpec
			{
				Type = "rect",
				Pts = 
				{
					new PdfPoint(60.0, 60.0),
					new PdfPoint(260.0, 180.0)
				},
				Color = 4278190080u,
				Thickness = 1.0,
				FillColor = fill,
				FillOpacity = 1.0,
				FillStyle = FillStyles.None,
				IsFillHighlight = false
			};
			using PdfDocument pdfDocument2 = new PdfDocument(_docPath);
			nint num2 = PdfiumNative.FPDF_LoadPage(pdfDocument2.DocPtr, _page);
			if (num2 == IntPtr.Zero)
			{
				return "";
			}
			try
			{
				AnnotPdfWriter.WriteAnnotation(num2, a2, pw, ph, 0, pdfDocument2.DocPtr);
			}
			finally
			{
				PdfiumNative.FPDF_ClosePage(num2);
			}
			using MemoryStream memoryStream2 = new MemoryStream();
			PdfiumSave.SaveTo(pdfDocument2.DocPtr, memoryStream2);
			return Encoding.Latin1.GetString(memoryStream2.ToArray());
		}
		async Task<string> RenderPolyAsync(uint fill)
		{
			AnnotSpec a2 = new AnnotSpec
			{
				Type = "polygon",
				Pts = 
				{
					new PdfPoint(60.0, 60.0),
					new PdfPoint(260.0, 60.0),
					new PdfPoint(160.0, 180.0)
				},
				Color = 4278190080u,
				Thickness = 1.0,
				FillColor = fill,
				FillOpacity = 1.0,
				FillStyle = FillStyles.None,
				IsFillHighlight = false
			};
			using PdfDocument pdfDocument2 = new PdfDocument(_docPath);
			nint num2 = PdfiumNative.FPDF_LoadPage(pdfDocument2.DocPtr, _page);
			if (num2 == IntPtr.Zero)
			{
				return "";
			}
			try
			{
				AnnotPdfWriter.WriteAnnotation(num2, a2, pw, ph, 0, pdfDocument2.DocPtr);
			}
			finally
			{
				PdfiumNative.FPDF_ClosePage(num2);
			}
			using MemoryStream memoryStream2 = new MemoryStream();
			PdfiumSave.SaveTo(pdfDocument2.DocPtr, memoryStream2);
			return Encoding.Latin1.GetString(memoryStream2.ToArray());
		}
	}

	private async Task<string?> VerifyNewCapabilitiesAsync()
	{
		PdfDocument doc = _doc;
		if (doc == null)
		{
			return "无文档";
		}
		bool dotDensCostBad = false;
		PdfTextSnapshot textSnap = _textSnap;
		if (textSnap == null || textSnap.Count == 0)
		{
			return "无文字层，无法验证文字标记";
		}
		int num = textSnap.ResolveToSolid(0);
		if (num < 0)
		{
			num = 0;
		}
		int item = Math.Min(40, textSnap.Count - num);
		(ToggleButton, string, string)[] array = new (ToggleButton, string, string)[3]
		{
			(TglAnnotUnderline, "underline", "UNDERLINE"),
			(TglAnnotStrikeout, "strikeout", "STRIKEOUT"),
			(TglAnnotSquiggly, "squiggly", "SQUIGGLY")
		};
		for (int i = 0; i < array.Length; i++)
		{
			(ToggleButton, string, string) tuple = array[i];
			ToggleButton item2 = tuple.Item1;
			string item3 = tuple.Item2;
			string item4 = tuple.Item3;
			_textSel[_page] = (num, item);
			int count = AnnotsHere.Count;
			AnnotTool_Click(item2, new RoutedEventArgs());
			if (AnnotsHere.Count != count + 1)
			{
				return $"{item3}：点工具按钮后应新增 1 个批注，实际 +{AnnotsHere.Count - count}";
			}
			List<AnnotSpec> annotsHere = AnnotsHere;
			AnnotSpec sp = annotsHere[annotsHere.Count - 1];
			int num2 = sp.QuadRects?.Count ?? 0;
			if (sp.Type != item3 || num2 <= 0)
			{
				return $"{item3}：Type={sp.Type} 行带={num2}";
			}
			int num3 = AnnotLayer.Children.OfType<FrameworkElement>().Count((FrameworkElement fe) => fe.Tag as string == "hl-band:" + sp.Id);
			if (num3 < num2)
			{
				return $"{item3}：渲染元素 {num3} < 行带 {num2}（数据层画了、渲染层没跟上）";
			}
			_stLog.Add($"{item4} 行带={num2} 渲染元素={num3}");
			UndoAnnot();
		}
		SetAnnotTool("pen");
		AnnotPointerPressed((X: 100.0, Y: 100.0));
		for (int num4 = 1; num4 <= 6; num4++)
		{
			AnnotPointerMoved((X: 100 + num4 * 8, Y: 100 + (num4 <= 3 ? 0 : (num4 - 3) * 12)));
		}
		AnnotPointerReleased((X: 148.0, Y: 136.0));
		object obj;
		if (AnnotsHere.Count <= 0)
		{
			obj = null;
		}
		else
		{
			List<AnnotSpec> annotsHere2 = AnnotsHere;
			obj = annotsHere2[annotsHere2.Count - 1];
		}
		AnnotSpec annotSpec = (AnnotSpec)obj;
		if (annotSpec == null || annotSpec.Type != "pen" || annotSpec.Pts.Count < 3)
		{
			return $"自由笔：Type={annotSpec?.Type} 点数={annotSpec?.Pts.Count}";
		}
		_stLog.Add($"PEN 点数={annotSpec.Pts.Count}");
		UndoAnnot();
		foreach (string item9 in MultiPointTools.Where((string tool) => tool != "erasepolygon"))
		{
			SetAnnotTool(item9);
			int count2 = AnnotsHere.Count;
			AnnotPointerPressed((X: 60.0, Y: 60.0));
			AnnotPointerPressed((X: 160.0, Y: 60.0));
			AnnotPointerPressed((X: 160.0, Y: 140.0));
			AnnotMultiPointFinish();
			if (AnnotsHere.Count != count2 + 1)
			{
				return item9 + "：多点拾取后未成批注";
			}
			List<AnnotSpec> annotsHere3 = AnnotsHere;
			AnnotSpec annotSpec2 = annotsHere3[annotsHere3.Count - 1];
			bool expectedGeometry = item9 == "cloud" ? RevisionCloudGeometry.IsCloud(annotSpec2) && annotSpec2.Type == "polygon"
				: annotSpec2.Type == item9;
			if (!expectedGeometry || annotSpec2.Pts.Count < 2)
			{
				return $"{item9}：Type={annotSpec2.Type} 点数={annotSpec2.Pts.Count}";
			}
			_stLog.Add($"{item9.ToUpperInvariant()} 点数={annotSpec2.Pts.Count}");
			UndoAnnot();
		}
		SetAnnotTool("text");
		AnnotPointerPressed((X: 300.0, Y: 200.0));
		if (_inlineTextEditor == null)
		{
			throw new InvalidOperationException("文字批注未创建原位输入框");
		}
		SetInlineText("Inline annotation test");
		FinishInlineText();
		AnnotPointerMoved((X: 440.0, Y: 240.0));
		AnnotPointerReleased((X: 440.0, Y: 240.0));
		object obj2;
		if (AnnotsHere.Count <= 0)
		{
			obj2 = null;
		}
		else
		{
			List<AnnotSpec> annotsHere4 = AnnotsHere;
			obj2 = annotsHere4[annotsHere4.Count - 1];
		}
		AnnotSpec annotSpec3 = (AnnotSpec)obj2;
		if (annotSpec3 == null || annotSpec3.Type != "text" || string.IsNullOrWhiteSpace(annotSpec3.Text))
		{
			return "文本框：Type=" + annotSpec3?.Type + " 内容为空（空内容不该提交）";
		}
		_stLog.Add($"TEXT 内容={annotSpec3.Text} 字号={annotSpec3.FontSize:F0}pt");
		UndoAnnot();
		AnnotSpec annotSpec4 = BuildSpec("rect", new PdfPoint(20.0, 20.0), new PdfPoint(320.0, 220.0));
		if (annotSpec4 == null)
		{
			return "图案：矩形构建失败";
		}
		annotSpec4.FillStyle = FillStyles.Hatch;
		annotSpec4.FillColor = PdfContentOps.WithAlpha(PdfContentOps.Pack(byte.MaxValue, byte.MaxValue, 224), 1.0);
		annotSpec4.HatchColor = PdfContentOps.Pack(192, 64, 0);
		int num5 = CountVisuals(AnnotLayer);
		CommitSpec(annotSpec4);
		int value = CountVisuals(AnnotLayer) - num5;
		Microsoft.UI.Xaml.Controls.Image image = AnnotLayer.Children.OfType<Microsoft.UI.Xaml.Controls.Image>().LastOrDefault((Microsoft.UI.Xaml.Controls.Image im) => im.Source is WriteableBitmap);
		if (image != null)
		{
			WriteableBitmap writeableBitmap = (WriteableBitmap)image.Source;
			byte[] array2 = new byte[writeableBitmap.PixelWidth * writeableBitmap.PixelHeight * 4];
			PixelWriter.ReadBack(writeableBitmap, array2);
			int num6 = 0;
			for (int num7 = 3; num7 < array2.Length; num7 += 4)
			{
				if (array2[num7] != 0)
				{
					num6++;
				}
			}
			if (num6 < 50)
			{
				return $"图案填充：图案位图 {writeableBitmap.PixelWidth}×{writeableBitmap.PixelHeight} 里只有 {num6} 个不透明像素（图案没画上）";
			}
			_stLog.Add($"HATCH {annotSpec4.FillStyle} 图案位图={writeableBitmap.PixelWidth}×{writeableBitmap.PixelHeight} 不透明像素={num6} 新增视觉元素={value}");
		}
		else
		{
			Canvas canvas = AnnotLayer.Children.OfType<Canvas>().LastOrDefault((Canvas c) => c.Children.OfType<Microsoft.UI.Xaml.Shapes.Path>().Any());
			if (canvas == null)
			{
				return $"图案填充：渲染端没有产出图案（新增元素 {value}）";
			}
			int num8 = canvas.Children.OfType<Microsoft.UI.Xaml.Shapes.Path>().Count();
			if (num8 < 2)
			{
				return $"图案填充：矢量图案只有 {num8} 个 Path（图案没画上）";
			}
			_stLog.Add($"HATCH {annotSpec4.FillStyle} 矢量 Path={num8} 新增视觉元素={value}");
		}
		UndoAnnot();
		AnnotSpec annotSpec5 = BuildSpec("rect", new PdfPoint(20.0, 420.0), new PdfPoint(320.0, 560.0));
		if (annotSpec5 == null)
		{
			return "高亮：矩形构建失败";
		}
		annotSpec5.FillStyle = FillStyles.Solid;
		annotSpec5.FillColor = PdfContentOps.Pack(byte.MaxValue, 208, 0);
		annotSpec5.FillOpacity = 0.35;
		annotSpec5.IsFillHighlight = false;
		CommitSpec(annotSpec5);
		byte b = RectFillAlpha(annotSpec5);
		if (b != byte.MaxValue)
		{
			return $"高亮：不勾时应为实心填充（α=255），实测 α={b}";
		}
		_mulBdPixels = null;
		_mulBdBmp = null;
		_mulBdPxPerPt = 0.0;
		annotSpec5.IsFillHighlight = true;
		RebuildAnnotLayer();
		var (image2, writeableBitmap2) = MulImageOf(annotSpec5);
		if (image2 == null || writeableBitmap2 == null)
		{
			return "高亮：勾选后没有渲染出 Multiply 合成 Image —— 渲染端没走正片叠底（用户只会看到普通填充）";
		}
		int pixelWidth = writeableBitmap2.PixelWidth;
		int pixelHeight = writeableBitmap2.PixelHeight;
		byte[] array3 = new byte[pixelWidth * pixelHeight * 4];
		PixelWriter.ReadBack(writeableBitmap2, array3);
		byte[] pageBackdrop = GetPageBackdrop();
		var (pwPt, _) = _doc.GetPageSize(_page);
		if (pageBackdrop == null || pwPt <= 0.0 || _backdropW <= 0)
		{
			return "高亮：底图未就绪，无法核验合成数学";
		}
		int backdropW = _backdropW;
		int backdropH = _backdropH;
		double num9 = (double)backdropW / pwPt;
		double dpiScale = Content?.XamlRoot?.RasterizationScale ?? 1.0;
		double num10 = 1.3333333333333333 * _zoom * dpiScale;
		double num11 = Math.Min(annotSpec5.Pts[0].X, annotSpec5.Pts[1].X);
		double num12 = Math.Min(annotSpec5.Pts[0].Y, annotSpec5.Pts[1].Y);
		byte lastMulAlpha = _lastMulAlpha;
		if (lastMulAlpha < 80 || lastMulAlpha > 100)
		{
			return $"高亮：合成 α 应≈89（0.35×255），实测 α={lastMulAlpha}";
		}
		int num13 = PdfContentOps.R(annotSpec5.FillColor);
		int num14 = PdfContentOps.G(annotSpec5.FillColor);
		int num15 = PdfContentOps.B(annotSpec5.FillColor);
		double num16 = (double)(int)lastMulAlpha / 255.0;
		int num17 = 0;
		int num18 = 0;
		int num19 = 0;
		int num20 = Math.Max(1, pixelHeight / 8);
		int num21 = Math.Max(1, pixelWidth / 8);
		for (int num22 = 1; num22 < pixelHeight; num22 += num20)
		{
			for (int num23 = 1; num23 < pixelWidth; num23 += num21)
			{
				(double X, double Y) tuple4 = PageToDisplay(num11 + ((double)num23 + 0.5) / num10, num12 + ((double)num22 + 0.5) / num10);
				double item5 = tuple4.X;
				double item6 = tuple4.Y;
				int num24 = (int)(item5 * num9);
				int num25 = (int)(item6 * num9);
				if (num24 >= 0 && num24 < backdropW && num25 >= 0 && num25 < backdropH)
				{
					int num26 = (num25 * backdropW + num24) * 4;
					int num27 = (num22 * pixelWidth + num23) * 4;
					int num28 = (int)((double)(num15 * pageBackdrop[num26] / 255) * num16);
					int num29 = (int)((double)(num14 * pageBackdrop[num26 + 1] / 255) * num16);
					int num30 = (int)((double)(num13 * pageBackdrop[num26 + 2] / 255) * num16);
					num18++;
					num19 = Math.Max(num19, Math.Max(Math.Abs(num28 - array3[num27]), Math.Max(Math.Abs(num29 - array3[num27 + 1]), Math.Abs(num30 - array3[num27 + 2]))));
					if (Math.Abs(num28 - array3[num27]) > 2 || Math.Abs(num29 - array3[num27 + 1]) > 2 || Math.Abs(num30 - array3[num27 + 2]) > 2 || array3[num27 + 3] != lastMulAlpha)
					{
						num17++;
					}
				}
			}
		}
		if (num18 == 0)
		{
			return "高亮：合成核验采样点为空（形状与底图无交集）";
		}
		if (num17 > 0)
		{
			return $"高亮：正片叠底合成数学不符（{num17}/{num18} 个采样点偏差>2，最大 {num19}）—— " + "应为 out = fill×底图/255 且**预乘 alpha**（非预乘会整体偏亮）";
		}
		_stLog.Add($"HILITE 正片叠底合成 OK：位图={pixelWidth}x{pixelHeight}px α={lastMulAlpha} 采样 {num18} 点（最大偏差 {num19}）｜不勾时实心 α={b}");
		(double, double, double, double)? tuple5 = MulUnionBox();
		if (tuple5.HasValue)
		{
			(double X0, double Y0, double X1, double Y1) ubox = tuple5.GetValueOrDefault();
			if (!(await _gate.WaitAsync(TimeSpan.FromSeconds(8L))))
			{
				return "MUL-RES：渲染门 8 秒内未空闲，分辨率定点判据无法执行";
			}
			double zoom = _zoom;
			try
			{
				double value2 = (_zoom = Math.Min(4.0, 16.0));
				double num32 = ubox.X1 - ubox.X0;
				double ptH = ubox.Y1 - ubox.Y0;
				double num33 = 1.3333333333333333 * _zoom * dpiScale;
				double rdpi = MulBackdropRdpi(num32, ptH, dpiScale, out var capped);
				RenderedBitmap renderedBitmap = RenderMulBackdropCore(_page, num32, ptH, ubox.X0, ubox.Y0, rdpi);
				if (renderedBitmap.Pixels == null || renderedBitmap.Width <= 0)
				{
					return "MUL-RES：并集底图渲染失败（高倍下正片叠底会糊）";
				}
				double num34 = (double)renderedBitmap.Width / num32;
				double num35 = num34 / num33;
				double num36 = ((_backdropW > 0 && pwPt > 0.0) ? ((double)_backdropW / pwPt) : 0.0);
				_stLog.Add($"MUL-RES zoom={value2:F3} 并集底图 {renderedBitmap.Width}x{renderedBitmap.Height}px px/pt={num34:F3} 需={num33:F3} 比值={num35:F3} 触顶={capped} ｜撑场底图对照 px/pt={num36:F3}（比值={num36 / Math.Max(num33, 1E-06):F3}）");
				if (num35 < 0.9)
				{
					return $"MUL-RES：高倍下并集底图仅达屏幕分辨率的 {num35:F3} —— 正片叠底会糊（应 ≥0.9）";
				}
			}
			finally
			{
				_zoom = zoom;
				_gate.Release();
			}
			UndoAnnot();
			AnnotSpec annotSpec6 = BuildSpec("rect", new PdfPoint(40.0, 40.0), new PdfPoint(240.0, 160.0));
			if (annotSpec6 == null)
			{
				return "范围框：矩形构建失败";
			}
			CommitSpec(annotSpec6);
			SelectAnnot(annotSpec6);
			double num37 = 1.3333333333333333;
			double num38 = Math.Min(annotSpec6.Pts[0].X, annotSpec6.Pts[1].X);
			double num39 = Math.Min(annotSpec6.Pts[0].Y, annotSpec6.Pts[1].Y);
			double num40 = Math.Max(annotSpec6.Pts[0].X, annotSpec6.Pts[1].X);
			double num41 = Math.Max(annotSpec6.Pts[0].Y, annotSpec6.Pts[1].Y);
			Microsoft.UI.Xaml.Shapes.Rectangle rectangle = AnnotLayer.Children.OfType<Microsoft.UI.Xaml.Shapes.Rectangle>().FirstOrDefault((Microsoft.UI.Xaml.Shapes.Rectangle r) => r.Tag as string == "hl-band:seladorn");
			if (rectangle == null)
			{
				SelectAnnot(null);
				return "范围框：选中后渲染层没有虚线框";
			}
			double left = Canvas.GetLeft(rectangle);
			double top = Canvas.GetTop(rectangle);
			bool num42 = Math.Abs(left - num38 * num37) <= 0.6 && Math.Abs(top - num39 * num37) <= 0.6 && Math.Abs(rectangle.Width - (num40 - num38) * num37) <= 0.6 && Math.Abs(rectangle.Height - (num41 - num39) * num37) <= 0.6;
			SelectAnnot(null);
			if (!num42)
			{
				return $"范围框：与 bbox 不对齐（框=({left:F1},{top:F1}) {rectangle.Width:F1}×{rectangle.Height:F1}；期望=({num38 * num37:F1},{num39 * num37:F1}) {(num40 - num38) * num37:F1}×{(num41 - num39) * num37:F1}）";
			}
			_stLog.Add($"SELBOX 选中框与 bbox 对齐：({left:F1},{top:F1}) {rectangle.Width:F1}×{rectangle.Height:F1}");
			UndoAnnot();
			_stampLabel = StampLabels[^1];
			AnnotSpec annotSpec7 = BuildSpec("stamp", new PdfPoint(30.0, 300.0), new PdfPoint(180.0, 360.0));
			if (annotSpec7 == null || annotSpec7.Type != "stamp")
			{
				return "图章：构建失败";
			}
			if (annotSpec7.StampLabel != _stampLabel)
			{
				return "图章：可选章内容未落进 spec（得到 " + annotSpec7.StampLabel + "）";
			}
			if ((annotSpec7.StampOutline?.Count ?? 0) == 0)
			{
				return "图章：字形轮廓为空";
			}
			_stLog.Add($"STAMP 章={annotSpec7.StampLabel} 子路径={annotSpec7.StampOutline.Count} 可选={StampLabels.Length}种");
			AnnotSpec sc = BuildSpec("snapshot", new PdfPoint(60.0, 420.0), new PdfPoint(260.0, 540.0));
			if (sc == null)
			{
				return "快照：构建失败";
			}
			if (!(await CaptureForSnapshotAsync(sc)))
			{
				return "快照：像素抓取失败";
			}
			if (sc.RasterBgra == null || sc.RasterW < 2 || sc.RasterH < 2)
			{
				return "快照：位图为空";
			}
			CommitSpec(sc);
			int num43 = AnnotLayer.Children.OfType<Microsoft.UI.Xaml.Controls.Image>().Count();
			if (num43 == 0)
			{
				return "快照：渲染层没有 Image 元素";
			}
			_stLog.Add($"SNAPSHOT {sc.RasterW}x{sc.RasterH}px 渲染Image={num43}");
			UndoAnnot();
			await ApplyAnnotIconsAsync();
			string[] array4 = new string[13]
			{
				"Rect", "Ellipse", "Pen", "Line", "Polyline", "Polygon", "Text", "Highlight", "Underline", "StrikeOut",
				"Squiggly", "Stamp", "Snapshot"
			};
			string[] array5 = array4.Where((string k) => !Icons.Exists(k)).ToArray();
			if (array5.Length != 0)
			{
				return $"SVG 图标缺失 {array5.Length} 个：{string.Join(",", array5)}";
			}
			int num44 = AnnotToolButtons.Count((ToggleButton toggleButton2) => toggleButton2.Content is Microsoft.UI.Xaml.Controls.Image);
			if (num44 < array4.Length)
			{
				return $"工具条图标只上了 {num44}/{array4.Length} 个（染色/加载失败会退化成字符占位）";
			}
			_stLog.Add($"ICON {array4.Length} 个 SVG 就位，工具条 {num44} 个按钮已换成 Image");
			(ToggleButton, string)[] array6 = AnnotIconTargets();
			for (int i = 0; i < array6.Length; i++)
			{
				var (toggleButton, value3) = array6[i];
				if (toggleButton?.Content is Microsoft.UI.Xaml.Controls.Image)
				{
					double num45 = toggleButton.ActualWidth - toggleButton.Padding.Left - toggleButton.Padding.Right - toggleButton.BorderThickness.Left - toggleButton.BorderThickness.Right;
					double num46 = toggleButton.ActualHeight - toggleButton.Padding.Top - toggleButton.Padding.Bottom - toggleButton.BorderThickness.Top - toggleButton.BorderThickness.Bottom;
					if (num45 < 20.0 || num46 < 20.0)
					{
						return $"{value3}：按钮内容区只有 {num45:F0}x{num46:F0} dip，装不下 {20.0} dip 图标（padding={toggleButton.Padding.Left:F0},{toggleButton.Padding.Top:F0}）⇒ 图标两侧会被裁";
					}
				}
			}
			_stLog.Add($"ICON-FIT {num44} 个按钮的内容区都 ≥ {20.0} dip（padding 已清零）");
			RefreshAnnoPanelList();
			int currentRows = _annotationRows.Count(row => row.Page == _page);
			if (currentRows != AnnotsHere.Count)
			{
				return $"当前页的批注清单项数 {currentRows} 不等于批注数 {AnnotsHere.Count}";
			}
			_stLog.Add($"ANNOTLIST 当前页项数={currentRows}");
			AnnotSpec annotSpec8 = AnnotsHere.FirstOrDefault((AnnotSpec a) => a.Type == "rect") ?? AnnotsHere[0];
			SelectAnnot(annotSpec8);
			if (AnnoPropsBlock.Visibility != Visibility.Visible)
			{
				return "属性面板：选中后未展开批注属性";
			}
			double thickness = annotSpec8.Thickness;
			double num47 = thickness / 72.0 * 25.4;
			double nextPreset = PropThickness.Value < PropThickness.Maximum ? PropThickness.Value + 1 : PropThickness.Value - 1;
			double value4 = ThicknessFromSlider(nextPreset);
			PropThickness.Value = nextPreset;
			if (Math.Abs(annotSpec8.Thickness - thickness) < 1E-06)
			{
				return $"属性面板：改线宽({num47:F1}->{value4:F1}mm) 没有写回批注（仍 {annotSpec8.Thickness:F2}pt）";
			}
			UndoAnnot();
			if (Math.Abs(annotSpec8.Thickness - thickness) > 1E-06)
			{
				return $"属性面板：改线宽的撤销没还原（{annotSpec8.Thickness:F2} 不等于 {thickness:F2}）";
			}
			_stLog.Add($"PROPEDIT 线宽 {num47:F1}mm -> {value4:F1}mm -> 撤销还原 {annotSpec8.Thickness / 72.0 * 25.4:F1}mm");
			SelectAnnot(annotSpec8);
			double num48 = annotSpec8.Thickness / 72.0 * 25.4;
			PropThicknessBox.Text = "1.7";
			CommitThicknessBox();
			double num49 = annotSpec8.Thickness / 72.0 * 25.4;
			if (Math.Abs(num49 / 0.5 - Math.Round(num49 / 0.5)) > 1E-06)
			{
				return $"线宽手输：1.7 未被吸附到 0.5 网格（得到 {num49:F3}mm）";
			}
			if (Math.Abs(num49 - 1.5) > 1E-06 && Math.Abs(num49 - 2.0) > 1E-06)
			{
				return $"线宽手输：1.7 吸附结果 {num49:F2} 既不是 1.5 也不是 2.0";
			}
			_stLog.Add($"THICKBOX 手输 1.7mm -> 吸附 {num49:F1}mm");
			PropThicknessBox.Text = "99";
			CommitThicknessBox();
			double num50 = annotSpec8.Thickness / 72.0 * 25.4;
			if (Math.Abs(num50 - 8.0) > 1E-06)
			{
				return $"线宽手输：99 未夹取到上限 8.0mm（得到 {num50:F2}mm）";
			}
			_stLog.Add($"THICKBOX 手输 99mm -> 夹取 {num50:F1}mm");
			double num51 = annotSpec8.Thickness / 72.0 * 25.4;
			PropThicknessBox.Text = "abc";
			CommitThicknessBox();
			double num52 = annotSpec8.Thickness / 72.0 * 25.4;
			if (Math.Abs(num52 - num51) > 1E-06)
			{
				return $"线宽手输：非法文本 \"abc\" 竟然改动了线宽（{num51:F1} -> {num52:F1}mm）";
			}
			if (PropThicknessBox.Text != FormatMm(num52))
			{
				return $"线宽手输：非法文本回滚后输入框未复位（显示 \"{PropThicknessBox.Text}\"，应 \"{FormatMm(num52)}\"）";
			}
			_stLog.Add($"THICKBOX 非法输入回滚 OK（保持 {num52:F1}mm，框已复位）");
			double value5 = annotSpec8.Thickness / 72.0 * 25.4;
			PropThicknessBox.Text = "3.0";
			CommitThicknessBox(rollback: true);
			if (PropThicknessBox.Text != FormatMm(value5))
			{
				return "线宽手输：Esc 回滚后输入框显示 \"" + PropThicknessBox.Text + "\"，应回到 " + FormatMm(value5);
			}
			_stLog.Add("THICKBOX Esc 回滚 OK（框复位到 " + FormatMm(value5) + "mm）");
			UndoAnnot();
			UndoAnnot();
			if (Math.Abs(annotSpec8.Thickness / 72.0 * 25.4 - num48) > 1E-06)
			{
				return $"线宽手输：撤销未还原（{annotSpec8.Thickness / 72.0 * 25.4:F2} 不等于 {num48:F2}mm）";
			}
			SelectAnnot(null);
			SetAnnotTool(null);
			double num53 = 1.3333333333333333;
			_ = 1.0 / (num53 * _zoom);
			AnnotSpec rs = new AnnotSpec
			{
				Type = "rect",
				Color = _annotStroke,
				Pts = 
				{
					new PdfPoint(20.0, 20.0),
					new PdfPoint(320.0, 220.0)
				}
			};
			AnnotsHere.Add(rs);
			RebuildAnnotLayer();
			SelectAnnot(rs);
			RefreshPropPanel();
			PdfPoint p = new PdfPoint(110.0, 95.0);
			var (num54, num55) = ToPagePt(Dip(p, 1.0));
			if (Math.Abs(num54 - 110.0) > 0.5 || Math.Abs(num55 - 95.0) > 0.5)
			{
				return $"COORDFIX 页点(110,95) → 内容 DIP → 页点 = ({num54:F1},{num55:F1})（换算漏了层缩放？）";
			}
			Windows.Foundation.Point point = ToDip(p);
			Windows.Foundation.Point point2 = Dip(p, 1.0);
			if (Math.Abs(point.X - point2.X) > 0.5 || Math.Abs(point.Y - point2.Y) > 0.5)
			{
				return $"COORDFIX 生产换算 ToDip=({point.X:F1},{point.Y:F1}) ≠ 独立推导 ({point2.X:F1},{point2.Y:F1})";
			}
			_stLog.Add($"COORDFIX 页点↔内容DIP 自洽（zoom={_zoom:F3} 因子 DipPerPt×zoom={num53 * _zoom:F3} 生产={point.X:F2} 独立={point2.X:F2}）");
			PropLineStyle.SelectedIndex = 1;
			if (rs.LineStyle != LineStyles.Dash)
			{
				return "线型：面板选「虚线」没有写回 spec";
			}
			bool flag = AnnotLayer.Children.OfType<Shape>().Any((Shape sh) =>
			{
				if (sh.Tag as string == "hl-band:" + rs.Id)
				{
					DoubleCollection strokeDashArray = sh.StrokeDashArray;
					if ((object)strokeDashArray != null)
					{
						return strokeDashArray.Count > 0;
					}
					return false;
				}
				return false;
			});
			if (!flag)
			{
				return "线型：spec 已改为虚线，但**渲染层**没有 StrokeDashArray（屏幕仍画实线）";
			}
			_stLog.Add($"LINESTYLE 面板→spec→渲染 全通（虚线 dash={flag}）");
			int num56 = GetHandlePoints(rs).Count((PdfPoint h) => HitTestHandle(Dip(h, 1.0)) >= 0);
			if (num56 != 8)
			{
				return $"手柄命中：8 个只有 {num56} 个命中（编辑入口不可用）";
			}
			_stLog.Add("HANDLES 8/8 可命中（rect）");
			RebuildAnnotLayer();
			List<Microsoft.UI.Xaml.Shapes.Rectangle> list = (from r in AnnotLayer.Children.OfType<Microsoft.UI.Xaml.Shapes.Rectangle>()
				where r.Tag as string == "hl-band:seladorn"
				select r).Skip(1).ToList();
			if (list.Count != 8)
			{
				return $"手柄：选中装饰里只有 {list.Count} 个手柄方块（应 8 个）";
			}
			double num57 = list[0].Width * _zoom;
			if (Math.Abs(num57 - 8.0) > 0.05)
			{
				return $"手柄：屏幕尺寸 {num57:F2} DIP ≠ {8.0} DIP（层坐标没除以缩放 ⇒ 缩放后小到看不见）";
			}
			_stLog.Add($"HANDLESIZE 屏幕={num57:F2}dip 恒定（层坐标 {list[0].Width:F2} × zoom {_zoom:F3}）");
			PdfPoint p2 = GetHandlePoints(rs)[4];
			Windows.Foundation.Point pt = Dip(p2, 1.0);
			double num58 = rs.Pts.Max((PdfPoint pdfPoint) => pdfPoint.X) - rs.Pts.Min((PdfPoint pdfPoint) => pdfPoint.X);
			(double, double) tuple8 = PageDeltaToDipDelta(30.0, 30.0);
			BeginGeom(GeomDrag.Resize, pt, 4, -1);
			UpdateGeomDrag(new Windows.Foundation.Point(pt.X + tuple8.Item1, pt.Y + tuple8.Item2));
			EndGeomDrag();
			double num59 = rs.Pts.Max((PdfPoint pdfPoint) => pdfPoint.X) - rs.Pts.Min((PdfPoint pdfPoint) => pdfPoint.X);
			if (!(num59 > num58 + 1.0))
			{
				return $"缩放：宽度 {num58:F1} → {num59:F1} 页点（没有变大）";
			}
			UndoAnnot();
			double num60 = rs.Pts.Max((PdfPoint pdfPoint) => pdfPoint.X) - rs.Pts.Min((PdfPoint pdfPoint) => pdfPoint.X);
			if (Math.Abs(num60 - num58) > 0.5)
			{
				return $"缩放撤销：应回到 {num58:F1}，实际 {num60:F1}";
			}
			_stLog.Add($"RESIZE 宽 {num58:F1}→{num59:F1}→撤销 {num60:F1} 页点（手柄 4）");
			AnnotSpec pl = new AnnotSpec
			{
				Type = "polyline",
				Color = _annotStroke,
				Pts = 
				{
					new PdfPoint(200.0, 200.0),
					new PdfPoint(260.0, 230.0),
					new PdfPoint(320.0, 200.0)
				}
			};
			AnnotsHere.Add(pl);
			RebuildAnnotLayer();
			SelectAnnot(pl);
			int num61 = Enumerable.Count(pl.Pts, (PdfPoint p4) => HitTestVertex(Dip(p4, 1.0)) >= 0);
			if (num61 != pl.Pts.Count)
			{
				return $"顶点命中：{pl.Pts.Count} 个只有 {num61} 个命中";
			}
			PdfPoint p3 = pl.Pts[1];
			Windows.Foundation.Point pt2 = Dip(p3, 1.0);
			BeginGeom(GeomDrag.Vertex, pt2, -1, 1);
			UpdateGeomDrag(new Windows.Foundation.Point(pt2.X + 30.0, pt2.Y + 10.0));
			EndGeomDrag();
			(double, double) tuple9 = DipDeltaToPagePt(30.0, 10.0);
			if (Math.Abs(pl.Pts[1].X - p3.X - tuple9.Item1) > 0.5 || Math.Abs(pl.Pts[1].Y - p3.Y - tuple9.Item2) > 0.5)
			{
				return $"顶点拖动：页点位移与鼠标位移不符（实测 Δ=({pl.Pts[1].X - p3.X:F1},{pl.Pts[1].Y - p3.Y:F1})，期望 ({tuple9.Item1:F1},{tuple9.Item2:F1})）";
			}
			UndoAnnot();
			if (Math.Abs(pl.Pts[1].X - p3.X) > 0.5 || Math.Abs(pl.Pts[1].Y - p3.Y) > 0.5)
			{
				return "顶点拖动撤销：没还原";
			}
			_stLog.Add("VERTEX 命中 3/3（polyline）");
			_stLog.Add($"VERTEXDRAG 顶点1 页点 ({p3.X:F0},{p3.Y:F0})→({p3.X + tuple9.Item1:F0},{p3.Y + tuple9.Item2:F0})→撤销还原");
			SelectAnnot(rs);
			double x = rs.Pts[0].X;
			double y = rs.Pts[0].Y;
			Windows.Foundation.Point pt3 = Dip(new PdfPoint(x + 10.0, y + 10.0), 1.0);
			BeginGeom(GeomDrag.Move, pt3, -1, -1);
			UpdateGeomDrag(new Windows.Foundation.Point(pt3.X + 25.0, pt3.Y + 15.0));
			EndGeomDrag();
			(double, double) tuple10 = DipDeltaToPagePt(25.0, 15.0);
			if (Math.Abs(rs.Pts[0].X - x - tuple10.Item1) > 0.5 || Math.Abs(rs.Pts[0].Y - y - tuple10.Item2) > 0.5)
			{
				return $"移动：页点位移与鼠标位移不符（实测 Δ=({rs.Pts[0].X - x:F1},{rs.Pts[0].Y - y:F1})，期望 ({tuple10.Item1:F1},{tuple10.Item2:F1})）";
			}
			UndoAnnot();
			if (Math.Abs(rs.Pts[0].X - x) > 0.5 || Math.Abs(rs.Pts[0].Y - y) > 0.5)
			{
				return "移动撤销：没还原";
			}
			_stLog.Add($"MOVE 位移 ({tuple10.Item1:F1},{tuple10.Item2:F1}) 页点 + 撤销 OK");
			SelectAnnot(rs);
			double x2 = rs.Pts[0].X;
			double y2 = rs.Pts[0].Y;
			Windows.Foundation.Point pt4 = Dip(new PdfPoint(x2 + 10.0, y2 + 10.0), 1.0);
			BeginGeom(GeomDrag.Move, pt4, -1, -1);
			UpdateGeomDrag(new Windows.Foundation.Point(pt4.X + 40.0, pt4.Y + 25.0));
			List<FrameworkElement> list2 = (from el in AnnotLayer.Children.OfType<FrameworkElement>()
				where el.Tag as string == "hl-band:ghost"
				select el).ToList();
			if (list2.Count == 0)
			{
				return "残影：拖动中渲染层没有 ghost 元素（原位没留阴影）";
			}
			double opacity = list2[0].Opacity;
			if (Math.Abs(opacity - 0.3) > 0.02)
			{
				return $"残影：整体不透明度应≈{0.3:F2}，实测 {opacity:F2}";
			}
			Microsoft.UI.Xaml.Shapes.Rectangle rectangle2 = (from r in list2.OfType<Microsoft.UI.Xaml.Shapes.Rectangle>()
				orderby r.Width * r.Height descending
				select r).FirstOrDefault();
			if (rectangle2 == null)
			{
				return "残影：ghost 里没有可见矩形（几何画法漂移？）";
			}
			List<Microsoft.UI.Xaml.Shapes.Rectangle> list3 = (from r in list2.OfType<Microsoft.UI.Xaml.Shapes.Rectangle>()
				where r.Width < 10.0 && r.Height < 10.0
				select r).ToList();
			if (list3.Count > 0)
			{
				return $"残影：ghost 里混进了 {list3.Count} 个手柄（残影不该画选中装饰）";
			}
			double left2 = Canvas.GetLeft(rectangle2);
			double top2 = Canvas.GetTop(rectangle2);
			if (Math.Abs(left2 - x2 * 1.3333333333333333) > 1.0 || Math.Abs(top2 - y2 * 1.3333333333333333) > 1.0)
			{
				return $"残影：位置应是原位 ({x2 * 1.3333333333333333:F1},{y2 * 1.3333333333333333:F1})，实测 ({left2:F1},{top2:F1})（画到了新位置 = 残影没意义）";
			}
			var movedRectangle = RenderedHighlightBands(rs.Id).FirstOrDefault();
			var expectedOffset = DipDeltaToPagePt(40.0, 25.0);
			if (movedRectangle?.RenderTransform is not TranslateTransform translation ||
				Math.Abs(translation.X - ViewportZoomMath.PtToDip(expectedOffset.Item1)) > 1.0 ||
				Math.Abs(translation.Y - ViewportZoomMath.PtToDip(expectedOffset.Item2)) > 1.0)
			{
				return "残影：可见批注的预览位移与指针不一致";
			}
			if (Math.Abs(rs.Pts[0].X - x2) > 0.01 || Math.Abs(rs.Pts[0].Y - y2) > 0.01)
			{
				return "残影：松手前已写入批注几何";
			}
			_stLog.Add($"GHOST 拖动中 原位残影 {list2.Count} 个 α={opacity:F2} ｜可见批注平移 ({translation.X:F1},{translation.Y:F1})，几何待提交");
			EndGeomDrag();
			if (AnnotLayer.Children.OfType<FrameworkElement>().Any((FrameworkElement el) => el.Tag as string == "hl-band:ghost"))
			{
				return "残影：抬手后 ghost 元素仍在（应随重绘消失）";
			}
			(double, double) tuple11 = DipDeltaToPagePt(40.0, 25.0);
			if (Math.Abs(rs.Pts[0].X - x2 - tuple11.Item1) > 0.5 || Math.Abs(rs.Pts[0].Y - y2 - tuple11.Item2) > 0.5)
			{
				return $"残影：几何被污染（期望 ({x2 + tuple11.Item1:F1},{y2 + tuple11.Item2:F1})，实测 ({rs.Pts[0].X:F1},{rs.Pts[0].Y:F1})）—— 临时换 Pts 没还原干净";
			}
			UndoAnnot();
			if (Math.Abs(rs.Pts[0].X - x2) > 0.5)
			{
				return "残影：撤回复原失败";
			}
			_stLog.Add($"GHOST 抬手后消失 + 几何未污染（撤销回 {rs.Pts[0].X:F0}）");
			SelectAnnot(rs);
			int count3 = AnnotsHere.Count;
			DeleteSelected();
			if (AnnotsHere.Count != count3 - 1 || AnnotsHere.Contains(rs))
			{
				return "删除选中：批注没被删掉";
			}
			UndoAnnot();
			if (!AnnotsHere.Contains(rs))
			{
				return "删除选中：撤销后没回来";
			}
			_stLog.Add($"DELSEL 删除+撤销 OK（{count3}→{count3 - 1}→{count3}）");
			int count4 = AnnotsHere.Count;
			ClearPageAnnots();
			if (AnnotsHere.Count != 0)
			{
				return $"清除本页：应清空，实际剩 {AnnotsHere.Count}";
			}
			UndoAnnot();
			if (AnnotsHere.Count != count4)
			{
				return $"清除本页：一步撤销后应回到 {count4}，实际 {AnnotsHere.Count}";
			}
			_stLog.Add($"CLEARPAGE 清空+一步撤销 OK（{count4}→0→{count4}）");
			AnnotsHere.RemoveAll((AnnotSpec a) => a.Id == rs.Id || a.Id == pl.Id);
			SelectAnnot(null);
			RebuildAnnotLayer();
			PropLineStyle.SelectedIndex = 0;
			AnnotSpec fs = new AnnotSpec
			{
				Type = "rect",
				Color = _annotStroke,
				FillColor = 4294967040u,
				FillStyle = FillStyles.Hatch,
				Pts = 
				{
					new PdfPoint(100.0, 100.0),
					new PdfPoint(200.0, 160.0)
				}
			};
			AnnotsHere.Add(fs);
			RebuildAnnotLayer();
			SelectAnnot(fs);
			RefreshPropPanel();
			double num62 = 35.27777777777777;
			double num63 = 35.27777777777777;
			if (!double.TryParse(PropGeoX.Text, out var result) || Math.Abs(result - num62) > 0.2)
			{
				return $"几何位置：X 显示「{PropGeoX.Text}」，应为 {num62:F1} mm";
			}
			if (!double.TryParse(PropGeoW.Text, out var result2) || Math.Abs(result2 - num63) > 0.2)
			{
				return $"几何位置：W 显示「{PropGeoW.Text}」，应为 {num63:F1} mm";
			}
			_stLog.Add($"GEOPOS X={PropGeoX.Text} Y={PropGeoY.Text} W={PropGeoW.Text} H={PropGeoH.Text} mm（只读）");
			if (PropFillScale.Minimum != 50 || PropFillScale.Maximum != 200 || PropFillScale.Value != 100)
			{
				return "图案比例百分比的默认值或范围有误";
			}
			PropFillScale.Value = 137;
			if (Math.Abs(fs.FillScaleRatio - 1.37) > 1E-06)
			{
				return "图案比例没有保存输入的 137%";
			}
			PropFillScale.Value = 100;
			if (fs.FillScaleOverride.HasValue)
			{
				return "图案比例没有恢复为 100%";
			}
			_stLog.Add("图案比例可输入 137%，也可恢复为 100%");
			PropFillLineWidth.SelectedIndex = 3;
			if (Math.Abs(fs.FillLineWidth - 2.6) > 1E-06)
			{
				return $"图案线宽：没写回（{fs.FillLineWidth}）";
			}
			_stLog.Add("FILLLW 线宽=2.6 写回 OK");
			UndoAnnot();
			if (fs.FillScaleOverride.HasValue || Math.Abs(fs.FillLineWidth - 0.8) > 1E-06 || Math.Abs(fs.FillDotSize - 1.0) > 1E-06)
			{
				return $"属性撤销不完整：override={(fs.FillScaleOverride.HasValue ? "有" : "无")} 线宽={fs.FillLineWidth} 点={fs.FillDotSize}";
			}
			_stLog.Add($"FILLUNDO 撤销 → 线宽={fs.FillLineWidth:F1} 点={fs.FillDotSize:F1} override=无 OK");
			int num64 = 0;
			int num65 = PropHatch.Items.OfType<ComboBoxItem>().Count((ComboBoxItem comboBoxItem2) => (int)(comboBoxItem2.Tag ?? ((object)(-1))) == 16);
			int num66 = PropHatch.Items.OfType<ComboBoxItem>().Count((ComboBoxItem comboBoxItem2) => (int)(comboBoxItem2.Tag ?? ((object)(-1))) == 17);
			if (num65 != 0 || num66 != 0)
			{
				num64++;
				_stLog.Add($"DOTDENS ✗ 下拉仍含废弃项 Dots20×{num65} Dots30×{num66}");
			}
			if (!PropHatch.Items.OfType<ComboBoxItem>().Any((ComboBoxItem comboBoxItem2) => (int)(comboBoxItem2.Tag ?? ((object)(-1))) == 10))
			{
				num64++;
				_stLog.Add("DOTDENS ✗ 下拉缺「点阵」项");
			}
			int num67 = -1;
			for (int num68 = 0; num68 < PropHatch.Items.Count; num68++)
			{
				if (PropHatch.Items[num68] is ComboBoxItem { Tag: var obj3 })
				{
					if (obj3 == null)
					{
						obj3 = -1;
					}
					if ((int)obj3 == 10)
					{
						num67 = num68;
						break;
					}
				}
			}
			if (num67 < 0)
			{
				return "点阵密度：下拉里没有「点阵」项，无法继续";
			}
			PropHatch.SelectedIndex = num67;
			if (fs.FillStyle != FillStyles.Dots)
			{
				return $"点阵密度：选「点阵」没写回 spec（{fs.FillStyle}）";
			}
			if (PropDotDensityGroup.Visibility != Visibility.Visible)
			{
				num64++;
				_stLog.Add("DOTDENS ✗ 点阵时密度组未显示");
			}
			if (PropDotDensity.Items.Count != 2)
			{
				num64++;
				_stLog.Add($"DOTDENS ✗ 密度档位={PropDotDensity.Items.Count}（应 2）");
			}
			if (PropFillScale.Visibility != Visibility.Collapsed)
			{
				num64++;
				_stLog.Add("DOTDENS ✗ 点阵时「图案比例」仍可编辑（应与密度下拉互斥）");
			}
			for (int num69 = 1; num69 >= 0; num69--)
			{
				PropDotDensity.SelectedIndex = num69;
				double num70 = HatchLibrary.DotDensityScale((DotDensity)num69);
				if (!fs.FillScaleOverride.HasValue || Math.Abs(fs.FillScaleOverride.Value - num70) > 1E-09)
				{
					num64++;
					_stLog.Add($"DOTDENS ✗ 档{num69} 写回={fs.FillScaleOverride?.ToString("F4") ?? "null"}≠{num70:F4}");
				}
			}
			fs.FillScaleOverride = HatchLibrary.LegacyDenseScale;
			RefreshPropPanel();
			if (PropDotDensity.SelectedIndex != 1)
			{
				num64++;
				_stLog.Add($"DOTDENS ✗ 旧密档回填={PropDotDensity.SelectedIndex}（应归一为 {1}「中」）");
			}
			PropHatch.SelectedIndex = PropHatch.Items.OfType<ComboBoxItem>().Select((ComboBoxItem item9, int item10) => (x: item9, i: item10)).First(((ComboBoxItem x, int i) t) => (int)(t.x.Tag ?? ((object)(-1))) == 2)
				.i;
			if (PropDotDensityGroup.Visibility != Visibility.Collapsed)
			{
				num64++;
				_stLog.Add("DOTDENS ✗ 非点阵时密度组未隐藏");
			}
			if (PropPanelReentryDropped != 0)
			{
				num64++;
				_stLog.Add($"DOTDENS ✗ 面板刷新发生重入 {PropPanelReentryDropped} 次 —— _propUpdating 保护被破坏，随时可能崩溃（禁止嵌套置位）");
			}
			else
			{
				_stLog.Add("DOTDENS-REENTRY ✅ 切换密度/图案期间面板零重入（_propUpdating 保护完整）");
			}
			if (num64 > 0)
			{
				return $"点阵密度自检 {num64} 项不符（见日志 DOTDENS ✗）";
			}
			_stLog.Add("DOTDENS 单图案+两档 OK：下拉无废弃项 · 两档写回值一致 · 回填(旧密→中)/互斥/隐藏全通");
			AnnotSpec annotSpec9 = AnnotsHere.First((AnnotSpec a) => a.Id == fs.Id);
			double num71 = 0.0;
			double num72 = 0.0;
			try
			{
				(num71, num72) = doc.GetPageSize(_page);
			}
			catch
			{
			}
			if (num71 <= 0.0)
			{
				num71 = 2384.0;
			}
			if (num72 <= 0.0)
			{
				num72 = 1684.0;
			}
			double num73 = num71 * 0.12;
			double num74 = num72 * 0.09;
			annotSpec9.Pts.Clear();
			annotSpec9.Pts.Add(new PdfPoint(num71 * 0.4, num72 * 0.4));
			annotSpec9.Pts.Add(new PdfPoint(num71 * 0.4 + num73, num72 * 0.4 + num74));
			annotSpec9.FillStyle = FillStyles.Dots;
			annotSpec9.FillColor = 0u;
			annotSpec9.HatchColor = 4278190080u;
			List<(string, double)> list4 = new List<(string, double)>();
			DotDensity[] array7 = new DotDensity[2]
			{
				DotDensity.Sparse,
				DotDensity.Medium
			};
			for (int i = 0; i < array7.Length; i++)
			{
				DotDensity d = array7[i];
				annotSpec9.FillScaleOverride = HatchLibrary.DotDensityScale(d);
				double num75 = double.MaxValue;
				for (int num76 = 0; num76 < 3; num76++)
				{
					Stopwatch stopwatch = Stopwatch.StartNew();
					RebuildAnnotLayer();
					stopwatch.Stop();
					if (stopwatch.Elapsed.TotalMilliseconds < num75)
					{
						num75 = stopwatch.Elapsed.TotalMilliseconds;
					}
				}
				list4.Add((d.ToString(), num75));
			}
			double item7 = list4[0].Item2;
			double item8 = list4[1].Item2;
			double value7 = item8 / Math.Max(item7, 0.01);
			_stLog.Add($"DOTDENS-COST 区域={num73:F0}×{num74:F0}pt zoom={_zoom:F2} 疏={item7:F1}ms 中={item8:F1}ms（中/疏={value7:F2}×）");
			if (item7 > 0.5 && item8 > 800.0)
			{
				_stLog.Add($"DOTDENS-COST ✗ 中档耗时 {item8:F1}ms 超 800ms（应 <500ms）—— 疑似 `HatchRenderer.Build` 回退成逐元素建 Shape/Path");
				dotDensCostBad = true;
			}
			else
			{
				_stLog.Add($"DOTDENS-COST ✅ 中档 {item8:F1}ms 可接受（矢量 Path 恒 ≤3；Geometry 数 ∝ 密度但逐 Shape 已解耦）");
			}
			PropHatch.SelectedIndex = PropHatch.Items.OfType<ComboBoxItem>().Select((ComboBoxItem item9, int item10) => (x: item9, i: item10)).First(((ComboBoxItem x, int i) t) => (int)(t.x.Tag ?? ((object)(-1))) == 2)
				.i;
			AnnotsHere.RemoveAll((AnnotSpec a) => a.Id == fs.Id);
			SelectAnnot(null);
			RebuildAnnotLayer();
			AnnotSpec pk = new AnnotSpec
			{
				Type = "rect",
				Color = _annotStroke,
				Pts = 
				{
					new PdfPoint(60.0, 60.0),
					new PdfPoint(160.0, 130.0)
				}
			};
			AnnotsHere.Add(pk);
			RebuildAnnotLayer();
			Windows.Foundation.Point contentPt = Dip(new PdfPoint(110.0, 95.0), 1.0);
			if (HitTestAnnot(contentPt) != pk)
			{
				return "命中：矩形包围盒中心**没命中**（视觉命中恒为空的根因未修）";
			}
			double num77 = 100.0;
			double num78 = 100.0;
			foreach (AnnotSpec item10 in AnnotsHere)
			{
				foreach (PdfPoint pt5 in item10.Pts)
				{
					num77 = Math.Max(num77, pt5.X);
					num78 = Math.Max(num78, pt5.Y);
				}
				List<PdfRect> quadRects = item10.QuadRects;
				if (quadRects == null || quadRects.Count <= 0)
				{
					continue;
				}
				foreach (PdfRect quadRect in item10.QuadRects)
				{
					num77 = Math.Max(num77, quadRect.X + quadRect.Width);
					num78 = Math.Max(num78, quadRect.Y + quadRect.Height);
				}
			}
			num77 += 500.0;
			num78 += 500.0;
			if (HitTestAnnot(Dip(new PdfPoint(num77, num78), 1.0)) != null)
			{
				return $"命中：远点 ({num77:F0},{num78:F0}) 也命中了（容差过大 / 坐标口径不对）";
			}
			AnnotSpec ln = new AnnotSpec
			{
				Type = "polyline",
				Color = _annotStroke,
				Pts = 
				{
					new PdfPoint(300.0, 300.0),
					new PdfPoint(400.0, 300.0)
				}
			};
			AnnotsHere.Add(ln);
			RebuildAnnotLayer();
			if (HitTestAnnot(Dip(new PdfPoint(350.0, 302.0), 1.0)) != ln)
			{
				return "命中：折线中段 2pt 外没命中（线段距离判据没生效）";
			}
			if (HitTestAnnot(Dip(new PdfPoint(350.0, 360.0), 1.0)) == ln)
			{
				return "命中：折线外 60pt 也命中（退化成包围盒了）";
			}
			_stLog.Add($"PICK 包围盒 + 线段距离判据 OK（rect 中心命中 / 动态远点 ({num77:F0},{num78:F0}) 不命中 / 折线 2pt 命中 60pt 不命中）");
			int value8 = VisualTreeHelper.FindElementsInHostCoordinates(Dip(new PdfPoint(110.0, 95.0), 1.0), AnnotLayer).OfType<FrameworkElement>().Count((FrameworkElement el) => (el.Tag as string)?.StartsWith("hl-band:", StringComparison.Ordinal) ?? false);
			_stLog.Add($"VISUALHIT 旧口径命中元素数={value8} 层可命中={AnnotLayer.IsHitTestVisible} 子元素数={AnnotLayer.Children.Count}");
			CursorMode cursorModeNow = CursorModeNow;
			CursorMode[] array8 = new CursorMode[2]
			{
				CursorMode.Hand,
				CursorMode.Select
			};
			foreach (CursorMode cursorMode in array8)
			{
				SetCursorMode(cursorMode);
				SelectAnnot(null);
				if (!TryPickAnnotAt(Dip(new PdfPoint(110.0, 95.0), 1.0)))
				{
					return $"PICKMODE {cursorMode} 模式下点中批注**没有被选中**（门控把该模式排除了）";
				}
				if (_selSpec != pk)
				{
					return $"PICKMODE {cursorMode} 模式下 TryPickAnnotAt 返回 true，但 `_selSpec` 不是它";
				}
			}
			SetCursorMode(cursorModeNow);
			SelectAnnot(null);
			_stLog.Add($"PICKMODE 抓手/选择指针都能点中并选中（模式往返 {cursorModeNow}→Hand→Select→{cursorModeNow}）");
			AnnotsHere.RemoveAll((AnnotSpec a) => a.Id == pk.Id || a.Id == ln.Id);
			RebuildAnnotLayer();
			if (dotDensCostBad)
			{
				return "点阵密度-成本未解耦（密档耗时 ≫ 疏档；见日志 DOTDENS-COST ✗）";
			}
			return null;
		}
		return "MUL-RES：本页没有高亮形状，分辨率判据无从执行（前置条件未满足）";
		Windows.Foundation.Point Dip(PdfPoint pdfPoint, double k)
		{
			double num79 = pdfPoint.X;
			double num80 = pdfPoint.Y;
			PdfDocument doc2 = _doc;
			if (doc2 != null)
			{
				var (num81, num82) = doc2.GetMediaBox(_page);
				(num79, num80) = ((doc2.GetPageRotation(_page) % 4 + 4) % 4) switch
				{
					1 => (num82 - pdfPoint.Y, pdfPoint.X), 
					2 => (num81 - pdfPoint.X, num82 - pdfPoint.Y), 
					3 => (pdfPoint.Y, num81 - pdfPoint.X), 
					_ => (pdfPoint.X, pdfPoint.Y), 
				};
			}
			return new Windows.Foundation.Point(num79 * k * 1.3333333333333333 * _zoom, num80 * k * 1.3333333333333333 * _zoom);
		}
		(double DX, double DY) DipDeltaToPagePt(double dxDip, double dyDip)
		{
			double num79 = 1.0 / (1.3333333333333333 * _zoom);
			double num80 = dxDip * num79;
			double num81 = dyDip * num79;
			PdfDocument doc2 = _doc;
			return ((doc2 != null) ? ((doc2.GetPageRotation(_page) % 4 + 4) % 4) : 0) switch
			{
				1 => (DX: num81, DY: 0.0 - num80), 
				2 => (DX: 0.0 - num80, DY: 0.0 - num81), 
				3 => (DX: 0.0 - num81, DY: num80), 
				_ => (DX: num80, DY: num81), 
			};
		}
		(double DX, double DY) PageDeltaToDipDelta(double dpx, double dpy)
		{
			double num79 = 1.0 / (1.3333333333333333 * _zoom);
			PdfDocument doc2 = _doc;
			var (num80, num81) = ((doc2 != null) ? ((doc2.GetPageRotation(_page) % 4 + 4) % 4) : 0) switch
			{
				1 => (0.0 - dpy, dpx), 
				2 => (0.0 - dpx, 0.0 - dpy), 
				3 => (dpy, 0.0 - dpx), 
				_ => (dpx, dpy), 
			};
			return (DX: num80 / num79, DY: num81 / num79);
		}
	}

	private static int CountVisuals(DependencyObject root)
	{
		int num = 0;
		int childrenCount = VisualTreeHelper.GetChildrenCount(root);
		for (int i = 0; i < childrenCount; i++)
		{
			num += 1 + CountVisuals(VisualTreeHelper.GetChild(root, i));
		}
		return num;
	}

	private static int CountOccurrences(string hay, string needle)
	{
		int num = 0;
		int startIndex = 0;
		while ((startIndex = hay.IndexOf(needle, startIndex, StringComparison.Ordinal)) >= 0)
		{
			num++;
			startIndex += needle.Length;
		}
		return num;
	}

	private (Microsoft.UI.Xaml.Controls.Image? Img, WriteableBitmap? Bmp) MulImageOf(AnnotSpec s)
	{
		string text = "hl-band:" + s.Id;
		foreach (UIElement child in AnnotLayer.Children)
		{
			if (child is Microsoft.UI.Xaml.Controls.Image image && image.Tag as string == text && image.Source is WriteableBitmap item)
			{
				return (Img: image, Bmp: item);
			}
		}
		return (Img: null, Bmp: null);
	}

	private byte RectFillAlpha(AnnotSpec s)
	{
		string text = "hl-band:" + s.Id;
		foreach (UIElement child in AnnotLayer.Children)
		{
			if (child is Shape shape && shape.Tag as string == text && shape.Opacity >= 0.99 && shape.Fill is SolidColorBrush { Color: var color })
			{
				return color.A;
			}
		}
		return 0;
	}

	private void AnnotSelfTestTick()
	{
		if (_stPhase == 0 && !(PageImage.Source == null) && !(AnnotLayer.Width <= 0.0) && _doc != null)
		{
			bool flag = Math.Abs(AnnotLayer.Width - SelectionLayer.Width) < 0.01 && Math.Abs(AnnotLayer.Height - SelectionLayer.Height) < 0.01 && Math.Abs(AnnotRotate.Angle - SelRotate.Angle) < 1E-06 && Math.Abs(AnnotScale.ScaleX - SelScale.ScaleX) < 1E-09 && Math.Abs(AnnotScale.ScaleY - SelScale.ScaleY) < 1E-09;
			_stLog.Add($"GEOM annot={AnnotLayer.Width:F0}x{AnnotLayer.Height:F0}dip 选择层={SelectionLayer.Width:F0}x{SelectionLayer.Height:F0}dip rot={AnnotRotate.Angle:F0} scale={AnnotScale.ScaleX:F4} 同构={flag}");
			if (!flag)
			{
				FinishSelfTest("批注层与选择层几何不同构（两者必须共用一套坐标系）");
				return;
			}
			_stPhase = 1;
			StartSelfTestStep(() => RunAnnotSelfTestAsync());
		}
	}

	private async Task RunAnnotSelfTestAsync()
	{
		try
		{
			_annotsByPage.Clear();
			Draw4ForTest();
			_stLog.Add($"DRAW 批注数={AnnotsHere.Count}（图层子元素={AnnotLayer.Children.Count}，图章含框+轮廓故多于 4）");
			if (AnnotsHere.Count != 4)
			{
				FinishSelfTest($"应画 4 个批注，实际 {AnnotsHere.Count}（构建路径被拒？）");
				return;
			}
			await EnsureTextSnapshotAsync();
			PdfTextSnapshot textSnap = _textSnap;
			if (textSnap == null || textSnap.Count == 0)
			{
				FinishSelfTest("该样本没有文字层，无法验证「高亮选中文字」");
				return;
			}
			int count = AnnotsHere.Count;
			int num = textSnap.ResolveToSolid(0);
			if (num < 0)
			{
				num = 0;
			}
			int num2 = Math.Min(40, textSnap.Count - num);
			_textSel[_page] = (num, num2);
			AddHighlightFromSelection();
			int count2 = AnnotsHere.Count;
			List<AnnotSpec> annotsHere = AnnotsHere;
			AnnotSpec annotSpec = annotsHere[annotsHere.Count - 1];
			int num3 = annotSpec.QuadRects?.Count ?? 0;
			_stLog.Add($"HILITE 选 {num2} 字符（起 {num}）→ 批注 {count}→{count2}，行带={num3}，类型={annotSpec.Type}");
			if (count2 != count + 1)
			{
				FinishSelfTest($"高亮后批注数应 {count + 1}，实际 {count2}");
				return;
			}
			if (annotSpec.Type != "highlight" || num3 <= 0)
			{
				FinishSelfTest($"高亮批注不合法：Type={annotSpec.Type} 行带={num3}（行带 0 ⇒ 全被退化框跳过）");
				return;
			}
			var list = RenderedHighlightBands(annotSpec.Id);
			_stLog.Add($"HILITE-RENDER 行带元素={list.Count}（数据层 {num3}）Opacity={list.FirstOrDefault()?.Opacity:F3} Stroke={((list.FirstOrDefault()?.Stroke == null) ? "无" : "有")}");
			string text = CheckHighlightRendering(annotSpec);
			if (text != null)
			{
				FinishSelfTest("②b 菜单路径 —— " + text);
				return;
			}
			UndoAnnot();
			int count3 = AnnotsHere.Count;
			_stLog.Add($"UNDO 批注 {count2}→{count3}（期望 {count}）canUndo={_undo.CanUndo} canRedo={_undo.CanRedo}");
			if (count3 != count)
			{
				FinishSelfTest($"撤销后批注数应 {count}，实际 {count3}");
				return;
			}
			RedoAnnot();
			int count4 = AnnotsHere.Count;
			int num4;
			if (count4 > 0)
			{
				List<AnnotSpec> annotsHere2 = AnnotsHere;
				num4 = ((annotsHere2[annotsHere2.Count - 1].Id == annotSpec.Id) ? 1 : 0);
			}
			else
			{
				num4 = 0;
			}
			bool flag = (byte)num4 != 0;
			_stLog.Add($"REDO 批注 {count3}→{count4}（期望 {count2}）Id 复原={flag}");
			if (count4 != count2)
			{
				FinishSelfTest($"重做后批注数应 {count2}，实际 {count4}");
				return;
			}
			if (!flag)
			{
				FinishSelfTest("重做后批注 Id 与原不同（命令捕获的不是同一对象）");
				return;
			}
			int num5 = (_textSel.TryGetValue(_page, out (int, int) value) ? value.Item2 : 0);
			if (num5 <= 0)
			{
				FinishSelfTest("E3：前置不成立（②b 之后文字选择已丢失）");
				return;
			}
			int count5 = AnnotsHere.Count;
			AnnotTool_Click(TglAnnotHighlight, new RoutedEventArgs());
			if (AnnotsHere.Count != count5)
			{
				FinishSelfTest("E3：相同选区不能重复叠加高亮");
				return;
			}
			UndoAnnot();
			count5 = AnnotsHere.Count;
			AnnotTool_Click(TglAnnotHighlight, new RoutedEventArgs());
			int count6 = AnnotsHere.Count;
			int num6 = (_textSel.TryGetValue(_page, out (int, int) value2) ? value2.Item2 : 0);
			object obj;
			if (count6 <= count5)
			{
				obj = null;
			}
			else
			{
				List<AnnotSpec> annotsHere3 = AnnotsHere;
				obj = annotsHere3[annotsHere3.Count - 1];
			}
			AnnotSpec annotSpec2 = (AnnotSpec)obj;
			int valueOrDefault = (annotSpec2?.QuadRects?.Count).GetValueOrDefault();
			_stLog.Add($"E3-TOOL 点 ▨：批注 {count5}→{count6} 行带={valueOrDefault} 类型={annotSpec2?.Type} 选择 {num5}→{num6} 工具={_annotTool ?? "无"}");
			if (count6 != count5 + 1)
			{
				FinishSelfTest($"E3：有文字选择时点 ▨ 应新增 1 个高亮批注，实际 {count6 - count5}");
				return;
			}
			if (annotSpec2 == null || annotSpec2.Type != "highlight" || valueOrDefault <= 0)
			{
				FinishSelfTest($"E3：点 ▨ 生成的批注不合法：Type={annotSpec2?.Type} 行带={valueOrDefault}");
				return;
			}
			var list2 = RenderedHighlightBands(annotSpec2.Id);
			_stLog.Add($"E3-TOOL-RENDER 行带元素={list2.Count}（数据层 {valueOrDefault}）Opacity={list2.FirstOrDefault()?.Opacity:F3} Stroke={((list2.FirstOrDefault()?.Stroke == null) ? "无" : "有")}");
			string text2 = CheckHighlightRendering(annotSpec2);
			if (text2 != null)
			{
				FinishSelfTest("②c 工具路径 —— " + text2);
				return;
			}
			if (num6 != num5)
			{
				FinishSelfTest($"E3：点 ▨ 之后文字选择被清掉（{num5}→{num6}）—— 必须保留");
				return;
			}
			if (_annotTool != null)
			{
				FinishSelfTest("E3：有文字选择时点 ▨ 不该进入绘制模式（_annotTool=" + _annotTool + "）");
				return;
			}
			UndoAnnot();
			string text3 = await VerifyNewCapabilitiesAsync();
			if (text3 != null)
			{
				FinishSelfTest("新能力 —— " + text3);
				return;
			}
			AnnotSpec annotSpec3 = BuildSpec("rect", new PdfPoint(60.0, 60.0), new PdfPoint(260.0, 180.0));
			if (annotSpec3 == null)
			{
				FinishSelfTest("写盘：高亮矩形构建失败");
				return;
			}
			annotSpec3.FillStyle = FillStyles.Solid;
			annotSpec3.FillColor = PdfContentOps.Pack(byte.MaxValue, 208, 0);
			annotSpec3.FillOpacity = 0.35;
			annotSpec3.IsFillHighlight = true;
			CommitSpec(annotSpec3);
			string tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"lypdf_annot_selftest_{Environment.ProcessId}.pdf");
			int written;
			bool ok;
			long bytes;
			using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
			{
				(written, ok, bytes) = await WriteAnnotsToStreamAsync(fs);
				await fs.FlushAsync();
			}
			_stLog.Add($"SAVE 写入={written} 保存={(ok ? "OK" : "FAIL")} 字节={bytes:N0} → {tmp}");
			string text4 = Encoding.Latin1.GetString(File.ReadAllBytes(tmp));
			int num7 = CountOccurrences(text4, "/BM");
			bool flag2 = text4.Contains("/Multiply");
			_stLog.Add($"SAVE-BM /BM 出现 {num7} 次 · /Multiply={flag2}");
			if (num7 == 0 || !flag2)
			{
				FinishSelfTest("写盘：高亮批注没写出 /BM /Multiply（阅读器会退回 Normal 半透明 —— 黑线被染色）");
				return;
			}
			UndoAnnot();
			await _gate.WaitAsync();
			string text5;
			try
			{
				text5 = await VerifyNoneFillBackdropAsync();
			}
			finally
			{
				_gate.Release();
			}
			if (text5 != null)
			{
				FinishSelfTest("填充=背景语义 —— " + text5);
				return;
			}
			string text6 = await VerifyFlattenAsync();
			if (text6 != null)
			{
				FinishSelfTest("扁平化引擎 —— " + text6);
				return;
			}
			await _gate.WaitAsync();
			int num9;
			double value3;
			double value4;
			try
			{
				using PdfDocument pdfDocument = new PdfDocument(tmp);
				nint num8 = PdfiumNative.FPDF_LoadPage(pdfDocument.DocPtr, _page);
				if (num8 == IntPtr.Zero)
				{
					throw new IOException("读回时 LoadPage 失败");
				}
				try
				{
					num9 = PdfiumNative.FPDFPage_GetAnnotCount(num8);
				}
				finally
				{
					PdfiumNative.FPDF_ClosePage(num8);
				}
				(value3, value4) = pdfDocument.GetMediaBox(_page);
			}
			finally
			{
				_gate.Release();
			}
			_stLog.Add($"READBACK 批注数={num9}（写入 {written}）页 {value3:F0}×{value4:F0}pt");
			if (num9 < written)
			{
				FinishSelfTest($"读回批注数 {num9} < 写入 {written}（批注没进文件？）");
			}
			else
			{
				string text7 = await VerifyRepeatedFlattenReloadAsync();
				if (text7 != null)
				{
					FinishSelfTest(text7);
				}
				else
				{
					FinishSelfTest(null);
				}
			}
		}
		catch (Exception ex)
		{
			FinishSelfTest("批注自检异常：" + ex.GetType().Name + " " + ex.Message);
		}
	}

	private void Draw4ForTest()
	{
		(double Width, double Height) pageSize = _doc.GetPageSize(_page);
		double item = pageSize.Width;
		double item2 = pageSize.Height;
		double num = item;
		double num2 = item2;
		SetAnnotTool("rect");
		AnnotPointerPressed((num * 0.05, num2 * 0.05));
		AnnotPointerReleased((num * 0.05, num2 * 0.05));
		AnnotPointerMoved((num * 0.3, num2 * 0.15));
		AnnotPointerPressed((num * 0.3, num2 * 0.15));
		Drag("ellipse", num * 0.4, num2 * 0.05, num * 0.65, num2 * 0.15);
		SetAnnotTool("line");
		AnnotPointerPressed((num * 0.05, num2 * 0.25));
		AnnotPointerReleased((num * 0.05, num2 * 0.25));
		AnnotPointerMoved((num * 0.35, num2 * 0.35));
		AnnotPointerPressed((num * 0.35, num2 * 0.35));
		Drag("stamp", num * 0.45, num2 * 0.45, num * 0.75, num2 * 0.55);
		SetAnnotTool(null);
		void Drag(string tool, double x0, double y0, double x1, double y1)
		{
			SetAnnotTool(tool);
			AnnotPointerPressed((X: x0, Y: y0));
			AnnotPointerMoved((X: x1, Y: y1));
			AnnotPointerReleased((X: x1, Y: y1));
		}
	}

	private async Task VerifyAssemblyAndDrawingAssistAsync()
	{
		string root = System.IO.Path.Combine(AppContext.BaseDirectory, "_qa", "assembly");
		Directory.CreateDirectory(root);
		using (await PdfiumGate.EnterAsync())
		{
			string path = Fixture("source-one");
			string path2 = Fixture("source-two");
			byte[] array = File.ReadAllBytes(path);
			using PdfDocument pdfDocument = new PdfDocument(path);
			using PdfDocument document = new PdfDocument(path2);
			PdfAssemblyInput pdfAssemblyInput = new PdfAssemblyInput(pdfDocument, new int[2] { 2, 0 }, "第一来源", 1);
			byte[] bytes = PdfAssembly.Combine(new PdfAssemblyInput[2]
			{
				pdfAssemblyInput,
				new PdfAssemblyInput(document, new int[1] { 1 }, "第二来源")
			}, keepLabels: true, keepBookmarks: true, sourceBookmarks: true, separators: true);
			File.WriteAllBytes(System.IO.Path.Combine(root, "merged.pdf"), bytes);
			using (PdfDocument pdfDocument2 = new PdfDocument(bytes))
			{
				Check(pdfDocument2.PageCount == 4 && pdfDocument2.GetPageLabel(0) == "B" && pdfDocument2.GetPageLabel(1) == "A" && pdfDocument2.GetPageLabel(2) == "分隔页", "合并页序及标签");
				Check(pdfDocument2.GetPageRotation(0) == 2 && pdfDocument2.GetPageRotation(1) == 1, "合并旋转");
				Check(AnnotPdfReader.Read(pdfDocument2).Values.Sum((List<AnnotSpec> a) => a.Count) == 3, "合并保留批注");
				List<PdfDocument.PdfBookmark> bookmarksTree = pdfDocument2.GetBookmarksTree();
				Check(bookmarksTree.Count == 2 && bookmarksTree[0].Title == "第一来源" && bookmarksTree[1].Page == 3, "合并来源书签与目标");
			}
			string[] labels = Enumerable.Range(0, 3).Select(pdfDocument.GetPageLabel).ToArray();
			List<PdfSplitPart> list = PdfAssembly.ByLabels(new int[3] { 0, 1, 2 }, labels, groupIdentical: true);
			Check(list.Count == 2 && list[0].Pages.SequenceEqual(new int[2] { 0, 1 }), "相同页标签分组");
			List<PdfSplitPart> list2 = PdfAssembly.ByBookmarks(new int[3] { 0, 1, 2 }, PdfAssembly.MapTree(pdfDocument.GetBookmarksTree()), 1);
			Check(list2.Count == 2 && list2[1].Pages.SequenceEqual(new int[1] { 2 }), "书签拆分边界");
			foreach (PdfSplitPart item in list)
			{
				byte[] bytes2 = PdfAssembly.Combine(new PdfAssemblyInput[1]
				{
					new PdfAssemblyInput(pdfDocument, item.Pages, item.Name)
				}, keepLabels: true, keepBookmarks: true, sourceBookmarks: false);
				File.WriteAllBytes(System.IO.Path.Combine(root, "label-" + item.Name + ".pdf"), bytes2);
				using PdfDocument pdfDocument3 = new PdfDocument(bytes2);
				Check(pdfDocument3.PageCount == item.Pages.Length && pdfDocument3.GetPageLabel(0) == item.Name, "拆分标签保留");
				Check(AnnotPdfReader.Read(pdfDocument3).Values.Sum((List<AnnotSpec> a) => a.Count) == item.Pages.Length, "拆分批注保留");
			}
			List<PdfSplitPart> source = SizeParts(new PdfAssemblyInput(pdfDocument, new int[3] { 0, 1, 2 }, "大小"), "0.0001", labels: true, bookmarks: true, CancellationToken.None);
			Check(source.SelectMany((PdfSplitPart p) => p.Pages).SequenceEqual(new int[3] { 0, 1, 2 }) && source.All((PdfSplitPart p) => p.Pages.Length == 1), "按大小拆分不能丢页，超大单页保留");
			using (PdfDocument pdfDocument4 = new PdfDocument(PdfAssembly.Combine(new PdfAssemblyInput[1]
			{
				new PdfAssemblyInput(pdfDocument, new int[2], "重复")
			}, keepLabels: true, keepBookmarks: true, sourceBookmarks: false)))
			{
				Check(pdfDocument4.PageCount == 2 && pdfDocument4.GetPageLabel(0) == "A" && pdfDocument4.GetPageLabel(1) == "A", "重复页面导入");
			}
			Check(ContentSnapIndex.FromPage(pdfDocument, 0).TrySnap(new PdfPoint(21.0, 201.0), 3.0, out PdfPoint snapped, out string kind) && snapped.Equals(new PdfPoint(20.0, 200.0)) && kind == "端点", "原生页面内容吸附坐标");
			RenderedBitmap renderedBitmap = pdfDocument.Render(0, 1.0, 0);
			byte[] array2 = pdfDocument.RenderInk(0, 1.0, 0, out var outW, out var outH);
			pdfDocument.DisableLineWeights = true;
			RenderedBitmap renderedBitmap2 = pdfDocument.Render(0, 1.0, 0);
			Check(!renderedBitmap.Pixels.SequenceEqual(renderedBitmap2.Pixels), "忽略线宽必须改变显示");
			Check(!array2.SequenceEqual(pdfDocument.RenderInk(0, 1.0, 0, out outH, out outW, useDisplay: true)), "对比整页预览必须忽略线宽");
			Check(array2.SequenceEqual(pdfDocument.RenderInk(0, 1.0, 0, out outW, out outH)), "对比导出必须保留原线宽");
			for (int num = 0; num < 360; num += 90)
			{
				pdfDocument.DisableLineWeights = false;
				int num2 = ((num % 180 == 0) ? 600 : 800);
				int num3 = ((num % 180 == 0) ? 800 : 600);
				byte[]? array3 = pdfDocument.RenderRegionInkWithMatrix(0, 144.0, num, 1.0, 0.0, 0.0, num2, num3, out outH, out outW);
				pdfDocument.DisableLineWeights = true;
				Check(!MemoryExtensions.SequenceEqual(other: pdfDocument.RenderRegionInkWithMatrix(0, 144.0, num, 1.0, 0.0, 0.0, num2, num3, out outW, out outH, useDisplay: true), span: array3), $"{num}° 对比瓦片忽略线宽");
				Check(array3.SequenceEqual(pdfDocument.RenderRegionInkWithMatrix(0, 144.0, num, 1.0, 0.0, 0.0, num2, num3, out outH, out outW)), "旋转墨量默认路径不能污染导出");
			}
			Check(!pdfDocument.RenderRegionInk(0, 288.0, 0.0, 0.0, 1200.0, 1600.0, out outW, out outH).SequenceEqual(pdfDocument.RenderRegionInk(0, 288.0, 0.0, 0.0, 1200.0, 1600.0, out outH, out outW, useDisplay: true)), "未旋转高倍对比瓦片忽略线宽");
			nint page = pdfDocument.OpenPage(0);
			try
			{
				PdfiumNative.FPDFPageObj_GetStrokeWidth(PdfiumNative.FPDFPage_GetObject(page, 0), out var width);
				Check(width == 12f, "显示开关不能改变源线宽");
			}
			finally
			{
				PdfiumNative.FPDF_ClosePage(page);
			}
			pdfDocument.DisableLineWeights = false;
			Check(renderedBitmap.Pixels.SequenceEqual(pdfDocument.Render(0, 1.0, 0).Pixels), "恢复线宽像素必须一致");
			Check(array.SequenceEqual(File.ReadAllBytes(path)), "合并拆分和显示不能修改源文件");
		}
		_ = Directory.GetFiles(root, "collision*.pdf").Length;
		File.WriteAllText(System.IO.Path.Combine(root, "collision.pdf"), "original");
		List<string> list3 = WriteAssemblyOutputs(root, new List<(string, byte[])>
		{
			("collision", new byte[3] { 1, 2, 3 }),
			("collision", new byte[3] { 4, 5, 6 })
		}, CancellationToken.None);
		Check(list3.Count == 2 && list3.Distinct().Count() == 2 && File.ReadAllText(System.IO.Path.Combine(root, "collision.pdf")) == "original", "重名不能覆盖文件");
		using (CancellationTokenSource cancel = new CancellationTokenSource())
		{
			cancel.Cancel();
			try
			{
				WriteAssemblyOutputs(root, new List<(string, byte[])> { ("cancelled", new byte[1] { 1 }) }, cancel.Token);
				throw new Exception("取消未生效");
			}
			catch (OperationCanceledException)
			{
			}
			Check(!File.Exists(System.IO.Path.Combine(root, "cancelled.pdf")), "取消不能留下输出");
			AnnotSpec unsaved = new AnnotSpec
			{
				Type = "line",
				Pts = new List<PdfPoint>
				{
					new PdfPoint(40.0, 40.0),
					new PdfPoint(200.0, 40.0)
				}
			};
			byte[] sourceBefore = File.ReadAllBytes(_docPath);
			CommitSpec(unsaved);
			List<string> exported = await ExportAssemblyAsync(new AssemblyRow[1]
			{
				new AssemblyRow
				{
					Path = _docPath
				}
			}, split: false, 0, "1", root, "unsaved-proof", labels: false, bookmarks: false, sourceBookmarks: false, separators: false, CancellationToken.None);
			using (await PdfiumGate.EnterAsync())
			{
				using PdfDocument doc = new PdfDocument(exported.Single());
				Check(AnnotPdfReader.Read(doc).Values.SelectMany((List<AnnotSpec> v) => v).Any((AnnotSpec a) => a.Id == unsaved.Id), "合并输出必须包含未保存批注");
			}
			Check(sourceBefore.SequenceEqual(File.ReadAllBytes(_docPath)), "导出不能提前保存原文件");
			UndoAnnot();
			bool[] array4 = new bool[2] { false, true };
			foreach (bool split in array4)
			{
				Task pending = ShowAssemblyDialogAsync(split);
				for (int tick = 0; tick < 120; tick++)
				{
					if (!(_assemblyDialog == null) && _assemblyDialog.IsLoaded)
					{
						break;
					}
					await Task.Delay(25);
				}
				ContentDialog assemblyDialog = _assemblyDialog;
				Check((object)assemblyDialog != null && assemblyDialog.IsLoaded && _assemblyDialog.ActualWidth >= 650.0, "合并拆分对话框真实布局");
				Check(_assemblyDialog.Content is StackPanel { Tag: string tag } && tag == "assemblyBody" && _assemblyDialog.PrimaryButtonText == (split ? UiText.L("拆分") : UiText.L("合并")), "合并拆分入口及清单局部滚动布局");
				int visibleRows = split ? 5 : 10;
				Check(RegionControls<ListView>((DependencyObject)_assemblyDialog.Content).Single((ListView v) => object.Equals(v.Tag, "assemblyTableList")).Height <= visibleRows * 34.0 && _assemblyDialog.Title is Grid { Tag: string tag2 } && tag2 == "MovableDialog", "合并及拆分清单的可见行数和可移动标题");
				_assemblyDialog.Hide();
				await pending;
			}
			MenuSnapContent.IsChecked = true;
			await EnsureContentSnapAsync();
			SetAnnotTool("line");
			AnnotPointerPressed((0, 0));
			var origin = _polyPts.Single();
			PdfPoint pdfPoint = AssistDrawingPoint(origin.Offset(100, 99), shift: true);
			Check(Math.Abs((pdfPoint.X - origin.X) - (pdfPoint.Y - origin.Y)) < 0.01, "Shift 在工具生产路径生效");
			SetAnnotTool(null);
			MenuSnapContent.IsChecked = false;
			PdfPoint[] array5 = new PdfPoint[4]
			{
				new PdfPoint(0.0, 0.0),
				new PdfPoint(10.0, 1.0),
				new PdfPoint(20.0, -1.0),
				new PdfPoint(30.0, 0.0)
			};
			SetAnnotTool("pen");
			_penPts.AddRange(array5);
			AnnotSpec annotSpec = BuildPenSpec();
			Check(annotSpec != null && annotSpec.Pts[0].Equals(array5[0]) && annotSpec.Pts[^1].Equals(array5[^1]) &&
				annotSpec.Pts.Max(point => Math.Abs(point.Y)) < 1.0, "自由笔生产路径平滑且端点保持");
			SetAnnotTool(null);
			Check(((Pivot)BuildAboutContent()).Items.Count == 4 && Directory.GetFiles(System.IO.Path.Combine(AppContext.BaseDirectory, "licenses", "texts"), "*.txt").Length >= 23, "关于许可原文随交付包加载");
			await VerifyViewToolbarAsync();
			await VerifyContentSnapInputAsync(actualSample: false);
			_stLog.Add("UX_REFINEMENTS_OK captionSeparateTheme=True smoothPen=True compactMovableDialog=True offlineLicenses=True");
			_stLog.Add("ASSEMBLY_ASSIST_OK mergeOrder=True labels=True bookmarks=True annotations=True rotations=True separator=True labelSplit=True bookmarkSplit=True sizeSplit=True collisionSafe=True cancellation=True nativeSnap=True shiftConstraint=True thinView=True sourceUnchanged=True");
		}
		static void Check(bool flag, string reason)
		{
			if (!flag)
			{
				throw new InvalidOperationException("合并拆分与绘图辅助：" + reason);
			}
		}
		string Fixture(string name)
		{
			string text = System.IO.Path.Combine(root, name + ".pdf");
			nint num5 = PdfiumNative.FPDF_CreateNewDocument();
			try
			{
				for (int i = 0; i < 3; i++)
				{
					nint page2 = PdfiumNative.FPDFPage_New(num5, i, 300.0, 400.0);
					try
					{
						nint num6 = PdfiumNative.FPDFPageObj_CreateNewPath(20f, 200f);
						PdfiumNative.FPDFPath_LineTo(num6, 200f, 200f);
						PdfiumNative.FPDFPageObj_SetStrokeColor(num6, 0u, 0u, 0u, 255u);
						PdfiumNative.FPDFPageObj_SetStrokeWidth(num6, 12f);
						PdfiumNative.FPDFPath_SetDrawMode(num6, 0, stroke: true);
						PdfiumNative.FPDFPage_InsertObject(page2, num6);
						AnnotSpec a = new AnnotSpec
						{
							Type = "rect",
							Text = name + i,
							Pts = new List<PdfPoint>
							{
								new PdfPoint(30.0, 40.0),
								new PdfPoint(100.0, 80.0)
							},
							FillStyle = FillStyles.Solid,
							FillColor = 1509949184u
						};
						AnnotPdfWriter.WriteAnnotation(page2, a, 300.0, 400.0, 0, num5);
						Check(PdfiumNative.FPDFPage_GenerateContent(page2) != 0, "夹具内容生成");
						if (i == 2)
						{
							PdfiumNative.FPDFPage_SetRotation(page2, 1);
						}
					}
					finally
					{
						PdfiumNative.FPDF_ClosePage(page2);
					}
				}
				using MemoryStream memoryStream = new MemoryStream();
				Check(PdfiumSave.SaveTo(num5, memoryStream).ok, "夹具保存");
				File.WriteAllBytes(text, memoryStream.ToArray());
			}
			finally
			{
				PdfiumNative.FPDF_CloseDocument(num5);
			}
			Check(PdfPageLabels.WritePageLabels(text, new List<PageLabelRule>
			{
				new PageLabelRule
				{
					PageIndex = 0,
					Prefix = "A"
				},
				new PageLabelRule
				{
					PageIndex = 1,
					Prefix = "A"
				},
				new PageLabelRule
				{
					PageIndex = 2,
					Prefix = "B"
				}
			}, 3), "夹具页标签");
			Check(PdfOutlineWriter.WriteOutlines(text, new List<OutlineItem>
			{
				new OutlineItem
				{
					Title = "第一节",
					Page = 0,
					Children = new List<OutlineItem>
					{
						new OutlineItem
						{
							Title = "子节",
							Page = 1
						}
					}
				},
				new OutlineItem
				{
					Title = "第二节",
					Page = 2
				}
			}, 3), "夹具书签");
			return text;
		}
	}
}
