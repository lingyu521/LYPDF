namespace PdfViewer.Services.Ocr;

public sealed record OcrModelManifest(string Id, string Version, string ModelName, string Adapter, string Platform, string Runtime, string Parameters, OcrModelFile[] Files);
