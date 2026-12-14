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
	private void InitOcr()
	{
		ToolTipService.SetToolTip(BtnRegionOcr, UiText.L("框选识别文字…"));
		AutomationProperties.SetName(BtnRegionOcr, UiText.L("框选识别文字…"));
		Add("OcrPage", UiText.L("当前页识别…"), () =>
		{
			StartOcr(pick: false);
		});
		Add("OcrRegion", UiText.L("框选识别文字…"), () =>
		{
			StartOcr(pick: true);
		});
		Add("CancelOcr", UiText.L("取消识别"), CancelOcr);
		OcrMenu.Items.Add(new MenuFlyoutSeparator());
		Add("OcrResults", UiText.L("查看识别结果…"), async () =>
		{
			await ShowOcrResultAsync();
		});
		Add("ClearOcrLocation", UiText.L("清除识别定位框"), () =>
		{
			_ocrSelectedLine = -1;
			OcrResultLayer.Children.Clear();
		});
		OcrMenu.Items.Add(new MenuFlyoutSeparator());
		Add("DeleteOcr", UiText.L("删除 OCR 文字层…"), () => RunWindowCommand(DeleteOcrLayerAsync));
		Add("OcrSettings", UiText.L("OCR 模型与设置…"), async () =>
		{
			await ShowOcrSettingsAsync();
		});
		_ocrIdleTimer = DispatcherQueue.CreateTimer();
		_ocrIdleTimer.Interval = TimeSpan.FromMinutes(1L);
		_ocrIdleTimer.Tick += async (Microsoft.UI.Dispatching.DispatcherQueueTimer _, object _) =>
		{
			if (_ocrEngine != null && !_ocrManaging && !_regionDialogOpen && _ocrCancel == null && !(DateTime.UtcNow - _ocrLastUse < TimeSpan.FromMinutes(3L)))
			{
				PaddleOcrEngine? ocrEngine = _ocrEngine;
				_ocrLastUse = DateTime.UtcNow;
				await Task.Run((Action)ocrEngine.Unload);
			}
		};
		_ocrIdleTimer.Start();
		void Add(string id, string text, Action action)
		{
			MenuFlyoutItem menuFlyoutItem = new MenuFlyoutItem
			{
				Text = text
			};
			menuFlyoutItem.Click += (object _, RoutedEventArgs _) =>
			{
				action();
			};
			OcrMenu.Items.Add(menuFlyoutItem);
			if (id != "CancelOcr")
				RegisterKey(id, OcrMenu, menuFlyoutItem, action, id switch
				{
					"OcrPage" => "Ctrl+Shift+T", "OcrRegion" => "Ctrl+Alt+T", _ => ""
				});
		}
	}

	private void RegionOcr_Click(object sender, RoutedEventArgs e)
	{
		StartOcr(pick: true);
	}

	private void CancelOcr()
	{
		_ocrCancel?.Cancel();
		if (_ocrPicking)
		{
			CancelBookmarkPick();
		}
	}

	private static async Task OcrModelSelfTestAsync(OcrInstalledModel model, CancellationToken token)
	{
		using PaddleOcrEngine engine = new PaddleOcrEngine(() => model);
		await engine.RecognizeAsync(new OcrBitmap(Enumerable.Repeat(byte.MaxValue, 51200).ToArray(), 160, 80), OcrQuality.Normal, token);
	}

	private static string BundledOcrModelPath => System.IO.Path.Combine(
		AppContext.BaseDirectory, "OcrPacks", OcrModelManager.RecommendedModelId + ".lyocr");

	private Task EnsureOcrModelAsync(CancellationToken token)
	{
		OcrModelManager manager = OcrModels;
		return Task.Run(() => manager.EnsureRecommendedAsync(BundledOcrModelPath, OcrModelSelfTestAsync, token), token);
	}

	private async void StartOcr(bool pick)
	{
		if (_ocrCancel != null || _ocrManaging || _saveRunning || _historyRunning || _pageEditInFlight || _documentOutputBusy || _regionDialogOpen || _colorWorkflowRunning || _bookmarkPick != null || DialogHost.IsOpen || _doc == null || _overlayOn || _shutdownRequested)
		{
			TxtStatus.Text = UiText.L("请先打开 PDF，并结束当前操作。");
			return;
		}
		try
		{
			_ocrTask = RunOcrAsync(pick);
			await _ocrTask;
		}
		catch (Exception ex)
		{
			TxtStatus.Text = "OCR：" + ex.Message;
		}
		finally
		{
			_ocrTask = null;
		}
	}

	// Only remember successful full-page commands. The service owns the actual
	// text and its eviction policy; no page handles or second text cache here.
	private readonly ConditionalWeakTable<PdfDocument, Dictionary<int, (OcrCacheKey Key, OcrPageFrame Frame)>> _ocrPages = new();
	private ContentDialog? _ocrProgressDialog;

	private void RestorePageOcr()
	{
		if (_shutdownRequested || _ocrCancel != null || _doc is not { IsDisposed: false } doc ||
			_ocrService?.CacheEnabled != true || !_ocrPages.TryGetValue(doc, out var pages) ||
			!pages.TryGetValue(_page, out var saved))
			return;
		if (saved.Key.ContentVersion != doc.ContentVersion || _ocrService.Cache.Get(saved.Key) is not { } result)
		{
			pages.Remove(_page);
			return;
		}
		_ocrView = new OcrView(doc, doc.ContentVersion, _page, saved.Frame, result);
		_ocrRegionResult = false;
		_ocrSelectedLine = -1;
	}

	private async Task RunOcrAsync(bool pick)
	{
		using var operation = ReliabilityDiagnostics.Begin(DiagnosticKind.Ocr);
		PdfDocument doc = _doc;
		TabSession session = _s;
		int page = _page;
		int version = doc.ContentVersion;
		using var cancel = new CancellationTokenSource();
		Task dialogTask = null;
		bool finishing = false;
		bool success = false;
		bool embedded = false;
		var bar = new ProgressBar { IsIndeterminate = true, Height = 5 };
		var stage = new TextBlock { Text = UiText.L("正在准备本地 OCR…"), TextWrapping = TextWrapping.Wrap };
		try
		{
			_ocrCancel = cancel;
			_ocrRegionCursorActive = pick;
			UpdatePageCursor();
			try
			{
				ClearSelection();
				_ocrView = null;
				_ocrSelectionCacheView = null;
				_ocrSelectionLines.Clear();
				_ocrRegionResult = false;
				_ocrSelectedLine = -1;
				OcrResultLayer.Children.Clear();
				if (!pick)
				{
					var dialog = _ocrProgressDialog = new ContentDialog
					{
						Title = UiText.LF($"正在识别第 {page + 1} 页"),
						Content = new StackPanel { Spacing = 12, Children = { stage, bar } },
						CloseButtonText = UiText.L("取消识别")
					};
					var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
					dialog.Opened += (_, _) => opened.TrySetResult();
					dialog.Closing += (_, _) =>
					{
						if (!finishing) cancel.Cancel();
					};
					dialogTask = DialogHost.ShowAsync(dialog, RootGrid);
					await await Task.WhenAny(opened.Task, dialogTask);
					cancel.Token.ThrowIfCancellationRequested();
				}
				OcrPageFrame frame = await Task.Run(async () =>
				{
					using (await PdfiumGate.EnterAsync())
					{
						cancel.Token.ThrowIfCancellationRequested();
						if (!Current())
						{
							throw new OperationCanceledException();
						}
						return OcrPdfRenderer.Frame(doc, page);
					}
				});
				PdfRect? region = null;
				if (pick)
				{
					FinishDrawingAndSelect();
					_ocrPicking = true;
					_bookmarkRegions.Clear();
					_bookmarkReferenceFrame = null;
					_bookmarkPickSession = session;
					_bookmarkPickDocument = doc;
					_bookmarkPickPage = page;
					_bookmarkPickVersion = version;
					_bookmarkPick = new TaskCompletionSource<PdfRect?>(TaskCreationOptions.RunContinuationsAsynchronously);
					UpdatePageCursor();
					TxtStatus.Text = UiText.L("框选要识别的文字；中键移动图面，Esc 取消。");
					PdfRect? pdfRect = await _bookmarkPick.Task;
					_ocrPicking = false;
					BookmarkRegionLayer.Children.Clear();
					if (!pdfRect.HasValue || !Current())
					{
						throw new OperationCanceledException();
					}
					PdfRect visibleRegion = frame.VisibleRegion;
					region = new PdfRect(pdfRect.Value.X + visibleRegion.X, pdfRect.Value.Y + visibleRegion.Y, pdfRect.Value.Width, pdfRect.Value.Height);
				}
				TxtStatus.Text = UiText.L("正在准备本地 OCR，首次使用需要加载模型；Esc 取消。");
				await EnsureOcrModelAsync(cancel.Token);
				if (!Current())
				{
					throw new OperationCanceledException();
				}
				OcrService service = Ocr;
				OcrCacheKey? cacheKey = null;
				var tiles = new Progress<(int Completed, int Total)>(value =>
				{
					if (_ocrCancel != cancel || finishing || !Current() || value.Total <= 0) return;
					int block = Math.Min(value.Total, value.Completed + 1);
					stage.Text = UiText.LF($"正在识别区块 {block}/{value.Total}");
					bar.IsIndeterminate = value.Completed == 0;
					bar.Maximum = value.Total;
					bar.Value = value.Completed;
					TxtStatus.Text = stage.Text + UiText.L(" Esc 取消");
				});
				OcrResult ocrResult = await Task.Run(() => service.RecognizeAsync(doc, version, page, region,
					OcrStrategy.ForceOcr, _ocrQuality, Current, cancel.Token, tileProgress: tiles,
					cacheIdentity: key => cacheKey = key), cancel.Token);
				if (!Current()) throw new OperationCanceledException();
				if (!pick && !doc.HasSignatures && ocrResult.Lines.Count > 0)
				{
					stage.Text = UiText.L("正在生成可搜索文字层…");
					bar.IsIndeterminate = true;
					int changes = await ChangeOcrTextLayerAsync(session, doc, version, page, ocrResult, cancel.Token,
						() =>
						{
							embedded = true;
							finishing = true;
							doc = session.Doc;
							version = doc.ContentVersion;
						});
					if (changes != 0 && !embedded || !Current()) throw new OperationCanceledException();
				}
				if (!pick && !embedded && service.CacheEnabled && cacheKey is { } key)
					_ocrPages.GetOrCreateValue(doc)[page] = (key, frame);
				success = true;
				_ocrView = new OcrView(doc, version, page, frame, ocrResult);
				_ocrRegionResult = pick;
				operation?.Complete();
				TxtStatus.Text = UiText.LF($"第 {page + 1} 页识别完成：{ocrResult.Lines.Count} 行，{ocrResult.Milliseconds / 1000.0:F1} 秒。请复核文字。");
			}
			catch (OperationCanceledException)
			{
				operation?.Cancel();
				if (!_shutdownRequested)
				{
					TxtStatus.Text = UiText.L("识别已取消，或页面/文档已改变。");
				}
			}
			catch (Exception ex2)
			{
				operation?.Fail(ex2.HResult);
				TxtStatus.Text = UiText.L("OCR 失败：") + ex2.Message;
			}
			finally
			{
				if (_ocrPicking)
				{
					CancelBookmarkPick();
					_ocrPicking = false;
				}
				finishing = true;
				if (dialogTask != null && !dialogTask.IsCompleted) _ocrProgressDialog?.Hide();
				if (dialogTask != null) await dialogTask;
				_ocrProgressDialog = null;
				_ocrCancel = null;
				_ocrRegionCursorActive = false;
				_ocrLastUse = DateTime.UtcNow;
				UpdatePageCursor();
			}
			if (success && Current() && OcrViewValid)
			{
				if (pick)
					await ShowOcrResultAsync();
				else
				{
					SetCursorMode(CursorMode.Select);
					RedrawOcrOverlay();
					TxtStatus.Text = _ocrView.Result.Lines.Count == 0
						? UiText.L("本页未识别到文字。")
						: embedded ? UiText.LF($"第 {page + 1} 页文字可选，保存 PDF 后生效。")
						: doc.HasSignatures ? UiText.L("签名文档仅临时识别，未改写 PDF。")
						: UiText.L("本页已有文字，未重复添加 OCR 文字层。");
				}
			}
			else if (!success && !_shutdownRequested)
			{
				RedrawOcrOverlay();
			}
		}
		finally
		{
			if (_ocrCancel == cancel)
			{
				_ocrProgressDialog = null;
				_ocrCancel = null;
				_ocrRegionCursorActive = false;
			}
		}
		bool Current()
		{
			if ((embedded || !cancel.IsCancellationRequested) && !_shutdownRequested && !doc.IsDisposed && _doc == doc && _s == session && page == _page)
			{
				return doc.ContentVersion == version;
			}
			return false;
		}
	}

	private async Task ShowOcrResultAsync()
	{
		if (DialogHost.IsOpen)
		{
			return;
		}
		if (!OcrViewValid)
		{
			TxtStatus.Text = UiText.L("当前页没有有效的识别结果，请重新识别。");
			return;
		}
		OcrView view = _ocrView;
		TextBox text = new TextBox
		{
			Text = (_ocrRegionResult ? OcrParagraphComposer.Compose(view.Result.Lines, view.Frame) : view.Result.Text),
			AcceptsReturn = true,
			TextWrapping = TextWrapping.Wrap,
			Height = 210.0,
			MinWidth = 480.0
		};
		ListView lines = new ListView
		{
			MaxHeight = 190.0,
			SelectionMode = ListViewSelectionMode.Single
		};
		foreach (OcrLine line in view.Result.Lines)
		{
			lines.Items.Add($"{((line.Confidence < 0.8) ? UiText.L("需复核 · ") : "")}{line.Confidence:P0}  {line.Text}");
		}
		if (lines.Items.Count > 0)
		{
			lines.SelectedIndex = 0;
		}
		StackPanel stackPanel = new StackPanel
		{
			Spacing = 8.0
		};
		stackPanel.Children.Add(new TextBlock
		{
			Text = UiText.LF($"第 {view.Page + 1} 页 · {view.Result.ModelVersion} · {view.Result.Lines.Count} 行"),
			FontSize = UiTypography.Caption
		});
		stackPanel.Children.Add(new TextBlock
		{
			Text = UiText.L("可直接修改后复制。百分比是模型分数，不代表正确率；请核对图号、数字和符号。"),
			TextWrapping = TextWrapping.Wrap,
			FontSize = UiTypography.Caption
		});
		stackPanel.Children.Add(text);
		stackPanel.Children.Add(lines);
		ContentDialog contentDialog = (_ocrResultDialog = new ContentDialog
		{
			Title = UiText.L("识别文字"),
			Content = new ScrollViewer
			{
				Content = stackPanel,
				MaxHeight = Math.Max(200.0, DialogHost.ComputeMaxHeight(RootGrid.XamlRoot) - 140.0)
			},
			PrimaryButtonText = UiText.L("复制文字"),
			SecondaryButtonText = UiText.L("定位选中行"),
			CloseButtonText = UiText.L("关闭"),
			IsSecondaryButtonEnabled = (lines.Items.Count > 0)
		});
		contentDialog.PrimaryButtonClick += (ContentDialog _, ContentDialogButtonClickEventArgs e) =>
		{
			e.Cancel = true;
			DataPackage dataPackage = new DataPackage();
			dataPackage.SetText(text.Text);
			try
			{
				Clipboard.SetContent(dataPackage);
			}
			catch (Exception ex)
			{
				TxtStatus.Text = UiText.L("复制失败：") + ex.Message;
			}
		};
		ContentDialogResult contentDialogResult = await DialogHost.ShowAsync(contentDialog, RootGrid);
		_ocrResultDialog = null;
		if (contentDialogResult != ContentDialogResult.Secondary || !OcrViewValid)
		{
			return;
		}
		_ocrSelectedLine = lines.SelectedIndex;
		RedrawOcrOverlay();
		if (_ocrSelectedLine >= 0)
		{
			IReadOnlyList<PdfPoint> quad = view.Result.Lines[_ocrSelectedLine].Quad;
			Windows.Foundation.Point point = OcrContentPoint(new PdfPoint(quad.Average((PdfPoint p) => p.X), quad.Average((PdfPoint p) => p.Y)), view.Frame);
			CenterContentPoint(point);
		}
	}

	private Windows.Foundation.Point OcrContentPoint(PdfPoint point, OcrPageFrame frame)
	{
		PdfRect pdfRect = frame.ToDisplay(new PdfRect(point.X, point.Y, 0.0, 0.0));
		double x = pdfRect.X;
		double y = pdfRect.Y;
		double displayWidth = frame.CropPage.DisplayWidth;
		double displayHeight = frame.CropPage.DisplayHeight;
		(x, y) = NormRot() switch
		{
			90 => (displayHeight - y, x), 
			180 => (displayWidth - x, displayHeight - y), 
			270 => (y, displayWidth - x), 
			_ => (x, y), 
		};
		return new Windows.Foundation.Point(x * 1.3333333333333333 * _zoom, y * 1.3333333333333333 * _zoom);
	}

	private void RedrawOcrOverlay()
	{
		OcrResultLayer.Children.Clear();
		if (!OcrViewValid)
		{
			_ocrView = null;
			_ocrSelectionCacheView = null;
			_ocrSelectionLines.Clear();
			_ocrTextAnchor = (_ocrTextCursor = -1);
			_ocrTextDragging = false;
			RestorePageOcr();
			if (_ocrView == null) return;
		}
		OcrResultLayer.Width = ContentHost.Width;
		OcrResultLayer.Height = ContentHost.Height;
		DrawOcrTextSelection();
		if (_ocrSelectedLine < 0 || _ocrSelectedLine >= _ocrView.Result.Lines.Count)
		{
			return;
		}
		Polygon polygon = new Polygon
		{
			Stroke = new SolidColorBrush(Windows.UI.Color.FromArgb(byte.MaxValue, 0, 120, 215)),
			StrokeThickness = 1.0,
			IsHitTestVisible = false
		};
		foreach (PdfPoint item in _ocrView.Result.Lines[_ocrSelectedLine].Quad)
		{
			polygon.Points.Add(OcrContentPoint(item, _ocrView.Frame));
		}
		OcrResultLayer.Children.Add(polygon);
	}

	private async Task ShowOcrSettingsAsync()
	{
		await ShowGeneralSettingsAsync(null, null, null, "ocr");
	}

	private UIElement BuildOcrSettingsPanel()
	{
		_ocrManaging = true;
		OcrModelManager manager = OcrModels;
		TextBlock modelName = new TextBlock
		{
			Tag = "ocrBundledModelName",
			Text = UiText.L("PaddleOCR LY 特训版") + " · v" + OcrModelManager.RecommendedModelVersion,
			FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
			TextWrapping = TextWrapping.Wrap
		};
		TextBlock status = new TextBlock
		{
			TextWrapping = TextWrapping.Wrap,
			FontSize = UiTypography.Caption
		};
		ComboBox quality = new ComboBox
		{
			Header = UiText.L("识别精度"),
			ItemsSource = new[] { UiText.L("标准（250 DPI）"), UiText.L("图纸小字（400 DPI）") },
			SelectedIndex = (int)_ocrQuality
		};
		CheckBox cacheResults = new CheckBox
		{
			Content = UiText.L("在内存中缓存结果（最多 4 MiB；退出清空）"),
			IsChecked = Ocr.CacheEnabled
		};
		Button install = new Button
		{
			Tag = "ocrInstallBundledModel",
			Content = UiText.L("安装或修复随附模型")
		};
		Button clearCache = new Button { Content = UiText.L("清理识别缓存") };

		install.Click += async (_, _) =>
		{
			if (_ocrCancel != null || _regionDialogOpen || _drawingRenameBusy)
			{
				status.Text = UiText.L("请先完成或取消当前识别、框选，再修复模型。");
				return;
			}
			if (_ocrModelChanging)
			{
				return;
			}

			_ocrModelChanging = true;
			install.IsEnabled = false;
			try
			{
				status.Text = UiText.L("正在校验并加载模型…");
				await Task.Run(() => manager.InstallAsync(BundledOcrModelPath, OcrModelSelfTestAsync));
				ClearOcrResults();
				status.Text = UiText.L("模型已就绪。");
			}
			catch (Exception ex)
			{
				status.Text = UiText.L("模型修复失败：") + ex.Message;
			}
			finally
			{
				_ocrModelChanging = false;
				install.IsEnabled = true;
				_ocrLastUse = DateTime.UtcNow;
			}
		};
		clearCache.Click += (_, _) =>
		{
			ClearOcrResults();
			status.Text = UiText.L("内存缓存和识别定位已清理。");
		};
		quality.SelectionChanged += (_, _) => _ocrQuality = (OcrQuality)quality.SelectedIndex;
		cacheResults.Checked += (_, _) => Ocr.CacheEnabled = true;
		cacheResults.Unchecked += (_, _) =>
		{
			Ocr.CacheEnabled = false;
			Ocr.Cache.Clear();
			_ocrPages.Clear();
		};
		try
		{
			status.Text = manager.Current == null
				? UiText.L("首次识别时自动启用随附模型。")
				: UiText.L("模型已就绪。");
		}
		catch (IOException ex)
		{
			status.Text = ex.Message;
		}

		StackPanel panel = new StackPanel
		{
			Spacing = 10.0,
			HorizontalAlignment = HorizontalAlignment.Stretch,
			Children =
			{
				modelName,
				new TextBlock
				{
					Text = UiText.L("引擎及默认模型随 LYPDF 整体升级；离线识别，不联网检查更新。"),
					TextWrapping = TextWrapping.Wrap
				},
				install,
				status,
				quality,
				cacheResults,
				clearCache
			}
		};
		_ocrSettingsPanel = panel;
		return panel;

		void ClearOcrResults()
		{
			Ocr.Cache.Clear();
			_ocrPages.Clear();
			_ocrView = null;
			OcrResultLayer.Children.Clear();
		}
	}

	private List<OcrSelectableLine> OcrSelectableLines()
	{
		if (!OcrViewValid)
		{
			return new List<OcrSelectableLine>();
		}
		OcrView view = _ocrView;
		if ((object)_ocrSelectionCacheView == view)
		{
			return _ocrSelectionLines;
		}
		var orderedEnumerable = from l in view.Result.Lines
			where l.Quad.Count == 4 && !string.IsNullOrEmpty(l.Text)
			select new
			{
				Line = l,
				Position = view.Frame.ToDisplay(new PdfRect(l.Quad.Average((PdfPoint p) => p.X), l.Quad.Average((PdfPoint p) => p.Y), 0.0, 0.0))
			} into x
			orderby x.Position.Y, x.Position.X
			select x;
		List<OcrSelectableLine> list = new List<OcrSelectableLine>();
		int num = 0;
		foreach (var item in orderedEnumerable)
		{
			int[] array = StringInfo.ParseCombiningCharacters(item.Line.Text);
			if (array.Length != 0)
			{
				list.Add(new OcrSelectableLine(item.Line, array, num));
				num += array.Length;
			}
		}
		_ocrSelectionCacheView = view;
		_ocrSelectionLines = list;
		return list;
	}

	private int HitOcrText(Windows.Foundation.Point point, bool nearest = false)
	{
		if (!OcrViewValid)
		{
			return -1;
		}
		OcrView ocrView = _ocrView;
		double num = double.PositiveInfinity;
		int result = -1;
		foreach (OcrSelectableLine item in OcrSelectableLines())
		{
			Windows.Foundation.Point point2 = OcrContentPoint(item.Line.Quad[0], ocrView.Frame);
			Windows.Foundation.Point point3 = OcrContentPoint(item.Line.Quad[1], ocrView.Frame);
			Windows.Foundation.Point point4 = OcrContentPoint(item.Line.Quad[3], ocrView.Frame);
			double num2 = point3.X - point2.X;
			double num3 = point3.Y - point2.Y;
			double num4 = point4.X - point2.X;
			double num5 = point4.Y - point2.Y;
			double num6 = num2 * num5 - num3 * num4;
			if (!(Math.Abs(num6) < 1E-08))
			{
				double num7 = point.X - point2.X;
				double num8 = point.Y - point2.Y;
				double num9 = (num7 * num5 - num8 * num4) / num6;
				double num10 = (num2 * num8 - num3 * num7) / num6;
				double num11 = Math.Clamp(num9, 0.0, 1.0);
				double num12 = Math.Clamp(num10, 0.0, 1.0);
				double num13 = num7 - num11 * num2 - num12 * num4;
				double num14 = num8 - num11 * num3 - num12 * num5;
				double num15 = num13 * num13 + num14 * num14;
				if ((nearest || (!(num9 < 0.0) && !(num9 > 1.0) && !(num10 < 0.0) && !(num10 > 1.0))) && !(num15 >= num))
				{
					num = num15;
					result = item.Start + Math.Min(item.Elements.Length - 1, (int)(num11 * (double)item.Elements.Length));
				}
			}
		}
		return result;
	}

	private bool BeginOcrTextSelection(Windows.Foundation.Point point, int clickCount)
	{
		int hit = HitOcrText(point);
		if (hit < 0)
		{
			return false;
		}
		ClearSelection();
		SelectAnnot(null);
		ClearEmbeddedImageSelection();
		_ocrTextAnchor = (_ocrTextCursor = hit);
		_ocrTextDragging = true;
		if (clickCount >= 2)
		{
			OcrSelectableLine ocrSelectableLine = OcrSelectableLines().First((OcrSelectableLine l) => hit >= l.Start && hit < l.Start + l.Elements.Length);
			_ocrTextAnchor = ocrSelectableLine.Start;
			_ocrTextCursor = ocrSelectableLine.Start + ocrSelectableLine.Elements.Length - 1;
		}
		BtnCopy.IsEnabled = true;
		RedrawOcrOverlay();
		return true;
	}

	private bool MoveOcrTextSelection(Windows.Foundation.Point point)
	{
		if (!_ocrTextDragging)
		{
			return false;
		}
		int num = HitOcrText(point, nearest: true);
		if (num >= 0 && num != _ocrTextCursor)
		{
			_ocrTextCursor = num;
			RedrawOcrOverlay();
		}
		return true;
	}

	private bool EndOcrTextSelection()
	{
		if (!_ocrTextDragging)
		{
			return false;
		}
		_ocrTextDragging = false;
		return true;
	}

	private void ClearOcrTextSelection()
	{
		bool num = _ocrTextAnchor >= 0 || _ocrTextDragging;
		_ocrTextAnchor = (_ocrTextCursor = -1);
		_ocrTextDragging = false;
		if (num && OcrResultLayer != null)
		{
			RedrawOcrOverlay();
		}
	}

	private string SelectedOcrText()
	{
		if (!HasOcrTextSelection)
		{
			return "";
		}
		int num = Math.Min(_ocrTextAnchor, _ocrTextCursor);
		int num2 = Math.Max(_ocrTextAnchor, _ocrTextCursor);
		List<string> list = new List<string>();
		foreach (OcrSelectableLine item in OcrSelectableLines())
		{
			int num3 = Math.Max(0, num - item.Start);
			int num4 = Math.Min(item.Elements.Length, num2 - item.Start + 1);
			if (num3 < num4)
			{
				int num5 = item.Elements[num3];
				int num6 = ((num4 == item.Elements.Length) ? item.Line.Text.Length : item.Elements[num4]);
				string text = item.Line.Text;
				int num7 = num5;
				list.Add(text.Substring(num7, num6 - num7));
			}
		}
		return string.Join("\n", list);
	}

	private bool CopyOcrTextSelection()
	{
		if (!HasOcrTextSelection)
		{
			return false;
		}
		string text = SelectedOcrText();
		if (text.Length == 0)
		{
			return false;
		}
		try
		{
			DataPackage dataPackage = new DataPackage();
			dataPackage.SetText(text);
			Clipboard.SetContent(dataPackage);
			Clipboard.Flush();
			_selText = text;
			TxtStatus.Text = UiText.LF($"已复制 {text.Length} 字符");
		}
		catch (Exception ex)
		{
			TxtStatus.Text = UiText.L("复制失败：") + ex.Message;
		}
		return true;
	}

	private void DrawOcrTextSelection()
	{
		if (!HasOcrTextSelection)
		{
			return;
		}
		int num = Math.Min(_ocrTextAnchor, _ocrTextCursor);
		int num2 = Math.Max(_ocrTextAnchor, _ocrTextCursor);
		OcrPageFrame frame = _ocrView.Frame;
		foreach (OcrSelectableLine item in OcrSelectableLines())
		{
			int num3 = Math.Max(0, num - item.Start);
			int num4 = Math.Min(item.Elements.Length, num2 - item.Start + 1);
			if (num3 < num4)
			{
				Windows.Foundation.Point[] array = item.Line.Quad.Select((PdfPoint p) => OcrContentPoint(p, frame)).ToArray();
				double t = (double)num3 / (double)item.Elements.Length;
				double t2 = (double)num4 / (double)item.Elements.Length;
				Polygon polygon = new Polygon
				{
					Fill = SelFill,
					IsHitTestVisible = false
				};
				polygon.Points.Add(Along(array[0], array[1], t));
				polygon.Points.Add(Along(array[0], array[1], t2));
				polygon.Points.Add(Along(array[3], array[2], t2));
				polygon.Points.Add(Along(array[3], array[2], t));
				OcrResultLayer.Children.Add(polygon);
			}
		}
		static Windows.Foundation.Point Along(Windows.Foundation.Point x, Windows.Foundation.Point y, double num5)
		{
			return new Windows.Foundation.Point(x.X + (y.X - x.X) * num5, x.Y + (y.Y - x.Y) * num5);
		}
	}
}
