using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private bool _documentBatchRunning;
	private ContentDialog? _closeAllDocumentsDialog;

	private void InitializeBatchDocumentCommands()
	{
		MenuBarItem fileMenu = MainMenu.Items.Single(item => item.Items.Contains(MenuSave));
		fileMenu.Items.Insert(fileMenu.Items.IndexOf(MenuSaveAsPdf) + 1,
			MenuItem(UiText.L("保存全部 PDF"), () => _ = ObserveReaderWorkAsync(SaveAllDocumentsAsync(), "TAB-SAVE-ALL")));
		fileMenu.Items.Insert(fileMenu.Items.IndexOf(MenuCloseFile) + 1,
			MenuItem(UiText.L("关闭全部 PDF"), () => _ = ObserveReaderWorkAsync(CloseAllAsync(), "TAB-CLOSE-ALL")));
	}

	private async Task<bool> PrepareDocumentBatchAsync()
	{
		if (!CommitBookmarkRename())
		{
			return false;
		}
		FinishInlineText();
		return _contentTextEditor == null || await CompleteContentTextAsync();
	}

	private async Task<bool> SaveAllDocumentsAsync()
	{
		if (_documentBatchRunning || _closePromptActive || _saveRecoveryActive || DialogHost.IsOpen)
		{
			return false;
		}
		if (_book.Count == 0)
		{
			TxtStatus.Text = UiText.L("没有已打开的文件");
			return false;
		}

		_documentBatchRunning = true;
		TabSession? original = _book.Active;
		try
		{
			if (!await PrepareDocumentBatchAsync())
			{
				return false;
			}
			TabSession[] dirty = _book.Sessions.Where(session => session.HasUnsavedChanges).ToArray();
			if (!await SaveDirtyDocumentsAsync(dirty))
			{
				return false;
			}
			if (original != null && _book.Sessions.Contains(original) && _book.Active != original)
			{
				await ActivateSessionAsync(original);
			}
			TxtStatus.Text = dirty.Length == 0
				? UiText.L("所有打开的 PDF 均已保存")
				: UiText.LF($"已保存 {dirty.Length} 个 PDF");
			return true;
		}
		finally
		{
			_documentBatchRunning = false;
		}
	}

	private async Task CloseAllAsync()
	{
		if (_documentBatchRunning || _closePromptActive || _saveRecoveryActive || DialogHost.IsOpen)
		{
			return;
		}
		if (_book.Count == 0)
		{
			TxtStatus.Text = UiText.L("没有已打开的文件");
			return;
		}

		_documentBatchRunning = true;
		try
		{
			if (!await PrepareDocumentBatchAsync())
			{
				return;
			}

			TabSession[] targets = _book.Sessions.ToArray();
			TabSession[] dirty = targets.Where(session => session.HasUnsavedChanges).ToArray();
			bool discard = false;
			if (dirty.Length > 0)
			{
				ContentDialog dialog = _closeAllDocumentsDialog = new ContentDialog
				{
					Title = UiText.L("关闭全部 PDF"),
					Content = UiText.LF($"有 {dirty.Length} 个 PDF 待保存。是否保存后关闭？"),
					PrimaryButtonText = UiText.L("保存并关闭"),
					SecondaryButtonText = UiText.L("放弃并关闭"),
					CloseButtonText = UiText.L("取消"),
					DefaultButton = ContentDialogButton.Close
				};
				ContentDialogResult choice;
				try
				{
					choice = await DialogHost.ShowAsync(dialog, RootGrid);
				}
				finally
				{
					_closeAllDocumentsDialog = null;
				}
				if (choice == ContentDialogResult.None)
				{
					return;
				}
				discard = choice == ContentDialogResult.Secondary;
				if (!discard && !await SaveDirtyDocumentsAsync(dirty))
				{
					return;
				}
			}

			// Keep the visible tab until the end. Closing it early promotes the
			// next tab, starting a fresh layout and raster just to discard them.
			// Leave prompt/save ordering above unchanged.
			TabSession? visible = _book.Active;
			foreach (TabSession session in targets.OrderBy(session => session == visible))
			{
				if (_book.Sessions.Contains(session))
				{
					await CloseSessionAsync(session, activateAfter: false, force: discard);
					if (_book.Sessions.Contains(session))
					{
						return;
					}
				}
			}
		}
		finally
		{
			_documentBatchRunning = false;
		}
	}
}
