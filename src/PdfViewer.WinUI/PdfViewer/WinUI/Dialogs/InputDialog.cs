using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Localization;

namespace PdfViewer.WinUI.Dialogs;

internal static class InputDialog
{
	public static async Task<(bool Ok, string Text)> ShowAsync(FrameworkElement owner, string title, string label, string initial)
	{
		(ContentDialog, TextBox) tuple = Create(title, label, initial);
		var (dlg, _) = tuple;
		return new ValueTuple<bool, string>(item2: tuple.Item2.Text ?? "", item1: await DialogHost.ShowAsync(dlg, owner) == ContentDialogResult.Primary);
	}

	internal static (ContentDialog Dialog, TextBox Input) Create(string title, string label, string initial)
	{
		TextBox box = new TextBox
		{
			Text = initial,
			HorizontalAlignment = HorizontalAlignment.Stretch,
			MinWidth = 320.0
		};
		StackPanel stackPanel = new StackPanel
		{
			Spacing = 8.0,
			MinWidth = 320.0
		};
		stackPanel.Children.Add(new TextBlock
		{
			Text = label,
			TextWrapping = TextWrapping.Wrap
		});
		stackPanel.Children.Add(box);
		ContentDialog contentDialog = new ContentDialog();
		contentDialog.Title = title;
		contentDialog.Content = stackPanel;
		contentDialog.PrimaryButtonText = UiText.L("确定");
		contentDialog.CloseButtonText = UiText.L("取消");
		contentDialog.DefaultButton = ContentDialogButton.Primary;
		contentDialog.Opened += (ContentDialog _, ContentDialogOpenedEventArgs _) =>
		{
			box.Focus(FocusState.Programmatic);
			box.SelectAll();
		};
		return (Dialog: contentDialog, Input: box);
	}
}
