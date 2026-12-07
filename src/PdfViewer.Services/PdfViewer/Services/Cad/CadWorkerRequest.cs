using PdfViewer.Cad;

namespace PdfViewer.Services.Cad;

public sealed record CadWorkerRequest(int ProtocolVersion, string InputPdfPath, string OutputPath, CadExportOptions Options, int ParentProcessId, long ParentStartTimeUtcTicks);
