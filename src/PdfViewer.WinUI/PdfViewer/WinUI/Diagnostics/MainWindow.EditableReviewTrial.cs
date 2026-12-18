// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Ellipse = Microsoft.UI.Xaml.Shapes.Ellipse;
using PdfViewer.Annotations;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;
using Windows.Foundation;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	// Fixture-only feasibility experiment. Programmatic handoff and static reference frames,
	// not a replacement for the shipping review window or for actual pointer/keyboard tests.
	private async Task RunEditableReviewTrialAsync(string directory)
	{
		string FileIn(string name) => Path.Combine(directory,name);
		var checks = new List<string>();
		void Check(bool ok, string message)
		{
			RegionCheck(ok,message);
			checks.Add(message);
			File.AppendAllText(FileIn("trial.log"),message+Environment.NewLine);
		}
		try
		{
			Check(_doc?.FilePath==FileIn("set.pdf") && _doc.PageCount==2 && !DialogHost.IsOpen,"generated drawing set only");
			// All writes target newly created copies, even if the caller reused a fixture directory.
			foreach (string f in new[] {"set","a","b"}) File.Copy(FileIn(f+".pdf"),FileIn("trial-"+f+".pdf"));
			TabSession? owner = null;
			int ownerPage = -1;
			var reference = new Image { IsHitTestVisible=false, Stretch=Stretch.Fill };
			var preview = new Border { IsHitTestVisible=false, Child=reference, Background=BrushFromArgb(0xffffffff),
				HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center };
			Border left = Badge(), right = Badge();
			var focus = new Border{IsHitTestVisible=false,BorderBrush=BrushFromArgb(0xff3687d6),BorderThickness=new Thickness(2)};
			foreach (var box in new[] {preview,focus,left,right})
			{
				Grid.SetColumn(box,2);
				DocumentWorkspace.Children.Add(box);
			}
			Border Badge() => new() { Child = new TextBlock {FontSize=13,Foreground=BrushFromArgb(0xffffffff)},
				HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,
				Padding=new Thickness(10,4,10,4),CornerRadius=new CornerRadius(3), IsHitTestVisible=false };
			void Label(Border box,bool active,string text,double x)
			{
				((TextBlock)box.Child).Text=text;
				box.Margin=new Thickness(x+6,6,0,0);
				box.Background=BrushFromArgb(active ? 0xff175eab : 0xff384653);
			}
			async Task<TabSession> Open(string name)
			{
				Check(await OpenPdfAsync(FileIn("trial-"+name+".pdf")),"open "+name);
				SetContinuousReading(false);
				SetFacingPages(false);
				GoToFitPage(0);
				await WaitForTextProbeLayoutAsync();
				return _s;
			}
			FrameworkElement? comparison=null;
			async Task Show(TabSession a,int ai,TabSession b,int bi,bool editB,ReviewMode mode=ReviewMode.Split)
			{
				if (comparison!=null) ContentHost.Children.Remove(comparison);
				comparison=null;
				bool composite=mode!=ReviewMode.Split;
				var target = editB ? b : a;
				int page = editB ? bi : ai;
				var other = editB ? a : b;
				int otherPage = editB ? ai : bi;
				if (ContinuousInteractionInProgress || _draftStart!=null || _inlineTextEditor!=null)
					throw new InvalidOperationException("Complete the gesture in its original view first.");
				FinishDrawingAndSelect();
				if (target!=_s) await ActivateSessionAsync(target);
				var half = DocumentWorkspace.ColumnDefinitions[2].ActualWidth/2;
				var gutter = new Thickness(0,0,half+2,0);
				var inset = new Thickness(half+2,0,0,0);
				Scroller.Margin = composite ? new Thickness(0) : editB ? inset : gutter;
				focus.Margin=Scroller.Margin;
				preview.Margin=editB ? gutter : inset;
				preview.Visibility=composite ? Visibility.Collapsed : Visibility.Visible;
				RootGrid.UpdateLayout();
				GoToFitPage(page);
				await WaitForTextProbeLayoutAsync();
				await RegionWaitAsync(()=> PageImage.Source != null, "main page is ready");
				owner = target;
				ownerPage = page;
				Check(_s==target && _page==page && ContentHost.IsLoaded && AnnotLayer.IsLoaded &&
					ReferenceEquals(_undo,target.Undo) && !DialogHost.IsOpen,"original canvas bound "+target.DisplayName+" page "+(page+1));
				Label(left,!editB,"A  ·  "+a.DisplayName+"  /  "+(ai+1)+(!editB?"  ·  正在批注":""),0);
				Label(right,editB,"B  ·  "+b.DisplayName+"  /  "+(bi+1)+(editB?"  ·  正在批注":""),half);
				var w=ContentHost.ActualWidth;
				var h=ContentHost.ActualHeight;
				var dpi=RootGrid.XamlRoot.RasterizationScale;
				var width=(int)Math.Ceiling(w*dpi);
				var height=(int)Math.Ceiling(h*dpi);
				RenderedBitmap frame;
				using (await PdfiumGate.EnterAsync())
				{
					frame=await Task.Run(() =>
					{
						using var snapshot=ReadOnlySnapshot(other.Doc!,other);
						return snapshot.RenderReviewRegion(otherPage,width/600d,0,0,width,height);
					});
				}
				var bitmap=SpreadBitmap(frame.Pixels!,width,height);
				if (composite)
				{
					reference.Source=null;
					if (mode==ReviewMode.Lens)
					{
						// Static lens centred on a point near B's equipment. Check markup inside the lens.
						double size=w*.265, x=w*283/600-size/2, y=h*187/400-size/2;
						var brush=new ImageBrush { ImageSource=bitmap, Stretch=Stretch.Fill,
							Transform=new MatrixTransform { Matrix=new Matrix(w/size,0,0,h/size,-x,-y) } };
						comparison=new Ellipse { Width=size,Height=size,Fill=brush,StrokeThickness=2,Stroke=BrushFromArgb(0xff1676d2),
							HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,
							Margin=new Thickness(x,y,0,0),IsHitTestVisible=false };
					}
					else
						comparison=new Image { Source=bitmap,IsHitTestVisible=false,Stretch=Stretch.Fill,Opacity=.42,Width=w,Height=h };
					int index=ContentHost.Children.IndexOf(AnnotLayer);
					ContentHost.Children.Insert(index,comparison);
					Check(!comparison.IsHitTestVisible && ContentHost.Children.IndexOf(comparison)<ContentHost.Children.IndexOf(AnnotLayer),
						mode+" reference below editable marks");
				}
				else
				{
					preview.Width=w;
					preview.Height=h;
					reference.Source=bitmap;
				}
			}
			void Press(double x,double y)
			{
				var screen=ContentHost.TransformToVisual(DocumentWorkspace).TransformPoint(ToDip(new PdfPoint(x,y)));
				var local=DocumentWorkspace.TransformToVisual(ContentHost).TransformPoint(screen);
				var p=ToPagePt(local);
				Check(owner==_s && ownerPage==_page && Math.Abs(p.X-x)<.05 && Math.Abs(p.Y-y)<.05 &&
					AnnotPointerPressed(p),"page / workspace coordinate round trip "+x+","+y);
				AnnotPointerReleased(p);
			}
			void Cloud(bool inLens=false)
			{
				AnnotTool_Click(TglAnnotRectCloud,new RoutedEventArgs());
				if (inLens) Press(255,158); else Press(60,48);
				Check(ContinuousInteractionInProgress && _polyPts.Count==1,"unfinished cloud pins first page");
				if (inLens) Press(345,241); else Press(185,169);
				Check(AnnotsHere.Any(a=>RevisionCloudGeometry.IsCloud(a)) && _polyPts.Count==0,"cloud committed on active side");
			}
			void Symbol()
			{
				var tool=DraftingSymbols.ToolbarTools.Single(t=>t.Kind==DraftKind.Level);
				AnnotTool_Click(_draftButtons.Single(b=>Equals(b.Tag,tool.Key)),new RoutedEventArgs());
				if (AnnotsHere.Count==0) Press(346,212); else Press(203,286);
				Check(DraftSelection(GetSelectedAnnotationSet(),out var members)?.Tool.Kind==DraftKind.Level &&
					members.Length>=2 && PropGroupEdit.IsEnabled,"elevation group selected and properties available");
			}
			async Task Snapshot(string label)
			{
				await Task.Delay(225);
				await CaptureDialogAsync(RootGrid,FileIn(label+".png"));
			}
			async Task Save(TabSession session)
			{
				if (_s!=session) await ActivateSessionAsync(session);
				await RegionWaitAsync(()=>session.BookmarkReadOperations==0,"bookmarks settled");
				Check(await SaveCurrentPdfAsync() && !session.HasUnsavedChanges,"save "+session.DisplayName);
			}
			async Task Verify(string name,int page,bool cloud,bool level)
			{
				using var gate=await PdfiumGate.EnterAsync();
				using var pdf=new PdfDocument(FileIn("trial-"+name+".pdf"));
				var data=AnnotPdfReader.Read(pdf);
				var marks=data[page];
				Check(marks.Any(a=>RevisionCloudGeometry.IsCloud(a))==cloud && marks.Any(a=>a.Draft!=null)==level,
					"reopen correct marks in "+name+" page "+(page+1));
				if (cloud)
				{
					var shape=marks.Single(a=>RevisionCloudGeometry.IsCloud(a));
					double x=name=="b" ? 255 : 60, y=name=="b" ? 158 : 48;
					Check(Math.Abs(shape.Pts.Min(p=>p.X)-x)<.05 && Math.Abs(shape.Pts.Min(p=>p.Y)-y)<.05,
						"reopen cloud corner within 0.05 pt in "+name);
				}
			}

			var set=await Open("set");
			await Show(set,0,set,1,false);
			Cloud();
			await Show(set,0,set,1,true);
			Symbol();
			await Snapshot("set-B");
			Check(set.AnnotsByPage[0].Count==1 && set.AnnotsByPage[1].Count>1,"two distinct pages one session");
			await ChangeHistoryAsync(false);
			Check(set.AnnotsByPage[0].Count==1 && AnnotsHere.Count==0,"same-file undo removes only the last group");
			await ChangeHistoryAsync(true);
			await Save(set);
			await Verify("set",0,true,false);
			await Verify("set",1,false,true);
			var a=await Open("a");
			var b=await Open("b");
			await Show(a,0,b,0,false);
			Cloud();
			await Snapshot("files-A");
			await Show(a,0,b,0,true);
			Symbol();
			await Snapshot("files-B");
			Check(a.HasUnsavedChanges && b.HasUnsavedChanges && !ReferenceEquals(a.Undo,b.Undo),"two independent dirty sessions");
			await ChangeHistoryAsync(false);
			Check(AnnotsHere.Count==0 && a.AnnotsByPage[0].Count==1,"undo B preserves A");
			await ChangeHistoryAsync(true);
			await Save(b);
			Check(a.HasUnsavedChanges,"saving B leaves A pending");
			await Show(a,0,b,0,false,ReviewMode.Overlay);
			Symbol();
			await Snapshot("overlay-A");
			await Save(a);
			await Verify("a",0,true,true);
			await Verify("b",0,false,true);
			await Show(a,0,b,0,true,ReviewMode.Lens);
			Cloud(inLens:true);
			Check(comparison?.IsLoaded==true && _s==b && b.HasUnsavedChanges && !a.HasUnsavedChanges,"lens edit affects B alone");
			await Snapshot("lens-B");
			comparison!.Visibility=Visibility.Collapsed;
			await Snapshot("lens-released-B");
			await Save(b);
			await Verify("b",0,true,true);
			await Verify("a",0,true,true);
			File.WriteAllText(FileIn("review.json"),JsonSerializer.Serialize(new {Passed=true,checks}));
			Environment.Exit(0);
		}
		catch (Exception e)
		{
			File.WriteAllText(FileIn("review.json"),JsonSerializer.Serialize(new {Passed=false,checks,Error=e.ToString(),Status=TxtStatus.Text}));
			Environment.Exit(1);
		}
	}
}
