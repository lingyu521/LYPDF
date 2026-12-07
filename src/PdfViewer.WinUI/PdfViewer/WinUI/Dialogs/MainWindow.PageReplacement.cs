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
	private async void MenuReplacePages_Click(object sender, RoutedEventArgs e)
	{
		await ShowReplacePagesAsync(_page);
	}

	private async Task ShowReplacePagesAsync(int page, int[]? contextTargets = null)
	{
		if (SignedDocumentEditingBlocked())
		{
			return;
		}
		TabSession session = _s;
		PdfDocument document = _doc;
		if (document == null || _pageEditInFlight)
		{
			return;
		}
		int[] source = (contextTargets ?? ThumbnailContextPages(session, page)).ToArray();
		StackPanel stackPanel = ReaderXaml.Load<StackPanel>(ReaderView.ReplacePages, DialogTheme.ResolveTheme(RootGrid));
		TextBox targets = ReaderXaml.Element<TextBox>(stackPanel, "ReplacementTargetPages");
		targets.Header = UiText.L("要替换的本文件页码");
		targets.Text = string.Join(",", source.Select(p => p + 1));
		targets.PlaceholderText = UiText.L("例如 1-3,5");
		TextBox path = ReaderXaml.Element<TextBox>(stackPanel, "ReplacementSourcePath");
		path.Header = UiText.L("替换来源 PDF");
		path.PlaceholderText = UiText.L("选择外部 PDF 文件");
		TextBox sourcePages = ReaderXaml.Element<TextBox>(stackPanel, "ReplacementSourcePages");
		sourcePages.Header = UiText.L("来源页码（按顺序对应）");
		sourcePages.PlaceholderText = UiText.L("例如 2-4,8");
		Button button = ReaderXaml.Element<Button>(stackPanel, "BrowseReplacementSource");
		button.Content = UiText.L("浏览 PDF…");
		button.Click += async (object _, RoutedEventArgs _) =>
		{
			string text2 = await FilePickers.PickPdfAsync(this, FilePickers.DirOf(document.FilePath));
			if (text2 != null)
			{
				path.Text = text2;
			}
		};
		TextBlock instructions = ReaderXaml.Element<TextBlock>(stackPanel, "ReplacementInstructions");
		instructions.Text = UiText.L("替换页面内容，保留原页批注，并导入来源批注。总页数、页序和页面标签保持不变。可撤销，Ctrl+S 保存。");
		instructions.FontSize = UiTypography.Caption;
		TextBlock error = ReaderXaml.Element<TextBlock>(stackPanel, "ReplacementError");
		ContentDialog dialog = new ContentDialog
		{
			Content = stackPanel,
			PrimaryButtonText = UiText.L("替换"),
			CloseButtonText = UiText.L("取消"),
			DefaultButton = ContentDialogButton.Primary
		};
		MovableDialog.Enable(dialog, UiText.L("替换 PDF 页面"));
		DialogProgress progress = new DialogProgress(dialog, "PageReplacementProgress");
		bool applying = false;
		dialog.Closing += (ContentDialog _, ContentDialogClosingEventArgs e) =>
		{
			if (applying)
			{
				e.Cancel = true;
			}
		};
		dialog.PrimaryButtonClick += async (ContentDialog _, ContentDialogButtonClickEventArgs e) =>
		{
			ContentDialogButtonClickDeferral deferral = e.GetDeferral();
			e.Cancel = true;
			try
			{
				error.Text = "";
				if (session != _s || document != _doc || document.IsDisposed)
				{
					throw new IOException(UiText.L("原文档已改变。"));
				}
				int[] array2 = PdfAssembly.ParsePages(targets.Text, document.PageCount);
				if (array2.Length == 0 || array2.Length != array2.Distinct().Count())
				{
					throw new FormatException(UiText.L("目标页面不能重复。"));
				}
				string text2 = path.Text.Trim();
				if (text2.Length >= 2 && text2[0] == '"')
				{
					string text3 = text2;
					if (text3[text3.Length - 1] == '"')
					{
						string text4 = text2;
						text2 = text4.Substring(1, text4.Length - 1 - 1);
					}
				}
				if (!File.Exists(text2))
				{
					throw new FormatException(UiText.L("请选择有效的来源 PDF。"));
				}
				applying = true;
				dialog.IsPrimaryButtonEnabled = false;
				progress.Update(UiText.L("替换 PDF 页面"));
				if (await MutateThumbnailPagesAsync(UiText.L("替换 PDF 页面"), array2[0], text2, sourcePages.Text, 0, array2))
				{
					e.Cancel = false;
				}
				else
				{
					error.Text = (TxtStatus.Text.StartsWith(UiText.L("替换 PDF 页面") + UiText.L("未完成，原文档保留："), StringComparison.Ordinal) ? TxtStatus.Text : UiText.L("页面替换未完成。请检查来源文件、页码范围或稍后重试。"));
				}
			}
			catch (Exception ex)
			{
				error.Text = ex.Message;
				Logger.Warn("[PAGE-REPLACE-DIALOG] " + ex);
			}
			finally
			{
				applying = false;
				dialog.IsPrimaryButtonEnabled = true;
				progress.Panel.Visibility = Visibility.Collapsed;
				deferral.Complete();
			}
		};
		await DialogHost.ShowAsync(dialog, RootGrid);
	}
}
