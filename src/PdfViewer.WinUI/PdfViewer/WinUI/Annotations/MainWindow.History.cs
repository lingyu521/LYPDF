using System;
using System.Threading.Tasks;
using PdfViewer.Localization;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private void UndoAnnot() => RunWindowCommand(() => ChangeHistoryAsync(redo: false));

	private void RedoAnnot() => RunWindowCommand(() => ChangeHistoryAsync(redo: true));

	private async Task ChangeHistoryAsync(bool redo)
	{
		if (_colorApplyRunning || _historyRunning || _saveRunning || _saveRecoveryActive ||
			_contentEditBusy || _documentOutputBusy || _flattenInFlight || _eraseInFlight)
			return;
		if (_contentTextEditor is { } editor)
		{
			ChangeDraftHistory(editor, redo);
			return;
		}
		if (!redo && TryUndoAnnotationDraft())
			return;
		if (_geomDrag == GeomDrag.Move)
			CancelGeomDrag();
		if (redo ? !_undo.CanRedo : !_undo.CanUndo)
		{
			TxtStatus.Text = redo ? UiText.L("没有可重做的操作") : UiText.L("没有可撤销的操作");
			return;
		}

		string description = (redo ? _undo.NextRedoDescription : _undo.NextUndoDescription) ?? "";
		if (!redo)
			FinishInlineText();
		var session = _s;
		var view = CaptureRegionViewport();
		var document = session.Doc;
		long styleRevision = _stylePresentationRevision;
		bool previousHitTest = RootGrid.IsHitTestVisible;
		_historyRunning = true;
		try
		{
			RootGrid.IsHitTestVisible = false;
			try
			{
				if (redo)
					await session.Undo.RedoAsync();
				else
					await session.Undo.UndoAsync();
			}
			catch (Exception error)
			{
				if (!_shutdownRequested && session == _book.Active)
					TxtStatus.Text = (redo ? UiText.L("重做失败，历史已保留：") : UiText.L("撤销失败，历史已保留：")) + error.Message;
				return;
			}
			finally
			{
				// A style-only replay leaves the viewport in place. Avoid requesting base PDF tiles again.
				if (styleRevision == _stylePresentationRevision || session != _s || session.Doc != document ||
					EditingReview != null || _facingPages || CaptureRegionViewport() != view)
					RestoreHistoryViewport(session, view);
			}
			if (!_shutdownRequested && session == _book.Active)
				TxtStatus.Text = redo ? UiText.LF($"已重做：{description}") : UiText.LF($"已撤销：{description}");
		}
		finally
		{
			// View restoration can throw independently of a successful edit. Always release the
			// history gate and restore the previous input state, including on that path.
			_historyRunning = false;
			if (!_shutdownRequested)
			{
				RootGrid.IsHitTestVisible = previousHitTest;
				RefreshDocumentEditCommands();
			}
		}
	}
}
