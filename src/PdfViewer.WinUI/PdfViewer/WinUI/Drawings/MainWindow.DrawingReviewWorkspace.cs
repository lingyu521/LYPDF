// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Annotations;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;
using Windows.Foundation;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private DrawingReview? EditingReview => _review is { Mounted:true } current ? current : null;

	private sealed partial class DrawingReview
	{
		private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private readonly Dictionary<TabSession,(int Page,double Zoom,int Rotation)> _returnViews = [];
		private readonly MatrixTransform _placement = new();
		private ReviewRegistration _editorPlacement;
		private readonly Canvas _paper = new() { UseLayoutRounding=false };
		private readonly Border _focus = new() { IsHitTestVisible=false, BorderThickness=new Thickness(2) };
		private int _scrollerIndex, _contentIndex;
		private Thickness _padding;
		private bool _binding, _undoQueued;
		private (TabSession Session,int Page,double Zoom)? _geometry;
		internal bool Mounted { get; private set; }
		internal bool Opening { get; private set; }
		internal Side Active => _active ?? A;
		private Side? _active;
		private Side VisibleHost => Split ? Active : A;
		internal bool Editing => Mounted && !_closed && !_binding && !Opening &&
			_align.IsChecked!=true && VisibleInk(Active) && Problem()==null && Active.Current?.Source.Session==_owner._s;
		private bool VisibleInk(Side side) => !Overlay || (side.Show.IsChecked==true && side.Opacity.Value>0);

		internal Task ShowAsync()
		{
			var o=_owner;
			o.FinishDrawingAndSelect();
			o.CapturePresentedTabView();
			o.CancelTabViewRestore();
			o.AbortInteraction();
			o.SetFacingPages(false,false);
			o.CancelReadingPan();
			o.InvalidateLayerForDocSwitch();
			o._autoFit=false;
			o._anchorPending=false;
			o._pendingRender=false;
			_active=A;
			var sc=o.Scroller;
			_scrollerIndex=o.DocumentWorkspace.Children.IndexOf(sc);
			_contentIndex=o.WorkspaceHost.Children.IndexOf(o.ContentHost);
			_padding=sc.Padding;
			Mounted=true;
			o.QueueCadGridRefresh();
			o.DocumentWorkspace.Children.Remove(sc);
			o.WorkspaceHost.Children.Remove(o.ContentHost);
			_paper.RenderTransform=_placement;
			o.WorkspaceHost.Children.Add(_paper);
			_paper.LayoutUpdated+=AlignEditor;
			_paper.Children.Add(o.ContentHost);
			sc.Padding=new Thickness(0);
			sc.Background=BrushFromArgb(0x00000000);
			sc.HorizontalScrollBarVisibility=sc.VerticalScrollBarVisibility=ScrollBarVisibility.Disabled;
			sc.HorizontalScrollMode=sc.VerticalScrollMode=ScrollMode.Disabled;
			sc.ChangeView(0,0,null,true);
			sc.Visibility=Visibility.Collapsed;
			o.PageImage.Opacity=o.TileLayer.Opacity=o.SharpPageLayer.Opacity=0;
			o.ContentHost.Margin=new Thickness(0);
			_panes.Children.Add(sc);
			_panes.Children.Add(_focus);
			_focus.Visibility=Visibility.Collapsed;
			Grid.SetColumn(_layout,2);
			o.DocumentWorkspace.Children.Insert(_scrollerIndex,_layout);
			o.RootGrid.PreviewKeyDown+=KeyDown;
			o.RootGrid.AddHandler(UIElement.KeyUpEvent,new KeyEventHandler(KeyUp),true);
			o.Activated+=Activation;
			sc.AddHandler(UIElement.PointerMovedEvent,new PointerEventHandler(TrackLens),true);
			sc.PointerEntered+=TrackLens;
			sc.PointerExited+=LeaveLens;
			o.RootGrid.UpdateLayout();
			Start();
			return _done.Task;
		}

		private void Activation(object sender,WindowActivatedEventArgs e)
		{
			if (e.WindowActivationState!=WindowActivationState.Deactivated) return;
			_held=false;
			EndDrag();
			HideLens();
			HideSnapWindow();
		}

		private void TrackLens(object sender,PointerRoutedEventArgs e)
		{
			if (!Lens) return;
			_pointer=e.GetCurrentPoint(A.Host).Position;
			_inside=true;
			MoveLens();
		}

		private void LeaveLens(object sender,PointerRoutedEventArgs e) { _inside=false; HideLens(); }

		private void Remember(TabSession session)
		{
			if (!_returnViews.TryAdd(session,(session.CurrentPage,session.Zoom,session.Rotation))) return;
			session.Undo.StateChanged+=HistoryChanged;
		}

		private void HistoryChanged(object? sender,EventArgs e)
		{
			if (_closed || _undoQueued) return;
			_undoQueued=true;
			_owner.DispatcherQueue.TryEnqueue(() =>
			{
				_undoQueued=false;
				if (_closed) return;
				_owner.RefreshReviewTabIndicators(A.Current?.Source.Session,B.Current?.Source.Session);
				Request();
			});
		}

		internal void Close(bool force=false)
		{
			if (_closed) return;
			var o=_owner;
			if (!force && (Opening || !CanHandoff())) return;
			Stop();
			_done.TrySetResult();
			if (!Mounted) return;
			Mounted=false;
			o.HideCrosshair();
			o.QueueCadGridRefresh();
			if (o._review==this) o._review=null;
			if (!o._shutdownRequested) o.MarkReviewPageLayers();
			o.RootGrid.PreviewKeyDown-=KeyDown;
			o.RootGrid.RemoveHandler(UIElement.KeyUpEvent,new KeyEventHandler(KeyUp));
			o.Activated-=Activation;
			var sc=o.Scroller;
			sc.RemoveHandler(UIElement.PointerMovedEvent,new PointerEventHandler(TrackLens));
			sc.PointerEntered-=TrackLens;
			sc.PointerExited-=LeaveLens;
			foreach (var (session,view) in _returnViews)
			{
				session.Undo.StateChanged-=HistoryChanged;
				if (session.Doc is not { IsDisposed:false } doc) continue;
				session.CurrentPage=Math.Clamp(view.Page,0,doc.PageCount-1);
				session.Zoom=view.Zoom;
				session.Rotation=view.Rotation;
			}
			if (o._shutdownRequested) return;
			o.CancelReadingPan();
			o.FinishDrawingAndSelect();
			o.SelectAnnot(null,rebuildLayer:false);
			o.InvalidateLayerForDocSwitch();
			_panes.Children.Remove(sc);
			o.DocumentWorkspace.Children.Remove(_layout);
			_paper.Children.Remove(o.ContentHost);
			_paper.LayoutUpdated-=AlignEditor;
			o.WorkspaceHost.Children.Remove(_paper);
			o.WorkspaceHost.Children.Insert(_contentIndex,o.ContentHost);
			Canvas.SetLeft(o.ContentHost,0);
			Canvas.SetTop(o.ContentHost,0);
			sc.Padding=_padding;
			o.RefreshReaderBackground();
			sc.HorizontalScrollBarVisibility=sc.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
			sc.HorizontalScrollMode=sc.VerticalScrollMode=ScrollMode.Enabled;
			sc.Visibility=Visibility.Visible;
			o.PageImage.Opacity=o.TileLayer.Opacity=o.SharpPageLayer.Opacity=1;
			Grid.SetColumn(sc,2);
			o.DocumentWorkspace.Children.Insert(_scrollerIndex,sc);
			o.RootGrid.UpdateLayout();
			if (o._doc is {IsDisposed:false})
			{
				o.RestoreTabView(o._s);
				o.SyncPanelsToPage();
				o.RequestRender("EndReview");
			}
			sc.Focus(FocusState.Programmatic);
		}

		private bool CanHandoff()
		{
			var o=_owner;
			if (_closed || Opening || o._shutdownRequested || o._saveRunning || o._pageEditInFlight ||
				o._historyRunning || o._contentTextEditor!=null || o._contentEditBusy || o._flattenInFlight || o._eraseInFlight ||
				o._documentOutputBusy || o._layerEditBusy || o._colorWorkflowRunning || o._pickingLayer || DialogHost.IsOpen) return false;
			if (o.HasIssueDraft)
			{
				Message(DraftText("请先记录或取消当前复审，再切换图纸。","Record or discard the current review before changing drawings."));
				return false;
			}
			if (o.ContinuousInteractionInProgress || o._draftStart!=null || o._calloutCloudReady ||
				o._marqueeActive || o._dragging || o._pendingLeader!=null || o._imageLeaderSource!=null)
			{
				Message(DraftText("请先完成当前绘制，或按 Esc 取消。","Finish this markup or press Esc first."));
				return false;
			}
			if (o._inlineTextIme?.IsActive==true) return false;
			o.FinishInlineText();
			return o._inlineTextEditor==null;
		}

		internal async Task ChooseFileAsync(Side side,string path)
		{
			if (!CanHandoff()) return;
			if (Aligning) CancelAlignment();
			int index=_sources.FindIndex(s=>string.Equals(s.Path,path,StringComparison.OrdinalIgnoreCase));
			if (index<0)
			{
				var o=_owner;
				Opening=true;
				try
				{
					o.Scroller.Visibility=Visibility.Collapsed;
					if (!await o.OpenPdfAsync(path) || _closed) return;
					var session=o._s;
					session.WaitingForFirstPage=false;
					o.UpdatePdfLoadingNotice();
					o.SetFacingPages(false,false);
					o._autoFit=false;
					o._anchorPending=false;
					index=_sources.Count;
					Add(new Source(session.DisplayName,path,session));
				}
				finally
				{
					Opening=false;
					if (index<0 && !_closed) Request();
				}
			}
			if (side.Files.SelectedIndex==index) await SelectAsync(side,_sources[index]);
			else side.Files.SelectedIndex=index;
		}

		private void EnsureVisibleTarget()
		{
			if (!Mounted || !Overlay || VisibleInk(Active)) return;
			if (!CanHandoff())
			{
				Active.Show.IsChecked=true;
				if (Active.Opacity.Value<=0) Active.Opacity.Value=85;
				return;
			}
			var other=Active==A?B:A;
			if (VisibleInk(other)) _active=other;
		}

		internal bool Activate(Side side)
		{
			if (!Mounted || !CanHandoff() || Problem()!=null) { UpdateButtons(); return false; }
			if (!VisibleInk(side))
			{
				side.Show.IsChecked=true;
				if (side.Opacity.Value<=0) side.Opacity.Value=85;
			}
			_active=side;
			EndAlignment();
			LayoutMode();
			_owner.RootGrid.UpdateLayout();
			_owner.Scroller.Focus(FocusState.Programmatic);
			return Editing;
		}

		private void UpdateButtons()
		{
			A.Edit.IsChecked=Active==A;
			B.Edit.IsChecked=Active==B;
			A.Edit.IsEnabled=B.Edit.IsEnabled=Problem()==null;
		}

		// Switching is synchronous on the dispatcher. Do not restore tab zoom or cancel an
		// armed tool between the first press on a reference and its delivery to the editor.
		private void Bind(TabSession session,int page)
		{
			var o=_owner;
			bool different=o._s!=session;
			if (!different && o._page==page && _geometry?.Session==session && _geometry?.Page==page) return;
			o.CancelTabViewRestore();
			o.ExitAnnotationGroupEditing(restoreSelection:false);
			o.ClearExternalPointerSelection();
			o.CancelPendingEmbeddedGesture();
			o.ClearCopiedSnapshotOutline();
			o.ClearSelection();
			o.SelectAnnot(null,rebuildLayer:false);
			o.ClearEmbeddedImageSelection();
			o._clickCount=0;
			o._clickLastMs=0;
			o._textSnap=null;
			o._textSnapKey=(null,-1,-1);
			o._anchorPending=false;
			if (different)
			{
				o.CancelSignatureVerification();
				o._tabActivationGeneration++;
				o._book.Active=session;
				o._viewSession=session;
				o.InvalidateLayerForDocSwitch();
			}
			o._page=page;
			o.MarkReviewPageLayers();
			o._rotation=0;
			o._autoFit=false;
			if (different)
			{
				o.SyncTabs();
				o.RefreshThumbList();
				o.LoadBookmarksForDoc();
				o.RefreshAnnoPanelList();
				o.RefreshSignaturePanel();
				o.Title=o.TxtTitle.Text=UiProductCaption+" — "+session.DisplayName;
			}
			o.SyncPanelsToPage();
			o.SyncDrawingToolbarState();
			o.UpdateStatus();
			if (session.Doc!.HasSignatures && o._annotTool!=null) o.SetAnnotTool(null);
			_geometry=null;
		}

		internal void PositionEditor(bool force=false)
		{
			if (!Mounted || _binding || _closed || Opening) return;
			_binding=true;
			try
			{
				var o=_owner;
				var sc=o.Scroller;
				UpdateButtons();
				if (Problem()!=null || _align.IsChecked==true || !VisibleInk(Active))
				{
					sc.Visibility=_focus.Visibility=Visibility.Collapsed;
					return;
				}
				var side=Active;
				var source=side.Current!;
				var session=source.Source.Session;
				if (!o._book.Sessions.Contains(session) || session.Doc is not {IsDisposed:false} live ||
					source.Pages.Length!=live.PageCount || side.Index>=live.PageCount)
				{
					Close(true);
					return;
				}
				Remember(session);
				Bind(session,side.Index);
				int col=Split && side.Second?1:0;
				Grid.SetColumn(sc,col);
				Grid.SetColumn(_focus,col);
				sc.Visibility=_focus.Visibility=Visibility.Visible;
				var host=VisibleHost.Host;
				double width=host.ActualWidth,height=host.ActualHeight;
				if (width<2 || height<2) return;
				var p=source.Pages[side.Index];
				double unit=p.Unit*(side.Second?_sheetScale:1);
				_editorPlacement=Placement(side,_view,A.Host.ActualWidth,A.Host.ActualHeight);
				double zoom=_view.Scale*unit*.75;
				o.WorkspaceHost.Width=width;
				o.WorkspaceHost.Height=height;
				AlignEditor(null,null);
				bool changed=_geometry?.Session!=session || _geometry?.Page!=side.Index;
				if (!changed && !force && _geometry?.Zoom==zoom) return;
				_geometry=(session,side.Index,zoom);
				o._zoom=zoom;
				o.ContentHost.Width=p.W*zoom*4/3;
				o.ContentHost.Height=p.H*zoom*4/3;
				o.UpdateSelectionGeometry();
				o.UpdateAnnotGeometry();
				o.StampGhostLayer.RenderTransform=o.AnnotLayer.RenderTransform;
				o.InlineTextLayer.RenderTransform=o.SelectionLayer.RenderTransform;
				if (changed || force) o.RebuildAnnotLayer();
				o.TxtZoom.Text=$"{zoom*100:0.#}%";
				o.RefreshContentEditGeometry();
			}
			finally { _binding=false; }
		}

		// A and B share the raster extent. At fractional DPI the two star columns can
		// differ by one physical pixel, and the scroll presenter can round its origin.
		private void AlignEditor(object? sender,object? args)
		{
			if (!Mounted || _closed || _owner.Scroller.Visibility!=Visibility.Visible ||
				!_paper.IsLoaded || !VisibleHost.Host.IsLoaded) return;
			var anchor=_owner.WorkspaceHost.TransformToVisual(VisibleHost.Host).TransformPoint(default);
			double x=_editorPlacement.X-anchor.X, y=_editorPlacement.Y-anchor.Y;
			var (s,c)=Math.SinCos(_editorPlacement.Angle);
			var old=_placement.Matrix;
			if (Math.Abs(x-old.OffsetX)>.001 || Math.Abs(y-old.OffsetY)>.001 || old.M11!=c || old.M12!=s)
				_placement.Matrix=new Matrix(c,s,-s,c,x,y);
		}

		internal bool SelectTab(TabSession? session)
		{
			if (session==null || Opening) return false;
			var side=new[]{Active,Active==A?B:A}.FirstOrDefault(s=>s.Current?.Source.Session==session);
			if (side==null) return false;
			Activate(side);
			return true;
		}

		internal void SetActivePage(int page)
		{
			if (!Editing || !CanHandoff()) return;
			Active.Page.Value=page+1;
		}

		internal void ZoomEditor(double target,Point? anchor)
		{
			if ((!Editing && !Aligning) || _owner._zoom<=0) return;
			var host=Aligning ? NavigationTarget.Host : VisibleHost.Host;
			Zoom(Math.Clamp(target,.01,16)/_owner._zoom,
				(anchor?.X??host.ActualWidth/2)-host.ActualWidth/2,
				(anchor?.Y??host.ActualHeight/2)-host.ActualHeight/2);
		}

		internal void ReaderRefresh()
		{
			if (!_binding && !Opening && !_closed)
			{
				if (Active.Current is { } sheet && _owner._s==sheet.Source.Session && Active.Index!=_owner._page)
				{
					Active.Page.Value=_owner._page+1;
					return;
				}
				Request();
			}
		}
	}
}
