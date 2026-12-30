// SPDX-License-Identifier: GPL-3.0-only
using PdfViewer;
using PdfViewer.Services.Watermarks;
using System.Text.Json;
using static PdfViewer.Tests.WatermarkFixture;

PdfiumNative.FPDF_InitLibrary();
var root=args[0];
var checks=new List<string>();
void Check(bool ok,string name)
{
    if(!ok)throw new InvalidOperationException(name);
    checks.Add(name);
    File.WriteAllText(Path.Combine(root,"checks.json"),JsonSerializer.Serialize(checks));
}
static string[] Automatic(IEnumerable<MarkItem> items)=>items.Where(i=>i.DefaultSelected).Select(i=>i.Id).ToArray();
static int Objects(PdfDocument doc,int index)
{
    var page=doc.OpenPage(index);
    try{return PdfiumNative.FPDFPage_CountObjects(page);}
    finally{PdfiumNative.FPDF_ClosePage(page);}
}
const string image="q 60 0 0 60 110 20 cm /Pic Do Q";
const string vectors="q 0.1 0.4 0.7 rg 70 100 20 14 re f 100 115 m 130 144 l 120 105 l h f Q";
string body=Mark("AcmeTrialWatermark")+"\n"+Mark("AcmeTrialWatermark",110,170)+"\n"+
    Mark("Header",200,150)+"\n"+Mark("Other",235,245)+"\n"+Object("Symbol",20,210)+"\n"+
    image+"\n"+vectors;
var bytes=Make(body,true,ordinaryLinkBox:"110 170 150 192");
using(PdfiumGate.Enter())
{
    using var doc=new PdfDocument(bytes);
    var source=WatermarkReview.Capture(doc);
    var plan=source.Scan();
    var auto=Automatic(plan.Items);
    Check(auto.Length==5 && plan.Items.Count(i=>i.CanRemove && i.Kind==MarkKind.Link)==1,"marked forms, one web link and standard annotation");
    var first=plan.Items.First(i=>i.DefaultSelected);
    var link=plan.Items.Single(i=>i.Kind==MarkKind.Link && i.CanRemove);
    Check(!auto.Contains(link.Id),"linked actions are not preselected");
    var explicitSelection=auto.ToHashSet();
    MarkPlan.SyncLinks(plan.Items,explicitSelection,true);
    auto=plan.Select(explicitSelection);
    Check(auto.Length==6,"associated link requires explicit opt-in");
    var keep=source.Apply(plan,[first.Id]);
    using var a=new PdfDocument(keep);
    Check(PdfLinks.ReadPage(a,0).Count==3 && PdfLinks.ReadPage(doc,0).Count==3,"optional links retained");
    Check(Objects(doc,0)==Objects(a,0)+1 && Objects(doc,1)==Objects(a,1),"only one invocation, shared resources intact");
    Check(WatermarkReview.Render(doc,1,760).Pixels.SequenceEqual(WatermarkReview.Render(a,1,760).Pixels),"rotated unselected page identical");
    var preview=source.Preview(0,700,plan,auto);
    using var b=new PdfDocument(source.Apply(plan,auto));
    Check(WatermarkReview.Render(b,0,700).Pixels.SequenceEqual(preview.Pixels),"preview equals final render");
    Check(PdfLinks.ReadPage(b,0).Count==2 && !WatermarkReview.Capture(b).Scan().Items.Any(i=>i.DefaultSelected),"same URL regular links remain, no residual auto picks");
    try { WatermarkReview.Capture(a).Apply(plan,[first.Id]); Check(false,"stale plan"); }
    catch(IOException){Check(true,"foreign plan rejected");}
    try { source.Apply(plan,auto,new CancellationToken(true));Check(false,"cancel"); }
    catch(OperationCanceledException){Check(true,"canceled before mutation");}
    var retainedMark=plan.Items.First(i=>i.DefaultSelected && i.Page==first.Page && i.Id!=first.Id && i.Kind==first.Kind);
    var oneOut=source.Apply(plan,[first.Id]);
    var summary=source.Recheck(oneOut,plan,[first.Id],kept:new HashSet<string>{retainedMark.Id});
    Check(summary.Items.Count(i=>i.Disposition==MarkDisposition.Removed)==1 &&
        summary.Items.Count(i=>i.Disposition==MarkDisposition.Kept)==1 &&
        summary.Items.All(i=>i.Disposition!=MarkDisposition.None && !i.CanRemove),"receipt separates removed, kept and pending calls");
    var continued=summary.ContinueReview();
    var second=continued.Plan.Items.Single(i=>i.Page==retainedMark.Page && i.Kind==retainedMark.Kind && i.Bounds==retainedMark.Bounds);
    try { continued.Review.Apply(summary,[second.Id]); Check(false,"receipt was writable"); }
    catch(IOException){Check(true,"receipt cannot be submitted");}
    var twice=continued.Review.Apply(continued.Plan,[second.Id]);
    using var twoDoc=new PdfDocument(twice);
    Check(Objects(twoDoc,0)==Objects(doc,0)-2 && Objects(twoDoc,1)==Objects(doc,1),
        "next step starts from output without restoring the first deletion");
    var sample=source.Scan(samplePage:0,sample:new(0,0,1,1));
    foreach(var type in new[]{"image","form","path","group"})
    {
        var item=sample.Items.First(i=>i.CanRemove && i.Reason==MarkEvidence.Unmarked && type switch {
            "image"=>i.Kind==MarkKind.Image, "form"=>i.Kind==MarkKind.Form,
            "path"=>i.Kind==MarkKind.Vector && !i.Rule!.Shape.StartsWith("group:",StringComparison.Ordinal),
            _=>i.Kind==MarkKind.Vector && i.Rule!.Shape.StartsWith("group:",StringComparison.Ordinal)});
        var local=source.Scan(samplePage:0,sample:item.Bounds);
        var here=source.OnlyHere(local,item.Id);
        try { source.Apply(local,[item.Id]);Check(false,"unconfirmed sample"); }
        catch(IOException){Check(true,"sample requires a separate plan "+type);}
        var expected=source.Preview(0,700,here,[item.Id]);
        var outputBytes=source.Apply(here,[item.Id]);
        var result=source.Recheck(outputBytes,here,[item.Id]);
        Check(result.ReadOnlyResult && result.Items.All(i=>!i.CanRemove) &&
            result.ResultPage(0,700).Pixels.SequenceEqual(expected.Pixels),"single occurrence and read-only result "+type);
        var next=result.ContinueReview();
        Check(!next.Plan.ReadOnlyResult && next.Review.Hash==Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(outputBytes)),
            "resume from verified output "+type);
        try { source.Recheck(outputBytes[..^1],here,[item.Id]);Check(false,"stale result"); }
        catch(IOException){Check(true,"changed output rejected "+type);}
        using var isolated=new PdfDocument(outputBytes);
        Check(Objects(isolated,1)==Objects(doc,1) && Objects(isolated,0)==Objects(doc,0)-(type=="group"?2:1),
            "only one occurrence changed "+type);
        var matches=source.Scan(rule:item.Rule);
        Check(matches.Items.Any(i=>i.Reason==MarkEvidence.Exact && i.Page==1) &&
            matches.Items.All(i=>!i.DefaultSelected),"manual confirmation "+type);
        var id=matches.Items.First(i=>i.Reason==MarkEvidence.Exact && i.Page==1).Id;
        using var edited=new PdfDocument(source.Apply(matches,[id]));
        Check(Objects(edited,1)==Objects(doc,1)-(type=="group"?2:1) && Objects(edited,0)==Objects(doc,0),"partial rotated removal "+type);
        if(type=="image")
        {
            using var other=new PdfDocument(Make(image,alternate:true));
            var similar=WatermarkReview.Capture(other).Scan(rule:item.Rule);
            Check(similar.Items.Count(i=>i.Reason==MarkEvidence.Similar && !i.DefaultSelected)==2,"image appearance across changed samples");
        }
    }
    using var blank=new PdfDocument(Make(""));
    PageWatermark.Apply(blank,0,new(),[[new(0,0),new(20,40),new(40,0)]],40,40);
    var own=WatermarkReview.Capture(blank);
    var tagged=own.Scan();
    using var noOwn=new PdfDocument(own.Apply(tagged,Automatic(tagged.Items)));
    Check(tagged.Items.Count(i=>i.Reason==MarkEvidence.Own)==1 && Objects(noOwn,0)==0,"LYPDF vector watermark round trip");
    using var scan=new PdfDocument(Make("q 400 0 0 300 0 0 cm /Pic Do Q"));
    Check(!WatermarkReview.Capture(scan).Scan(samplePage:0,sample:new(0,0,1,1)).Items.Any(i=>i.CanRemove),"scanned full page protected");
    // A common layer and Form are reused by a marked and an ordinary invocation on each page.
    using var layered=new PdfDocument(Make(Mark("Watermark")+"\n"+Object("Symbol",160,130),
        layerText:"0 g 0 Tr BT /F1 10 Tf 2 3 Td (label) Tj ET"));
    var layerReview=WatermarkReview.Capture(layered);
    var layerPlan=layerReview.Scan();
    var target=layerPlan.Items.Single(i=>i.Page==0 && i.DefaultSelected);
    Check(Automatic(layerPlan.Items).Length==2 && target.Reason==MarkEvidence.LayeredText,
        "only explicitly marked layer text selected");
    using var partial=new PdfDocument(layerReview.Apply(layerPlan,[target.Id]));
    Check(PdfLayers.Read(partial).Count==1 && PdfLayers.Read(layered).SequenceEqual(PdfLayers.Read(partial)) &&
        Objects(partial,0)==1 && Objects(partial,1)==2,"layer and unmarked Form invocation preserved");
    Check(WatermarkReview.Render(layered,1,760).Pixels.SequenceEqual(WatermarkReview.Render(partial,1,760).Pixels) &&
        WatermarkReview.Capture(partial).Scan().Items.Single(i=>i.DefaultSelected).Page==1,
        "unselected layer text intact on rotated shared page");
    using var cleaned=new PdfDocument(layerReview.Apply(layerPlan,Automatic(layerPlan.Items)));
    Check(Objects(cleaned,0)==1 && Objects(cleaned,1)==1 && PdfLayers.Read(cleaned).Count==1 &&
        !WatermarkReview.Capture(cleaned).Scan().Items.Any(i=>i.CanRemove),"ordinary use of layer text survives full save");
    using var mixedLayer=new PdfDocument(Make(Mark("Watermark").Replace("/Symbol Do","/Symbol Do /Pic Do"),
        layerText:"BT /F1 10 Tf (label) Tj ET"));
    var mixedReview=WatermarkReview.Capture(mixedLayer);
    Check(!mixedReview.Scan().Items.Any(i=>i.CanRemove) &&
        !mixedReview.Scan(samplePage:0,sample:new(0,0,1,1)).Items.Any(i=>i.CanRemove),
        "mixed layer text and image protected during automatic and sample selection");
    foreach(var suffix in new[]{":8",":42"})
    {
        using var corner=new PdfDocument(Make(CornerOverlay(suffix)));
        var before=WatermarkReview.Capture(corner);
        var corners=before.Scan();
        var selected=Automatic(corners.Items);
        Check(selected.Length==2 && corners.Items.Count(i=>i.CanRemove)==2,"corner vector isolated "+suffix);
        using var result=new PdfDocument(before.Apply(corners,selected));
        using var expected=new PdfDocument(Make(PageImage));
        Check(!WatermarkReview.Capture(result).Scan().Items.Any(i=>i.CanRemove) &&
            Enumerable.Range(0,2).All(i=>WatermarkReview.Render(result,i,900).Pixels
                .SequenceEqual(WatermarkReview.Render(expected,i,900).Pixels)),"corner vector scan-only round trip "+suffix);
    }
    var combinedBytes=Make(WhiteUrl+PathOverlay,urlCopy:SampleUrl);
    using var combined=new PdfDocument(combinedBytes);
    var scanReview=WatermarkReview.Capture(combined);
    var both=scanReview.Scan();
    Check(both.Items.Count(i=>i.DefaultSelected && i.Reason==MarkEvidence.CoveredUrl)==2 &&
        both.Items.Count(i=>i.DefaultSelected && i.Reason==MarkEvidence.TaggedPath)==2,"independent URL and tagged vector selections");
    using var justPath=new PdfDocument(scanReview.Apply(both,both.Items.Where(i=>i.Kind==MarkKind.Vector).Select(i=>i.Id)));
    Check(WatermarkReview.Capture(justPath).Scan().Items.Count(i=>i.DefaultSelected && i.Kind==MarkKind.HiddenUrl)==2,
        "path removal retains separately selectable URLs");
    var urlItem=both.Items.Single(i=>i.Page==0 && i.Kind==MarkKind.HiddenUrl);
    using var oneUrl=new PdfDocument(scanReview.Apply(both,[urlItem.Id]));
    var afterUrl=WatermarkReview.Capture(oneUrl).Scan().Items;
    Check(afterUrl.Count(i=>i.DefaultSelected)==3 && afterUrl.Any(i=>i.Page==1 && i.Kind==MarkKind.HiddenUrl) &&
        WatermarkReview.Render(combined,0,1000).Pixels.SequenceEqual(WatermarkReview.Render(oneUrl,0,1000).Pixels),
        "one covered URL changed neither rendered page nor shared unselected page");
    using var allClean=new PdfDocument(scanReview.Apply(both,Automatic(both.Items)));
    using var plainScan=new PdfDocument(Make(PageImage));
    Check(!WatermarkReview.Capture(allClean).Scan().Items.Any(i=>i.CanRemove) && Enumerable.Range(0,2).All(i=>
        WatermarkReview.Render(plainScan,i,1000).Pixels.SequenceEqual(WatermarkReview.Render(allClean,i,1000).Pixels)),
        "all selected yields original scan on rotated and cropped pages");
    if(!PdfTextUrlWatermark.TryAddress(SampleUrl,out var sampleUri))throw new InvalidOperationException();
    var links=new PdfTextUrlWatermark.CoveredLookup(combined);
    Check(PdfTextUrlWatermark.CountMatchingPages(combined,sampleUri!)==2 &&
        links.ReadLinks(0,default).Any(l=>!l.Visible && !l.IsAnnotation),"covered location in link manager");
    var urlCopy=PdfTextUrlWatermark.CreateCopy(combinedBytes,"",sampleUri!,default);
    using var cleanUrls=new PdfDocument(urlCopy.Pdf);
    Check(urlCopy.MatchedPages==2 && urlCopy.RemovedOccurrences==2 &&
        PdfTextUrlWatermark.CountMatchingPages(cleanUrls,sampleUri!)==0 &&
        WatermarkReview.Capture(cleanUrls).Scan().Items.Count(i=>i.DefaultSelected)==2,
        "URL-only command preserves tagged artwork");
    using var unverified=new PdfDocument(Make(WhiteUrl+PageImage));
    Check(WatermarkReview.Capture(unverified).Scan().Items.Count(i=>i.Kind==MarkKind.HiddenUrl && !i.DefaultSelected && i.CanRemove)==2,
        "no duplicate source form means manual review");
    foreach(var (name,instructions,properties) in new[]{
        ("foreground",PageImage+" "+WhiteUrl,""),("visible",WhiteUrl,""),
        ("partially covered",WhiteUrl+PageImage.Replace("420","155"),""),
        ("other text",WhiteUrl.Replace(SampleUrl,"Heading")+PageImage,""),
        ("nonwhite",WhiteUrl.Replace("1 1 1 scn","0 0 0 scn")+PageImage,""),
        ("extra text",WhiteUrl.Replace("ET","(extra) Tj ET")+PageImage,""),
        ("mixed",WhiteUrl+" 10 50 10 50 re f "+PageImage,""),
        ("masked",WhiteUrl+PageImage,"/Mask [0 0]")})
    {
        using var sampleDoc=new PdfDocument(Make(instructions,urlCopy:SampleUrl,imageProperties:properties));
        Check(!WatermarkReview.Capture(sampleDoc).Scan().Items.Any(i=>i.Kind==MarkKind.HiddenUrl) &&
            PdfTextUrlWatermark.CountMatchingPages(sampleDoc,sampleUri!)==0,"protected label "+name);
    }
    using var signed=new PdfDocument(Make(body,signed:true));
    Check(signed.HasSignatures,"synthetic signature field recognized");
    try { WatermarkReview.Capture(signed);Check(false,"signed PDF"); }
    catch(UnauthorizedAccessException){ Check(true,"signed file blocked"); }
    if(File.Exists(Path.Combine(root,"restricted.pdf")))
    {
        using var restricted=new PdfDocument(Path.Combine(root,"restricted.pdf"));
        try{ WatermarkReview.Capture(restricted);Check(false,"restricted PDF"); }
        catch(UnauthorizedAccessException){Check(true,"restricted document blocked");}
    }
}
var svc=new WatermarkBatch(path=>Path.GetFullPath(path));
var inputs=Directory.CreateDirectory(Path.Combine(root,"samples")).FullName;
var sub=Directory.CreateDirectory(Path.Combine(inputs,"sub")).FullName;
var output=Directory.CreateDirectory(Path.Combine(inputs,"out")).FullName;
var one=Path.Combine(inputs,"drawing.pdf");var two=Path.Combine(sub,"drawing.pdf");
var bad=Path.Combine(inputs,"bad.pdf");
File.WriteAllBytes(one,bytes);
File.WriteAllBytes(two,Make(body,alternate:true));
File.WriteAllText(bad,"broken fixture");
string existing=Path.Combine(output,"drawing-clean.pdf");
File.WriteAllText(existing,"previous");
var docs=WatermarkBatch.Collect(inputs,output,true,default).ToList();
var queue=svc.Queue(docs.Append(one),output);
Check(queue.Count==3 && queue.Select(r=>r.Output).Distinct().Count()==3 && queue.All(r=>r.Output!=existing),"dedupe, recursion, existing copy and output excluded");
var good=await svc.InspectAsync(queue.First(q=>q.Path==one),null,default);
var failed=await svc.InspectAsync(queue.First(q=>q.Path==bad),null,default);
var change=await svc.InspectAsync(queue.First(q=>q.Path==two),null,default);
Check(good.Status==MarkStatus.Ready && change.Status==MarkStatus.Ready && failed.Status==MarkStatus.Failed,"per-file preflight");
var done=await svc.WriteAsync(good,Automatic(good.Items),default);
Check(done.Status==MarkStatus.Written && File.ReadAllBytes(one).SequenceEqual(bytes),"atomic new copy "+done.Error);
File.WriteAllBytes(two,Make("q Q"));
var stale=await svc.WriteAsync(change,Automatic(change.Items),default);
Check(stale.Status==MarkStatus.Changed && !File.Exists(change.Output),"stale source stopped");
var negative=await svc.InspectAsync(stale,null,default);
Check(negative.Status==MarkStatus.Skipped && !File.Exists(negative.Output),"no targets no output");
File.WriteAllBytes(bad,Make(body,alternate:true));
var rule=good.Items.First(i=>i.DefaultSelected).Rule;
var retry=await svc.InspectAsync(failed,rule,default);
Check(retry.Status==MarkStatus.Ready && retry.Items.Count(i=>i.Reason==MarkEvidence.Exact)>=4 &&
    Automatic(retry.Items).Length==0,"rule reapplied without object numbers, manual picks");
var picked=retry.Items.Where(i=>i.Reason==MarkEvidence.Exact).Take(1).Select(i=>i.Id).ToArray();
var cancel=await svc.WriteAsync(retry,picked,new CancellationToken(true));
Check(cancel.Status==MarkStatus.Canceled && !File.Exists(cancel.Output) && File.Exists(done.Output),"cancel preserves completed copies");
var fresh=await svc.InspectAsync(cancel,rule,default);
var resumed=await svc.WriteAsync(fresh,fresh.Items.Where(i=>i.Reason==MarkEvidence.Exact).Take(1).Select(i=>i.Id),default);
Check(resumed.Status==MarkStatus.Written && !done.Retryable && File.ReadAllText(existing)=="previous","only retry reviewed failures");
var race=await svc.WriteAsync(good,Automatic(good.Items),default);
Check(race.Status==MarkStatus.Failed && File.ReadAllText(existing)=="previous","output collision refused");
Console.WriteLine($"Passed {checks.Count} watermark checks");
