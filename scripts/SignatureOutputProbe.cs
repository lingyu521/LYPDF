using System.Reflection;
using System.Runtime.InteropServices;
using PdfViewer;

// Offline only. Load the candidate in-process without opening a printer or a WinUI window.
var bin = Path.GetFullPath(args[0]);
AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", bin + Path.DirectorySeparatorChar);
var printer = Assembly.LoadFrom(Path.Combine(bin, "LYPDF.WinUI.dll")).GetType("PdfViewer.WinUI.WindowsPdfPrinter", true)!;
var preview = printer.GetMethod("Preview", BindingFlags.NonPublic | BindingFlags.Static)!;
var draw = printer.GetMethod("DrawPrintPage", BindingFlags.NonPublic | BindingFlags.Static)!;
using var gate = PdfiumGate.Enter();
PdfiumNative.FPDF_InitLibrary();
try
{
    foreach (var input in args.Skip(2))
    {
        using var doc = PdfDocument.OpenReaderFile(input);
        if (!doc.HasSignatures || doc.AllowsEditRecovery) throw new Exception("Missing signed document protection");
        try { PdfSignatureProtection.RequireUnsignedForRewrite(doc.DocPtr); throw new Exception("Rewrite permitted"); }
        catch (SignedDocumentProtectedException) { }
        if (args[1] != "render-only")
        {
            if (Path.GetFileName(input).StartsWith("limit-"))
            {
                int count = int.Parse(Path.GetFileNameWithoutExtension(input).Substring(6));
                if (doc.SignatureCount != count) throw new Exception("Open protection count");
                try
                {
                    if (doc.ReadSignatureInventory().Signatures.Count != count || count > 256)
                        throw new Exception("Invalid inventory size");
                }
                catch (PdfSignatureReadBudgetException) when (count > 256) { }
                continue;
            }
            var inventory = doc.ReadSignatureInventory();
            if (inventory.Signatures.Count != 5 || inventory.Widgets.Count != 5) throw new Exception("Inventory");
        }
        void Save(string name, RenderedBitmap image)
        {
            File.WriteAllBytes($"{input}.{name}.{image.Width}.{image.Height}.bgra", image.Pixels);
        }
        Save("screen", doc.Render(0, 2, 0));
        var (w,h) = doc.GetPageSize(0);
        foreach (bool weights in new[]{true,false})
            RasterImageEncoder.Write($"{input}.{weights}.png", doc, [RasterExport.Plan(0,w,h,150,1)],
                false, RasterFormat.Png, RasterColor.Color, 150, includeLineWeights: weights);
        foreach (var (rotation,annotations,gray) in new[]{(0,false,false),(1,true,false),(2,false,true),(3,true,true)})
        {
            string tag = $"{rotation}-{gray}";
            var image = (RenderedBitmap)preview.Invoke(null,[doc,0,annotations,gray,rotation])!;
            Save("preview-"+tag,image);
            var page = doc.OpenPage(0);
            try
            {
                int width=image.Width, height=image.Height;
                var dc = Gdi.CreateCompatibleDC(0);
                nint bitmap=0, prior=0;
                if (dc==0) throw new Exception("DC");
                try
                {
                    bitmap=Gdi.CreateDIBSection(dc,[40,width,-height,0x200001,0,0,0,0,0,0],0,out var bits,0,0);
                    if (bitmap==0 || bits==0) throw new Exception("DIB");
                    prior=Gdi.SelectObject(dc,bitmap);
                    if (prior==0 || prior==-1) throw new Exception("SelectObject");
                    byte[] pixels=new byte[width*height*4];
                    Array.Fill(pixels,(byte)255);
                    Marshal.Copy(pixels,0,bits,pixels.Length);
                    draw.Invoke(null,[doc,page,dc,0,0,width,height,rotation,annotations,gray,CancellationToken.None]);
                    if (!Gdi.GdiFlush()) throw new Exception("Flush");
                    Marshal.Copy(bits,pixels,0,pixels.Length);
                    Save("dc-"+tag,new RenderedBitmap(width,height,96,96,pixels));
                }
                finally
                {
                    if (prior!=0 && prior!=-1) Gdi.SelectObject(dc,prior);
                    if (bitmap!=0) Gdi.DeleteObject(bitmap);
                    Gdi.DeleteDC(dc);
                }
            }
            finally { doc.ClosePage(page); }
        }
        Save("after",doc.Render(0,2,0));
    }
}
finally { PdfiumNative.FPDF_DestroyLibrary(); }

static class Gdi
{
    [DllImport("gdi32")] public static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32")] public static extern nint CreateDIBSection(nint dc,int[] header,int use,out nint bits,nint section,int offset);
    [DllImport("gdi32")] public static extern nint SelectObject(nint dc,nint obj);
    [DllImport("gdi32")] public static extern bool DeleteObject(nint obj);
    [DllImport("gdi32")] public static extern bool DeleteDC(nint dc);
    [DllImport("gdi32")] public static extern bool GdiFlush();
}
