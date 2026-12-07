namespace PdfViewer.Automation;

public sealed record AutomationError(string Code, string Message, bool Retryable = false);
