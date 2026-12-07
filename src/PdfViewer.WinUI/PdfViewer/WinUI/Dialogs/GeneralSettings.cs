namespace PdfViewer.WinUI.Dialogs;

internal sealed record GeneralSettings(int Theme, int Backdrop, bool SystemFont, double PanelWidth, double ThumbnailSize,
	string UiLanguage = "zh-CN", string IconScheme = PdfViewer.Services.App.ProductIconSchemes.Default,
	string? AnnotationAuthor = null);
