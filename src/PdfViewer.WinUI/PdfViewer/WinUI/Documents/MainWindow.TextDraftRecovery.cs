// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Annotations;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;
using Windows.ApplicationModel.DataTransfer;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed class DraftEditor(TabSession session, TextBox editor, TextDraftWriter writer)
	{
		internal readonly TabSession Session = session;
		internal readonly TextBox Editor = editor;
		internal readonly TextDraftWriter Writer = writer;
		internal Task<TextDraftResult>? Observed;
	}

	private sealed record PendingTextDraft(TextDraftWriter Writer, long Revision);
	private readonly Dictionary<TabSession, List<PendingTextDraft>> _pendingTextDrafts = new();
	private readonly Dictionary<TabSession, HashSet<Task<TextDraftResult>>> _endingTextDrafts = new();
	private DraftEditor? _protectedEditor;
	private (TabSession Session, AnnotSpec Spec, TextDraftWriter Writer)? _annotationTextDraft;
	private TextBlock? _draftProtectionStatus;
	private TextDraftStore DraftStore => new(_recoveryStore.RecoveryDirectory, _recoveryStore.Protected);

	private void AttachTextDraftProtection(TextBlock status) => _draftProtectionStatus = status;

	private void DraftStatus(string? text)
	{
		if (_draftProtectionStatus is not { } status) return;
		status.Text = text ?? "";
		status.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
	}

	private void DisplayDraftStatus(DraftEditor active)
	{
		if (_protectedEditor != active || _contentTextEditor != active.Editor || _shutdownRequested) return;
		DraftStatus(_contentTextIme?.IsActive == true
			? FlatText("组字中，确认后保护", "Composing. Protection resumes after confirmation.")
			: active.Writer.Result switch
			{
				TextDraftResult.Protected when active.Writer.Origin.Sha256 == null =>
					FlatText("草稿文字已保护，仅可取出文字", "Draft protected. Text retrieval only."),
				TextDraftResult.Protected => FlatText("草稿已保护（原件仍需保留）", "Draft protected. Keep the original file."),
				TextDraftResult.Pending => FlatText("未提交，正在保护草稿…", "Not applied. Protecting draft…"),
				TextDraftResult.Failed => FlatText("草稿保护失败，请保留当前编辑并及时保存。", "Draft protection failed. Keep editing and save soon."),
				_ => FlatText("未提交", "Not applied")
			});
	}

	private PdfContentTextScope DraftScope => _contentEditTextScope?.SelectedIndex switch
	{
		1 => PdfContentTextScope.Line,
		2 => PdfContentTextScope.Object,
		_ => PdfContentTextScope.Paragraph
	};

	private static string? DraftSourceDigest(TabSession session, RecoveryTracking tracking)
	{
		if (session.FilePath == null || session.Doc is not { ContentVersion: 0 } ||
			session.SaveNeedsReview || session.Undo.IsDirty || session.PendingBookmarks != null ||
			!tracking.Original.TryGetTarget(out var original) || original != session.Doc ||
			session.DiskVersion is not { Sha256: { } digest } disk ||
			!string.Equals(disk.Path, session.FilePath, StringComparison.OrdinalIgnoreCase)) return null;
		return digest;
	}

	private bool DraftAllowed(TabSession session, out RecoveryTracking tracking)
	{
		// The captured document/version already passed RequireEditable under the native gate
		// and InspectTextEdit for this object. Never call the native engine from a storage worker.
		return _recoverable.TryGetValue(session, out tracking!) && !tracking.Disabled &&
			!session.DisallowLocalSnapshots && session.Doc is { IsDisposed: false, HasSignatures: false, AllowsEditRecovery: true } &&
			(_protectionPolicy == null || _protectionPolicy.Recovery && _protectionPolicy.Includes(session.FilePath));
	}

	private void BeginTextDraftProtection(TextBox editor)
	{
		if (_contentTextEditor != editor || !ContentEditTargetCurrent() || _contentEditTarget is not { } target ||
			_contentTextDetail is not { CanEditText: true } item) return;
		DetachTextDraftProtection();
		try
		{
			if (DraftAllowed(target.Session, out var tracking))
			{
				var source = new TextDraftOrigin(tracking.Id, target.Session.FilePath is { } path ? Path.GetFullPath(path) : null,
					DraftSourceDigest(target.Session, tracking), target.Page, target.Document.PageCount, item.Index, DraftScope,
					TextDraftOrigin.Fingerprint(item)).WithExcerpt(item.Text);
				_protectedEditor = new DraftEditor(target.Session, editor, DraftStore.Begin(source));
				DisplayDraftStatus(_protectedEditor);
				return;
			}
		}
		catch (Exception error) when (error is not OutOfMemoryException) { }
		DraftStatus(FlatText("此文档不提供本机草稿保护", "Local draft protection is unavailable for this document."));
	}

	private TextDraftState? CaptureStableDraft(TextBox editor)
	{
		if (!ContentTextHasChanges()) return null;
		string text = editor.Text;
		int start = Math.Clamp(editor.SelectionStart, 0, text.Length);
		return new TextDraftState(text, start, Math.Clamp(editor.SelectionLength, 0, text.Length - start), WidthChoice,
			_contentParagraphWidth.Value, _contentEditFontSize.Value, _contentFontChanged ? _contentEditFont.SelectedItem as string : null,
			_contentTextActiveCaret < _contentTextFixedAnchor);
	}

	private void UpdateTextDraftProtection(TextBox editor)
	{
		if (_protectedEditor is not { } active || active.Editor != editor || _contentTextEditor != editor ||
			!ContentEditTargetCurrent() || _s != active.Session || _widthDrag != null || _contentPropertyUpdating || _replayingDraft) return;
		if (_contentTextIme?.IsActive == true) { DisplayDraftStatus(active); return; }
		if (!DraftAllowed(active.Session, out var tracking) || tracking.Id != active.Writer.Origin.Session ||
			!string.Equals(active.Session.FilePath, active.Writer.Origin.Source, StringComparison.OrdinalIgnoreCase))
		{
			DraftStatus(FlatText("此文档不提供本机草稿保护", "Local draft protection is unavailable for this document."));
			return;
		}
		var task = active.Writer.Update(CaptureStableDraft(editor));
		if (!task.IsCompleted && active.Observed != task)
		{
			active.Observed = task;
			_ = ObserveDraftAsync(active, task);
		}
		DisplayDraftStatus(active);
	}

	private async Task ObserveDraftAsync(DraftEditor active, Task<TextDraftResult> task)
	{
		await task;
		if (active.Observed == task) DisplayDraftStatus(active);
	}

	private void RetiringDraft(TabSession session, Task<TextDraftResult> task)
	{
		if (!_endingTextDrafts.TryGetValue(session, out var waiting)) _endingTextDrafts.Add(session, waiting = new());
		if (waiting.Add(task)) _ = ObserveEndAsync();

		async Task ObserveEndAsync()
		{
			var result = await task;
			waiting.Remove(task);
			if (waiting.Count == 0) _endingTextDrafts.Remove(session);
			if (result == TextDraftResult.Failed && !_shutdownRequested && _book.Active == session)
				TxtStatus.Text = FlatText("草稿保护或清理未完成，请在帮助菜单核对本机草稿。",
					"Draft protection or cleanup failed. Check local drafts in Help.");
		}
	}

	private DraftEditor? TakeDraftEditor()
	{
		var active = _protectedEditor;
		_protectedEditor = null;
		DraftStatus(null);
		return active;
	}

	private void DiscardTextDraftProtection()
	{
		if (TakeDraftEditor() is { } active) RetiringDraft(active.Session, active.Writer.DiscardAsync());
	}

	private void DetachTextDraftProtection()
	{
		// Loss of target, focus or tab is not consent to throw away the last stable input.
		if (TakeDraftEditor() is { } active) RetiringDraft(active.Session, active.Writer.ReleaseAsync());
	}

	private void CommitTextDraftProtection(TabSession session)
	{
		if (_protectedEditor is not { } active || active.Session != session || active.Editor != _contentTextEditor) return;
		if (!DraftAllowed(session, out var tracking) || active.Writer.Origin.Session != tracking.Id ||
			!string.Equals(active.Writer.Origin.Source, session.FilePath, StringComparison.OrdinalIgnoreCase))
		{
			DetachTextDraftProtection();
			return;
		}
		TakeDraftEditor();
		// PublishContentHistory has just replaced the working document. Use the editor
		// that produced this commit and bind it to the resulting recovery revision.
		if (_contentTextIme?.IsActive != true && _widthDrag == null)
			_ = active.Writer.Update(CaptureStableDraft(active.Editor));
		AwaitDraftCheckpoint(session, tracking, active.Writer);
	}

	// A newly opened annotation editor is not yet a committed annotation.
	private void BeginTextDraftAnnotation(AnnotSpec spec)
	{
		if (_protectedEditor is not { } active || active.Editor != _contentTextEditor || active.Session != _inlineTextSession ||
			!ReferenceEquals(_inlineTextSpec, spec)) return;
		if (_annotationTextDraft is { } old) RetiringDraft(old.Session, old.Writer.ReleaseAsync());
		TakeDraftEditor();
		_annotationTextDraft = (active.Session, spec, active.Writer);
		RetiringDraft(active.Session, active.Writer.CommitAsync());
	}

	private void EndTextDraftAnnotation(TabSession session, AnnotSpec spec, bool committed, bool discarded = false)
	{
		if (_annotationTextDraft is not { } held || held.Session != session || !ReferenceEquals(held.Spec, spec)) return;
		_annotationTextDraft = null;
		if (committed && _recoverable.TryGetValue(session, out var tracking) && held.Writer.Origin.Session == tracking.Id)
			AwaitDraftCheckpoint(session, tracking, held.Writer);
		else RetiringDraft(session, discarded ? held.Writer.DiscardAsync() : held.Writer.ReleaseAsync());
	}

	private void AwaitDraftCheckpoint(TabSession session, RecoveryTracking tracking, TextDraftWriter writer)
	{
		var committed = writer.CommitAsync();
		RetiringDraft(session, committed);
		if (!_pendingTextDrafts.TryGetValue(session, out var pending)) _pendingTextDrafts.Add(session, pending = new());
		var item = new PendingTextDraft(writer, tracking.Revision);
		pending.Add(item);
		_ = DropEmptyAsync();

		async Task DropEmptyAsync()
		{
			await committed;
			// A full or unavailable store must not create an unbounded list of failed
			// draft bodies in a long-lived tab. Keep only writers with a record to retire.
			if (!writer.HasRecord && pending.Remove(item) && pending.Count == 0) _pendingTextDrafts.Remove(session);
		}
	}

	private void RetireCommitted(TabSession session, Guid? id, long revision, bool retain)
	{
		if (!_pendingTextDrafts.TryGetValue(session, out var pending)) return;
		for (int i = pending.Count - 1; i >= 0; i--)
		{
			var item = pending[i];
			if (id != null && item.Writer.Origin.Session != id || item.Revision > revision) continue;
			pending.RemoveAt(i);
			RetiringDraft(session, retain ? item.Writer.ReleaseAsync() : item.Writer.DiscardAsync());
		}
		if (pending.Count == 0) _pendingTextDrafts.Remove(session);
	}

	private void TextDraftCheckpointSaved(TabSession session, Guid recoveryId, long revision) =>
		RetireCommitted(session, recoveryId, revision, retain: false);

	private void TextDraftFileSaved(TabSession session) =>
		RetireCommitted(session, null, long.MaxValue, retain: false);

	private async Task EndTextDraftSessionAsync(TabSession session, bool keepCheckpoint)
	{
		if (_protectedEditor?.Session == session) DetachTextDraftProtection();
		if (_annotationTextDraft is { } held && held.Session == session)
			EndTextDraftAnnotation(session, held.Spec, committed: false);
		RetireCommitted(session, null, long.MaxValue, keepCheckpoint);
		// EndDocumentRecoveryAsync can hold the document gate; this queue never needs it.
		if (_endingTextDrafts.TryGetValue(session, out var waiting)) await Task.WhenAll(waiting.ToArray());
	}

	private bool CanResumeDraft(TextDraftRecord preview)
	{
		if (_protectedEditor is not { } active || active.Editor != _contentTextEditor || active.Editor.IsReadOnly ||
			_contentEditBusy || _contentTextLoading || _contentTextIme?.IsActive == true || _widthDrag != null ||
			_replayingDraft || _contentPropertyUpdating || _historyRunning || _saveRunning || _pageEditInFlight ||
			!ContentEditTargetCurrent() || _s != active.Session || ContentTextHasChanges() ||
			active.Writer.Result != TextDraftResult.Empty || !DraftAllowed(active.Session, out var tracking) ||
			tracking.Id != active.Writer.Origin.Session || !active.Writer.Origin.Matches(preview.Origin) ||
			DraftSourceDigest(active.Session, tracking) != active.Writer.Origin.Sha256 ||
			DraftScope != preview.Origin.Scope || _contentTextDetail is not { CanEditText: true } item ||
			TextDraftOrigin.Fingerprint(item) != preview.Origin.Target) return false;
		var state = preview.State;
		if (state.Text.Length > active.Editor.MaxLength || !ContentTextSizeAllowed(state.PointSize, item) ||
			state.Width < _contentParagraphWidth.Minimum || state.Width > _contentParagraphWidth.Maximum ||
			state.Family != null && !_contentEditFont.Items.Contains(state.Family)) return false;
		return !item.InPlaceOnly || state is { Family: null, Mode: PdfTextWidthMode.Auto } &&
			Math.Abs(state.PointSize - item.EffectiveFontSize) < 0.0001;
	}

	private async Task<bool> ResumeTextDraftAsync(TextDraftStore store, TextDraftRecord preview)
	{
		if (!CanResumeDraft(preview) || _protectedEditor is not { } active) return false;
		TxtStatus.Text = FlatText("正在核对原件…", "Checking the original file…");
		var writer = await Task.Run(() => store.Resume(active.Writer.Origin, preview));
		if (_protectedEditor != active || !CanResumeDraft(preview))
		{
			await writer.ReleaseAsync();
			if (!_shutdownRequested) TxtStatus.Text = FlatText("编辑位置已变化，草稿仍保留。", "The editing target changed. Your draft was kept.");
			return false;
		}
		// Reuse only an explicitly opened, unmodified editor. Normal preview, validation,
		// warnings and confirmation still run before any PDF mutation.
		var state = preview.State;
		var editor = active.Editor;
		var claimed = new DraftEditor(active.Session, editor, writer);
		_replayingDraft = _contentPropertyUpdating = true;
		try
		{
			_contentEditFontSize.Value = state.PointSize;
			_widthMode.SelectedIndex = (int)state.Mode;
			_contentParagraphWidth.Value = state.Width;
			if (state.Family is { } family)
			{
				_contentEditFont.SelectedItem = family;
				_contentFontChanged = true;
				editor.FontFamily = new Microsoft.UI.Xaml.Media.FontFamily(family);
			}
			editor.Text = state.Text;
			editor.Focus(FocusState.Programmatic);
			editor.Select(state.Start, state.Length);
			_contentTextFixedAnchor = state.Backwards ? state.Start + state.Length : state.Start;
			_contentTextActiveCaret = state.Backwards ? state.Start : state.Start + state.Length;
			_contentTextPreferredLine = -1;
			_protectedEditor = claimed;
		}
		finally
		{
			_replayingDraft = _contentPropertyUpdating = false;
			if (_protectedEditor != claimed) RetiringDraft(active.Session, writer.ReleaseAsync());
		}
		RecordDraft();
		UpdateTextWidth();
		ContentTextSelectionChanged();
		ScheduleContentTextPreview();
		DisplayDraftStatus(claimed);
		TxtStatus.Text = FlatText("草稿已放回原位置，请核对后完成编辑。", "Draft restored to the editor. Review it before applying.");
		return true;
	}

	private async Task ShowTextDraftRecoveryAsync(bool userRequested = false)
	{
		if (_recoveryDialogActive || _shutdownRequested) return;
		_recoveryDialogActive = true;
		try
		{
			var store = DraftStore;
			var list = await Task.Run(store.FindAvailable);
			if (_shutdownRequested) return;
			if (list.Items.Length == 0)
			{
				if (list.Unreadable != 0) TxtStatus.Text = FlatText("有草稿无法读取，记录已保留。", "Some drafts could not be read. They were kept.");
				else if (userRequested) TxtStatus.Text = FlatText("没有可找回的原文草稿。", "No text drafts are available.");
				return;
			}
			if (!await WaitForRecoveryDialogOwnerAsync()) return;
			var picker = new ComboBox
			{
				HorizontalAlignment = HorizontalAlignment.Stretch, MaxWidth = 460,
				ItemsSource = list.Items.Select(d => (d.Origin.Source == null ? FlatText("未命名", "Untitled") :
					Path.GetFileName(d.Origin.Source)) + "  ·  " + FlatText($"第 {d.Origin.Page + 1} 页", $"Page {d.Origin.Page + 1}") +
					$"  ·  {d.Updated.LocalDateTime:g}").ToArray()
			};
			var source = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
			var text = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
				MinHeight = 72, MaxHeight = 168, PlaceholderText = FlatText("原文已清空", "Text cleared") };
			var advice = new TextBlock { TextWrapping = TextWrapping.Wrap };
			var copy = new Button { Content = FlatText("复制草稿文字", "Copy draft text") };
			var stack = new StackPanel { Spacing = 8, MaxWidth = 460 };
			stack.Children.Add(picker);
			stack.Children.Add(source);
			stack.Children.Add(text);
			stack.Children.Add(copy);
			stack.Children.Add(advice);
			if (list.Unreadable > 0) stack.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap,
				Text = FlatText("部分记录无法读取，已保留。", "Some records could not be read and were kept.") });
			var dialog = new ContentDialog
			{
				Title = FlatText("找回原文草稿", "Recover text drafts"), Content = stack,
				PrimaryButtonText = FlatText("核对并恢复到原位置", "Verify and resume"),
				SecondaryButtonText = FlatText("删除选中草稿…", "Delete draft…"),
				CloseButtonText = FlatText("稍后处理", "Later"), DefaultButton = ContentDialogButton.Close
			};
			AutomationProperties.SetAutomationId(dialog, "TextDraftRecoveryDialog");
			AutomationProperties.SetAutomationId(picker, "TextDraftRecoveryList");
			AutomationProperties.SetAutomationId(text, "TextDraftRecoveryText");
			AutomationProperties.SetAutomationId(copy, "TextDraftCopy");
			AutomationProperties.SetName(text, FlatText("草稿文字", "Draft text"));
			dialog.Opened += (_, _) =>
			{
				if (VisualTreeHelper.GetChildrenCount(dialog) == 0 ||
					VisualTreeHelper.GetChild(dialog, 0) is not FrameworkElement template) return;
				if (template.FindName("PrimaryButton") is Button resume) AutomationProperties.SetAutomationId(resume, "TextDraftResume");
				if (template.FindName("SecondaryButton") is Button remove) AutomationProperties.SetAutomationId(remove, "TextDraftDiscard");
			};
			copy.Click += (_, _) =>
			{
				try
				{
					var data = new DataPackage();
					data.SetText(text.Text);
					Clipboard.SetContent(data);
					copy.Content = FlatText("已复制", "Copied");
				}
				catch (Exception) { copy.Content = FlatText("复制失败，请选取文字复制", "Select the text to copy it"); }
			};
			picker.SelectionChanged += (_, _) =>
			{
				if (picker.SelectedIndex < 0) { dialog.IsPrimaryButtonEnabled = false; return; }
				var entry = list.Items[picker.SelectedIndex];
				source.Text = entry.Origin.Source ?? FlatText("未命名文档", "Untitled document");
				text.Text = entry.State.Text;
				copy.Content = FlatText("复制草稿文字", "Copy draft text");
				copy.IsEnabled = entry.State.Text.Length != 0;
				dialog.IsPrimaryButtonEnabled = CanResumeDraft(entry);
				advice.Text = dialog.IsPrimaryButtonEnabled
					? FlatText("编辑位置一致。核对原件后只恢复到输入框，仍需确认完成。", "The target matches. We will verify the file before restoring to the editor for review.")
					: entry.Origin.Sha256 == null
						? FlatText("缺少可核对的原件版本，仅能取出文字。", "No matching original version is available. Retrieve the text only.")
						: FlatText("当前未匹配原位置。可复制文字，或打开原件，进入同页同一处原文编辑，再从帮助菜单找回。", "Copy the text, or open the unchanged original and edit the same text on this page, then retry from Help.");
			};
			picker.SelectedIndex = 0;
			_activeRecoveryDialog = dialog;
			var choice = await DialogHost.ShowAsync(dialog, RootGrid);
			_activeRecoveryDialog = null;
			if (_shutdownRequested || picker.SelectedIndex < 0) return;
			var selected = list.Items[picker.SelectedIndex];
			if (choice == ContentDialogResult.Primary)
			{
				if (await LocateAndResumeDraftAsync(selected) is { } reason) TxtStatus.Text = reason;
			}
			else if (choice == ContentDialogResult.Secondary)
			{
				var confirm = new ContentDialog
				{
					Title = FlatText("删除本机草稿？", "Delete this local draft?"),
					Content = FlatText("删除后无法再找回这份文字，原 PDF 不受影响。", "This draft will be lost. The PDF will stay unchanged."),
					PrimaryButtonText = FlatText("删除", "Delete"), CloseButtonText = FlatText("取消", "Cancel"),
					DefaultButton = ContentDialogButton.Close
				};
				_activeRecoveryDialog = confirm;
				if (await DialogHost.ShowAsync(confirm, RootGrid) == ContentDialogResult.Primary && !_shutdownRequested)
					TxtStatus.Text = await Task.Run(() => store.DiscardInactive(selected))
						? FlatText("已删除本机草稿。", "Local draft deleted.")
						: FlatText("草稿已变化或正在使用，请重新查看。", "The draft changed or is in use. Check again.");
			}
		}
		catch (Exception error) when (error is not OutOfMemoryException)
		{
			if (!_shutdownRequested) TxtStatus.Text = FlatText("草稿或原件无法核实，未写入 PDF。请从帮助菜单重试或复制草稿文字。",
				"Could not verify the draft or original. The PDF is unchanged. Retry from Help or copy the text.");
		}
		finally { _activeRecoveryDialog = null; _recoveryDialogActive = false; }
	}
}
