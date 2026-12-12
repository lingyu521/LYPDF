using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using PdfViewer.UndoRedo;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private Task ShowOwnedAnnotationNoteAsync((int Page, AnnotSpec Spec) item, Func<bool> current)
	{
		TabSession session = _s;
		var (page, selected) = item;
		bool editable = AnnotationOrderAvailable && !selected.Locked;
		return ShowAnnotationNoteAsync(selected.Note ?? "", editable ? Save : null);

		void Save(string note)
		{
			if (!current() || !AnnotationOrderAvailable || selected.Locked || note == (selected.Note ?? ""))
				return;
			string previous = selected.Note;
			Apply(note);
			session.Undo.Push(new LambdaCommand(UiText.L("备注"), _ => Apply(note), _ => Apply(previous)));
			SyncTabs();
		}

		void Apply(string note)
		{
			if (session.AnnotsByPage.TryGetValue(page, out var pageItems) &&
				pageItems.Find(spec => spec.Id == selected.Id) is { } spec)
			{
				spec.Note = note;
				if (session == _s)
				{
					AfterAnnotChange();
					RefreshPropPanel();
				}
			}
		}
	}

	private async Task ShowAnnotationNoteAsync(string contents, Action<string>? save)
	{
		if (DialogHost.IsOpen)
			return;
		var text = new TextBox
		{
			Name = "AnnotationNoteText",
			Text = contents,
			AcceptsReturn = true,
			TextWrapping = TextWrapping.Wrap,
			MinWidth = 360,
			MinHeight = 120,
			MaxHeight = 320,
			IsReadOnly = save == null
		};
		var dialog = new ContentDialog
		{
			Title = UiText.L("批注备注"),
			Content = text,
			CloseButtonText = save == null ? UiText.L("关闭") : UiText.L("取消"),
			PrimaryButtonText = save == null ? "" : UiText.L("确定"),
			DefaultButton = ContentDialogButton.None
		};
		MovableDialog.Enable(dialog, UiText.L("批注备注"));
		if (await DialogHost.ShowAsync(dialog, RootGrid) == ContentDialogResult.Primary)
			save?.Invoke(text.Text);
	}
}
