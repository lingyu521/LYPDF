namespace PdfViewer.Automation;

public sealed record AutomationCallContext(AutomationGrant Grant, string ClientScope, string? OperationId = null, string PrincipalId = "local");
