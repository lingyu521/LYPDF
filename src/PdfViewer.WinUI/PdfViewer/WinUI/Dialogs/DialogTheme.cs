using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Markup;

namespace PdfViewer.WinUI.Dialogs;

internal static class DialogTheme
{
	public static ElementTheme ResolveTheme(FrameworkElement? owner)
	{
		FrameworkElement frameworkElement = owner;
		while (frameworkElement != null)
		{
			if (frameworkElement.RequestedTheme != ElementTheme.Default)
			{
				return frameworkElement.RequestedTheme;
			}
			frameworkElement = frameworkElement.Parent as FrameworkElement;
		}
		if (Application.Current.RequestedTheme != ApplicationTheme.Dark)
		{
			return ElementTheme.Light;
		}
		return ElementTheme.Dark;
	}

	public static T Load<T>(string xaml, FrameworkElement? owner) where T : FrameworkElement
	{
		T val = (T)XamlReader.Load(xaml);
		val.RequestedTheme = ResolveTheme(owner);
		return val;
	}
}
