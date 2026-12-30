// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Annotations;
using PdfViewer.WinUI.Dialogs;
using IssueKey = PdfViewer.Annotations.AnnotationIssueKey;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed partial class IssueTracker
	{
		private async Task BatchAsync()
		{
			if (!ReadyToLeave() || _owner.CaptureIssueVersion() is not { } version || version != _version) return;
			var selected = _visible.Where(r => _state.Checked.Contains(IssueKey.Of(r))).ToArray();
			if (selected.Length == 0 || selected.Length != _state.Checked.Count) return;
			var allowed = selected.Where(r => !version.Document.HasSignatures && r.Editable &&
				r.Issue!.History.Length < AnnotationIssue.MaximumReviews).ToArray();
			string Reason(AnnotationIssueRow row) => version.Document.HasSignatures ? FlatText("文档已签署", "Signed document")
				: !row.Editable ? FlatText("锁定或不支持编辑", "Locked or unsupported")
				: FlatText("已达复审上限", "Review limit reached");
			var blocked = selected.Except(allowed).ToArray();
			double width = Math.Clamp(Surface.ActualWidth - 155, 245, 585);
			var form = new StackPanel { Width = width, Spacing = 8 };
			form.Children.Add(IssueCaption(FlatText($"已勾选 {selected.Length} 项。留空字段保持原值，整批可一次撤销。",
				$"{selected.Length} checked. Blank fields stay unchanged. Undo applies to the whole batch.")));
			var skip = IssueControl(FlatCheck(FlatText($"排除受限的 {blocked.Length} 项", $"Exclude {blocked.Length} restricted issues"), false),
				"IssueBatchExclude");
			if (blocked.Length > 0)
			{
				var errors = IssueCaption(string.Join("\n", blocked.Select(r => $"{Cell(r, 0)} · {ShortHeading(r)} · {Reason(r)}")));
				form.Children.Add(new ScrollViewer { Content = errors, MaxHeight = 130 });
				if (allowed.Length != 0) form.Children.Add(skip);
			}
			var status = Combo("IssueBatchStatus", FlatText("状态", "Status"));
			status.ItemsSource = new[] { FlatText("状态不变", "Keep status") }.Concat(_states).ToArray();
			status.SelectedIndex = 0;
			var discipline = Field("IssueBatchDiscipline", FlatText("专业不变", "Keep discipline"), 100);
			var assignee = Field("IssueBatchAssignee", FlatText("责任人不变", "Keep assignee"));
			var note = Field("IssueBatchNote", FlatText("统一复审意见，批量解决时必填", "Common review note, required for resolution"), 2048);
			note.AcceptsReturn = true;
			note.TextWrapping = TextWrapping.Wrap;
			note.MinHeight = 68;
			note.MaxHeight = 140;
			var preview = IssueControl(IssueCaption(), "IssueBatchPreview");
			if (allowed.Length > 0)
			{
				form.Children.Add(IssueFields(width, status, discipline, assignee));
				form.Children.Add(note);
				form.Children.Add(preview);
			}
			var dialog = _owner.IssueDialog("IssueBatchDialog", FlatText("批量修改校审问题", "Edit selected issues"), form);
			dialog.CloseButtonText = FlatText("取消", "Cancel");
			if (allowed.Length > 0) dialog.PrimaryButtonText = FlatText("确认修改", "Apply changes");
			dialog.Opened += (_, _) => IdentifyIssueButtons(dialog, "IssueBatchApply", "IssueBatchCancel");

			AnnotationIssueUpdate Update() => new(status.SelectedIndex > 0 ? (AnnotationIssueStatus)(status.SelectedIndex-1) : null,
				string.IsNullOrWhiteSpace(discipline.Text) ? null : discipline.Text.Trim(),
				string.IsNullOrWhiteSpace(assignee.Text) ? null : assignee.Text.Trim(),
				_owner._viewerPreferences.EffectiveAnnotationAuthor, DateTimeOffset.Now, note.Text.Trim());
			void Preview()
			{
				var update = Update();
				var fields = new List<string>();
				if (update.Status.HasValue) fields.Add(_states[(int)update.Status]);
				if (update.Discipline != null) fields.Add(FlatText("专业 ", "Discipline ") + update.Discipline);
				if (update.Assignee != null) fields.Add(FlatText("责任人 ", "Assignee ") + update.Assignee);
				if (update.Note.Length > 0) fields.Add(FlatText("追加复审意见", "Append note"));
				dialog.IsPrimaryButtonEnabled = false;
				if (!_owner.IssueCurrent(version)) { preview.Text = Changed; return; }
				if (update.Status == AnnotationIssueStatus.Resolved && update.Note.Length == 0)
				{
					preview.Text = FlatText("批量解决时请填写统一复审意见。", "A common note is required for resolution.");
					return;
				}
				int count = allowed.Count(row => update.Review(row.Issue!.Current) != null);
				preview.Text = count == 0 ? FlatText("还没有可应用的更改。", "No changes to apply.") :
					FlatText($"将更改 {count} 项 · ", $"Change {count} issues · ") + string.Join(" / ", fields);
				dialog.IsPrimaryButtonEnabled = count != 0 && (blocked.Length == 0 || skip.IsChecked == true);
			}
			status.SelectionChanged += (_, _) => Preview();
			skip.Click += (_, _) => Preview();
			foreach (var box in new[] { discipline, assignee, note }) box.TextChanged += (_, _) => Preview();
			Preview();
			int applied = 0;
			dialog.PrimaryButtonClick += (_, e) =>
			{
				e.Cancel = true;
				Preview();
				if (!dialog.IsPrimaryButtonEnabled || _owner.CannotStartFlatten || version.Document.HasSignatures ||
					!_state.Checked.SetEquals(selected.Select(IssueKey.Of)) || HasDraft) { preview.Text = Changed; return; }
				try
				{
					var batch = new AnnotationIssueBatch(allowed, Update());
					if (batch.Count == 0) return;
					_owner.CommitIssueBatch(version.Session, batch);
					applied = batch.Count;
					e.Cancel = false;
				}
				catch (InvalidDataException) { preview.Text = Limit; }
				catch (InvalidOperationException) { preview.Text = Changed; }
			};
			await DialogHost.ShowAsync(dialog, _owner.RootGrid);
			if (applied > 0 && !_disposed && version.Session == _owner._s)
			{
				_state.Checked.Clear();
				RefreshNow();
				_feedback.Text = _owner.TxtStatus.Text = FlatText($"已修改 {applied} 项，可整批撤销。PDF 尚未保存。",
					$"{applied} issues updated. Undo as a batch. PDF not saved yet.");
				Resize();
			}
		}
	}
}
