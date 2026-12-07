using Microsoft.UI.Xaml.Markup;
using PdfViewer.Localization;

namespace PdfViewer.WinUI.Localization;

[MarkupExtensionReturnType(ReturnType = typeof(string))]
public sealed class TextExtension : MarkupExtension
{
	public string Key { get; set; } = string.Empty;

	protected override object ProvideValue()
	{
		return UiText.Get(Key);
	}
}
