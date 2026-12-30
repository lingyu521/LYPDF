using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace PdfViewer.WinUI.Dialogs;

internal static class DialogHost
{
	private static int _openDialogs;

	internal static bool IsOpen => _openDialogs > 0;

	// A ContentDialog blocks its own XamlRoot only. Disable the attached
	// markup window too, without interrupting other reader windows.
	internal static event Action<FrameworkElement, bool>? ModalChanged;

	public static double ComputeMaxHeight(XamlRoot? root, double margin = 96.0)
	{
		double num = root?.Size.Height ?? 0.0;
		if (num <= 0.0)
		{
			num = 720.0;
		}
		return Math.Max(320.0, num - margin);
	}

	public static void ApplySize(ContentDialog dlg, XamlRoot? root, double margin = 96.0)
	{
		if (dlg.Title is string && dlg.TitleTemplate == null)
		{
			dlg.TitleTemplate = (DataTemplate)Application.Current.Resources["UiDialogTitleTemplate"];
		}
		dlg.XamlRoot = root;
		dlg.MaxHeight = ComputeMaxHeight(root, margin);
		ReserveScrollGutters(dlg.Content as DependencyObject);
	}

	internal static void ReserveScrollGutters(DependencyObject? content)
	{
		if (content is ScrollViewer scrollViewer)
		{
			if (scrollViewer.Content is FrameworkElement frameworkElement && frameworkElement.Tag as string != "DialogScrollGutter")
			{
				Thickness thickness;
				if (frameworkElement is Grid grid)
				{
					thickness = grid.Padding;
				}
				else if (frameworkElement is StackPanel stackPanel)
				{
					thickness = stackPanel.Padding;
				}
				else if (frameworkElement is Border border)
				{
					thickness = border.Padding;
				}
				else
				{
					thickness = ((!(frameworkElement is Control control)) ? default(Thickness) : control.Padding);
				}
				Thickness thickness2 = thickness;
				bool flag = scrollViewer.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled;
				ScrollBarVisibility horizontalScrollBarVisibility = scrollViewer.HorizontalScrollBarVisibility;
				bool flag2 = ((horizontalScrollBarVisibility == ScrollBarVisibility.Auto || horizontalScrollBarVisibility == ScrollBarVisibility.Visible));
				bool flag3 = flag2;
				scrollViewer.Content = null;
				scrollViewer.Content = new Border
				{
					Tag = "DialogScrollGutter",
					Padding = new Thickness(0.0, 0.0, flag ? Math.Max(0.0, 24.0 - thickness2.Right) : 0.0, flag3 ? Math.Max(0.0, 20.0 - thickness2.Bottom) : 0.0),
					Child = frameworkElement
				};
			}
			if (scrollViewer.Content is Border border2)
			{
				ReserveScrollGutters(border2.Child);
			}
			return;
		}
		if (content is Panel panel)
		{
			{
				foreach (UIElement child in panel.Children)
				{
					ReserveScrollGutters(child);
				}
				return;
			}
		}
		if (content is Border border3)
		{
			ReserveScrollGutters(border3.Child);
			return;
		}
		if (content is Pivot pivot)
		{
			{
				foreach (PivotItem item in pivot.Items.OfType<PivotItem>())
				{
					ReserveScrollGutters(item.Content as DependencyObject);
				}
				return;
			}
		}
		if (content is Expander expander)
		{
			ReserveScrollGutters(expander.Content as DependencyObject);
		}
	}

	public static async Task<ContentDialogResult> ShowAsync(ContentDialog dlg, FrameworkElement owner, double margin = 96.0, bool modal = true,
		UiThemePalette? theme = null)
	{
		MovableDialog.Ensure(dlg).ApplyTheme(theme ?? UiThemePalette.For(owner));
		ApplySize(dlg, owner.XamlRoot, margin);
		using (DialogInputCommit.Attach(dlg))
		{
			dlg.RequestedTheme = owner.ActualTheme;
			owner.ActualThemeChanged += OwnerThemeChanged;
			dlg.Opened += Opened;
			dlg.LayoutUpdated += LayoutUpdated;
			if (modal)
			{
				_openDialogs++;
			}
			try
			{
				if (modal) ModalChanged?.Invoke(owner, true);
				return await dlg.ShowAsync();
			}
			finally
			{
				owner.ActualThemeChanged -= OwnerThemeChanged;
				dlg.Opened -= Opened;
				dlg.LayoutUpdated -= LayoutUpdated;
				if (modal)
				{
					_openDialogs--;
					ModalChanged?.Invoke(owner, false);
				}
			}
		}
		void OwnerThemeChanged(FrameworkElement sender, object args) => dlg.RequestedTheme = sender.ActualTheme;

		void LayoutUpdated(object? sender, object args)
		{
			UiTypography.ApplyDialogCommands(dlg);
			DialogChoiceAlignment.Apply(dlg);
		}
		static void Opened(ContentDialog sender, ContentDialogOpenedEventArgs args)
		{
			UiTypography.ApplyDialogCommands(sender);
			DialogChoiceAlignment.Apply(sender);
		}
	}
}
