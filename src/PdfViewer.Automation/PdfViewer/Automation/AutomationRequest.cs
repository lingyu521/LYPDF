using System.Text.Json;

namespace PdfViewer.Automation;

public sealed record AutomationRequest(string ToolName, JsonElement Arguments, string? OperationId = null, int ContractVersion = 1);
