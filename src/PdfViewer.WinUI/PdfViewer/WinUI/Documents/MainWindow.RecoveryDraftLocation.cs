// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private bool DraftNavigationConflict =>
		_shutdownRequested || _closePromptActive || _pendingOpenRequests > 0 || _overlayOn || EditingReview != null ||
		_saveRunning || _saveRecoveryActive || _historyRunning || _pageEditInFlight || _restoreInFlight > 0 ||
		_eraseInFlight || _flattenInFlight || _contentEditBusy || _contentTextLoading || _documentOutputBusy ||
		_layerEditBusy || _colorWorkflowRunning || _draftPrompt || _contentEditDrag != null || _widthDrag != null ||
		_inlineTextSession != null || _contentTextIme?.IsActive == true || DialogHost.IsOpen;

	private bool CleanDraftSession(TabSession session, TextDraftOrigin origin) =>
		_book.Active == session && _viewSession == session && _book.FindByPath(origin.Source!) == session &&
		DraftAllowed(session, out var tracking) && !session.HasUnsavedChanges && session.PageCount == origin.Pages &&
		origin.Sha256 != null && DraftSourceDigest(session, tracking) == origin.Sha256;

	private static string DraftScopeName(PdfContentTextScope scope) => scope switch
	{
		PdfContentTextScope.Line => FlatText("单行", "Line"),
		PdfContentTextScope.Object => FlatText("单个文字对象", "Text object"),
		_ => FlatText("段落", "Paragraph")
	};

	// The preview is untrusted until both the source and the inactive generation are
	// checked. Only the explicit second action can claim a record or insert any text.
	private async Task<string?> LocateAndResumeDraftAsync(TextDraftRecord preview)
	{
		var origin = preview.Origin;
		var store = DraftStore;
		string conflict = FlatText("当前有其他编辑或任务。请先完成或取消，再核对原文。", "Finish your other edit or task first.");
		string mismatch = FlatText("原件版本、页或编辑权限不符，或该文档有未保存的修改。只能取出文字。",
			"The original, page or permissions differ, or the document has unsaved changes. Copy the text only.");
		string changed = FlatText("草稿或编辑位置已变化。请刷新后重新核对。", "The draft or editor changed. Refresh and check again.");
		string ambiguous = FlatText("未能唯一匹配可编辑的原文对象和范围。只能取出文字。",
			"Could not identify a unique editable text object and range. Copy the text only.");
		if (DraftNavigationConflict || _contentTextEditor != null && !CanResumeDraft(preview)) return conflict;
		var before = _book.Active;
		var originalEditor = _contentTextEditor;
		DraftEditor? opened = null;
		bool resumed = false;
		try
		{
			var check = await Task.Run(() => store.CheckForLocation(preview));
			if (check == TextDraftStore.LocationCheck.Stale) return changed;
			if (check == TextDraftStore.LocationCheck.Disabled)
				return FlatText("当前保护设置不允许恢复此文档。可以取出文字。", "Protection settings prohibit resuming. Copy the text instead.");
			if (check != TextDraftStore.LocationCheck.Verified || origin.Source == null)
				return FlatText("原 PDF 的内容已改变或缺少版本信息。只能取出文字。", "The original changed or its version is missing. Copy the text only.");
			if (DraftNavigationConflict || _book.Active != before || _contentTextEditor != originalEditor) return changed;
			var session = _book.FindByPath(origin.Source);
			if (session == null)
			{
				if (!await OpenPdfAsync(origin.Source))
					return FlatText("原 PDF 未能打开。可取出文字，或在文件可用时重试。", "Cannot open the original. Copy the text or try later.");
				session = _book.FindByPath(origin.Source);
			}
			else if (session != _book.Active) await ActivateSessionAsync(session);
			if (session == null || DraftNavigationConflict || _contentTextEditor != originalEditor ||
				!CleanDraftSession(session, origin)) return mismatch;

			if (originalEditor == null)
			{
				// Scope changes can rebuild the editor. Set it outside edit mode,
				// then use the same page index and preflight as a normal double click.
				if (_contentEditOn) ExitContentEditing();
				if (_contentEditTextScope == null) return mismatch;
				_contentEditTextScope.SelectedIndex = origin.Scope switch
				{
					PdfContentTextScope.Line => 1,
					PdfContentTextScope.Object => 2,
					_ => 0
				};
				CancelTabViewRestore();
				GoToPage(origin.Page);
				if (_page != origin.Page || _s != session || DraftScope != origin.Scope) return changed;
				await EnterContentEditingAsync();
				int generation = _contentEditGeneration;
				bool Current() => !DraftNavigationConflict && ContentEditTargetCurrent(generation) &&
					_s == session && _page == origin.Page && DraftScope == origin.Scope &&
					_contentTextEditor == null && CleanDraftSession(session, origin);
				if (!Current()) return mismatch;
				var candidates = _contentEditObjects.Where(o => o.Kind == PdfContentKind.Text && o.Index == origin.Index)
					.Take(2).ToArray();
				if (candidates.Length != 1 || !candidates[0].CanEditText) return ambiguous;
				var item = candidates[0];
				var doc = session.Doc!;
				using (await PdfiumGate.EnterAsync())
				{
					if (!Current()) return changed;
					var detail = await Task.Run(() => PdfContentEditing.InspectTextEdit(doc, origin.Page, item));
					if (!detail.CanEditText || TextDraftOrigin.Fingerprint(detail) != origin.Target) return ambiguous;
				}
				if (!Current()) return changed;
				_contentEditSelected = item;
				UpdateContentEditButtons();
				RefreshContentEditGeometry();
				CenterDraftObject(item);
				await EditContentTextAsync();
				if (_s != session || !ContentEditTargetCurrent(generation)) return changed;
				if (_protectedEditor?.Writer.Origin.Matches(origin) == true) opened = _protectedEditor;
			}
			if (DraftNavigationConflict || !CanResumeDraft(preview) || _contentTextDetail is not { } target)
				return FlatText("文字对象、字号、字体或编辑范围不再适用。只能取出文字。",
					"Text object, size, font or edit range no longer matches. Copy the text only.");
			CenterDraftObject(target);
			var verifiedEditor = _protectedEditor;
			var confirm = new ContentDialog
			{
				Title = FlatText("已定位原文", "Original text located"),
				Content = new StackPanel
				{
					Spacing = 8, MaxWidth = 455,
					Children =
					{
						VersionNote(Path.GetFileName(origin.Source) + $"  ·  {origin.Page + 1} / {origin.Pages}  ·  " + DraftScopeName(origin.Scope)),
						RecoveryTextBox(FlatText("已核对的原文", "Verified original"), target.Text, "TextDraftVerifiedOriginal"),
						RecoveryTextBox(FlatText("受保护的草稿", "Protected draft"), preview.State.Text, "TextDraftVerifiedText"),
						VersionNote(FlatText("只填入编辑框。核对并完成编辑后才能保存到 PDF。",
							"Restores to the editor only. Review and apply your changes before saving the PDF."))
					}
				},
				PrimaryButtonText = FlatText("放回编辑框", "Restore to editor"),
				CloseButtonText = FlatText("取消", "Cancel"),
				DefaultButton = ContentDialogButton.Close
			};
			AutomationProperties.SetAutomationId(confirm, "TextDraftConfirmDialog");
			confirm.Opened += (_, _) => RecoveryButtonIds(confirm, "TextDraftResume", "", "TextDraftCancel");
			_activeRecoveryDialog = confirm;
			ContentDialogResult action;
			try { action = await DialogHost.ShowAsync(confirm, RootGrid); }
			finally { _activeRecoveryDialog = null; }
			if (action != ContentDialogResult.Primary) return null;
			if (DraftNavigationConflict || _protectedEditor != verifiedEditor || !CleanDraftSession(session, origin) ||
				!CanResumeDraft(preview)) return changed;
			resumed = await ResumeTextDraftAsync(store, preview);
			return resumed ? null : changed;
		}
		catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
		{
			return FlatText("原 PDF 或草稿已不在原路径。可取出文字或刷新记录。", "The original or draft is missing. Copy the text or refresh.");
		}
		catch (Exception error) when (error is not OutOfMemoryException)
		{
			return FlatText("原件或草稿已变化、被占用或无法核实。未写入 PDF。可取出文字或刷新后重试。",
				"The original or draft changed or is unavailable. The PDF is unchanged. Copy the text or refresh.");
		}
		finally
		{
			if (!resumed && !_shutdownRequested && opened != null && _protectedEditor == opened &&
				!ContentTextHasChanges() && _contentTextIme?.IsActive != true && _widthDrag == null)
				ExitContentEditing();
		}
	}

	private void CenterDraftObject(PdfContentObject item)
	{
		var bounds = item.Bounds;
		CenterContentPoint(ToDip(new PdfPoint(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2)));
	}
}
