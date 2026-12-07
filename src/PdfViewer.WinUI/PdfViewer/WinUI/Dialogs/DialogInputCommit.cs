using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace PdfViewer.WinUI.Dialogs;

internal static class DialogInputCommit
{
	private sealed class Subscription(UIElement content, KeyEventHandler handler) : IDisposable
	{
		public void Dispose()
		{
			content.KeyDown -= handler;
		}
	}

	private sealed class Empty : IDisposable
	{
		internal static readonly Empty Instance = new Empty();

		public void Dispose()
		{
		}
	}

	internal static IDisposable Attach(ContentDialog dialog)
	{
		object content = dialog.Content;
		UIElement content2 = content as UIElement;
		if ((object)content2 == null)
		{
			return Empty.Instance;
		}
		DependencyObject[] array = (from control in AuthoredControls(dialog.Content)
			where (control is NumberBox || control is TextBox || control is ComboBox)
			select control).ToArray();
		bool parameterForm = array.Any((DependencyObject control) => control is NumberBox) || array.Length > 1;
		KeyEventHandler keyEventHandler = (object _, KeyRoutedEventArgs e) =>
		{
			if (e.Key == VirtualKey.Enter && !e.Handled)
			{
				DependencyObject[] source = Route(e.OriginalSource as DependencyObject, content2).ToArray();
				if (!source.Any((DependencyObject node) => node is ButtonBase))
				{
					TextBox textBox = source.OfType<TextBox>().FirstOrDefault();
					ComboBox comboBox = source.OfType<ComboBox>().FirstOrDefault();
					bool flag = source.Any((DependencyObject node) => node is NumberBox);
					bool flag2 = source.Any((DependencyObject node) => (node is ColorEditor || node is AciColorGrid));
					if (((object)textBox == null || !textBox.AcceptsReturn) && (flag || ((object)comboBox != null && comboBox.IsEditable) || (textBox != null && (parameterForm | flag2))))
					{
						if (textBox != null && !flag)
						{
							textBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
						}
						e.Handled = true;
					}
				}
			}
		};
		content2.KeyDown += keyEventHandler;
		return new Subscription(content2, keyEventHandler);
	}

	private static IEnumerable<DependencyObject> AuthoredControls(object? value)
	{
		if (!(value is DependencyObject dependencyObject))
		{
			yield break;
		}
		yield return dependencyObject;
		IEnumerable<object> enumerable;
		if (value is Panel panel)
		{
			enumerable = panel.Children.Cast<object>();
		}
		else if (value is Border border)
		{
			enumerable = [border.Child];
		}
		else if (value is ContentControl contentControl)
		{
			enumerable = [contentControl.Content];
		}
		else
		{
			enumerable = ((!(value is Pivot pivot)) ? Array.Empty<object>() : pivot.Items.Cast<object>());
		}
		IEnumerable<object> enumerable2 = enumerable;
		foreach (object item in enumerable2)
		{
			foreach (DependencyObject item2 in AuthoredControls(item))
			{
				yield return item2;
			}
		}
	}

	private static IEnumerable<DependencyObject> Route(DependencyObject? node, UIElement content)
	{
		while (node != null)
		{
			yield return node;
			if ((object)node == content)
			{
				break;
			}
			node = VisualTreeHelper.GetParent(node);
		}
	}
}
