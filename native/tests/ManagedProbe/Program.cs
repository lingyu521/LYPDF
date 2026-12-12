using System.Diagnostics;
using System.Text.Json;
using PdfViewer;

PdfiumNative.FPDF_InitLibrary();
try
{
    string identity = PdfiumNative.EngineIdentity();
    if (identity != "LYpdfium 1.0.0")
        throw new InvalidOperationException("Unexpected engine: " + identity);
    nint document = PdfiumNative.FPDF_CreateNewDocument();
    if (document == 0) throw new InvalidOperationException("Document creation failed.");
    try
    {
        if (PdfiumNative.FPDF_GetPageCount(document) != 0)
            throw new InvalidOperationException("New document is not empty.");
    }
    finally { PdfiumNative.FPDF_CloseDocument(document); }
    var engineModules = Process.GetCurrentProcess().Modules.Cast<ProcessModule>()
        .Where(module => string.Equals(module.ModuleName, "LYpdfium.dll", StringComparison.OrdinalIgnoreCase)
                      || string.Equals(module.ModuleName, "pdfium.dll", StringComparison.OrdinalIgnoreCase))
        .Select(module => module.FileName).ToArray();
    if (engineModules.Length != 1 || !engineModules[0].EndsWith("LYpdfium.dll", StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("Unexpected native modules: " + string.Join(", ", engineModules));
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        passed = true,
        engine = identity,
        modules = engineModules,
        backend = PdfiumNative.ProbeBackend(),
        core = typeof(PdfiumNative).Assembly.Location
    }));
}
finally { PdfiumNative.FPDF_DestroyLibrary(); }
