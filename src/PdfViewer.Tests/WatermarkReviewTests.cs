// SPDX-License-Identifier: GPL-3.0-only
using Xunit;
using static PdfViewer.Tests.WatermarkFixture;

namespace PdfViewer.Tests;

public sealed class WatermarkReviewTests
{
    private static WatermarkReview Read(string body,bool annotations=false) => new(Make(body,annotations),"memory",
        [(new(0,0,400,300),0),(new(10,20,410,320),1)],CancellationToken.None);

    [Theory]
    [InlineData("样本",true)]
    [InlineData("仅供内部使用",true)]
    [InlineData("SAMPLE",true)]
    [InlineData("试阅 example.org 请核对",true)]
    [InlineData("工程编号 A-01.DWG",false)]
    [InlineData("A-01.DWG",false)]
    [InlineData("目录",false)]
    [InlineData("Title example.org",false)]
    [InlineData("图号 example.org",false)]
    [InlineData("a@example.org",false)]
    [InlineData("one.org two.org",false)]
    public void MarginLabelEvidenceIsConservative(string text,bool expected) =>
        Assert.Equal(expected,WatermarkReview.ScanTextReader.IsMarginLabel(text));

    [Fact]
    public void MarginSampleRequiresLocalCoverage()
    {
        MarkBox label=new(.03,.2,.02,.3);
        Assert.True(WatermarkReview.MarginSample(new(.02,.18,.04,.35),label));
        Assert.False(WatermarkReview.MarginSample(new(0,0,1,1),label));
        Assert.False(WatermarkReview.MarginSample(new(.049,.2,.02,.3),label));
        Assert.False(WatermarkReview.MarginSample(new(.03,.51,.02,.3),label));
        Assert.False(WatermarkReview.MarginSample(new(-.01,.2,.06,.3),label));
        Assert.False(new MarkItem("label",0,label,MarkKind.MarginText,MarkEvidence.Exact,
            MarkConfidence.Explicit,true,null).DefaultSelected);
    }

    [Theory]
    [InlineData("Watermark",true)]
    [InlineData("AcmeTrialWatermark",true)]
    [InlineData("Water#6Dark",true)]
    [InlineData("Header",false)]
    [InlineData("Footer",false)]
    [InlineData("Other",false)]
    [InlineData("NotWatermark",false)]
    [InlineData("WatermarkHeader",false)]
    public void ChecksNameValueInsteadOfParameterType(string value,bool enabled)
    {
        var plan=Read(Mark(value)).Scan();
        Assert.Equal(enabled?2:0,plan.Items.Count(i=>i.DefaultSelected));
    }

    [Fact]
    public void RecognizesTagsAndResourceMetadataAndPreservesProtectedContent()
    {
        var plan=Read("/Artifact /Water BDC q 10 20 15 5 re f Q EMC\n"+
            "/LYPDF_Watermark BMC q 11 23 13 8 re f Q EMC\n"+
            Object("App",50,60)+"\n"+Object("Seal",70,120)+"\n"+
            "/LYPDF_HeaderFooter BMC "+Object("Symbol",50,100)+" EMC\n"+
            "/Artifact <</Type/Pagination>> BDC "+Object("Symbol",60,190)+" EMC").Scan();
        Assert.Equal(6,plan.Items.Count(i=>i.DefaultSelected));
        Assert.Contains(plan.Items,i=>i.Reason==MarkEvidence.Header && !i.CanRemove);
        Assert.Contains(plan.Items,i=>i.Reason==MarkEvidence.Frame && !i.CanRemove);
        Assert.Contains(plan.Items,i=>i.Reason==MarkEvidence.Repeat && !i.DefaultSelected);
    }

    [Fact]
    public void MarginLinksMustAlignAndHaveBoundedCoverage()
    {
        MarkBox label=new(.02,.03,.01,.3);
        MarkBox match=new(.021,.04,.021,.61);
        Assert.True(WatermarkReview.MarginHotspot(label,match));
        Assert.True(WatermarkReview.IsolatedHotspot(label,match,[match,new(.4,.2,.1,.3),new(.2,.8,.2,.1)]));
        Assert.False(WatermarkReview.IsolatedHotspot(label,match,[match,match]));
        Assert.False(WatermarkReview.IsolatedHotspot(label,match,[match,new(.038,.55,.1,.01)]));
        Assert.False(WatermarkReview.IsolatedHotspot(label,match,[match,default]));
        Assert.False(WatermarkReview.MarginHotspot(label,new(.025,.04,.02,.6)));
        Assert.False(WatermarkReview.MarginHotspot(label,new(.02,.03,.03,.6)));
        Assert.False(WatermarkReview.MarginHotspot(label,new(.02,.23,.01,.3)));
        Assert.False(WatermarkReview.MarginHotspot(label,new(0,0,1,1)));
        Assert.False(WatermarkReview.MarginHotspot(label,new(.02,.03,.3,.01)));
        Assert.Equal("sample.org",WatermarkReview.ScanTextReader.SingleDomain("试阅 sample.org"));
        Assert.Null(WatermarkReview.ScanTextReader.SingleDomain("one.org two.org"));
        Assert.Equal("sample.org",WatermarkReview.ScanTextReader.SingleDomain("https://sample.org/doc.pdf?id=1#p"));
        Assert.Null(WatermarkReview.ScanTextReader.SingleDomain("https://first.org/?next=https://two.org"));
        Assert.Null(WatermarkReview.ScanTextReader.SingleDomain("https://user@sample.org/"));
    }

    [Fact]
    public void RemovesOnlyLinkedItemsWhoseParentIsSelected()
    {
        string body=Mark("AcmeWatermark")+"\n"+Mark("AcmeWatermark",150,40);
        Assert.DoesNotContain(Read(body,true).Scan().Items,i=>i.Kind==MarkKind.Link && i.CanRemove);
        var plan=new WatermarkReview(Make(body,true,ordinaryLinkBox:"150 40 190 62"),"memory",
            [(new(0,0,400,300),0),(new(10,20,410,320),1)],CancellationToken.None).Scan();
        var all=plan.Items.Where(i=>i.DefaultSelected).Select(i=>i.Id).ToArray();
        Assert.Equal(5,all.Length);
        var link=Assert.Single(plan.Items,i=>i.Kind==MarkKind.Link && i.CanRemove);
        Assert.Contains(plan.Items,i=>i.Reason==MarkEvidence.AmbiguousLink && !i.CanRemove);
        Assert.False(link.DefaultSelected);
        var selected=all.ToHashSet();
        MarkPlan.SyncLinks(plan.Items,selected,true);
        Assert.Contains(link.Id,plan.Select(selected));
        Assert.DoesNotContain(link.Id,plan.Select(selected,[1]));
        selected.Remove(link.Parent!);
        MarkPlan.SyncLinks(plan.Items,selected,true);
        Assert.DoesNotContain(link.Id,selected);
        selected.Add(link.Parent!);
        MarkPlan.SyncLinks(plan.Items,selected,true);
        MarkPlan.SyncLinks(plan.Items,selected,false);
        Assert.DoesNotContain(link.Id,selected);
        Assert.Empty(plan.Select([link.Id]));
        Assert.Equal(2,plan.Select([link.Id,link.Parent!]).Length);
        Assert.Single(plan.Select([link.Parent!]));
        Assert.Equal(2,plan.Select(all,[1]).Length);
        Assert.DoesNotContain(link.Id,plan.Select(all.Except([link.Parent!])));
        Assert.Throws<InvalidOperationException>(()=>plan.Select(["invalid"]));
        Assert.Throws<InvalidOperationException>(()=>plan.Select([plan.Items.First(i=>!i.CanRemove).Id]));
    }

    [Fact]
    public void SinglePreviewBindsOnlyThePickedInvocation()
    {
        string body=Object("Symbol",40,180)+" "+Object("Symbol",98,180);
        var review=Read(body);
        var sample=review.Scan(samplePage:0,sample:new(.09,.30,.27,.13));
        Assert.Equal(2,sample.Items.Count);
        var id=sample.Items[1].Id;
        Assert.Throws<IOException>(()=>review.Apply(sample,[id]));
        Assert.Throws<IOException>(()=>Read(body).OnlyHere(sample,id));
        Assert.Throws<IOException>(()=>review.OnlyHere(sample,"unknown"));
        var one=review.OnlyHere(sample,id);
        Assert.Equal(id,Assert.Single(one.Items).Id);
        Assert.False(one.Items[0].DefaultSelected);
        Assert.Throws<InvalidOperationException>(()=>one.Select([sample.Items[0].Id]));
        Assert.Throws<IOException>(()=>review.OnlyHere(one,id));
        var huge=review.Scan(samplePage:0,sample:new(0,0,1,1));
        Assert.False(review.CanOnlyHere(huge,huge.Items[0].Id));
    }

    [Fact]
    public void PossibleLinkRequiresIndividualConsent()
    {
        var review=Read(Object("Symbol",40,180));
        var parent=new MarkItem("p",0,new(.1,.1,.2,.1),MarkKind.MarginText,MarkEvidence.MarginText,MarkConfidence.Possible,true,null);
        var link=parent with {Id="l",Kind=MarkKind.Link,Reason=MarkEvidence.ReviewLink,Parent="p"};
        var plan=new MarkPlan(review,[new(parent,0,2,-1,[],false),new(link,-1,-1,0,[],false)]);
        var picked=new HashSet<string>{"p"};
        MarkPlan.SyncLinks(plan.Items,picked,true);
        Assert.DoesNotContain("l",picked);
        picked.Add("l");
        Assert.Equal(2,plan.Select(picked).Length);
        Assert.Empty(plan.Select(picked,[1]));
        picked.Remove("p");
        MarkPlan.SyncLinks(plan.Items,picked,true);
        Assert.Empty(picked);
    }

    [Fact]
    public void RotatedCropAndRepeatedInvocationHaveDistinctBoundsAndIdentity()
    {
        var plan=Read(Mark("Watermark")+"\n"+Mark("Watermark",140,120)).Scan();
        var items=plan.Items.Where(i=>i.DefaultSelected).ToList();
        Assert.Equal(4,items.Select(i=>i.Id).Distinct().Count());
        Assert.Single(items.Select(i=>i.Rule!.Fingerprint).Distinct());
        Assert.Equal(.075,items[0].Bounds.X,5);
        Assert.Equal(20d/300,items[2].Bounds.X,5);
        Assert.Equal(.05,items[2].Bounds.Y,5);
        Assert.Equal(40d/400,items[2].Bounds.Height,5);
        var matches=Read(Object("Symbol",100,120)).Scan(rule:items[0].Rule);
        Assert.All(matches.Items,i=>Assert.True(i.CanRemove && !i.DefaultSelected && i.Reason==MarkEvidence.Exact));
        Assert.Equal(2,matches.Items.Count);
    }

    [Theory]
    [InlineData("/Artifact <</Type/Pagination/Subtype(Header)>> BDC q 1 1 10 10 re f Q EMC")]
    [InlineData("/Artifact <</Type/Pagination/Subtype(Watermark)>> BDC q 1 1 10 10 re f Q EMC")]
    [InlineData("BT (/Artifact <</Subtype/Watermark>> BDC /Symbol Do EMC) Tj ET")]
    [InlineData("% /Watermark BMC 1 1 10 10 re f EMC\nq Q")]
    [InlineData("/Watermark BMC q BT (mixed) Tj ET 1 1 10 10 re f Q EMC")]
    [InlineData("/Watermark BMC q 1 1 10 10 re f Q")]
    [InlineData("/Watermark BMC q 1 1 10 10 re W n Q EMC")]
    [InlineData("q 400 0 0 300 0 0 cm /Pic Do Q")]
    [InlineData("q BI /W 1 /H 1 ID /Watermark EI Q")]
    public void NeverDeletesAmbiguousContent(string body)
    {
        Assert.DoesNotContain(Read(body).Scan().Items,i=>i.DefaultSelected);
    }

    private const string LayerText="BT /F1 10 Tf 2 3 Td (label) Tj ET";
    private static WatermarkReview Layer(string body,string payload=LayerText,bool metadata=true,bool locked=false) =>
        new(Make(body,layerText:payload,privateMark:metadata,locked:locked),"memory",
            [(new(0,0,400,300),0),(new(10,20,410,320),1)],CancellationToken.None);

    [Theory]
    [InlineData(LayerText)]
    [InlineData("q 0 g 0 Tr BT /F1 12 Tf <4142> Tj ET Q")]
    [InlineData("BT /F1 12 Tf [(A) -40 (B)] TJ ET")]
    public void IndependentTextOnLayerIsSelectable(string payload)
    {
        var review=Layer(Mark("Watermark"),payload);
        var items=review.Scan().Items;
        Assert.Equal(2,items.Count);
        Assert.All(items,i=>Assert.True(i.DefaultSelected && i.Reason==MarkEvidence.LayeredText));
        var sample=Assert.Single(review.Scan(samplePage:0,sample:new(0,0,1,1)).Items);
        Assert.True(sample.CanRemove);
        Assert.Equal(2,review.Scan(rule:sample.Rule).Items.Count(i=>i.CanRemove && !i.DefaultSelected));
    }

    [Theory]
    [InlineData(LayerText,false,false)]
    [InlineData(LayerText,true,true)]
    [InlineData(LayerText+" 2 3 4 5 re f",true,false)]
    [InlineData("/Logo Do "+LayerText,true,false)]
    [InlineData("/OC /A BDC "+LayerText+" EMC",true,false)]
    [InlineData("3 Tr "+LayerText,true,false)]
    [InlineData("BT /F1 12 Tf 123 Tj ET",true,false)]
    [InlineData("BT /F1 12 Tf [20 30] TJ ET",true,false)]
    [InlineData("BT /NoFont 12 Tf (abc) Tj ET",true,false)]
    [InlineData("q "+LayerText,true,false)]
    public void ProtectsLockedUnverifiedAndMixedLayerContent(string payload,bool metadata,bool locked)
    {
        var review=Layer(Mark("Watermark"),payload,metadata,locked);
        Assert.DoesNotContain(review.Scan().Items,i=>i.CanRemove);
        Assert.DoesNotContain(review.Scan(samplePage:0,sample:new(0,0,1,1)).Items,i=>i.CanRemove);
    }

    [Fact]
    public void LayerMetadataDoesNotAuthorizeOtherInvocations()
    {
        var mixed=Mark("Watermark").Replace("/Symbol Do","/Symbol Do 1 2 3 4 re f");
        foreach(var body in new[]{Object("Symbol",30,40),Mark("Header"),Mark("Other"),mixed,
            Mark("Watermark").Replace("/Type/Pagination","/Type(Header)"),
            Mark("Watermark").Replace("/Symbol Do","/Seal Do"),
            Mark("Watermark").Replace("/Type/Pagination","/MCID 3")})
        {
            var review=Layer(body);
            Assert.DoesNotContain(review.Scan().Items,i=>i.CanRemove);
            Assert.DoesNotContain(review.Scan(samplePage:0,sample:new(0,0,1,1)).Items,i=>i.CanRemove);
        }
    }

    [Fact]
    public void TiledSampleRequiresEvidenceAndIsolatesTheSharedLegend()
    {
        var calls=Enumerable.Range(0,16).Select(i=>Mark("Watermark",30+75*(i%4),40+55*(i/4)));
        var review=Read(string.Join("\n",calls)+"\n"+Object("Symbol",30,255));
        var tile=review.Scan().Items.First(i=>i.Rule?.IsTile==true);
        var sample=review.Scan(samplePage:0,sample:tile.Bounds);
        var picked=Assert.Single(sample.Items,i=>i.CanRemove);
        var local=review.Scan(rule:picked.Rule,matchPage:0);
        Assert.Equal(16,local.Items.Count);
        Assert.All(local.Items,i=>Assert.True(i.Page==0 && i.Rule!.IsTile && i.CanRemove && !i.DefaultSelected));
        Assert.Equal(15,local.Select(local.Items.Skip(1).Select(i=>i.Id)).Length);
        Assert.Throws<IOException>(()=>review.Scan(matchPage:0));
        Assert.Throws<IOException>(()=>review.Scan(matchPage:2,rule:picked.Rule));
        Assert.Throws<InvalidOperationException>(()=>local.ContinueReview());
        Assert.Throws<IOException>(()=>review.Recheck([],local,[picked.Id]));
        Assert.Throws<OperationCanceledException>(()=>review.Scan(new CancellationToken(true),rule:picked.Rule));
    }

    [Fact]
    public void PatternAloneCannotAuthorizeTileDeletion()
    {
        var body=string.Join("\n",Enumerable.Range(0,16).Select(i=>Object("Symbol",30+75*(i%4),40+55*(i/4))));
        var review=Read(body);
        var sample=review.Scan(samplePage:0,sample:new(.07,.78,.12,.10));
        Assert.NotEmpty(sample.Items);
        Assert.All(sample.Items,i=>Assert.True(!i.CanRemove && i.Rule?.IsTile!=true));
    }

    [Fact]
    public void LimitPrecedesFingerprintBuckets()
    {
        var calls=Enumerable.Range(0,1025).Select(i=>Mark("Watermark",20+i%10,20+i%11));
        var review=Read(string.Join("\n",calls));
        var plan=review.Scan(samplePage:0,sample:new(.05,.85,.1,.08));
        Assert.All(plan.Items,i=>Assert.False(i.CanRemove));
        Assert.Equal(MarkEvidence.Limit,Assert.Single(plan.Items).Reason);
    }

    [Fact]
    public void DistributedThirdPartyTilesRequireSpecialHandling()
    {
        var body=string.Join("\n",Enumerable.Range(0,20).Select(i=>Mark("VendorWatermark",15+75*(i%5),15+65*(i/5))));
        var tiles=Read(body).Scan().Items;
        Assert.NotEmpty(tiles);
        Assert.All(tiles,i=>Assert.True(!i.CanRemove && i.Reason==MarkEvidence.Tiled));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" Q")]
    public void DedicatedScanDecorationAcceptsOnlyItsOwnOptionalFinalRestore(string suffix)
    {
        var scan=Read(PathOverlay+suffix);
        var list=scan.Scan().Items;
        Assert.Equal(2,list.Count(i=>i.Kind==MarkKind.Vector && i.DefaultSelected && i.Reason==MarkEvidence.TaggedPath));
        Assert.Equal(2,list.Count(i=>i.Reason==MarkEvidence.Scan && !i.CanRemove));
        var hit=Assert.Single(scan.Scan(samplePage:0,sample:new(.06,.11,.14,.09)).Items,i=>i.CanRemove);
        Assert.Equal(2,scan.Scan(rule:hit.Rule).Items.Count(i=>i.CanRemove && !i.DefaultSelected));
    }

    [Theory]
    [InlineData("")]
    [InlineData(":0")]
    [InlineData(":7")]
    [InlineData(":05")]
    [InlineData(":83")]
    [InlineData(":000")]
    [InlineData(":999")]
    public void DetectsCornerPathWithOptionalUnpaddedMilliseconds(string suffix)
    {
        var scan=Read(CornerOverlay(suffix));
        var items=scan.Scan().Items;
        Assert.Equal(2,items.Count(i=>i.DefaultSelected && i.Reason==MarkEvidence.TaggedPath));
        Assert.Equal(2,items.Count(i=>!i.CanRemove && i.Reason==MarkEvidence.Scan));
        var hit=Assert.Single(scan.Scan(samplePage:0,sample:new(.8,0,.2,.06)).Items,i=>i.CanRemove);
        Assert.Equal(2,scan.Scan(rule:hit.Rule).Items.Count(i=>i.CanRemove && !i.DefaultSelected));
    }

    [Theory]
    [InlineData(":")]
    [InlineData(":0000")]
    [InlineData(":-2")]
    [InlineData(":7a")]
    [InlineData(":2:3")]
    [InlineData(":11#20")]
    public void RejectsMalformedCornerPathMilliseconds(string suffix)
    {
        var scan=Read(CornerOverlay(suffix));
        Assert.DoesNotContain(scan.Scan().Items,i=>i.CanRemove);
        Assert.DoesNotContain(scan.Scan(samplePage:0,sample:new(.8,0,.2,.06)).Items,i=>i.CanRemove);
    }

    [Theory]
    [InlineData("/FNCTTag","/Other")]
    [InlineData("/JTWM","/Header")]
    [InlineData("/JTWM","/MCID 5 /JTWM")]
    [InlineData("2020#2F8","2020#2F18")]
    [InlineData("420 0 0 340","375 0 0 340")]
    [InlineData("1 i EMC","1 i 12 30 4 4 re f EMC")]
    [InlineData("h f EMC","h f /Symbol Do EMC")]
    [InlineData("h f EMC","h f EMC q Q")]
    [InlineData("h f EMC","h f EMC Q Q")]
    [InlineData("h f EMC","h f EMC q")]
    [InlineData("h f EMC","h W n EMC")]
    [InlineData("h f EMC","h f")]
    public void RejectsUnprovenOrMixedScanDecorations(string from,string to)
    {
        var scan=Read(PathOverlay.Replace(from,to));
        Assert.DoesNotContain(scan.Scan().Items,i=>i.CanRemove);
        Assert.DoesNotContain(scan.Scan(samplePage:0,sample:new(0,0,1,1)).Items,i=>i.CanRemove);
    }

    [Fact]
    public void CanceledScanDoesNotPoisonNextPlan()
    {
        var review=Read(Mark("Watermark"));
        Assert.Throws<OperationCanceledException>(()=>review.Scan(new CancellationToken(true)));
        Assert.Equal(2,review.Scan().Items.Count);
    }
}
