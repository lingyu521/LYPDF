using PdfViewer.Cad;

namespace PdfViewer.Services.Cad;

public sealed record CadWorkerMessage(int ProtocolVersion, string Type, CadProgress? Progress = null, CadExportResult? Result = null, string? ErrorCode = null);
