// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Annotations;
using PdfViewer.UndoRedo;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;
using IssueKey = PdfViewer.Annotations.AnnotationIssueKey;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	// History closures own the tab and the operation, never the panel or row controls.
	private void CommitIssueBatch(TabSession session, AnnotationIssueBatch batch)
	{
		void Apply(bool undo) => batch.Apply(session.AnnotsByPage, undo);
		Apply(false);
		session.Undo.Push(new LambdaCommand(FlatText($"批量复审 {batch.Count} 项", $"Review {batch.Count} issues"),
			_ => Apply(false), _ => Apply(true)));
		SyncTabs();
	}

	private void CommitIssueReply(TabSession session, AnnotationIssueReply reply)
	{
		void Apply(bool undo) => reply.Apply(session.AnnotsByPage, undo);
		Apply(false);
		session.Undo.Push(new LambdaCommand(FlatText("回复批注", "Reply to markup"), _ => Apply(false), _ => Apply(true)));
		SyncTabs();
		RefreshAnnoPanelList();
		RefreshPropPanel();
	}

	private sealed partial class IssueTracker
	{
		private readonly Grid _editor = IssueControl(FlatGrid(-1), "IssueEditor");
		private readonly TextBlock _details = IssueControl(IssueCaption(), "IssueDetails");
		private readonly TextBlock _history = IssueControl(IssueCaption(), "IssueHistory");
		private readonly ScrollViewer _historyScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(7, 3, 18, 3) };
		private readonly Button _showHistory = ActionButton("IssueHistoryOpen", FlatText("详情", "History"));
		private readonly ComboBox _editStatus = Combo("IssueStatus", FlatText("状态", "Status"));
		private readonly TextBox _editDiscipline = Field("IssueDiscipline", FlatText("专业", "Discipline"), 100);
		private readonly TextBox _editAssignee = Field("IssueAssignee", FlatText("责任人", "Assignee"));
		private readonly TextBox _number = Field("IssueDrawingNumber", FlatText("图号", "Drawing no."));
		private readonly TextBox _note = Field("IssueReviewNote", FlatText("输入回复或复审意见…", "Reply or review note…"), 2048);
		private readonly Button _reply = ActionButton("IssueReply", FlatText("回复", "Reply"));
		private readonly Button _save = ActionButton("IssueSave", FlatText("记录复审", "Record review"));
		private readonly Button _saveNext = ActionButton("IssueSaveNext", FlatText("记录并下一条", "Record and next"));
		private readonly Button _close = ActionButton("IssueReviewCancel", FlatText("收起", "Close"));
		private readonly Grid _form = FlatGrid(0, -1, -1, -1, 0);
		private readonly Grid _actions = FlatGrid(-1, 0);
		private readonly Grid _input = FlatGrid(-1, -1);
		private AnnotationIssueRow? _editorRow;
		private IssueVersion? _editorVersion;
		private bool _filling;
		internal bool HasDraft => _state.Draft != null;

		private void BuildEditor()
		{
			_editor.Visibility = Visibility.Collapsed;
			_editor.RowSpacing = _input.RowSpacing = _form.ColumnSpacing = _actions.ColumnSpacing = _input.ColumnSpacing = 4;
			FlatRows(_editor, 0, 0);
			FlatRows(_input, 0, 0);
			_details.IsTextSelectionEnabled = _history.IsTextSelectionEnabled = true;
			_historyScroll.Content = _details;
			FlatPut(_editor, _historyScroll);
			_showHistory.Flyout = new Flyout { Content = new ScrollViewer { MaxHeight = 330,
				Width = 345, Content = _history, Padding = new Thickness(3, 0, 16, 0) } };
			_editStatus.ItemsSource = _states;
			_editStatus.Width = ExtractEnglish ? 143 : 99;
			_editStatus.SelectionChanged += (_, _) => InputChanged();
			foreach (var box in new[] { _editDiscipline, _editAssignee, _number, _note })
				box.TextChanging += (_, _) => InputChanged();
			_note.AcceptsReturn = true;
			_note.TextWrapping = TextWrapping.Wrap;
			_note.MaxHeight = 58;
			FlatPut(_form, _editStatus);
			FlatPut(_form, _editDiscipline, 1);
			FlatPut(_form, _editAssignee, 2);
			FlatPut(_form, _number, 3);
			FlatPut(_form, _showHistory, 4);
			FlatPut(_actions, _note);
			_saveNext.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
			FlatPut(_actions, Strip(_reply, _save, _saveNext, _close), 1);
			FlatPut(_input, _form);
			FlatPut(_input, _actions, 1);
			FlatPut(_editor, _input, 0, 1);
			_reply.Click += (_, _) => CommitDraft(true, false);
			_save.Click += (_, _) => CommitDraft(false, false);
			_saveNext.Click += (_, _) => CommitDraft(false, true);
			_close.Click += (_, _) => _owner.RunWindowCommand(async () =>
			{
				if (!await ConfirmDraftAsync()) return;
				_state.Details = false;
				LoadEditor();
			});
		}

		private void ResizeEditor()
		{
			bool stacked = Surface.ActualWidth < (ExtractEnglish ? 1180 : 930);
			bool narrow = Surface.ActualWidth < (ExtractEnglish ? 585 : 445);
			Grid.SetColumn(_actions, stacked ? 0 : 1);
			Grid.SetRow(_actions, stacked ? 1 : 0);
			Grid.SetColumnSpan(_form, stacked ? 2 : 1);
			Grid.SetColumnSpan(_actions, stacked ? 2 : 1);
			var buttons = (FrameworkElement)_actions.Children[1];
			if (_actions.RowDefinitions.Count == 0) FlatRows(_actions, 0, 0);
			Grid.SetColumnSpan(_note, narrow ? 2 : 1);
			Grid.SetColumn(buttons, narrow ? 0 : 1);
			Grid.SetRow(buttons, narrow ? 1 : 0);
			Grid.SetColumnSpan(buttons, narrow ? 2 : 1);
			foreach (var field in new Button[] { _reply, _save, _saveNext, _close })
				field.Padding = narrow ? new Thickness(4, 2, 4, 2) : new Thickness(8, 3, 8, 3);
			double room = Surface.ActualHeight - (narrow ? 250 : stacked ? 215 : 175);
			_historyScroll.MaxHeight = Math.Clamp(room, 35, 190);
			_historyScroll.Visibility = room < 35 ? Visibility.Collapsed : Visibility.Visible;
			_showHistory.Visibility = room < 35 ? Visibility.Visible : Visibility.Collapsed;
		}

		private void LoadEditor()
		{
			// A draft keeps its original row and version even when a filter, page,
			// undo or background update removes that row from the visible table.
			var draft = _state.Draft;
			var row = draft?.Row ?? Selected;
			_editor.Visibility = row != null && (_state.Details || draft != null) ? Visibility.Visible : Visibility.Collapsed;
			if (_editor.Visibility == Visibility.Collapsed)
			{
				_editorVersion = null;
				_editorRow = null;
				return;
			}
			if (draft != null && _editorRow == draft.Row && _editorVersion == draft.Version)
			{
				UpdateEditor();
				return;
			}
			_filling = true;
			try
			{
				_editorRow = row;
				_editorVersion = draft?.Version ?? _version;
				var entry = row!.Issue!.Current;
				_editStatus.SelectedIndex = (int)(draft?.Status ?? entry.Status);
				_editDiscipline.Text = draft?.Discipline ?? entry.Discipline;
				_editAssignee.Text = draft?.Assignee ?? entry.Assignee;
				_number.Text = draft?.Number ?? entry.DrawingNumber;
				_note.Text = draft?.Note ?? "";
				_details.Text = _history.Text = Cell(row, 0) + "  ·  " + ShortHeading(row) + "\n" + IssueDetails(row);
				_historyScroll.ChangeView(null, 0, null, true);
			}
			finally { _filling = false; }
			UpdateEditor();
		}

		private void InputChanged()
		{
			if (_filling || _updating || _editorRow == null || _editorVersion == null || _editStatus.SelectedIndex < 0) return;
			var entry = _editorRow.Issue!.Current;
			_state.Draft = (int)entry.Status == _editStatus.SelectedIndex && entry.Assignee == _editAssignee.Text &&
				entry.Discipline == _editDiscipline.Text && entry.DrawingNumber == _number.Text && _note.Text.Length == 0
				? null : new(_editorVersion, _editorRow, (AnnotationIssueStatus)_editStatus.SelectedIndex, _editDiscipline.Text,
					_editAssignee.Text, _number.Text, _note.Text);
			UpdateEditor();
		}

		private void UpdateEditor()
		{
			if (_editorRow == null || _editorVersion == null) return;
			bool stale = !_owner.IssueCurrent(_editorVersion);
			bool editable = !stale && _editorRow.Editable && !_editorVersion.Document.HasSignatures && !_confirming;
			_editStatus.IsEnabled = editable;
			_editDiscipline.IsReadOnly = _editAssignee.IsReadOnly = _number.IsReadOnly = _note.IsReadOnly = !editable;
			_reply.IsEnabled = editable && !string.IsNullOrWhiteSpace(_note.Text);
			_save.IsEnabled = _saveNext.IsEnabled = editable && HasDraft;
			_close.Content = HasDraft ? FlatText("取消", "Cancel") : FlatText("收起", "Close");
			if (stale && HasDraft) _feedback.Text = Changed;
			else if (!editable && !_confirming && !stale)
				_feedback.Text = FlatText("只读，文档已签署或批注锁定、不支持修改。", "Read only. Signed PDF, locked or unsupported markup.");
		}

		private static string Changed => FlatText("文档或批注已变化，未写入。请保留所需文字后重新选取。", "Document or issue changed. Copy your text and reselect.");
		private static string Recorded => FlatText("已记录，PDF 尚未保存。", "Recorded. PDF not saved yet.");
		private static string Limit => FlatText("复审记录数量或文字超出限制，未更改。", "Review limit reached. No changes.");

		private bool ReadyToLeave()
		{
			if (!Idle || DialogHost.IsOpen || _owner.CannotStartFlatten) return false;
			if (!HasDraft) return true;
			_feedback.Text = FlatText("请先记录或取消当前输入。", "Record or cancel the current input first.");
			Resize();
			return false;
		}

		internal async Task<bool> ConfirmDraftAsync()
		{
			if (_state.Draft is not { } draft) return true;
			if (_disposed || _confirming || DialogHost.IsOpen || draft.Version.Session != _owner._s) return false;
			_confirming = true;
			try
			{
				var label = draft.Version.Session.DisplayName + "  ·  " + Cell(draft.Row, 0);
				var content = new StackPanel { Width = Math.Clamp(_owner.RootGrid.ActualWidth - 160, 240, 470), Spacing = 8 };
				content.Children.Add(IssueCaption(label));
				content.Children.Add(IssueCaption(ShortHeading(draft.Row)));
				if (draft.Note.Length != 0) content.Children.Add(IssueCaption(IssueShort(draft.Note, 400)));
				var original = draft.Row.Issue!.Current;
				var replyOnly = FlatCheck(FlatText("只追加回复，不记录复审", "Append as reply only"), false);
				if (draft.Status == original.Status && draft.Assignee == original.Assignee &&
					draft.Discipline == original.Discipline && draft.Number == original.DrawingNumber && !string.IsNullOrWhiteSpace(draft.Note))
					content.Children.Add(replyOnly);
				var dialog = _owner.IssueDialog("IssueDraftDialog", FlatText("还有未提交的校审意见", "Unsubmitted review"), content);
				dialog.PrimaryButtonText = FlatText("记录到原文档", "Record in original");
				dialog.SecondaryButtonText = FlatText("放弃", "Discard");
				dialog.CloseButtonText = FlatText("留在原文档", "Stay");
				dialog.IsPrimaryButtonEnabled = _owner.IssueCurrent(draft.Version);
				if (!dialog.IsPrimaryButtonEnabled) content.Children.Add(IssueCaption(Changed));
				UpdateEditor();
				var result = await DialogHost.ShowAsync(dialog, _owner.RootGrid);
				if (_disposed || _state.Draft != draft || _owner._s != draft.Version.Session) return false;
				if (result == ContentDialogResult.Primary) return CommitDraft(replyOnly.IsChecked == true, false);
				if (result != ContentDialogResult.Secondary) return false;
				_state.Draft = null;
				_feedback.Text = "";
				LoadEditor();
				return true;
			}
			finally { _confirming = false; if (!_disposed) UpdateActions(); }
		}

		private bool CommitDraft(bool replyOnly, bool step)
		{
			if (_state.Draft is not { } draft || _disposed || _running != null || DialogHost.IsOpen) return false;
			var version = draft.Version;
			var row = draft.Row;
			if (!_owner.IssueCurrent(version) || _owner.CaptureIssueVersion() == null || version.Document.HasSignatures ||
				!row.Editable || !version.Session.AnnotsByPage.TryGetValue(row.Page, out var items))
			{
				_feedback.Text = Changed;
				return false;
			}
			var next = step ? IssueKey.Next(_visible, IssueKey.Of(row), 1) : null;
			try
			{
				var parent = items.SingleOrDefault(a => a.Id == row.Anchor);
				if (parent == null || AnnotationIssueRegister.Resolve(row.Page, items, row.Label, parent) is not { Editable: true } fresh ||
					fresh.Issue != row.Issue) throw FlattenSourceChanged();
				string author = _owner._viewerPreferences.EffectiveAnnotationAuthor;
				if (replyOnly)
				{
					if (string.IsNullOrWhiteSpace(draft.Note)) return false;
					_owner.CommitIssueReply(version.Session, new AnnotationIssueReply(row, parent, draft.Note.Trim(), author, DateTime.Now));
				}
				else
				{
					var entry = new AnnotationIssueReview(draft.Status, draft.Discipline.Trim(), draft.Assignee.Trim(),
						draft.Number.Trim(), author, DateTimeOffset.Now, draft.Note.Trim());
					_owner.CommitIssue(version.Session, new AnnotationIssueChange(row, entry), FlatText("复审问题", "Review issue"));
				}
			}
			catch (InvalidDataException) { _feedback.Text = Limit; return false; }
			catch (InvalidOperationException) { _feedback.Text = Changed; return false; }
			_state.Draft = null;
			_state.Selected = next ?? IssueKey.Of(row);
			if (step && next == null) _state.Details = false;
			RefreshNow();
			if (replyOnly && Selected is { } replied && IssueKey.Of(replied) == IssueKey.Of(row))
			{
				// Sending the discussion never submits an independent status edit.
				_editStatus.SelectedIndex = (int)draft.Status;
				_editDiscipline.Text = draft.Discipline;
				_editAssignee.Text = draft.Assignee;
				_number.Text = draft.Number;
				InputChanged();
			}
			_feedback.Text = _owner.TxtStatus.Text = Recorded;
			if (step && next.HasValue && _visible.FirstOrDefault(r => IssueKey.Of(r) == next) is { } target)
				Request(target, true);
			else if (step) _feedback.Text += " " + EndOfRange();
			Resize();
			return true;
		}

		private async Task RegisterAsync(AnnotationIssueRow row)
		{
			if (!ReadyToLeave() || _version == null || row.Page != _page || row.Page != _owner._page ||
				!_version.Session.AnnotsByPage.TryGetValue(row.Page, out var items) ||
				items.SingleOrDefault(a => a.Id == row.Anchor) is not { } mark) return;
			var session = _version.Session;
			await _owner.ShowIssueReviewAsync(mark, row.Page);
			if (_owner._s != session || _disposed || mark.TrackingIssue == null) return;
			_state.Selected = new(row.Page, mark.Id, mark.TrackingIssue.Id);
			RefreshNow();
			_feedback.Text = Recorded;
		}
	}
}
