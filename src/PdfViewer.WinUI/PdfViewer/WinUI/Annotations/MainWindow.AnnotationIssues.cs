// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using PdfViewer.Annotations;
using PdfViewer.UndoRedo;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private void RefreshDiscussionSummary(List<AnnotSpec> selection)
	{
		bool single = selection.Count == 1 || (selection.Count > 1 && !string.IsNullOrEmpty(selection[0].GroupId)
			&& selection.All(a => a.GroupId == selection[0].GroupId));
		PropIssueLabel.Text = DraftText("问题描述", "Issue description");
		PropDiscussion.IsEnabled = single;
		var issues = selection.Select(a => a.IssueText).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct();
		string summary = single ? string.Join(" / ", issues) : "";
		PropIssueSummary.Text = !single ? DraftText("请选择单个批注或批注组", "Select one annotation or group") :
			summary.Length > 0 ? summary : DraftText("尚无问题描述", "No issue description");
		int count = single ? DiscussionReplies(AnnotsHere, selection.Select(a => a.Id).ToHashSet()).Count : 0;
		PropDiscussion.Content = DraftText($"问题描述与回复（{count}）", $"Issue and replies ({count})");
	}

	private void PropDiscussion_Click(object sender, RoutedEventArgs e)
	{
		if (_selSpec is { } mark && PropDiscussion.IsEnabled && AnnotsHere.Contains(mark))
			RunWindowCommand(() => ShowAnnotationDiscussionAsync(mark, _page));
	}

	private void SaveIssue(TabSession session, int page, AnnotSpec mark, string text)
	{
		if (mark.IssueUsesText || mark.Locked || session != _s || session.Doc is not { HasSignatures: false } ||
			!session.AnnotsByPage.TryGetValue(page, out var marks) || !marks.Contains(mark)) return;
		string id = mark.Id;
		string? before = mark.IssueDescription;
		string after = string.IsNullOrWhiteSpace(text) ? "" : text;
		if (before == after) return;
		Apply(after);
		session.Undo.Push(new LambdaCommand(DraftText("编辑问题描述", "Edit issue"), _ => Apply(after), _ => Apply(before)));
		SyncTabs();

		void Apply(string? value)
		{
			if (session.AnnotsByPage.TryGetValue(page, out var items) && items.Find(a => a.Id == id) is { } current)
			{
				current.IssueDescription = value;
				if (session == _s)
				{
					AfterAnnotChange();
					RefreshPropPanel();
				}
			}
		}
	}
}
