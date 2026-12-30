// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed partial class RecoveryPicker
	{
		private byte[]? cached;

		private async Task ShowPdfAsync(RecoveryRow row)
		{
			bool history = row.Page == RecoveryPage.History;
			Dialog.PrimaryButtonText = history ? FlatText("另存此版本…", "Save version as…") :
				FlatText("另存恢复副本…", "Save recovered copy…");
			var edits = row.Record as DocumentCheckpoint;
			string summary = row.Record switch
			{
				LocalPdf pdf => (history
					? FlatText("保存前的历史版本", "Version before saving")
					: FlatText("完整快照，另存无需原 PDF", "Full snapshot. No source PDF required.")) + $"   ·   {pdf.Length / 1048576.0:0.##} MB",
				DocumentCheckpoint { Annotations: null } => FlatText("书签编辑", "Bookmark edits"),
				DocumentCheckpoint { Bookmarks: null } => FlatText("批注编辑", "Annotation edits"),
				_ => FlatText("批注与书签编辑", "Annotation and bookmark edits")
			};
			if (row.Earlier) summary += FlatText("（较早的编辑，另有完整快照）", " (Earlier edits. A newer snapshot exists.)");
			detail.Children.Add(VersionNote(summary));
			var image = Id(new Image { Height = 215, Stretch = Stretch.Uniform }, "RecoveryPreview");
			var position = Id(VersionNote(""), "RecoveryPreviewPage");
			position.VerticalAlignment = VerticalAlignment.Center;
			int page = 0;
			var previous = Id(new Button { Content = "‹", MinWidth = 32 }, "RecoveryPrevious");
			var next = Id(new Button { Content = "›", MinWidth = 32 }, "RecoveryNext");
			ToolTipService.SetToolTip(previous, UiText.L("上一页"));
			ToolTipService.SetToolTip(next, UiText.L("下一页"));
			var pages = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
				Spacing = 10, Children = { previous, position, next } };
			var alternatives = new StackPanel { Spacing = 6 };
			previous.Click += async (_, _) => await PreviewAsync(page - 1);
			next.Click += async (_, _) => await PreviewAsync(page + 1);
			detail.Children.Add(alternatives);
			detail.Children.Add(image);
			detail.Children.Add(pages);
			if (history)
			{
				detail.Children.Add(Tool(UiText.L("清理此文档历史…"), "RecoveryClearHistory", () => Run("clear")));
				detail.Children.Add(Tool(UiText.L("清理超期和超限版本…"), "RecoveryTrimHistory", () => Run("trim")));
			}
			else detail.Children.Add(Tool(FlatText("关闭此记录的启动提醒", "Dismiss startup reminder for this record"),
				"RecoveryDismiss", () => Run("dismiss")));
			await PreviewAsync(0);

			async Task PreviewAsync(int index)
			{
				if (stopped || Selected != row) return;
				int request = ++generation;
				previous.IsEnabled = next.IsEnabled = Dialog.IsPrimaryButtonEnabled = false;
				alternatives.Children.Clear();
				image.Source = null;
				image.Visibility = Visibility.Visible;
				pages.Visibility = Visibility.Visible;
				position.Text = UiText.L("正在加载预览…");
				notice.Text = edits == null ? FlatText("另存只创建新文件，不替换原件。", "Save to a new file. The original is unchanged.") :
					FlatText("需要原 PDF，正在核对文件和修改内容…", "Checking the required source PDF and edits…");
				await readGate.WaitAsync();
				try
				{
					if (!Current(request)) return;
					(RenderedBitmap bitmap, int count) result;
					if (row.Record is LocalPdf local)
					{
						var bytes = cached ?? await Task.Run(() => owner._recoveryStore.Protected.Read(local));
						if (!Current(request)) return;
						cached = bytes;
						result = await Task.Run(() =>
						{
							using var gate = PdfiumGate.Enter();
							using var pdf = new PdfDocument(bytes);
							return RenderRecoveryPage(pdf, index);
						});
					}
					else
					{
						var original = Paired;
						string? path = Relocated;
						result = await Task.Run(() => owner.WithRecoveredDocument(edits!, original, path, pdf => RenderRecoveryPage(pdf, index)));
					}
					if (!Current(request)) return;
					if (edits != null)
						notice.Text = Paired != null ? FlatText("已核对配对的本机原版。另存只创建新文件。", "Local original verified. Save to a new file only.") :
							FlatText("已核对原 PDF。另存只创建新文件。", "Source PDF verified. Save to a new file only.") +
							(Relocated == null ? "" : Environment.NewLine + Relocated);
					var bitmap = result.bitmap;
					var preview = new WriteableBitmap(bitmap.Width, bitmap.Height);
					using (var output = preview.PixelBuffer.AsStream()) output.Write(bitmap.Pixels);
					preview.Invalidate();
					image.Source = preview;
					page = index;
					position.Text = $"{index + 1} / {result.count}";
					previous.IsEnabled = index > 0;
					next.IsEnabled = index + 1 < result.count;
					Dialog.IsPrimaryButtonEnabled = true;
				}
				catch (Exception error) when (error is not OutOfMemoryException)
				{
					if (!Current(request)) return;
					image.Visibility = pages.Visibility = Visibility.Collapsed;
					notice.Text = UiText.L("无法核验或预览，文件已保留。");
					if (edits == null || error is not RecoverySourceChangedException) return;
					notice.Text = FlatText("需要原 PDF。文件已变化或不可读取，请选择与记录完全一致的原版本。",
						"Original PDF required. Choose the exact version used when editing.");
					alternatives.Children.Add(Tool(FlatText("重新定位原 PDF…", "Locate original PDF…"), "RecoveryLocateSource", () =>
					{
						if (!Current(request)) return;
						try
						{
							string? selected = Win32FileDialog.OpenFile(WinRT.Interop.WindowNative.GetWindowHandle(owner),
								null, "PDF", "*.pdf", FlatText("选择原 PDF", "Select original PDF"));
							if (selected == null || !Current(request)) return;
							Relocated = selected;
							Paired = null;
							_ = PreviewAsync(0);
						}
						catch (Exception) { notice.Text = FlatText("无法选择原 PDF，请重试。", "Cannot select source file. Try again."); }
					}));
					try
					{
						var paired = await Task.Run(() => owner._recoveryStore.Protected.Original(edits.Id));
						if (paired == null || !Current(request)) return;
						alternatives.Children.Add(Tool(FlatText("使用并核对本机保存的原版本", "Use and verify the saved original"),
							"RecoveryPairedOriginal", () =>
							{
								if (!Current(request)) return;
								Paired = paired;
								Relocated = null;
								_ = PreviewAsync(0);
							}));
					}
					catch (Exception) { /* A matching original can still be selected by the user. */ }
				}
				finally { readGate.Release(); }
			}
		}
	}

	private static (RenderedBitmap bitmap, int count) RenderRecoveryPage(PdfDocument pdf, int index)
	{
		if (!pdf.AllowsEditRecovery || index < 0 || index >= pdf.PageCount) throw new InvalidDataException();
		var (width, height) = pdf.GetPageSize(index);
		double pixels = 880 * width / Math.Max(width, height);
		if (!double.IsFinite(pixels) || pixels < 1 || pixels > 880) throw new InvalidDataException();
		return (pdf.RenderThumbnail(index, (int)pixels), pdf.PageCount);
	}
}
