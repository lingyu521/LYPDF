using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task<bool> ShowLinkWatermarkRemovalAsync(TabSession session, PdfDocument document, string address, int pages)
	{
		int version = document.ContentVersion;
		if (DialogHost.IsOpen || !LinkDocumentCurrent(session, document, version) || !LinkEditAvailable ||
			string.IsNullOrEmpty(session.FilePath) || !PdfTextUrlWatermark.TryAddress(address, out Uri? uri))
		{
			return false;
		}

		string sourcePath = session.FilePath;
		if (session.HasUnsavedAnnotations)
		{
			TxtStatus.Text = UiText.L("请先保存当前 PDF 的更改，再移除透明网址水印。");
			return false;
		}

		bool requiresPassword;
		using (await PdfiumGate.EnterAsync())
		{
			if (!LinkDocumentCurrent(session, document, version) || DialogHost.IsOpen || !LinkEditAvailable)
			{
				return false;
			}
			requiresPassword = !PdfTextUrlWatermark.CanModifyPageContent(document);
		}

		string suggested = System.IO.Path.GetFileNameWithoutExtension(sourcePath) + UiText.L("-已移除网址水印");
		string? sourceDirectory = FilePickers.DirOf(sourcePath);
		var urlLabel = new TextBlock
		{
			Name = "TextUrlWatermarkAddress",
			Text = address,
			TextWrapping = TextWrapping.Wrap,
			IsTextSelectionEnabled = true
		};
		PasswordBox? password = requiresPassword ? new PasswordBox
		{
			Name = "TextUrlWatermarkPassword",
			Header = UiText.L("PDF 权限密码"),
			PlaceholderText = UiText.L("受保护的 PDF 需要输入权限密码"),
			PasswordRevealMode = PasswordRevealMode.Hidden,
			MaxLength = 256
		} : null;
		var target = new TextBox
		{
			Name = "TextUrlWatermarkOutput",
			Header = UiText.L("另存为新 PDF"),
			Text = sourceDirectory == null ? "" : System.IO.Path.Combine(sourceDirectory, suggested + ".pdf")
		};
		AutomationProperties.SetName(target, UiText.L("另存为新 PDF"));
		var browse = new Button { Content = UiText.L("浏览…") };
		var outputRow = new Grid { ColumnSpacing = 8 };
		outputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		outputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		Grid.SetColumn(browse, 1);
		outputRow.Children.Add(target);
		outputRow.Children.Add(browse);

		var status = new TextBlock { Name = "TextUrlWatermarkStatus", TextWrapping = TextWrapping.Wrap };
		var progress = new ProgressBar { Name = "TextUrlWatermarkProgress", Visibility = Visibility.Collapsed, Maximum = 100 };
		var body = new StackPanel { Spacing = 8, MinWidth = 420 };
		body.Children.Add(new TextBlock
		{
			Name = "TextUrlWatermarkScope",
			Text = UiText.LF($"该网址在链接列表中涉及 {pages} 页。删除会处理整个文件中匹配的透明水印，并另存副本。"),
			TextWrapping = TextWrapping.Wrap
		});
		body.Children.Add(urlLabel);
		if (password != null)
		{
			body.Children.Add(password);
		}
		body.Children.Add(outputRow);
		body.Children.Add(progress);
		body.Children.Add(status);

		var dialog = new ContentDialog
		{
			Content = body,
			PrimaryButtonText = UiText.L("移除并另存"),
			CloseButtonText = UiText.L("取消"),
			DefaultButton = ContentDialogButton.Primary
		};
		MovableDialog.Enable(dialog, UiText.L("删除透明网址水印"));
		CancellationTokenSource? operation = null;
		bool saved = false;
		dialog.Opened += (_, _) => (password as Control ?? target).Focus(FocusState.Programmatic);
		target.TextChanged += (_, _) => UpdateEnabled();
		browse.Click += (_, _) =>
		{
			try
			{
				var path = Win32FileDialog.SelectNewPdfPath(WinRT.Interop.WindowNative.GetWindowHandle(this), sourceDirectory, suggested + ".pdf", UiText.L("另存为新 PDF"));
				if (path != null && dialog.IsLoaded)
				{
					target.Text = path;
				}
			}
			catch (Exception error)
			{
				status.Text = UiText.L("无法选择副本的保存位置。");
				Logger.Warn("[LINK-WATERMARK-PICKER] " + error);
			}
		};
		dialog.Closing += (_, args) =>
		{
			if (operation != null)
			{
				args.Cancel = true;
				operation.Cancel();
			}
		};
		dialog.PrimaryButtonClick += async (_, args) =>
		{
			args.Cancel = true;
			if (operation != null)
			{
				return;
			}
			var deferral = args.GetDeferral();
			string secret = password?.Password ?? string.Empty;
			if (password != null)
			{
				password.Password = string.Empty;
			}
			using var cancel = new CancellationTokenSource();
			operation = cancel;
			_documentOutputBusy = true;
			UpdateEnabled();
			try
			{
				string path = System.IO.Path.GetFullPath(target.Text.Trim());
				if (!string.Equals(System.IO.Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase) ||
					File.Exists(path) || Directory.Exists(path))
				{
					status.Text = UiText.L("请选择一个尚不存在的 PDF 文件名。");
					return;
				}
				if (!Directory.Exists(System.IO.Path.GetDirectoryName(path)) || !LinkDocumentCurrent(session, document, version))
				{
					status.Text = UiText.L("保存目录不存在，或原文档已改变。");
					return;
				}

				progress.Value = 0;
				progress.Visibility = Visibility.Visible;
				status.Text = UiText.L("正在验证 PDF 权限并检查水印…");
				var stages = new Progress<(PdfTextUrlWatermark.Phase Phase, int Done, int Total)>(value =>
				{
					if (operation != cancel)
					{
						return;
					}
					progress.Value = ((int)value.Phase + (double)value.Done / value.Total) * (100.0 / 3);
					status.Text = value.Phase switch
					{
						PdfTextUrlWatermark.Phase.Inspect => UiText.LF($"检查页面 {value.Done}/{value.Total}"),
						PdfTextUrlWatermark.Phase.Remove => UiText.LF($"移除透明水印 {value.Done}/{value.Total}"),
						_ => UiText.LF($"核对 PDF 副本 {value.Done}/{value.Total}")
					};
				});
				PdfTextUrlWatermark.CopyResult result;
				using (await PdfiumGate.EnterAsync(cancel.Token))
				{
					if (!LinkDocumentCurrent(session, document, version))
					{
						return;
					}
					result = await Task.Run(() => PdfTextUrlWatermark.CreateCopy(document.GetOriginalBytes(), secret, uri!, cancel.Token,
						(phase, done, total) =>
						{
							if (done == 1 || done == total || done % 8 == 0)
							{
								((IProgress<(PdfTextUrlWatermark.Phase, int, int)>)stages).Report((phase, done, total));
							}
						}), cancel.Token);
				}
				cancel.Token.ThrowIfCancellationRequested();
				if (!LinkDocumentCurrent(session, document, version))
				{
					return;
				}
				await Task.Run(() => AtomicFile.WriteNew(path, result.Pdf), cancel.Token);
				TxtStatus.Text = UiText.LF($"已移除 {result.MatchedPages} 页中的 {result.RemovedOccurrences} 处透明网址水印，已另存 PDF 副本。");
				saved = true;
				args.Cancel = false;
			}
			catch (OperationCanceledException)
			{
				status.Text = UiText.L("已取消，未生成 PDF 副本。");
			}
			catch (UnauthorizedAccessException error)
			{
				status.Text = UiText.L(error.Message);
			}
			catch (Exception error)
			{
				status.Text = UiText.L("未生成 PDF 副本。") + " " + UiText.L(error.Message);
				Logger.Warn("[LINK-WATERMARK-EXPORT] " + error);
			}
			finally
			{
				secret = string.Empty;
				operation = null;
				_documentOutputBusy = false;
				progress.Visibility = Visibility.Collapsed;
				UpdateEnabled();
				deferral.Complete();
			}
		};

		try
		{
			UpdateEnabled();
			await DialogHost.ShowAsync(dialog, RootGrid);
			return saved;
		}
		finally
		{
			if (password != null)
			{
				password.Password = string.Empty;
			}
		}

		void UpdateEnabled()
		{
			bool idle = operation == null;
			if (password != null)
			{
				password.IsEnabled = idle;
			}
			target.IsEnabled = browse.IsEnabled = idle;
			dialog.IsPrimaryButtonEnabled = idle && !string.IsNullOrWhiteSpace(target.Text);
		}
	}
}
