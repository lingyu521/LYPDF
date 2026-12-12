using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace PdfViewer.WinUI;

internal sealed class DrawingRenameSeparator : ComboBox
{
	internal DrawingRenameSeparator()
	{
		Loaded += (object _, RoutedEventArgs _) =>
		{
			ShowEditor();
		};
		GotFocus += (object _, RoutedEventArgs _) =>
		{
			DispatcherQueue.TryEnqueue(ShowEditor);
		};
		LostFocus += (object _, RoutedEventArgs _) =>
		{
			DispatcherQueue.TryEnqueue(ShowEditor);
		};
		SelectionChanged += (object _, SelectionChangedEventArgs _) =>
		{
			DispatcherQueue.TryEnqueue(ShowEditor);
		};
	}

	private void ShowEditor()
	{
		if (GetTemplateChild("EditableText") is TextBox textBox)
		{
			bool flag = textBox.FocusState != FocusState.Unfocused;
			if (GetTemplateChild("ContentPresenter") is ContentPresenter contentPresenter)
			{
				contentPresenter.Visibility = (flag ? Visibility.Collapsed : Visibility.Visible);
				contentPresenter.Content = ((SelectedItem is ComboBoxItem comboBoxItem) ? comboBoxItem.Content : Text);
			}
			textBox.Visibility = Visibility.Visible;
			textBox.Opacity = (flag ? 1 : 0);
			if (textBox.Text != Text)
			{
				textBox.Text = Text ?? "";
			}
		}
	}

	protected override void OnApplyTemplate()
	{
		base.OnApplyTemplate();
		if (GetTemplateChild("EditableText") is TextBox textBox)
		{
			textBox.Padding = new Thickness(6.0, 0.0, 28.0, 0.0);
			textBox.VerticalContentAlignment = VerticalAlignment.Center;
			textBox.MaxLength = 16;
		}
		ShowEditor();
	}
}
