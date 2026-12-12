using System.Collections.Generic;
using System.Text.Json;

namespace PdfViewer.Automation;

public sealed record AutomationJobResult(string JobId, AutomationJobState State, double? Progress = null, string? Stage = null, JsonElement? Result = null, AutomationError? Error = null, IReadOnlyList<AutomationArtifact>? Artifacts = null);
