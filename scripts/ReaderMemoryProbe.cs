// SPDX-License-Identifier: GPL-3.0-only
#nullable enable annotations
// Offline probe. Uses only files created in a private temporary folder.
using System.Security.Cryptography;
using System.Text;
using PdfViewer;
using PdfViewer.UndoRedo;

AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", Path.GetFullPath(args[0]) + Path.DirectorySeparatorChar);
using var gate = PdfiumGate.Enter();
PdfiumNative.FPDF_InitLibrary();
using var folder = new TemporaryFolder();
try
{
    Environment.SetEnvironmentVariable("TMP", folder.Root);
    Environment.SetEnvironmentVariable("TEMP", folder.Root);
    string path = Path.Combine(folder.Root, "input.pdf");
    string small = Path.Combine(folder.Root, "small.pdf");
    Generate(path, true);
    Generate(small, false);
    string Hash(string file)
    {
        using var input = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(input));
    }
    string hash = Hash(path);
    using var other = PdfDocument.OpenReaderFile(small);
    Check(!other.UsesMappedInput, "small managed input");
    var expected = other.RenderCachedPage(2, 1, 0).Pixels;
    other.ReleasePageCache();
    byte[]? Cold(CancellationToken token)
    {
        byte[]? result = null;
        other.ReleasePageCache();
        other.RenderRegionsWithMatrixIndexed(5, 72, 0, 1, [(0, 0, 80, 80)],
            (_, bitmap) => { result = bitmap.Pixels; return true; }, null, token);
        return result;
    }
    using (var cancelled = new CancellationTokenSource())
    using (var active = new CancellationTokenSource())
    {
        cancelled.Cancel();
        Check(Cold(cancelled.Token) == null, "cancel before cold page");
        var plain = Cold(default);
        Check(plain is { Length: > 0 } && plain.SequenceEqual(Cold(active.Token)!), "cancelable cold reload pixels");
        other.ReleasePageCache();
    }
    var before = GC.GetAllocatedBytesForCurrentThread();
    using var reader = PdfDocument.OpenReaderFile(path);
    reader.PreparePhysicalGeometry();
    Check(reader.UsesNativeMappedStreams == !args.Contains("--legacy"), "native streams " + reader.UsesNativeMappedStreams);
    _ = reader.GetSourceVectorDpi(0);
    Check(reader.UsesMappedInput && hash == reader.GetOriginalSha256(), "mapped SHA256");
    Check(reader.GetCachedUserUnit(0) == 2, "split UserUnit");
    long delta = GC.GetAllocatedBytesForCurrentThread() - before;
    Console.WriteLine($"open managed bytes {delta}");
    Check(delta < (16 << 20), "bounded managed allocations");
    File.Copy(small, path, true);
    Check(reader.RenderCachedPage(2, 1, 0).Pixels.SequenceEqual(expected), "unvisited pixels after truncate");
    byte[] first = reader.RenderCachedPage(0, 1, 0).Pixels;
    Check(reader.RecentPageIndex == 2 && reader.RecentPageEstimatedBytes is > 0 and <= (128L << 20), "one extra page");
    Check(reader.RenderCachedPage(2, 1, 0).Pixels.SequenceEqual(expected) && reader.RecentPageHits == 1, "back hit");
    Check(reader.RenderCachedPage(0, 1, 0).Pixels.SequenceEqual(first) && reader.RecentPageHits == 2, "forward hit");
    other.AcquirePage(0); other.AcquirePage(1);
    Check(other.RecentPageIndex == 0 && reader.RecentPageIndex == -1, "process eviction");
    other.AcquirePage(2);
    Check(other.RecentPageIndex == -1, "sequential bypass");
    other.AcquirePage(0);
    other.DisableLineWeights = true;
    Check(other.RecentPageIndex == -1, "display change");
    other.DisableLineWeights = false;
    other.AcquirePage(3); other.AcquirePage(0);
    bool precise = !args.Contains("--old-estimator") && !args.Contains("--legacy");
    Check(other.RecentPageIndex == (precise ? 3 : -1), "16000 paths estimate");
    other.AcquirePage(5); other.AcquirePage(0);
    Check(other.RecentPageIndex == -1, "90000 paths skipped");
    object bitmap = new();
    other.AcquirePage(4);
    other.AcquirePage(1);
    other.OfferPreviousBase(4, 1, "exact", bitmap, 64000);
    Check(other.RecentPageEstimatedBytes == 64000 && other.TryReuseReaderBase(4, "different") == null &&
        other.RecentPageIndex == -1, "fallback rejects old zoom");
    other.OfferPreviousBase(4, 1, "exact", bitmap, 64000);
    Check(ReferenceEquals(bitmap, other.TryReuseReaderBase(4, "exact")) &&
        other.RecentPageIndex == -1, "consume exact base");
    other.OfferPreviousBase(4, 1, "exact", bitmap, 64000);
    other.ReleasePageCache();
    Check(other.TryReuseReaderBase(4, "exact") == null, "fallback invalidated");
    other.AcquirePage(4); other.AcquirePage(0);
    Check(other.RecentPageIndex == -1, "form skipped");
    other.AcquirePage(2);
    other.SetPageRotation(0, 1);
    Check(other.RecentPageIndex == -1 && other.GetPageRotation(0) == 1, "edit invalidation");
    other.AcquirePage(1); other.AcquirePage(0);
    Check(other.RecentPageIndex == -1, "edited reader bypass");
    var pressure = typeof(PdfDocument).GetMethod("HasRecentPageHeadroom", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
    bool Room(uint load, ulong ram, ulong commit) => (bool)pressure.Invoke(null, [load, ram, commit])!;
    Check(!Room(85, 1UL<<31, 1UL<<31) && !Room(20, 1, 1UL<<31) && !Room(20, 1UL<<31, 1), "pressure policy");
    var budget = typeof(PdfDocument).Assembly.GetType("PdfViewer.PdfInput")!
        .GetMethod("HasEditSpace", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
    bool Enough(ulong free, ulong incoming) => (bool)budget.Invoke(null, [free, incoming])!;
    Check(Enough(320UL<<20,64UL<<20) && !Enough(319UL<<20,64UL<<20) && !Enough(1,ulong.MaxValue), "snapshot disk reserve");
    using (var baseline = reader.CapturePageBaseline("baseline"))
    {
        Check(baseline.IsMapped && reader.OriginalMaterializations == 0, "undo baseline shares input");
        using (var original = reader.OpenOriginalRecoveryStream())
            Check(!original.CanWrite && Convert.ToHexString(SHA256.HashData(original)) == reader.GetOriginalSha256() &&
                reader.OriginalMaterializations == 0, "recovery original matches without materialization");
        using var working = baseline.Open("");
        working.SetPageRotation(0, 1);
        Check(working.DeletePage(5) && working.InsertBlankPage(5, 120, 120), "page mutation");
        using (var firstMove = PdfPageReorder.MoveToSnapshot(working, [0], 6, out _, out var firstProof))
        using (var savedMove = firstMove.Open(""))
        using (var frozen = savedMove.CapturePageBaseline("repeat"))
        using (var repeated = PdfPageReorder.MoveFrozen(frozen, "", [5], 0, out var nextProof))
        using (var restored = repeated.Open(""))
        {
            Check(firstProof?.SaveCount == 2 && nextProof?.SaveCount == 1 &&
                nextProof.VerifiedObjects > 0 && restored.GetPageRotation(0) == 1 &&
                savedMove.GetPageRotation(5) == 1, "repeat frozen reorder uses one write");
            var digest = restored.WriteOriginalWithDigest(Stream.Null);
            Check(digest == Convert.ToHexString(SHA256.HashData(restored.GetOriginalBytes())), "streamed save digest");
        }
        using (var streamed = working.OpenVerifiedRecoveryStream(6))
            Check(streamed is System.IO.MemoryMappedFiles.MemoryMappedViewStream && streamed.Length > 0 &&
                !streamed.CanWrite && streamed.ReadByte() == '%', "independent verified recovery mapping");
        using (var frozen = working.SavePageSnapshot("stream lifetime"))
        {
            using var doc = frozen.Open("");
            var sha = doc.GetOriginalSha256();
            using var view = doc.OpenMappedHistoryStream();
            doc.Dispose();
            frozen.Dispose();
            Check(!view.CanWrite && Convert.ToHexString(SHA256.HashData(view)) == sha, "immutable recovery stream after close");
        }
        var snapshot = working.SavePageSnapshot("write", [new PageLabelRule { PageIndex = 0, Prefix = "LABEL" }], 6);
        using var updated = snapshot.Open("");
        Check(snapshot.IsMapped && updated.GetPageRotation(0) == 1 && updated.PageCount == 6 &&
            updated.GetPageLabel(0) == "LABEL", "mapped labels and rotation");
        using (var moved = PdfPageReorder.MoveToSnapshot(updated, [0], 6, out _, out var proof))
        using (var reopenedMove = moved.Open(""))
            Check(moved.IsMapped && proof != null && reopenedMove.GetPageLabel(5) == "LABEL" &&
                reopenedMove.GetPageRotation(5) == 1 && updated.OriginalMaterializations == 0, "mapped reorder proof and labels");
        using var unchanged = baseline.Open("");
        Check(unchanged.GetPageRotation(0) == 0 && unchanged.GetOriginalSha256() == hash, "undo isolation");
        var manager = new UndoRedoManager { MaxHeavy = 1 };
        manager.RegisterHeavyType(typeof(Owned));
        manager.Push(new Owned(snapshot));
        manager.Undo(); manager.Redo();
        Check(snapshot.Length > 0, "undo redo preserve storage");
        var second = working.SavePageSnapshot("history");
        manager.Push(new Owned(second));
        Check(snapshot.Length == 0 && updated.GetPageRotation(0) == 1, "heavy cutoff retains active lease");
        manager.Undo();
        var third = working.SavePageSnapshot("branch");
        manager.Push(new Owned(third));
        Check(second.Length == 0, "redo truncation");
        manager.Clear();
        Check(third.Length == 0, "history release");
        var temp = Path.GetTempPath();
        try
        {
            Environment.SetEnvironmentVariable("TMP", small);
            Environment.SetEnvironmentVariable("TEMP", small);
            try
            {
                using var blocked = PdfPageReorder.MoveToSnapshot(updated, [0], 6, out _, out _);
                throw new Exception("failed reorder published");
            }
            catch (IOException)
            {
                using var undo = baseline.Open("");
                Check(undo.GetOriginalSha256() == hash && updated.GetPageLabel(0) == "LABEL" &&
                    updated.GetPageRotation(0) == 1, "blocked reorder preserves active and undo");
            }
            using var failed = working.SavePageSnapshot("cannot write");
            throw new Exception("unwritable location accepted");
        }
        catch (IOException) { Check(unchanged.GetOriginalSha256() == hash, "write rejection preserves baseline"); }
        finally
        {
            Environment.SetEnvironmentVariable("TMP", temp);
            Environment.SetEnvironmentVariable("TEMP", temp);
        }
    }
    using var copy = reader.CreateOriginalSnapshot("");
    Check(copy.UsesMappedInput && reader.OriginalMaterializations == 0, "shared original");
    reader.Dispose();
    Check(reader.RecentPageIndex == -1 && !reader.UsesMappedInput, "owner release");
    File.Delete(path);
    using (var output = File.Create(path)) copy.WriteOriginalTo(output);
    Check(Hash(path) == hash && copy.OriginalMaterializations == 0, "exact original after close");
    using var destination = new PdfDocument(small);
    Check(PdfiumNative.FPDF_ImportPages(destination.DocPtr, copy.DocPtr, "3", 0) == 1, "import");
    copy.Dispose();
    using (var reopened = destination.CreateSavedSnapshot("", "save imported"))
        Check(reopened.PageCount == 7 && reopened.RenderCachedPage(0, 1, 0).Pixels.SequenceEqual(expected),
            "import after last source closed");
    destination.Dispose();
    Check(Directory.GetFiles(folder.Root).Length == 2, "last mapping released");
    using (var input = File.OpenWrite(path)) { input.SetLength(0); input.SetLength(64L<<20); }
    try { using var invalid = PdfDocument.OpenReaderFile(path); throw new Exception("invalid accepted"); }
    catch (InvalidOperationException ex) { Console.WriteLine("invalid rejected " + ex.GetType().Name); }
    Check(Directory.GetFiles(folder.Root).Length == 2, "failed open released");
}
finally { PdfiumNative.FPDF_DestroyLibrary(); }

static void Check(bool value, string label)
{
    if (!value) throw new Exception(label);
    Console.WriteLine("PASS " + label);
}

static void Generate(string path, bool large)
{
    using var stream = File.Open(path, FileMode.CreateNew);
    List<long> offsets = [0];
    void Write(string s) => stream.Write(Encoding.ASCII.GetBytes(s));
    void Obj(string body)
    {
        int id = offsets.Count;
        offsets.Add(stream.Position);
        Write($"{id} 0 obj\n{body}\nendobj\n");
    }
    Write("%PDF-1.7\n");
    Obj("<</Type/Catalog/Pages 2 0 R>>");
    Obj("<</Type/Pages/CropBox[0 0 120 120]/Count 6/Kids[3 0 R 5 0 R 7 0 R 9 0 R 11 0 R 14 0 R]>>");
    for (int i=0; i<5; i++)
    {
        string start = $"{offsets.Count} 0 obj\n<</Type/Page/Parent 2 0 R";
        if (large && i==0) stream.Position = (256<<10)-4-start.Length;
        string res = i==4 ? "/XObject <</F 13 0 R>>" : "";
        Obj("<</Type/Page/Parent 2 0 R/UserUnit 2/MediaBox[0 0 120 120]/Resources<<" + res + ">>/Contents " + (4+2*i)+" 0 R>>");
        string cmd = i switch { 3 => string.Concat(Enumerable.Repeat("1 1 m 2 2 l S\n", 16000)), 4 => "/F Do\n", _ => $"{10+i*10} 15 15 30 re f\n" };
        Obj($"<</Length {cmd.Length}>>\nstream\n{cmd}endstream");
    }
    Obj("<</Type/XObject/Subtype/Form/BBox[0 0 120 120]/Length 13>>\nstream\n1 1 5 5 re f\nendstream");
    Obj("<</Type/Page/Parent 2 0 R/MediaBox[0 0 120 120]/Resources<<>>/Contents 15 0 R>>");
    string dense = string.Concat(Enumerable.Repeat("1 1 m 2 2 l S\n", 90000));
    Obj($"<</Length {dense.Length}>>\nstream\n{dense}endstream");
    if (large) stream.Position = 64L<<20;
    long xref = stream.Position;
    Write($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
    foreach (var offset in offsets.Skip(1)) Write($"{offset:D10} 00000 n \n");
    Write($"trailer\n<</Root 1 0 R/Size {offsets.Count}>>\nstartxref\n{xref}\n%%EOF\n");
}
sealed class TemporaryFolder : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("ly-reader-").FullName;
    public void Dispose() => Directory.Delete(Root, true);
}

sealed class Owned(PdfEditSnapshot snapshot) : CommandBase, IHistoryResource
{
    public override string Description => "snapshot";
    public void ReleaseHistory() => snapshot.Dispose();
    protected override void DoApply(IEntityResolver resolver) { using var doc = snapshot.Open(""); }
    protected override void DoUndo(IEntityResolver resolver) { using var doc = snapshot.Open(""); }
}
