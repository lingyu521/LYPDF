using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private bool _unsignedEditCopyPending;

	private void OfferUnsignedEditCopy(PdfDocument document)
	{
		var session = _s;
		if (_unsignedEditCopyPending || DialogHost.IsOpen || _documentOutputBusy || _saveRunning ||
			document.IsDisposed || session.Doc != document || _shutdownRequested || _closePromptActive)
			return;

		_unsignedEditCopyPending = true;
		if (!DispatcherQueue.TryEnqueue(async () =>
		{
			try
			{
				await ShowUnsignedEditCopyAsync(session, document);
			}
			catch (Exception error)
			{
				TxtStatus.Text = UiText.L("未能另存未签名副本。");
				Logger.Warn("[UNSIGNED-EDIT-COPY] " + error);
			}
			finally
			{
				_unsignedEditCopyPending = false;
			}
		}))
			_unsignedEditCopyPending = false;
	}

	private async Task ShowUnsignedEditCopyAsync(TabSession session, PdfDocument document)
	{
		bool Current() => session == _book.Active && session.Doc == document && !document.IsDisposed &&
			document.ContentVersion == 0 && !_shutdownRequested && !_closePromptActive;

		if (!Current() || DialogHost.IsOpen)
			return;
		if (_book.IsFull)
		{
			TxtStatus.Text = UiText.L("请先关闭一个标签页，以便自动打开未签名副本。");
			return;
		}

		bool requiresPassword;
		using (await PdfiumGate.EnterAsync())
		{
			if (!Current() || DialogHost.IsOpen)
				return;
			requiresPassword = PdfUnsignedEditCopy.RequiresPermissionPassword(document);
		}
		var directory = FilePickers.DirOf(document.FilePath);
		string suggested = System.IO.Path.GetFileNameWithoutExtension(document.FilePath) + UiText.L("-未签名副本");
		var target = new TextBox
		{
			Name = "UnsignedEditCopyPath",
			Header = UiText.L("另存为新 PDF"),
			Text = directory == null ? "" : System.IO.Path.Combine(directory, suggested + ".pdf")
		};
		var browse = new Button { Content = UiText.L("浏览…"), VerticalAlignment = VerticalAlignment.Bottom };
		var location = new Grid { ColumnSpacing = 8 };
		location.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		location.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		Grid.SetColumn(browse, 1);
		location.Children.Add(target);
		location.Children.Add(browse);
		PasswordBox? password = requiresPassword ? new PasswordBox
		{
			Name = "UnsignedEditCopyPassword",
			Header = UiText.L("PDF 权限密码"),
			PlaceholderText = UiText.L("受保护的 PDF 需要输入权限密码"),
			PasswordRevealMode = PasswordRevealMode.Hidden,
			MaxLength = 256
		} : null;
		var progress = new ProgressBar { IsIndeterminate = true, Visibility = Visibility.Collapsed };
		var status = new TextBlock { Name = "UnsignedEditCopyStatus", TextWrapping = TextWrapping.Wrap };
		var body = new StackPanel { Spacing = 8, MinWidth = 440 };
		body.Children.Add(new TextBlock
		{
			Text = UiText.L("签名原件保留供验签。副本会清除证书签名和对应的签章外观，普通图章和批注随图纸保留。"),
			TextWrapping = TextWrapping.Wrap
		});
		body.Children.Add(location);
		if (password != null)
			body.Children.Add(password);
		body.Children.Add(progress);
		body.Children.Add(status);

		string action = UiText.L("另存未签名副本并编辑");
		var dialog = new ContentDialog
		{
			Name = "UnsignedEditCopyDialog",
			Content = body,
			PrimaryButtonText = action,
			CloseButtonText = UiText.L("取消"),
			DefaultButton = ContentDialogButton.Primary,
			PrimaryButtonStyle = (Style)Application.Current.Resources["AccentButtonStyle"]
		};
		MovableDialog.Enable(dialog, action);
		string? savedTo = null;
		CancellationTokenSource? operation = null;

		dialog.Opened += (_, _) => (password as Control ?? target).Focus(FocusState.Programmatic);
		browse.Click += (_, _) =>
		{
			try
			{
				string? path = Win32FileDialog.SelectNewPdfPath(WinRT.Interop.WindowNative.GetWindowHandle(this),
					directory, suggested, action);
				if (!string.IsNullOrEmpty(path))
					target.Text = path;
			}
			catch (Exception error)
			{
				status.Text = UiText.L("无法选择副本的保存位置。");
				Logger.Warn("[UNSIGNED-EDIT-COPY-PICKER] " + error);
			}
		};
		dialog.Closing += (_, args) =>
		{
			if (operation != null && savedTo == null)
			{
				args.Cancel = true;
				operation.Cancel();
			}
		};
		dialog.PrimaryButtonClick += async (_, args) =>
		{
			args.Cancel = true;
			if (operation != null)
				return;
			var deferral = args.GetDeferral();
			using var cancel = new CancellationTokenSource();
			bool writing = false;
			string secret = password?.Password ?? string.Empty;
			if (password != null)
				password.Password = string.Empty;
			try
			{
				if (string.IsNullOrWhiteSpace(target.Text) || !Current())
				{
					status.Text = UiText.L("请选择一个尚不存在的 PDF 文件名。");
					return;
				}
				string path = System.IO.Path.GetFullPath(target.Text.Trim());
				if (!string.Equals(System.IO.Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase) ||
					string.Equals(System.IO.Path.GetFullPath(document.FilePath), path, StringComparison.OrdinalIgnoreCase) ||
					File.Exists(path) || Directory.Exists(path))
				{
					status.Text = UiText.L("请选择一个尚不存在的 PDF 文件名。");
					return;
				}
				if (!Directory.Exists(System.IO.Path.GetDirectoryName(path)))
				{
					status.Text = UiText.L("保存目录不存在，或原文档已改变。");
					return;
				}
				operation = cancel;
				_documentOutputBusy = writing = true;
				SetSaving(true);
				status.Text = UiText.L("正在生成并核对未签名副本…");
				byte[] bytes;
				using (await PdfiumGate.EnterAsync(cancel.Token))
				{
					if (!Current())
						return;
					bytes = await Task.Run(() => PdfUnsignedEditCopy.Create(SignedOriginalBytes(document, session), secret, cancel.Token),
						cancel.Token);
				}
				cancel.Token.ThrowIfCancellationRequested();
				if (!Current())
					return;
				// The new name is claimed atomically, including when another process
				// creates the destination after this dialog checked it.
				await Task.Run(() => AtomicFile.WriteNew(path, stream =>
				{
					cancel.Token.ThrowIfCancellationRequested();
					stream.Write(bytes);
					cancel.Token.ThrowIfCancellationRequested();
				}), cancel.Token);
				savedTo = path;
				args.Cancel = false;
			}
			catch (OperationCanceledException)
			{
				status.Text = UiText.L("已取消，未生成 PDF 副本。");
			}
			catch (UnauthorizedAccessException error) when (error.Message == "PDF 权限密码缺失或不正确。")
			{
				status.Text = UiText.L(error.Message);
				password?.Focus(FocusState.Programmatic);
			}
			catch (Exception error)
			{
				status.Text = UiText.L("未能另存未签名副本。") + " " + UiText.L(error.Message);
				Logger.Warn("[UNSIGNED-EDIT-COPY-SAVE] " + error);
			}
			finally
			{
				secret = string.Empty;
				operation = null;
				if (writing)
				{
					_documentOutputBusy = false;
					SetSaving(false);
				}
				deferral.Complete();
			}
		};

		try
		{
			await DialogHost.ShowAsync(dialog, RootGrid);
		}
		finally
		{
			if (password != null)
				password.Password = string.Empty;
		}
		if (savedTo != null)
		{
			bool opened = await OpenPdfAsync(savedTo);
			TxtStatus.Text = opened ? UiText.L("已打开未签名副本，可以编辑。")
				: UiText.L("已保存未签名副本，请从所选位置打开。");
		}

		void SetSaving(bool saving)
		{
			target.IsEnabled = browse.IsEnabled = dialog.IsPrimaryButtonEnabled = !saving;
			if (password != null)
				password.IsEnabled = !saving;
			progress.Visibility = saving ? Visibility.Visible : Visibility.Collapsed;
		}
	}

	private void SignatureUnsignedCopy_Click(object sender, RoutedEventArgs e)
	{
		if (_doc is { HasSignatures: true } document)
			OfferUnsignedEditCopy(document);
	}
}
