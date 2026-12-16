using PdfViewer.Annotations;
using Xunit;

namespace PdfViewer.Tests;

public sealed class DraftingSymbolTests
{
    private const double Mm = DraftingSymbols.Mm;

    private static DraftTool Tool(DraftKind kind) => DraftingSymbols.Tools.Single(t => t.Kind == kind);

    private static bool Measure(AnnotSpec a)
    {
        a.TextContentWidth = a.TextBoxWidth = 4 + a.FontSize * a.Text!.Length * .55;
        a.TextContentHeight = a.TextBoxHeight = 4 + a.FontSize;
        return true;
    }

    private static void Near(PdfPoint expected, PdfPoint actual)
    {
        Assert.Equal(expected.X, actual.X, 6);
        Assert.Equal(expected.Y, actual.Y, 6);
    }

    [Fact]
    public void OnlyCompleteNativeSymbolsUseTheSharedGroupProperties()
    {
        var sign = DraftingSymbols.Build(DraftingSymbols.At(Tool(DraftKind.SiteEntrance), new(40, 50)), Measure);
        var wheel = DraftingSymbols.Build(DraftingSymbols.At(Tool(DraftKind.Accessibility), new(80, 50)), Measure);
        var manual = sign.Select(p => new AnnotSpec { Type = p.Type, GroupId = "Group", Pts = p.Pts, Subject = p.Subject }).ToArray();
        Assert.Empty(DraftingSymbols.ReadGroups(manual));
        Assert.Empty(DraftingSymbols.ReadGroups([.. sign, .. manual]));
        Assert.Empty(DraftingSymbols.ReadGroups([.. sign, .. wheel.Skip(1)]));
        Assert.Empty(DraftingSymbols.ReadGroups([.. sign, sign[0]]));
        Assert.Equal(2, DraftingSymbols.ReadGroups([.. wheel.AsEnumerable().Reverse(), .. sign]).Count);
        Assert.False(AnnotationGroupAppearance.From(wheel).Text.Available);
        Assert.True(AnnotationGroupAppearance.From([.. wheel, .. sign]).Text.Available);
        sign[0].FillColor = 0xffabcdef;
        Assert.Equal(new GroupColorField(true, null), AnnotationGroupAppearance.From(sign).Graphics);
        sign[1].Locked = true;
        Assert.True(AnnotationGroupAppearance.From(sign).Locked);
        sign.ForEach(part => part.GroupId = "Revu:import");
        Assert.Empty(DraftingSymbols.ReadGroups(sign));
        sign.ForEach(part => part.GroupId = null);
        Assert.Empty(DraftingSymbols.ReadGroups(sign));
    }

    [Fact]
    public void GroupInkPreservesHolesAlphaAndIndependentTextAcrossRebuilds()
    {
        const uint ink = 0xff116ca5, label = 0xff734421;
        Assert.Equal(0x66116ca5u, GroupColorField.ReplaceRgb(0x66123456, ink));
        Assert.Equal(0x123456u, GroupColorField.ReplaceRgb(0x123456, ink));
        foreach (var tool in DraftingSymbols.Tools)
        {
            var layout = DraftingSymbols.At(tool, new(240, 300));
            if (tool.Kind == DraftKind.Elevations) layout = layout with { Values = ["", "B", "C", ""] };
            var parts = DraftingSymbols.Build(layout, Measure);
            var filled = parts.Select(p => p.HasFillContent).ToArray();
            foreach (var p in parts)
            {
                p.Color = GroupColorField.ReplaceRgb(p.Color, p.Type == "text" ? label : ink);
                if (p.Type != "text") p.FillColor = GroupColorField.ReplaceRgb(p.FillColor, ink);
            }
            var changed = DraftingSymbols.Build(layout.WithScale(1.25), Measure, parts);
            var appearance = AnnotationGroupAppearance.From(changed);
            Assert.Equal(new GroupColorField(true, ink), appearance.Graphics);
            Assert.Equal(tool.Fields.Length > 0 ? new GroupColorField(true, label) : default, appearance.Text);
            Assert.Equal(filled, changed.Select(p => p.HasFillContent));
            Assert.All(changed.Where(p => p.HasFillContent), p => Assert.Equal(ink, p.FillColor));
            foreach (var p in changed.Where(p => p.ImportedPolylineStroke != null))
                Assert.Equal(ink, p.ImportedPolylineStroke!.ResolveFill(p.ImportedPolylineStroke.Start, p.Color));
        }
    }

    [Fact]
    public void DefaultPenIsNearestIndexedColorAndDraftToolsKeepTheirExactAccent()
    {
        static int Distance(uint rgb)
        {
            int r = (int)(rgb >> 16 & 255) - 169, g = (int)(rgb >> 8 & 255) - 77, b = (int)(rgb & 255) - 69;
            return r*r + g*g + b*b;
        }
        Assert.Equal(15, Enumerable.Range(1, AciPalette.MaxIndex).MinBy(i => Distance(AciPalette.GetRgb(i))));
        Assert.Equal(0xff994c4cu, new AnnotSpec().Color);
        foreach (var tool in DraftingSymbols.Tools)
        {
            var layout = DraftingSymbols.At(tool, new(240, 300));
            var parts = DraftingSymbols.Build(layout, Measure);
            Assert.All(parts, p => Assert.Equal(p.Type == "text" ? 0xff172433u : 0xffa94d45u, p.Color));
            parts[0].Color = 0xff123456u;
            Assert.Equal(0xff123456u, DraftingSymbols.Build(layout, Measure, parts)[0].Color);
        }
    }

    [Fact]
    public void ExistingToolbarPreferencesSurviveTheAdditionalRightDock()
    {
        var original = ToolbarLayout.Defaults();
        original.Bars.RemoveAll(b => b.Id == "Drafting");
        original.Bars.Single(b => b.Id == "Annotations").Visible = false;
        var next = ToolbarLayout.Normalize(original);
        Assert.False(next.Bars.Single(b => b.Id == "Annotations").Visible);
        var draft = next.Bars.Single(b => b.Id == "Drafting");
        Assert.True(draft.Visible);
        Assert.Equal(ToolbarDock.Right, draft.Dock);
        Assert.NotEqual(next.Bars.Single(b => b.Id == "Annotations").Row, draft.Row);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CategoriesBalanceAcrossTwoStripsWithoutSplittingOrAddingALine(bool vertical)
    {
        var sizes = new double[] { 192, 92, 117, 117, 117, 67, 117 }
            .Select(n => vertical ? (30d,n) : (n,30d)).ToArray();
        var one = ToolbarFlowLayout.Pack(sizes, 999, 4, vertical, balancePair: true);
        var pair = ToolbarFlowLayout.Pack(sizes, 556, 4, vertical, balancePair: true);
        var narrow = ToolbarFlowLayout.Pack(sizes, 275, 4, vertical, balancePair: true);
        double Across(PdfRect r) => vertical ? r.X : r.Y;
        Assert.Single(one.Slots.Select(Across).Distinct());
        Assert.Equal(new[] { 0d,0,0,34,34,34,34 }, pair.Slots.Select(Across));
        Assert.Equal(430, vertical ? pair.Height : pair.Width, 6);
        Assert.Equal(ToolbarFlowLayout.Pack(sizes,275,4,vertical).Slots,narrow.Slots);
    }

    [Fact]
    public void AllSymbolsSurviveClipboardTranslationAndHaveSeparateGroupIds()
    {
        Assert.Equal(29, DraftingSymbols.Tools.Select(t => t.Key).Distinct().Count());
        Assert.Equal(28, DraftingSymbols.ToolbarTools.Count());
        Assert.DoesNotContain(DraftingSymbols.ToolbarTools, t => t.Kind == DraftKind.MultilineLevel);
        Assert.Equal(16, DraftingSymbols.Tools.Count(t => t.Variable));
        foreach (var tool in DraftingSymbols.Tools)
        {
            Assert.Same(tool, DraftingSymbols.Find(tool.Key));
            var layout = DraftingSymbols.At(tool, new(240, 300), turn: -90);
            var parts = DraftingSymbols.Build(layout, Measure);
            var copied = AnnotationClipboard.CreateCopies(AnnotationClipboard.Encode(parts), 18, -27, DateTime.Now);
            Assert.NotEqual(parts[0].GroupId, copied[0].GroupId);
            Assert.Single(copied.Select(p => p.GroupId).Distinct());
            var result = Assert.IsType<DraftLayout>(DraftingSymbols.Read(copied));
            Near(layout.Start.Offset(18, -27), result.Start);
            Near(layout.End.Offset(18, -27), result.End);
            Assert.Equal(layout.Values, result.Values);
            var rebuilt = DraftingSymbols.Build(result.WithLength(result.Length * 1.4), Measure, copied);
            Assert.Equal(copied.Select(p => p.Id), rebuilt.Select(p => p.Id));
            Assert.Equal(result.Length * 1.4, DraftingSymbols.Read(rebuilt)!.Length, 6);
        }
    }

    [Theory]
    [InlineData(DraftKind.Section)]
    [InlineData(DraftKind.Break)]
    [InlineData(DraftKind.Symmetry)]
    public void StretchKeepsEndMarksAndTheCenteredBreakAtPaperSize(DraftKind kind)
    {
        var layout = DraftingSymbols.At(Tool(kind), new(100, 50), new(220, 210));
        var a = DraftingSymbols.Build(layout, Measure);
        var b = DraftingSymbols.Build(layout.WithLength(400), Measure, a);
        if (kind == DraftKind.Section)
        {
            Near(a[0].Pts[0], b[0].Pts[0]);
            Near(a[2].Pts[0].Offset(120, 160), b[2].Pts[0]);
            var changed = DraftingSymbols.Build(layout with { Values = ["7"] }, Measure, a);
            Assert.Equal(2, changed.Count(p => p.Text == "7"));
        }
        else if (kind == DraftKind.Break)
        {
            for (int i = 1; i < 5; i++) Near(a[0].Pts[i].Offset(60, 80), b[0].Pts[i]);
            Near(b[0].Pts[^1], b[1].Pts[0]);
        }
        else
        {
            Near(a[1].Pts[0], b[1].Pts[0]);
            Near(a[4].Pts[1].Offset(120, 160), b[4].Pts[1]);
        }
        Assert.Throws<ArgumentException>(() => DraftingSymbols.Build(layout.WithLength(Mm), Measure));
    }

    [Theory]
    [InlineData(DraftKind.Title)]
    [InlineData(DraftKind.SheetTitle)]
    [InlineData(DraftKind.SectionIndex)]
    public void HorizontalTitlesStayOnTheirGripsWhenRotated(DraftKind kind)
    {
        var model = DraftingSymbols.At(Tool(kind), new(160, 160), new(200, 40), 90);
        Near(new(160, 40), model.End);
        var drag = DraftingSymbols.Constrain(model with { Start = new(310, 250) }, moveStart: true);
        Near(model.End, drag.End);
        Near(new(160, 250), drag.Start);
        Near(drag.End, DraftingSymbols.Read(DraftingSymbols.Build(drag, Measure))!.End);
    }

    [Theory]
    [InlineData(DraftKind.SiteEntrance, 60)]
    [InlineData(DraftKind.BuildingEntrance, 120)]
    public void EntranceTipAndCaptionFollowTheSameBase(DraftKind kind, double apex)
    {
        var model = DraftingSymbols.At(Tool(kind), new(130, 175));
        var original = DraftingSymbols.Build(model, Measure);
        Assert.Equal(new[] { "polygon", "text" }, original.Select(p => p.Type));
        Assert.True(original[0].HasFillContent);
        Assert.Equal(model.Tool.Name, original[1].Text);
        Assert.Equal(10, original[1].FontSize, 6);
        Assert.Equal(model.Start.X, (original[1].Pts[0].X + original[1].Pts[1].X)/2, 6);
        Assert.True(original[1].Pts[0].Y > original[0].Pts[1].Y);
        foreach (double direction in new[] { 0, 40, 90, 150, 180, -75, -270 })
        {
            var custom = model.WithScale(1.25) with { DirectionAngle = direction, Values = ["东门"] };
            var parts = DraftingSymbols.Build(custom, Measure, original);
            Assert.Equal(original.Select(a => a.Id), parts.Select(a => a.Id));
            Assert.Equal(direction, DraftingSymbols.Read(parts)!.DirectionAngle);
            Near(model.Start, parts[0].Pts[0]);
            double half = 10 * Mm / Math.Sqrt(3);
            double height = half / Math.Tan(apex * Math.PI/360);
            Near(AnnotationPlacement.Rotate(model.Start.Offset(half,height),model.Start,direction), parts[0].Pts[1]);
            Near(AnnotationPlacement.Rotate(model.Start.Offset(-half,height),model.Start,direction), parts[0].Pts[2]);
            Assert.Equal(12.5, parts[1].FontSize, 6);
            Assert.InRange(parts[1].Rotation, -90, 90);
            Assert.Equal("东门", parts[1].Text);
        }
        Assert.Throws<ArgumentException>(() => DraftingSymbols.Build(model with { Values = ["东门\n西门"] }, Measure));
    }

    [Fact]
    public void GridLineStartsOnBubbleAndStretchesIndependentlyOfLabel()
    {
        var start = new PdfPoint(125,100);
        var model = DraftingSymbols.At(Tool(DraftKind.GridAxis), start);
        var parts = DraftingSymbols.Build(model, Measure);
        Assert.Equal(new[] { "ellipse", "line", "text" }, parts.Select(a => a.Type));
        Near(start.Offset(0,-5*Mm),parts[1].Pts[0]);
        Near(start.Offset(0,-18*Mm),parts[1].Pts[1]);
        Assert.Equal("1",parts[2].Text);
        var target = start.Offset(18*Mm,24*Mm);
        var diagonal = DraftingSymbols.At(model.Tool,start,target) with { Values = ["A-1"] };
        var moved = DraftingSymbols.Build(diagonal,Measure,parts);
        Assert.Equal(parts[0].Pts,moved[0].Pts);
        Near(start.Offset(3*Mm,4*Mm), moved[1].Pts[0]);
        Near(target,moved[1].Pts[1]);
        Assert.Equal(0,moved[2].Rotation);
        Assert.Equal("A-1",DraftingSymbols.Read(moved)!.Values.Single());
        Assert.Throws<ArgumentException>(() => DraftingSymbols.Build(diagonal.WithLength(5*Mm),Measure));
    }

    [Theory]
    [InlineData(DraftKind.SiteEntrance)]
    [InlineData(DraftKind.BuildingEntrance)]
    [InlineData(DraftKind.GridAxis)]
    [InlineData(DraftKind.Elevations)]
    [InlineData(DraftKind.SingleFireDoor)]
    [InlineData(DraftKind.DoubleFireDoor)]
    public void RotationKeepsAnchorSpanAndIdsOnRotatedPages(DraftKind kind)
    {
        foreach (int turn in new[] { 0, -90, -180, -270 })
        {
            var model = DraftingSymbols.At(Tool(kind), new(212,316), turn: turn);
            Assert.True(model.Tool.Rotatable);
            Assert.Equal(0, model.FacingDegrees, 6);
            var original = DraftingSymbols.Build(model, Measure);
            foreach (double degrees in new[] { 25.75, -90, 135, 245.125, 360 })
            {
                var layout = model.WithFacing(degrees);
                var parts = DraftingSymbols.Build(layout, Measure, original);
                Assert.Equal(original.Select(p => p.Id), parts.Select(p => p.Id));
                var saved = DraftingSymbols.Read(AnnotationClipboard.Decode(AnnotationClipboard.Encode(parts)).Items)!;
                Assert.Equal(0, Math.IEEERemainder(degrees-saved.FacingDegrees,360), 6);
                Near(model.Start, saved.Start);
                Assert.Equal(model.Length,saved.Length,6);
                if (kind is DraftKind.GridAxis or DraftKind.Elevations)
                    Assert.All(parts.Where(p => p.Type == "text"), p => Assert.Equal(turn,p.Rotation,6));
                if (model.Tool.Variable)
                    Near(AnnotationPlacement.Rotate(model.End, model.Start, degrees), saved.End);
                var reset = DraftingSymbols.Build(saved.WithFacing(0),Measure,parts);
                for (int n=0;n<reset.Count;n++)
                    for(int i=0;i<reset[n].Pts.Count;i++) Near(original[n].Pts[i],reset[n].Pts[i]);
            }
        }
    }

    [Fact]
    public void RotatingAnInteriorIndexTakesItsBlanksAndAllCurveControlsWithIt()
    {
        var model = DraftingSymbols.At(Tool(DraftKind.Elevations), new(200,200)) with { Values = ["A", "", "C", ""] };
        var initial = DraftingSymbols.Build(model, Measure);
        var rotated = DraftingSymbols.Build(model.WithFacing(37.5),Measure,initial);
        Assert.Equal(initial[0].Pts,rotated[0].Pts);
        for (int i=1;i<rotated.Count;i++)
        {
            var a = initial[i];
            var b = rotated[i];
            if (a.Type == "text")
            {
                PdfPoint Center(AnnotSpec p) => new((p.Pts[0].X+p.Pts[1].X)/2,(p.Pts[0].Y+p.Pts[1].Y)/2);
                Near(AnnotationPlacement.Rotate(Center(a),model.Start,37.5),Center(b));
                Assert.Equal(a.Text,b.Text);
                continue;
            }
            for (int j=0;j<a.Pts.Count;j++) Near(AnnotationPlacement.Rotate(a.Pts[j],model.Start,37.5),b.Pts[j]);
            if (a.Type != "polygon") continue;
            Assert.Equal(a.HasFillContent,b.HasFillContent);
            Near(AnnotationPlacement.Rotate(a.CurveSegments![0].Control1,model.Start,37.5),b.CurveSegments![0].Control1);
            Near(AnnotationPlacement.Rotate(a.CurveSegments[0].Control2,model.Start,37.5),b.CurveSegments[0].Control2);
        }
    }

    [Theory]
    [InlineData(DraftKind.SingleFireDoor, 1, "FM甲1124")]
    [InlineData(DraftKind.DoubleFireDoor, 2, "FM甲1524")]
    public void DoorLeavesAndQuarterCirclesMeetAtTheCorrectJambOrMidpoint(DraftKind kind,int count,string caption)
    {
        var model = DraftingSymbols.At(Tool(kind),new(112,124));
        var original = DraftingSymbols.Build(model,Measure);
        Assert.Equal(2*count+1,original.Count);
        Assert.Equal(caption,original[^1].Text);
        Assert.All(original.Take(2*count),part => Assert.Equal(.3*Mm,part.Thickness,6));
        var scaled = DraftingSymbols.Build(model.WithScale(1.5),Measure,original);
        Assert.All(scaled.Take(2*count),part => Assert.Equal(.45*Mm,part.Thickness,6));
        var previous = DraftingSymbols.Build(model,Measure);
        previous[0].Thickness = .13*Mm;
        var resized = DraftingSymbols.Build(model.WithLength(24*Mm),Measure,previous);
        Assert.Equal(.13*Mm,resized[0].Thickness,6);
        foreach (var angle in new[] { 0d, 48, 170, -90 })
        {
            var layout = model.WithLength(24*Mm).WithFacing(angle) with { Values = ["FM乙1221"] };
            var parts = DraftingSymbols.Build(layout,Measure,original);
            Assert.Equal(original.Select(p => p.Id),parts.Select(p => p.Id));
            Assert.Equal("FM乙1221",parts[^1].Text);
            Assert.InRange(parts[^1].Rotation,-90,90);
            for (int i=0;i<count;i++)
            {
                var leaf = parts[i*2];
                var arc = parts[i*2+1];
                Assert.Equal("polygon",leaf.Type);
                Assert.False(leaf.HasFillContent);
                Assert.Equal("polyline",arc.Type);
                Assert.Equal(2,arc.CurveSegments!.Count);
                Assert.True(AnnotationCurveGeometry.IsValid(arc));
                Near(leaf.Pts[2],arc.Pts[0]);
                Near(AnnotationPlacement.Rotate(model.Start.Offset(24*Mm/count,0),model.Start,angle),arc.Pts[^1]);
                foreach (var point in AnnotationCurveGeometry.Sample(arc))
                {
                    var p = leaf.Pts[3];
                    double r = Math.Sqrt(Math.Pow(point.X-p.X,2)+Math.Pow(point.Y-p.Y,2));
                    Assert.InRange(Math.Abs(r-(24.0/count-.5)*Mm),0,.002);
                }
            }
        }
    }

    [Fact]
    public void AccessibilitySignKeepsTheRingOpenAndScalesItsCurves()
    {
        var model = DraftingSymbols.At(Tool(DraftKind.Accessibility),new(80,120));
        var parts = DraftingSymbols.Build(model,Measure);
        Assert.Equal(new[] { "ellipse", "ellipse", "polygon", "polygon" },parts.Select(p => p.Type));
        Assert.False(parts[0].HasFillContent);
        Assert.Equal(16*Mm,parts[0].Pts[1].X-parts[0].Pts[0].X+parts[0].Thickness,6);
        Assert.All(parts.Skip(1), part => Assert.True(part.HasFillContent));
        Assert.All(parts.Skip(2), part => Assert.True(AnnotationCurveGeometry.IsValid(part)));
        var scaled = DraftingSymbols.Build(model.WithScale(2),Measure,parts);
        Assert.Equal(parts.Select(a => a.Id), scaled.Select(a => a.Id));
        Assert.Equal(2*parts[0].Thickness, scaled[0].Thickness, 6);
        for (int i=2; i<4; i++)
        {
            var p = parts[i].CurveSegments![0].Control1;
            Near(new(2*p.X-80,2*p.Y-120), scaled[i].CurveSegments![0].Control1);
        }
    }

    [Fact]
    public void InteriorElevationFieldsCanBeClearedAndRestoredInAllSixteenCombinations()
    {
        var model = DraftingSymbols.At(Tool(DraftKind.Elevations), new(140, 80), turn: -90);
        var initial = DraftingSymbols.Build(model, Measure);
        for (int mask = 0; mask < 16; ++mask)
        {
            var values = model.Values.Select((v, i) => (mask & (1 << i)) != 0 ? v : "  ").ToArray();
            var blank = DraftingSymbols.Build(model with { Values = values }, Measure, initial);
            var copy = AnnotationClipboard.CreateCopies(AnnotationClipboard.Encode(blank), 0, 0, DateTime.Now);
            var saved = DraftingSymbols.Read(copy)!;
            for (int i = 0; i < 4; ++i)
            {
                var wedge = copy[3 + i * 2];
                var label = copy[4 + i * 2];
                bool filled = (mask & (1 << i)) != 0;
                Assert.Equal(filled, wedge.HasFillContent);
                Assert.Equal(initial[3 + i * 2].Pts, wedge.Pts);
                Assert.Equal(initial[3 + i * 2].CurveSegments, wedge.CurveSegments);
                Assert.Equal(values[i].Trim(), saved.Values[i]);
                if (!filled)
                {
                    Assert.Empty(label.Text!);
                    Assert.False(label.TextFrame);
                    Assert.False(label.TextOutline?.Count > 0);
                }
            }
            var full = DraftingSymbols.Build(saved with { Values = model.Values }, Measure, copy);
            Assert.Equal(copy.Select(p => p.Id), full.Select(p => p.Id));
            Assert.Equal(4, full.Count(a => a.Type == "polygon" && a.HasFillContent));
            Assert.Equal(model.Values, DraftingSymbols.Read(full)!.Values);
        }
        var level = DraftingSymbols.At(Tool(DraftKind.Level), default);
        Assert.Throws<ArgumentException>(() => DraftingSymbols.Build(level with { Values = [" "] }, Measure));
    }

    [Fact]
    public void ClearingOversizedInteriorLabelsSkipsGlyphMeasurementAndKeepsTheirSize()
    {
        var model = DraftingSymbols.At(Tool(DraftKind.Elevations), default);
        var original = DraftingSymbols.Build(model, Measure);
        foreach (var label in original.Where(a => a.Type == "text")) label.FontSize = 36;
        var empty = DraftingSymbols.Build(model with { Values = ["", " ", "", ""] }, _ => false, original);
        Assert.Equal(original.Select(p => p.Id), empty.Select(p => p.Id));
        Assert.All(empty.Where(a => a.Type == "text"), a =>
        {
            Assert.Equal(36, a.FontSize);
            Assert.Empty(a.Text!);
            Assert.True(a.TextBoxWidth <= 4.5 * Mm);
        });
        Assert.All(empty.Where(a => a.Type == "polygon"), a => Assert.False(a.HasFillContent));
    }

    [Fact]
    public void InteriorCornersAreTangentToTheInscribedCircleAtBothEnds()
    {
        var model = DraftingSymbols.At(Tool(DraftKind.Elevations), default);
        var parts = DraftingSymbols.Build(model, Measure);
        Assert.Equal(new[] { "A", "B", "C", "D" }, parts.Where(a => a.Type == "text").Select(a => a.Text));
        var corners = parts.Where(p => p.Type == "polygon").ToArray();
        Assert.Equal(4, corners.Length);
        foreach (var corner in corners)
        {
            Assert.True(corner.HasFillContent && AnnotationCurveGeometry.IsValid(corner));
            var curve = AnnotationCurveGeometry.Curves(corner)[0];
            foreach (double t in new[] { 0d, .25, .5, .75, 1 })
            {
                var q = AnnotationCurveGeometry.PointAt(curve, t);
                Assert.InRange(Math.Sqrt(q.X*q.X + q.Y*q.Y) / Mm, 5.999, 6.002);
            }
            Assert.Contains(parts.Where(p => p.Type == "line").SelectMany(p => p.Pts),
                q => Math.Abs(q.X - corner.Pts[0].X) + Math.Abs(q.Y - corner.Pts[0].Y) < 1e-6);
        }
    }

    [Theory]
    [InlineData(DraftKind.HalfArrow)]
    [InlineData(DraftKind.FullArrow)]
    public void ArrowTipAndHeadSizeFollowFirstPickAndLabelsRemainReadable(DraftKind kind)
    {
        var left = DraftingSymbols.At(Tool(kind), new(0, 100), new(200, 100));
        var a = DraftingSymbols.Build(left, Measure);
        var b = DraftingSymbols.Build(left with { Start = new(400, 100), End = new(0, 100) }, Measure, a);
        Assert.Equal(new[] { "line", "text", "text" }, a.Select(p => p.Type));
        Assert.Equal(kind == DraftKind.HalfArrow ? ArrowStyles.Half : ArrowStyles.Full, a[0].ArrowTail);
        static List<PdfPoint> Head(AnnotSpec line) =>
            line.ImportedPolylineStroke!.Start.Shape(line.Pts.AsEnumerable().Reverse().ToList(), line.Thickness);
        var head = Head(a[0]);
        var reverse = Head(b[0]);
        Near(left.Start, head[0]);
        Near(new(400, 100), reverse[0]);
        Assert.Equal(4 * Mm, head[1].X, 6);
        Assert.Equal(4 * Mm, 400 - reverse[1].X, 6);
        Assert.Equal(100 - .56 * Mm, reverse.Min(p => p.Y), 6);
        Assert.Equal(kind == DraftKind.FullArrow ? 100 + .56 * Mm : 100, reverse.Max(p => p.Y), 6);
        Assert.Equal(0, b[1].Rotation, 6);
        Assert.True(b[1].Pts[1].Y < 100 && b[2].Pts[0].Y > 100);
        foreach (var text in b.Skip(1)) Assert.Equal(200, (text.Pts[0].X + text.Pts[1].X) / 2, 6);
        var angled = DraftingSymbols.Build(left with { End = new(-150, -50) }, Measure);
        Assert.Equal(45, angled[1].Rotation, 6);
    }

    [Theory]
    [InlineData(DraftKind.ArrowNote, ArrowStyles.Full)]
    [InlineData(DraftKind.DotNote, ArrowStyles.FilledCircle)]
    public void NoteMarkerBelongsToTheThreePointPolyline(DraftKind kind, ArrowStyles style)
    {
        var model = DraftingSymbols.At(Tool(kind), new(190, 110), new(40, 70));
        var items = DraftingSymbols.Build(model, Measure);
        Assert.Equal(new[] { "polyline", "text", "text" }, items.Select(p => p.Type));
        Assert.Equal(style, items[0].ArrowTail);
        Assert.Equal(3, items[0].Pts.Count);
        Near(model.Start, items[0].Pts[0]);
        Near(model.End, items[0].Pts[2]);
        Assert.Equal(model.End.Y, items[0].Pts[1].Y, 6);
        Assert.Equal(0, items[1].TextAlignment);
        var copy = AnnotationClipboard.CreateCopies(AnnotationClipboard.Encode(items), 11, 19, DateTime.Now);
        Assert.Equal(items[0].ImportedPolylineStroke!.Start, copy[0].ImportedPolylineStroke!.Start);
        var marker = copy[0].ImportedPolylineStroke!.Start.Shape(copy[0].Pts.AsEnumerable().Reverse().ToList(), copy[0].Thickness);
        if (kind == DraftKind.DotNote) Near(copy[0].Pts[0].Offset(.55 * Mm, 0), marker[0]);
        else Near(copy[0].Pts[0], marker[0]);
    }

    [Fact]
    public void CenteredLevelsHaveOneTriangleAndOneCenteredLabel()
    {
        var layout = DraftingSymbols.At(Tool(DraftKind.CenterLevel), new(110, 90));
        var a = DraftingSymbols.Build(layout, Measure);
        var b = DraftingSymbols.Build(layout with { Tool = Tool(DraftKind.SolidCenterLevel) }, Measure, a);
        Assert.Equal(new[] { "polygon", "text" }, a.Select(x => x.Type));
        Assert.Equal(3, a[0].Pts.Count);
        Near(layout.Start, a[0].Pts[0]);
        Assert.False(a[0].HasFillContent);
        Assert.Equal(a[0].Pts, b[0].Pts);
        Assert.Equal(a.Select(x => x.Id), b.Select(x => x.Id));
        Assert.Equal(FillStyles.Solid, b[0].FillStyle);
        Assert.Equal(b[0].Color, b[0].FillColor);
        Assert.Equal(layout.Start.X, (b[1].Pts[0].X + b[1].Pts[1].X)/2, 6);
        Assert.Equal(DraftKind.SolidCenterLevel, DraftingSymbols.Read(b)!.Tool.Kind);
    }

    [Fact]
    public void ScalingUpdatesEveryLabelAndRoundsVariableLengthsOnlyWhenRequested()
    {
        foreach (var tool in DraftingSymbols.Tools)
        {
            var model = DraftingSymbols.At(tool, new(300, 300), turn:90);
            var a = DraftingSymbols.Build(model, Measure);
            var atDouble = model.WithScale(2);
            var b = DraftingSymbols.Build(atDouble, Measure, a);
            Near(model.Start, atDouble.Start);
            Assert.Equal(Math.Round(2*model.Length/Mm, MidpointRounding.AwayFromZero), atDouble.Length/Mm, 6);
            Assert.Equal(a.Select(x => x.Id), b.Select(x => x.Id));
            foreach (var first in a.Where(s => s.Type == "text"))
            {
                var second = b.Single(s => s.Id == first.Id);
                Assert.Equal(first.Text, second.Text);
                Assert.Equal(2 * first.FontSize, second.FontSize, 5);
            }
        }
    }

    [Fact]
    public void FractionalLegacyDistanceUsesUnroundedValueForScalingAndKeepsTheFixedGrip()
    {
        var model = DraftingSymbols.At(Tool(DraftKind.Offset), new(40, 100), new(90, 60))
            .WithLength(10.66163398*Mm);
        var old = DraftingSymbols.Build(model, Measure);
        Assert.Equal(11, model.Millimetres);
        var label = old.Single(a => a.Type == "text");
        label.FontSize = 9;
        label.TextRuns = [new(0, 2, "SimHei", 11)];
        var next = model.WithScale(2);
        Assert.Equal(21, next.Length/Mm, 6);
        var scaled = DraftingSymbols.Build(next, Measure, old).Single(a => a.Type == "text");
        Assert.Equal(18, scaled.FontSize, 6);
        Assert.Equal(22, scaled.TextRuns![0].FontSize, 6);
        Near(model.End, DraftingSymbols.SnapLength(model, true).End);
        Near(model.End, model.WithScale(1).End);
        var dot = DraftingSymbols.At(Tool(DraftKind.DotNote), new(5,5)).WithLength(39.38388197*Mm);
        Assert.Equal(39, DraftingSymbols.SnapLength(dot).Length/Mm, 6);
        Assert.Equal(79, dot.WithScale(2).Length/Mm, 6);
    }

    [Theory]
    [InlineData(DraftKind.Level)]
    [InlineData(DraftKind.Outdoor)]
    [InlineData(DraftKind.Slab)]
    [InlineData(DraftKind.Offset)]
    [InlineData(DraftKind.CenterLevel)]
    [InlineData(DraftKind.SolidCenterLevel)]
    [InlineData(DraftKind.Spot)]
    public void NewLevelsUseLargerGeometryAtOneHundredPercentWithoutChangingLegacyEdits(DraftKind kind)
    {
        var model = DraftingSymbols.At(Tool(kind), new(100, 100), turn: 90);
        Assert.Equal(1, model.Scale);
        Assert.True(model.EnlargedLevel);
        Assert.Equal(8, DraftingSymbols.Tools.Count(t => t.IsLevel));
        var old = model with { EnlargedLevel = false };
        if (model.Tool.Variable) old = old.WithLength(model.Length / 1.2);
        var legacy = DraftingSymbols.Build(old, Measure);
        var current = DraftingSymbols.Build(model, Measure);
        for (int i = 0; i < current.Count; ++i)
        {
            Assert.Equal(legacy[i].Thickness * 1.2, current[i].Thickness, 6);
            if (current[i].Type == "text")
            {
                Assert.Equal("Microsoft YaHei", current[i].FontFamily);
                Assert.Equal(10, current[i].FontSize, 6);
                Assert.Equal(1, current[i].TextWrapLineScale);
                continue;
            }
            // The rule is fitted to the new 10 pt text. Only the marker itself scales geometrically.
            if (i != 0) continue;
            for (int j = 0; j < current[i].Pts.Count; ++j)
            {
                var p = legacy[i].Pts[j];
                Near(model.Start.Offset((p.X - model.Start.X) * 1.2, (p.Y - model.Start.Y) * 1.2), current[i].Pts[j]);
            }
        }
        foreach (var parts in new[] { legacy, current })
        {
            var copied = AnnotationClipboard.CreateCopies(AnnotationClipboard.Encode(parts), 0, 0, DateTime.Now);
            var saved = DraftingSymbols.Read(copied)!;
            Assert.Equal(1, saved.Scale);
            Assert.Equal(parts == current, saved.EnlargedLevel);
            var edited = DraftingSymbols.Build(saved with { Values = ["15.480"] }, Measure, copied);
            Assert.Equal(parts[0].Pts, edited[0].Pts);
            Assert.Equal(parts[0].Thickness, edited[0].Thickness, 6);
            Assert.Equal(parts.Single(p => p.Type == "text").FontSize, edited.Single(p => p.Type == "text").FontSize, 6);
        }
    }

    [Theory]
    [InlineData(DraftKind.Level)]
    [InlineData(DraftKind.MultilineLevel)]
    [InlineData(DraftKind.Slab)]
    [InlineData(DraftKind.Outdoor)]
    public void LevelRowsAlignDecimalsAndKeepTheRuleClearOfNotes(DraftKind kind)
    {
        static bool WithMarker(AnnotSpec a)
        {
            Measure(a);
            // A small contour at each decimal makes its aligned location observable.
            int dot = a.Text!.IndexOf('.');
            a.TextOutline = [[new(dot * .55, 0), new(dot * .55, .1), new(dot * .55 + .1, 0)]];
            return true;
        }
        var model = DraftingSymbols.At(Tool(kind), new(100, 120));
        var initial = DraftingSymbols.Build(model, WithMarker);
        var multiline = model with { Values = ["+106.250\r\n16.100（结）\r-2.350（底）"] };
        var parts = DraftingSymbols.Build(multiline, WithMarker, initial);
        Assert.Equal(initial.Select(x => x.Id), parts.Select(x => x.Id));
        var saved = DraftingSymbols.Read(parts)!;
        Assert.Equal("+106.250\n16.100（结）\n-2.350（底）", saved.Values[0]);
        Near(model.Start, saved.Start);
        var label = parts.Single(p => p.Type == "text");
        var contours = label.TextOutline!;
        Assert.Equal(3, contours.Count);
        Assert.All(contours, c => Assert.Equal(contours[0][0].X, c[0].X, 6));
        Assert.True(contours[0][0].Y < contours[1][0].Y && contours[1][0].Y < contours[2][0].Y);
        Assert.Equal(1, contours[1][0].Y - contours[0][0].Y, 6);
        Assert.Equal(1, contours[2][0].Y - contours[1][0].Y, 6);
        Assert.True(parts[^1].Pts[1].X < label.Pts[1].X);
        var numeric = DraftingSymbols.Build(saved with { Values = ["+106.250\n16.100\n-2.350"] }, WithMarker, parts);
        Near(parts[^1].Pts[1], numeric[^1].Pts[1]);
        Assert.True(numeric[^2].TextBoxWidth < label.TextBoxWidth);
        var single = DraftingSymbols.Build(saved with { Values = ["16.250"] }, WithMarker, parts);
        Assert.True(single[^2].TextBoxHeight < label.TextBoxHeight);
        Assert.Equal(initial.Select(x => x.Id), single.Select(x => x.Id));
        Near(model.Start, DraftingSymbols.Read(single)!.Start);
    }

    [Theory]
    [InlineData("30.374", 0)]
    [InlineData("16.250\n16.100（结）", 0)]
    [InlineData("+106.250\n16.100（结）\n-2.350（底）", -90)]
    public void ArchitecturalSlabAndOutdoorLevelsShareExactlyTheSameLabelAndRule(string value, int turn)
    {
        List<AnnotSpec> Make(DraftKind kind) => DraftingSymbols.Build(
            DraftingSymbols.At(Tool(kind), new(90, 130), turn: turn) with { Values = [value] }, Measure);
        var regular = Make(DraftKind.Level);
        var slab = Make(DraftKind.Slab);
        var outdoor = Make(DraftKind.Outdoor);
        Assert.Equal(regular[0].Pts, slab[0].Pts);
        Assert.Equal(regular.Count + 1, slab.Count);
        Assert.Equal("line", slab[1].Type);
        Assert.True(outdoor[0].HasFillContent);
        Assert.False(regular[0].HasFillContent);
        foreach (var parts in new[] { slab, outdoor })
        {
            Assert.Equal(regular[^2].Pts, parts[^2].Pts);
            Assert.Equal(regular[^1].Pts, parts[^1].Pts);
            Assert.Equal(regular[^2].Text, parts[^2].Text);
            Assert.Equal(10, parts[^2].FontSize, 6);
            Assert.Equal("Microsoft YaHei", parts[^2].FontFamily);
        }
    }

    [Fact]
    public void PriorLevelTextKeepsItsOwnTypefaceSizeAndSpacingDuringEdits()
    {
        var model = DraftingSymbols.At(Tool(DraftKind.Level), new(80,90));
        var old = DraftingSymbols.Build(model, Measure);
        old[1].FontFamily = "SimHei";
        old[1].TextWrapLineScale = 0;
        old[1].FontSize = 11.9;
        var edited = DraftingSymbols.Build(DraftingSymbols.Read(old)! with { Values = ["16.100\n15.950"] }, Measure, old);
        Assert.Equal(11.9, edited[1].FontSize, 6);
        Assert.Equal("SimHei", edited[1].FontFamily);
        Assert.Equal(0, edited[1].TextWrapLineScale);
    }

    [Fact]
    public void MultilineElevationRetainsBothRowsWhenCopiedRotatedAndResized()
    {
        var model = DraftingSymbols.At(Tool(DraftKind.MultilineLevel), new(50,70), turn: -90);
        Assert.Equal("16.250\n16.100（结）", model.Values[0]);
        var a = DraftingSymbols.Build(model, Measure);
        Assert.Equal(10, a[1].FontSize, 6);
        var b = AnnotationClipboard.CreateCopies(AnnotationClipboard.Encode(a), 10, 30, DateTime.Now);
        var copied = DraftingSymbols.Read(b)!;
        var scaled = DraftingSymbols.Build(copied.WithScale(1.5), Measure, b);
        Assert.Equal(model.Values, DraftingSymbols.Read(scaled)!.Values);
        Assert.Equal(1.5 * a[1].TextBoxHeight, scaled[1].TextBoxHeight, 5);
        Assert.Equal(1.5 * (a[2].Pts[1].Y - model.Start.Y), scaled[2].Pts[1].Y - copied.Start.Y, 5);
        Near(new(60,100), DraftingSymbols.Read(scaled)!.Start);
    }

    [Fact]
    public void OffsetLevelKeepsThePickedSpanAndManualScaleUsesItsNewBaseline()
    {
        var start = new PdfPoint(80, 150);
        var end = start.Offset(12 * Mm, -9 * Mm);
        var model = DraftingSymbols.SnapLength(DraftingSymbols.At(Tool(DraftKind.Offset), start, end));
        Near(end, model.End);
        Assert.Equal(15, model.Millimetres);
        var parts = DraftingSymbols.Build(model, Measure);
        var changed = DraftingSymbols.Build(model.WithScale(2), Measure, parts);
        Assert.Equal(30, DraftingSymbols.Read(changed)!.Millimetres);
        Assert.Equal(20, changed.Single(p => p.Type == "text").FontSize, 6);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(50)]
    [InlineData(100)]
    [InlineData(200)]
    [InlineData(500)]
    [InlineData(1000)]
    public void ManualPercentageScalesEachSymbolAndItsLabels(double percent)
    {
        double scale = percent / 100;
        foreach (var tool in DraftingSymbols.Tools)
        {
            var sizes = DraftingSymbols.Build(DraftingSymbols.At(tool, default), Measure);
            var model = DraftingSymbols.At(tool, default, scale:scale);
            var scaled = DraftingSymbols.Build(model, Measure);
            Assert.Equal(scale, DraftingSymbols.Read(scaled)!.Scale, 8);
            foreach (var label in scaled.Where(a => a.Type == "text"))
            {
                var original = sizes[label.Draft!.Index];
                Assert.Equal(original.FontSize * scale, label.FontSize, 6);
                Assert.Equal(original.TextBoxWidth!.Value * scale, label.TextBoxWidth!.Value, 6);
            }
        }
    }

    [Fact]
    public void NumberedTitleReflowsAndBrokenGroupsFallBackToIndividualAnnotations()
    {
        var model = DraftingSymbols.At(Tool(DraftKind.Detail), new(90, 90));
        var a = DraftingSymbols.Build(model, Measure);
        var b = DraftingSymbols.Build(model with { Values = ["2", "标准层平面布置图", "1:100"] }, Measure, a);
        Assert.Equal("2", b[1].Text);
        Assert.True(b[3].Pts[0].X > a[3].Pts[0].X);
        Assert.Equal(b[2].Pts[1].X, b[3].Pts[0].X, 6);
        Assert.Null(DraftingSymbols.Read(b.Take(b.Count - 1).ToList()));
        b[1].GroupId = null;
        Assert.Null(DraftingSymbols.Read(b));
    }
}
