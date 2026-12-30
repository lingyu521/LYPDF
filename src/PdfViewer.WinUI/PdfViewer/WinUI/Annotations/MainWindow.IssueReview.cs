// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Annotations;
using PdfViewer.UndoRedo;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed record IssueVersion(TabSession Session, PdfDocument Document, int Content, long Revision)
	{
		internal bool Unchanged => Session.Doc == Document && !Document.IsDisposed &&
			Document.ContentVersion == Content && Session.AnnotationPreviewRevision == Revision;
	}

	private IssueVersion? CaptureIssueVersion()
	{
		if (_doc is not { IsDisposed: false } doc || DialogHost.IsOpen || CannotStartFlatten) return null;
		if (_inlineTextEditor != null || _contentTextEditor != null || _geomDrag != GeomDrag.None || _annotDragging || _polyPts.Count > 0)
		{
			TxtStatus.Text = FlatText("请先完成当前编辑，再打开问题清单。", "Finish the current edit before reviewing issues.");
			return null;
		}
		return new(_s, doc, doc.ContentVersion, _s.AnnotationPreviewRevision);
	}

	private bool IssueCurrent(IssueVersion version) => !_shutdownRequested && version.Unchanged &&
		_s == version.Session && _book.Active == version.Session && _doc == version.Document;

	private async Task ShowIssueReviewAsync(AnnotSpec selected, int page)
	{
		if (CaptureIssueVersion() is not { } version || (uint)page >= version.Document.PageCount ||
			!version.Session.AnnotsByPage.TryGetValue(page, out var items)) return;
		var row = AnnotationIssueRegister.Resolve(page, items, version.Document.GetPageLabel(page), selected);
		if (row == null)
		{
			TxtStatus.Text = FlatText("找不到唯一批注，请在问题清单中选取具体记录。", "Select an unambiguous record in the issue tracker.");
			return;
		}
		bool create = row.Issue == null;
		bool editable = row.Editable && !version.Document.HasSignatures;
		var last = row.Issue?.Current;
		string title = create ? FlatText("标为问题", "Track issue") : FlatText("复审问题", "Review issue");
		var status = IssueControl(new ComboBox { Header = FlatText("状态", "Status"), ItemsSource = IssueStates(),
			SelectedIndex = (int)(last?.Status ?? AnnotationIssueStatus.Pending), HorizontalAlignment = HorizontalAlignment.Stretch,
			IsEnabled = editable }, "IssueStatus");
		var discipline = Field("IssueDiscipline", FlatText("专业", "Discipline"), last?.Discipline, 100);
		var assignee = Field("IssueAssignee", FlatText("责任人", "Assignee"), last?.Assignee, 128);
		var number = Field("IssueDrawingNumber", FlatText("图号（留空用页面标签）", "Drawing no. (blank uses label)"), last?.DrawingNumber, 128);
		number.PlaceholderText = row.Label;
		var note = Field("IssueReviewNote", FlatText("本次复审意见", "Review note"), null, 2048);
		note.AcceptsReturn = true;
		note.TextWrapping = TextWrapping.Wrap;
		note.MinHeight = 66;
		note.MaxHeight = 112;
		var message = IssueControl(IssueCaption(!editable
			? FlatText("已签署、锁定或不支持修改。仅可查看。", "Read only. Signed, locked or unsupported annotation.")
			: FlatText("原描述、备注与回复保持不变。确认后可撤销，保存 PDF 后可重开。",
				"The original thread is kept. You can undo this review. Save the PDF to keep changes.")), "IssueReviewStatus");
		var details = IssueControl(IssueCaption(IssueDetails(row)), "IssueHistory");
		details.IsTextSelectionEnabled = true;
		double width = Math.Clamp(RootGrid.ActualWidth - 150, 290, 660);
		var form = new StackPanel { Spacing = 8, Width = width };
		form.Children.Add(FlatFrame(this, new ScrollViewer { Content = details, MaxHeight = 175, Padding = new Thickness(8,5,20,5),
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }));
		form.Children.Add(IssueFields(width, discipline, assignee));
		form.Children.Add(IssueFields(width, status, number));
		form.Children.Add(note);
		form.Children.Add(message);
		var dialog = IssueDialog("IssueReviewDialog", title, form);
		dialog.PrimaryButtonText = create ? title : FlatText("保存复审", "Save review");
		dialog.CloseButtonText = editable ? FlatText("取消", "Cancel") : FlatText("关闭", "Close");
		dialog.Opened += (_, _) => IdentifyIssueButtons(dialog, "IssueSave", "IssueReviewCancel");
		void Update()
		{
			dialog.IsPrimaryButtonEnabled = editable && IssueCurrent(version) && status.SelectedIndex >= 0 &&
				(last == null || (int)last.Status != status.SelectedIndex || discipline.Text.Trim() != last.Discipline ||
				assignee.Text.Trim() != last.Assignee || number.Text.Trim() != last.DrawingNumber || !string.IsNullOrWhiteSpace(note.Text));
		}
		foreach (var field in new[] { discipline, assignee, number, note }) field.TextChanged += (_, _) => Update();
		status.SelectionChanged += (_, _) => Update();
		Update();
		dialog.PrimaryButtonClick += (_, args) =>
		{
			args.Cancel = true;
			Update();
			if (!dialog.IsPrimaryButtonEnabled || CannotStartFlatten || SignedDocumentEditingBlocked(version.Document) ||
				!items.Contains(selected) || !ReferenceEquals(version.Session.AnnotsByPage.GetValueOrDefault(page), items))
			{
				message.Text = FlatText("批注或文档已变化，请重新打开。", "Document or annotation changed. Reopen the issue.");
				return;
			}
			try
			{
				var entry = new AnnotationIssueReview((AnnotationIssueStatus)status.SelectedIndex, discipline.Text.Trim(),
					assignee.Text.Trim(), number.Text.Trim(), _viewerPreferences.EffectiveAnnotationAuthor, DateTimeOffset.Now, note.Text.Trim());
				CommitIssue(version.Session, new AnnotationIssueChange(row, entry), title);
				args.Cancel = false;
				TxtStatus.Text = FlatText("已记录问题，可撤销。Ctrl+S 保存 PDF。", "Issue recorded. Undo is available. Ctrl+S saves the PDF.");
			}
			catch (InvalidDataException)
			{
				message.Text = FlatText("复审记录已达数量或文字上限，未更改原记录。", "Review count or text limit reached. Original history kept.");
			}
			catch (InvalidOperationException)
			{
				message.Text = FlatText("批注或文档已变化，请重新打开。", "Document or annotation changed. Reopen the issue.");
			}
		};
		await DialogHost.ShowAsync(dialog, RootGrid);

		TextBox Field(string id, string header, string? text, int limit) => IssueControl(new TextBox
			{ Header = header, Text = text ?? "", MaxLength = limit, IsReadOnly = !editable }, id);
	}

	// A separate method keeps the window controls, dialog records and filtered
	// list out of the undo closure. A metadata change needs no raster refresh.
	private void CommitIssue(TabSession session, AnnotationIssueChange change, string title)
	{
		void Apply(bool undo) => change.Apply(session.AnnotsByPage, undo);
		var command = new LambdaCommand(title, _ => Apply(false), _ => Apply(true));
		Apply(false);
		session.Undo.Push(command);
		SyncTabs();
	}

	private static string[] IssueStates() => [FlatText("待整改", "Pending"), FlatText("已整改", "Corrected"),
		FlatText("待复核", "Awaiting review"), FlatText("已解决", "Resolved")];

	private static string IssueDetails(AnnotationIssueRow row)
	{
		var body = new StringBuilder();
		body.AppendLine(FlatText($"第 {row.Page + 1} 页", $"Page {row.Page + 1}") +
			(row.DrawingNumber.Length == 0 ? "" : "  ·  " + row.DrawingNumber));
		if (row.Issue is { } issue)
		{
			body.AppendLine(FlatText("问题 ID  ", "Issue ID  ") + issue.Id.ToString("D"));
			if (issue.CopyOriginId is { } original) body.AppendLine(FlatText("复制来源  ", "Copied from  ") + original.ToString("D"));
			var states = IssueStates();
			foreach (var entry in issue.History.Reverse())
			{
				if (body.Length > 32000) break;
				body.AppendLine().Append(entry.RecordedAt.ToString("yyyy-MM-dd HH:mm")).Append("  ·  ").Append(entry.Reviewer)
					.Append("  ·  ").AppendLine(states[(int)entry.Status]);
				body.AppendLine(string.Join("  /  ", new[] { entry.Discipline, entry.Assignee, entry.DrawingNumber }.Where(s => s.Length > 0)));
				if (entry.Note.Length != 0) body.AppendLine(entry.Note);
			}
		}
		body.AppendLine().AppendLine(FlatText("原批注与回复", "Original annotations and replies"));
		foreach (var item in row.Members.Concat(row.Replies))
		{
			if (body.Length > 32000) break;
			body.AppendLine().Append(item.ParentId != null ? "↳ " : "").Append(IssueShort(item.Author, 512))
				.Append("  ·  ").AppendLine(item.Created.ToString("yyyy-MM-dd HH:mm"));
			if (item.Text.Length > 0) body.AppendLine(IssueShort(item.Text, 32000));
			if (item.Note.Length > 0 && item.Note != item.Text)
				body.Append(FlatText("备注  ", "Note  ")).AppendLine(IssueShort(item.Note, 32000));
		}
		return body.Length > 32000 ? IssueShort(body.ToString(), 32000) +
			FlatText("\n详情较长，原批注及复审记录保留。", "\nLong preview shortened. All records are retained.") : body.ToString().TrimEnd();
	}

	private static string IssueShort(string text, int limit) => text.Length <= limit ? text :
		text[..(char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit)] + "…";

	private static T IssueControl<T>(T control, string id) where T : FrameworkElement
	{
		control.Tag = id;
		AutomationProperties.SetAutomationId(control, id);
		return control;
	}

	private static void IdentifyIssueButtons(ContentDialog dialog, string primary, string close)
	{
		foreach (var button in TypographyVisuals(dialog).OfType<Button>())
			if (button.Name is "PrimaryButton" or "CloseButton")
				AutomationProperties.SetAutomationId(button, button.Name == "PrimaryButton" ? primary : close);
	}

	private static TextBlock IssueCaption(string text = "") => new()
	{
		Text = text, TextWrapping = TextWrapping.Wrap, FontSize = UiTypography.Compact, VerticalAlignment = VerticalAlignment.Center
	};

	private ContentDialog IssueDialog(string id, string title, FrameworkElement form)
	{
		var dialog = IssueControl(new ContentDialog
		{
			Title = title, Content = new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
				HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = Math.Max(200, RootGrid.ActualHeight - 202) },
			CloseButtonText = FlatText("关闭", "Close"), DefaultButton = ContentDialogButton.None,
			PrimaryButtonStyle = (Style)Application.Current.Resources["AccentButtonStyle"]
		}, id);
		dialog.Resources["ContentDialogMaxWidth"] = 920d;
		MovableDialog.Enable(dialog, title);
		return dialog;
	}

	private static Grid IssueFields(double width, params FrameworkElement[] controls)
	{
		int columns = Math.Clamp((int)(width / 175), 1, controls.Length);
		if (columns == 3 && controls.Length == 4) columns = 2;
		var grid = FlatGrid(Enumerable.Repeat(-1d, columns).ToArray());
		FlatRows(grid, new double[(controls.Length + columns - 1) / columns]);
		grid.ColumnSpacing = grid.RowSpacing = 7;
		for (int i = 0; i < controls.Length; ++i) FlatPut(grid, controls[i], i % columns, i / columns);
		return grid;
	}
}
