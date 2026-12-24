// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Annotations;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;
using Windows.Foundation;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private bool TabShowsUnsaved(TabSession session) =>
		ReaderXaml.Element<TextBlock>(_tabHosts.Single(t => t.Session == session).Host, "TabDirtyIndicator").Visibility == Visibility.Visible;

	private async Task ProbeReviewEditingAsync(string aPath, string bPath, string label,
		Action<bool,string> check, Func<DrawingReview,Task> frame, Func<FrameworkElement,string,Task> capture)
	{
		bool same=aPath==bPath;
		void Check(bool ok,string name) => check(ok,label+" "+name);
		Check(await OpenPdfAsync(aPath),"open A");
		var a=_s;
		SetFacingPages(false);
		GoToFitPage(0);
		await WaitForTextProbeLayoutAsync();
		int origPage=_page;
		var originalParent=VisualTreeHelper.GetParent(Scroller);
		var running=ShowDrawingReviewAsync(ReviewMode.Split);
		await RegionWaitAsync(()=>_review?.Surface.IsLoaded==true,"mounted in reader");
		var w=_review!;
		await frame(w);
		await w.ProbeBrowse(bPath,w.B);
		await frame(w);
		if (same && a.Doc!.PageCount>2) { w.B.Page.Value=3; await frame(w); }
		var b=w.B.Current!.Source.Session;
		Check(w.A.Current!.Source.Session==a && _s==a && (same ? b==a && w.A.Index!=w.B.Index :
			b!=a && b.Doc!.FilePath==bPath && a.Undo!=b.Undo),"pair bound to live sessions");
		Check(!DialogHost.IsOpen && w.Editing && Scroller.IsLoaded && Scroller.Visibility==Visibility.Visible &&
			TglAnnotRectCloud.IsEnabled && DocumentWorkspace.Children.Contains(w.Surface),"reader and toolbar available");
		var expected=new List<(string Path,int Page,string Id,double X,double Y,bool Cloud)>();
		var highlights=new List<(string Path,int Page,string Id,bool Value)>();
		var notes=new List<(string Path,int Page,string Id,string Text)>();
		var tool=DraftingSymbols.ToolbarTools.Single(t=>t.Kind==DraftKind.Level);
		var draft=_draftButtons.Single(btn=>Equals(btn.Tag,tool.Key));
		void Press(DrawingReview.Side side,double x,double y)
		{
			RootGrid.UpdateLayout();
			var host=w.Last!.Split ? side.Host : w.A.Host;
			var key=(side==w.A ? w.Last.First : w.Last.Second).Key;
			var width=w.Last.Width;
			var height=w.Last.Height;
			var dpi=Math.Min(host.XamlRoot.RasterizationScale,Math.Min(4096/Math.Max(width,height),Math.Sqrt(7500000/(width*height))));
			var screen=ContentHost.TransformToVisual(host).TransformPoint(ToDip(new PdfPoint(x,y)));
			var dx=screen.X-(key.Left+x*key.Density)/dpi;
			var dy=screen.Y-(key.Top+y*key.Density)/dpi;
			var p=ToPagePt(host.TransformToVisual(ContentHost).TransformPoint(screen));
			if (Math.Abs(dx)>1.1 || Math.Abs(dy)>1.1 || Math.Abs(p.X-x)>.05 || Math.Abs(p.Y-y)>.05 ||
				screen.X<0 || screen.X>host.ActualWidth || screen.Y<0 || screen.Y>host.ActualHeight)
				throw new InvalidOperationException($"Registration failed {side.Id} {screen} vs raster delta {dx} {dy}, page {p} / {x},{y}");
			if (!AnnotPointerPressed(p)) throw new InvalidOperationException("Tool did not accept page point "+p);
			AnnotPointerReleased(p);
		}
		try
		{
			foreach (var mode in Enum.GetValues<ReviewMode>())
			{
				string sharedId=Guid.NewGuid().ToString("N");
				w.Switch(mode);
				if (mode==ReviewMode.Overlay) w.ProbeScale(125);
				await frame(w);
				w.Fit();
				await frame(w);
				if (mode == ReviewMode.Overlay && label == "workflow")
					await ProbeReviewLayerRoundtripAsync(w, Check, frame, capture);
				w.Pan(7,-5,true);
				w.Pan(-8,6,false);
				HandleReadingWheel(120,0,new Point(w.A.Host.ActualWidth/2,w.A.Host.ActualHeight/2));
				await frame(w);
				foreach (var side in new[]{w.A,w.B})
				{
					var other=side==w.A?w.B:w.A;
					string part=mode+" "+side.Id;
					string path=side==w.A?aPath:bPath;
					var session=side.Current!.Source.Session;
					var before=w._view;
					AnnotTool_Click(TglAnnotRectCloud,new RoutedEventArgs());
					Check(w.Activate(side) && _s==session && _page==side.Index && w._view==before && _annotTool!=null,
						part+" armed tool follows the edit target and retains registration");
					await frame(w);
					var raster=side==w.A?w.Last!.First:w.Last!.Second;
					Check(raster.Key.Editing && (mode!=ReviewMode.Lens || w.Last!.Reverse==side.Second),part+" editable surface");
					if (mode==ReviewMode.Lens) w.ProbeHold();
					if (side == w.B)
						await ProbeDrawingGuidesAsync(w,label+"-guide-"+mode,Check,capture);
					var sheet=side.Current.Pages[side.Index];
					double x=sheet.W*(mode==ReviewMode.Split?.29:mode==ReviewMode.Lens?.45:.60);
					double y=sheet.H*(side.Second?.5:.4);
					var ids=AnnotsHere.Select(mark=>mark.Id).ToHashSet();
					Press(side,x,y);
					Check(!w.Activate(other) && _s==session && _page==side.Index && _polyPts.Count==1,part+" unfinished cloud stays on target");
					Press(side,x+sheet.W*.11,y+sheet.H*.12);
					var cloud=AnnotsHere.Single(mark=>!ids.Contains(mark.Id) && RevisionCloudGeometry.IsCloud(mark));
					expected.Add((path,_page,cloud.Id,x,y,true));
					Check(session.HasUnsavedChanges && AnnotLayer.Children.Count>0 && _annotTool==null && CursorModeNow==CursorMode.Select,part+" cloud committed and returned to pointer");
					if (side == w.A)
					{
						TglAnnotationVisibility.IsChecked=false;
						AnnotationVisibility_Click(TglAnnotationVisibility,new RoutedEventArgs());
						await frame(w);
						Check(w.Last is { } hidden && !hidden.First.Key.ShowAnnotations && !hidden.Second.Key.ShowAnnotations &&
							AnnotLayer.Visibility==Visibility.Collapsed,part+" annotations hidden on both sheets");
						TglAnnotationVisibility.IsChecked=true;
						AnnotationVisibility_Click(TglAnnotationVisibility,new RoutedEventArgs());
						await frame(w);
						Check(w.Last is { } shown && shown.First.Key.ShowAnnotations && shown.Second.Key.ShowAnnotations &&
							AnnotLayer.Visibility==Visibility.Visible,part+" annotations shown on both sheets");
						SelectAnnot(cloud);
					}
					AnnotTool_Click(draft,new RoutedEventArgs());
					Press(side,x+sheet.W*.04,y+sheet.H*.16);
					Check(DraftSelection(GetSelectedAnnotationSet(),out var members)?.Tool.Kind==DraftKind.Level &&
						members.Length>=2 && PropGroupEdit.IsEnabled,part+" level group and property panel");
					foreach (var mark in members) expected.Add((path,_page,mark.Id,0,0,false));
					if (mode == ReviewMode.Overlay && side == w.A && label == "workflow" &&
						Environment.GetEnvironmentVariable("LYPDF_WORKFLOW_EXPECT_STACKING") == "1")
					{
						// Keep all three original overlaps and add a separate clear control.
						if (_annotTool != tool.Key) AnnotTool_Click(draft, new RoutedEventArgs());
						Press(side, sheet.W * .45, sheet.H * .40);
						Check(DraftSelection(GetSelectedAnnotationSet(), out var clear)?.Tool.Kind == DraftKind.Level &&
							clear.Length >= 2 && clear[0].GroupId != members[0].GroupId, "separate control symbol");
						foreach (var mark in clear) expected.Add((path,_page,mark.Id,0,0,false));
					}
					if (mode==ReviewMode.Split)
					{
						await ChangeHistoryAsync(false);
						Check(_s==session && _page==side.Index && AnnotsHere.All(mark=>mark.Id!=members[0].Id) &&
							AnnotsHere.Any(mark=>mark.Id==cloud.Id),part+" undo last group only");
						await ChangeHistoryAsync(true);
						Check(AnnotsHere.Any(mark=>mark.Id==members[0].Id),part+" redo");
					}
					await frame(w);
					if (mode==ReviewMode.Lens)
					{
						w.ProbeHold();
						Check(w._lens.Visibility==Visibility.Visible && _s==session && _page==side.Index,part+" peek keeps target");
					}
					Check(TabShowsUnsaved(session) && w.ProbeZoom==TxtZoom.Text && w.ProbeZoom==$"{_zoom*100:0.#}%",
						part+" tab dirty flag and active zoom");
					await capture(RootGrid,label+"-"+mode+"-"+side.Id);
					w.Hold(false);
					if (mode==ReviewMode.Overlay)
					{
						var position=ContentHost.TransformToVisual(w.A.Host).TransformPoint(ToDip(new PdfPoint(x+sheet.W*.05,y+sheet.H*.10)));
						double cx=position.X-w.A.Host.ActualWidth/2, cy=position.Y-w.A.Host.ActualHeight/2;
						w.Pan(-cx,-cy,false);
						w.Zoom(sheet.W>1200?5:2,0,0);
						await frame(w);
						AnnotTool_Click(TglAnnotText,new RoutedEventArgs());
						Press(side,x+sheet.W*.035,y+sheet.H*.086);
						Check(_inlineTextEditor!=null && _inlineTextSession==session && _inlineTextPage==side.Index,part+" inline editor bound");
						string text="复核 "+side.Id;
						SetInlineText(text);
						FinishInlineText();
						Check(_annotTool==null && CursorModeNow==CursorMode.Select,part+" text returned to pointer");
						var note=AnnotsHere.Single(mark=>mark.Text==text && !ids.Contains(mark.Id));
						SelectAnnot(null);
						var center=new PdfPoint((note.Pts[0].X+note.Pts[1].X)/2,(note.Pts[0].Y+note.Pts[1].Y)/2);
						Check(OpenAnnotationPropertiesAt(ToDip(center)) && _inlineTextSpec==note,part+" reopen text by hit test");
						SetInlineText(text+" V");
						FinishInlineText();
						notes.Add((path,_page,note.Id,text+" V"));
						SelectAnnot(null);
						SetCursorMode(CursorMode.Select);
						// Committing the longer label can resize its box and queue an
						// overlay refresh. Drag the new centre in the settled view.
						await frame(w);
						RootGrid.UpdateLayout();
						var edited = AnnotsHere.Single(a => a.Id == note.Id);
						center = new PdfPoint((edited.Pts[0].X+edited.Pts[1].X)/2,(edited.Pts[0].Y+edited.Pts[1].Y)/2);
						Check(TryBeginGeomDrag(ToDip(center)) && _geomDrag==GeomDrag.Move && _selSpec?.Id==edited.Id,
							part+" start text drag");
						var start=note.Pts[0];
						var end=ToDip(center.Offset(18,12));
						UpdateGeomDrag(end);
						EndGeomDrag(end);
						Check(note.Pts[0].X>start.X+5 && note.Pts[0].Y>start.Y+3 && note.Text==text+" V",part+" move edited text");
						await frame(w);
						await capture(RootGrid,label+"-detail-"+side.Id);
						w._view=before;
						w.Request();
						await frame(w);
					}
					Check(w._lens.Visibility!=Visibility.Visible && w.Active==side,part+" edit target preserved");
					// Deliberately reuse the same name on both sides. A ends on, B ends off.
					SetAnnotTool(null);
					var fill = new AnnotSpec { Id=sharedId, Type="rect", FillColor=0xffcc7744,
						IsFillHighlight=side.Second, Pts=[new(x,y),new(x+40,y+25)] };
					CommitSpec(fill);
					SelectAnnot(fill);
					int depth=session.Undo.UndoCount;
					Check(PropFillHighlight.IsEnabled && PropFillHighlight.IsChecked==side.Second,part+" initial highlight");
					PropFillHighlight.IsChecked=!side.Second;
					Check(fill.IsFillHighlight!=side.Second && session.Undo.UndoCount==depth+1,part+" one highlight command");
					ApplyFillHighlight(!side.Second);
					Check(session.Undo.UndoCount==depth+1,part+" repeated highlight is a no-op");
					highlights.Add((path,_page,sharedId,!side.Second));
					await frame(w);
					Check(w.Activate(other),part+" switch to reference");
					await frame(w);
					var otherMark=AnnotsHere.FirstOrDefault(mark=>mark.Id==sharedId);
					bool? otherValue=otherMark?.IsFillHighlight;
					await session.Undo.UndoAsync();
					Check(fill.IsFillHighlight==side.Second && otherMark?.IsFillHighlight==otherValue &&
						_s==other.Current!.Source.Session && _page==other.Index,part+" undo original page after side change");
					await session.Undo.RedoAsync();
					Check(fill.IsFillHighlight!=side.Second && otherMark?.IsFillHighlight==otherValue,
						part+" redo leaves other page unchanged");
					await frame(w);
					var reference=side==w.A?w.Last!.First:w.Last!.Second;
					Check(!reference.Key.Editing && side.Revision==session.AnnotationPreviewRevision &&
						!reference.Pixels.SequenceEqual(raster.Pixels),part+" unsaved marks visible on reference");
				}
			}
			foreach (var side in same ? new[]{w.A} : new[]{w.B,w.A})
			{
				Check(w.Activate(side),"select for save "+side.Id);
				await RegionWaitAsync(()=>_s.BookmarkReadOperations==0,"bookmarks settled");
				Check(await SaveCurrentPdfAsync() && !_s.HasUnsavedChanges && w.Mounted,"save "+side.Id+" in review");
				if (!same && side==w.B) Check(a.HasUnsavedChanges,"saving B leaves A unsaved");
				await frame(w);
				Check(!TabShowsUnsaved(_s) && (same || side==w.A || TabShowsUnsaved(a)),"saved tab indicator "+side.Id);
			}
		}
		finally { w.Close(true); await running; }
		await WaitForTextProbeLayoutAsync();
		Check(_review==null && _s==a && _page==origPage && VisualTreeHelper.GetParent(Scroller)==originalParent &&
			WorkspaceHost.Children.Contains(ContentHost) && PageImage.Opacity==1,"normal reader restored");
		foreach (string path in new[]{aPath,bPath}.Distinct())
		{
			using var gate=await PdfiumGate.EnterAsync();
			using var pdf=new PdfDocument(path);
			var data=AnnotPdfReader.Read(pdf);
			foreach (var entry in expected)
			{
				var found=data.SelectMany(row=>row.Value.Where(mark=>mark.Id==entry.Id).Select(mark=>(Page:row.Key,Mark:mark))).ToArray();
				if (entry.Path!=path && found.Length==0) continue;
				if (entry.Path!=path || found.Length!=1 || found[0].Page!=entry.Page)
					throw new InvalidOperationException($"Wrong saved sheet or count {entry.Page} {entry.Id} / {found.Length}");
				var mark=found[0].Mark;
				if (entry.Cloud ? !RevisionCloudGeometry.IsCloud(mark) ||
					Math.Abs(mark.Pts.Min(p=>p.X)-entry.X)>.05 || Math.Abs(mark.Pts.Min(p=>p.Y)-entry.Y)>.05 :
					mark.Draft?.Kind!=DraftKind.Level) throw new InvalidOperationException("Reopened geometry mismatch "+entry.Id);
			}
			foreach (var entry in highlights.Where(e=>e.Path==path))
			{
				var saved=data[entry.Page].Single(mark=>mark.Id==entry.Id);
				Check(saved.IsFillHighlight==entry.Value && saved.FillColor==0xffcc7744,
					"reopened page-local highlight "+entry.Page+" "+entry.Value);
			}
			foreach (var note in notes)
			{
				var match=data.SelectMany(row=>row.Value.Where(mark=>mark.Id==note.Id).Select(mark=>(Page:row.Key,Mark:mark))).ToArray();
				if (note.Path!=path ? match.Length!=0 : (match.Length!=1 || match[0].Page!=note.Page || match[0].Mark.Text!=note.Text))
					throw new InvalidOperationException("Reopened text or target mismatch "+note.Id);
			}
			Check(true,"reopened "+Path.GetFileName(path)+" edited text on correct page");
			Check(true,"reopened "+Path.GetFileName(path)+" all cloud corners within 0.05 pt and level groups on correct pages");
		}
	}
}
