// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading;
using Xunit;

namespace PdfViewer.Tests;

public sealed class DrawingReviewTests
{
	[Fact]
	public void CrossSheetTintUsesExactIdentityThenUniqueMatchingName()
	{
		PdfLayer[] layers = [new(1,0,"WALL",true,false,false), new(4,0,"WALL",true,false,false),
			new(7,0,"WALL",true,false,false), new(8,0,"wall",true,false,false),new(9,0,"A",true,false,false)];
		var scope = new LayerTintScope(layers,[1,9]);
		Assert.Equal([1,9,4],scope.Resolve(new System.Collections.Generic.HashSet<int>{4,8,9},out var ambiguous));
		Assert.False(ambiguous);
		Assert.Equal([1,9],scope.Resolve(new System.Collections.Generic.HashSet<int>{1,4,7},out ambiguous));
		Assert.False(ambiguous);
		Assert.Equal([1,9],scope.Resolve(new System.Collections.Generic.HashSet<int>{4,7},out ambiguous));
		Assert.True(ambiguous);
		Assert.Equal([1,9],scope.Resolve(null,out ambiguous));
		Assert.True(ambiguous);
	}

	[Fact]
	public void LockedOrUnnamedLayerDoesNotExpandAndCloningPreservesOrigin()
	{
		PdfLayer[] layers = [new(1,0,"WALL",true,true,false), new(2,0,"WALL",true,false,false),
			new(3,0,"",true,false,false), new(4,0,"",true,false,false)];
		Assert.Empty(new LayerTintScope(layers,[1,3]).Candidates);
		var options = new ColorProcessingOptions { LayerSourcePage=3, LayerIndices=[1,3] };
		var clone = options.Clone();
		Assert.Equal(3,clone.LayerSourcePage);
		Assert.NotSame(options.LayerIndices,clone.LayerIndices);
		Assert.Null(new ColorProcessingOptions().LayerSourcePage);
	}

	[Fact]
	public void ZoomKeepsTheCursorFixedInBothDrawings()
	{
		var v = new ReviewView(13,-10,1.5,9,-20);
		var z = v.ZoomAt(2.7,214,-63);
		Assert.Equal(v.World(214,-63).X,z.World(214,-63).X,8);
		Assert.Equal(v.World(214,-63).Y,z.World(214,-63).Y,8);
		Assert.Equal(v.OffsetX,z.OffsetX);
		Assert.Equal(v.OffsetY,z.OffsetY);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void PreviewTransformMatchesNewFrame(bool second)
	{
		var initial = ReviewView.Fit(880,670,612,792);
		var final = initial.Move(73,-19).ZoomAt(3.5,37,-2).Move(-25,10,true);
		var old = initial.Origin(880,670,612,792,second);
		var current = final.Origin(920,740,612,792,second);
		var projection = final.Project(initial,920,740,880,670,second);
		Assert.Equal(current.X,old.X*projection.Ratio+projection.Left,8);
		Assert.Equal(current.Y,old.Y*projection.Ratio+projection.Top,8);
	}

	[Fact]
	public void RegistrationRetainsEarlierAdjustments()
	{
		var v = new ReviewView(20,60,2,8,-12);
		var aligned = v.Align(v.World(20,10),v.World(4,20));
		Assert.Equal(new ReviewView(20,60,2,16,-17),aligned);
		Assert.Equal(v.Origin(500,400,300,200,false),aligned.Origin(500,400,300,200,false));
	}

	[Fact]
	public void RegistrationRejectsPartialDuplicateAndInvalidPairs()
	{
		PdfPoint[] valid=[new(1,0),new(4,7)];
		Assert.False(ReviewRegistration.TryFit(valid[..1],valid[..1],out _));
		Assert.False(ReviewRegistration.TryFit(valid,valid[..1],out _));
		Assert.False(ReviewRegistration.TryFit(valid,[valid[0],valid[0]],out _));
		Assert.False(ReviewRegistration.TryFit([valid[0],valid[0]],valid,out _));
		Assert.False(ReviewRegistration.TryFit(valid,[new(double.NaN,2),new(3,4)],out _));
		Assert.False(ReviewRegistration.TryFit(valid,[new(0,0),new(1e6,1)],out _));
	}

	[Theory]
	[InlineData(0.0,1,2)]
	[InlineData(1.5707963267948966,2,2)]
	[InlineData(-.218,0.5,4)]
	public void RegistrationFitsPaperNotViewport(double angle,double scale,int n)
	{
		var expected = new ReviewRegistration(92,-77,scale,angle);
		PdfPoint[] pts = [new(-412,0),new(-100,35),new(180,246),new(0,-81)];
		var b = pts[..n];
		var a = b.Select(expected.Map).ToArray();
		Assert.True(ReviewRegistration.TryFit(a,b,out var fit));
		Assert.Equal(scale,fit.Scale,9);
		Assert.Equal(angle,fit.Angle,9);
		foreach (var p in pts)
		{
			var original = fit.Unmap(expected.Map(p));
			Assert.Equal(p.X,original.X,8);
			Assert.Equal(p.Y,original.Y,8);
		}
	}

	[Fact]
	public void OverlayTreatsPaperAsTransparentAndDarkensIntersections()
	{
		byte[] white = [255,255,255,255], black = [0,0,0,255];
		var red = new ReviewInk(0xffff0000,100,true);
		var blue = new ReviewInk(0xff0000ff,100,true);
		Assert.Equal(white,ReviewInk.Blend(white,white,red,blue));
		Assert.Equal(black,ReviewInk.Blend(black,black,red,blue));
		Assert.Equal(new byte[]{0,0,255,255},ReviewInk.Blend(black,black,red,blue with {Visible=false}));
		Assert.Equal(new byte[]{255,127,127,255},ReviewInk.Blend(black,black,red with {Opacity=0},blue with {Opacity=50}));
		Assert.Throws<ArgumentException>(()=>ReviewInk.Blend(white,[],red,blue));
		Assert.Throws<OperationCanceledException>(()=>ReviewInk.Blend(white,black,red,blue,new CancellationToken(true)));
	}

	[Fact]
	public void LockedAndReadOnlyLayersRemainUntouched()
	{
		PdfLayer[] layers = [new(7,0,"walls",true,false,false),new(11,1,"beams",true,false,false),
			new(9,0,"locked",true,true,false),new(15,0,"ro",true,false,true),new(14,0,"off",false,false,false)];
		Assert.Equal([7,11],LayerObjectPicker.VisibilityTargets(layers,false));
		Assert.Equal([14],LayerObjectPicker.VisibilityTargets(layers,true));
		Assert.Equal([7],LayerObjectPicker.VisibilityTargets(layers,false,[11]));
		Assert.Empty(LayerObjectPicker.VisibilityTargets(layers,false,[7,11]));
	}

	[Fact]
	public void IsolationRetainsEveryPickedParentAndOnlyHidesUnprotectedNeighbors()
	{
		PdfLayer[] layers = [new(1,0,"A",true,false,false),new(2,0,"B",true,false,false),
			new(3,1,"Detail",true,false,false),new(4,1,"Detail",true,false,false),
			new(5,0,"Outline",true,false,false),new(6,0,"Stamp",true,true,false),
			new(7,0,"Automatic",true,false,true),new(8,0,"Hidden",false,false,false)];
		var first = new LayerObjectHit(layers[2],[1,3],false);
		var second = new LayerObjectHit(layers[2],[2,3],false);
		var merged = first.Merge(second).Merge(first);
		Assert.Equal([1,3,2],merged.Membership);
		Assert.Equal([4,5], LayerObjectPicker.VisibilityTargets(layers,false,merged.Membership));
		Assert.Equal([4], LayerObjectPicker.VisibilityTargets(layers,false,[..merged.Membership,5]));
		Assert.Throws<ArgumentException>(()=>first.Merge(new LayerObjectHit(layers[3],[4],false)));
	}

	[Fact]
	public void PickingSharedLeafKeepsAnUnlockedOccurrenceEditable()
	{
		var leaf = new PdfLayer(8,1,"Leaf",true,false,false);
		var locked = new LayerObjectHit(leaf,[3,8],true);
		var editable = new LayerObjectHit(leaf,[5,8],false);
		Assert.True(locked.Merge(locked).Locked);
		Assert.False(locked.Merge(editable).Locked);
		Assert.False(editable.Merge(locked).Locked);
	}

	[Fact]
	public void UpgradeAddsOneLayerBarWithoutLosingCustomDock()
	{
		var layout = ToolbarLayout.Defaults();
		layout.Bars.RemoveAll(b=>b.Id=="Layers");
		layout.Bars.Single(b=>b.Id=="Drawing").Dock=ToolbarDock.Right;
		var result = ToolbarLayout.Normalize(ToolbarLayout.Normalize(layout));
		Assert.Equal(ToolbarDock.Top,result.Bars.Single(b=>b.Id=="Layers").Dock);
		Assert.Equal(ToolbarDock.Right,result.Bars.Single(b=>b.Id=="Drawing").Dock);
	}
}
