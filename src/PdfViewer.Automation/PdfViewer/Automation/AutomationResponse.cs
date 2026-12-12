using System.Text.Json;

namespace PdfViewer.Automation;

public sealed record AutomationResponse(bool Success, JsonElement? Result = null, AutomationError? Error = null, int ContractVersion = 1);
