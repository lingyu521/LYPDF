// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;
using Windows.Foundation;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed partial class DrawingReview
	{
		private double _angle;
		// Preserve the computed scale independently of NumberBox formatting.
		// Showing the overlay drawer can cause the editor to reparse its text.
		private double _sheetScale = 1;
		private void SetSheetScale(double scale)
		{
			_sheetScale = scale;
			_ratio.Value = Math.Round(scale*100,2);
		}
		private Action? _restoreTool;
		internal bool Aligning => _restoreTool != null;
		internal bool AlignmentSnap { get; private set; }
		private ReviewView ViewFor(Side side) => _picks?.For(side).View ?? _view;
		private Side NavigationTarget => _picks?.Target ?? Active;

		private void TargetPane(Side side)
		{
			if (_picks is not { } picks || picks.Target==side || picks.Confirmation!=null) return;
			picks.Target = side;
			UpdateReviewZoom();
		}

		internal void ToggleAlignmentSnap()
		{
			AlignmentSnap = !AlignmentSnap;
			HideSnapWindow();
			_owner.SyncViewToolbar();
			AlignmentHint();
		}

		// Placement maps visible page coordinates into pane DIPs. The two images
		// share A's exact extent even when star columns round differently at high DPI.
		private ReviewRegistration Placement(Side side, ReviewView view, double width, double height)
		{
			var p = side.Current!.Pages[side.Index];
			var centre = view.Origin(width,height,0,0,side.Second);
			var pose = new ReviewRegistration(centre.X,centre.Y,view.Scale*p.Unit*(side.Second?_sheetScale:1),
				side.Second?_angle:0);
			var topLeft = pose.Map(new(-p.W/2,-p.H/2));
			return pose with { X=topLeft.X, Y=topLeft.Y };
		}

		private ReviewRegistration Placement(Side side) => Placement(side,ViewFor(side),A.Host.ActualWidth,A.Host.ActualHeight);

		private sealed class PickSheet(ReviewView initial)
		{
			internal ReviewView View = initial;
			internal readonly List<PdfPoint> Points = [];
			internal readonly Canvas Marks = new() { IsHitTestVisible=false };
			internal int Generation = -1;
			internal ContentSnapIndex? Index;
			internal bool Ready;
		}

		private sealed class PointSession(CancellationTokenSource lifetime, ReviewView initial, Side target)
		{
			internal readonly PickSheet Left = new(initial), Right = new(initial);
			internal Side Target = target;
			internal ContentDialog? Confirmation;
			internal bool Prompted;
			internal readonly Stack<Side> History = new();
			internal readonly CancellationTokenSource Lifetime = lifetime;
			internal PickSheet For(Side side) => side.Second ? Right : Left;
		}

		private PointSession? _picks;
		private readonly StackPanel _pointActions = Row();
		private Button _applyPoints = null!, _undoPoint = null!;
		private readonly TextBlock _progress = FlatLabel("",true);

		private Grid AlignmentFooter()
		{
			var footer = FlatGrid(-1,0);
			footer.ColumnSpacing = 6;
			FlatPut(footer,_status);
			_applyPoints = FlatAction(DraftText("完成对齐","Apply"),FinishAlignment);
			_undoPoint = FlatAction(DraftText("撤回","Undo point"),UndoAlignmentPoint);
			ToolTipService.SetToolTip(_applyPoints,DraftText("至少两组同序对应点 · Enter","At least two matching pairs · Enter"));
			ToolTipService.SetToolTip(_undoPoint,DraftText("撤回上一个点 · Backspace","Undo last point · Backspace"));
			_pointActions.Children.Add(_progress);
			_pointActions.Children.Add(_undoPoint);
			_pointActions.Children.Add(_applyPoints);
			_pointActions.Children.Add(FlatAction(DraftText("取消","Cancel"),CancelAlignment));
			_pointActions.Visibility = Visibility.Collapsed;
			FlatPut(footer,_pointActions,1);
			return footer;
		}

		// Temporarily disarm an idle tool, without re-running the drawing command,
		// changing its style or building the active tab's unrelated text/snap index.
		private void SuspendTool()
		{
			var o = _owner;
			var tool = o._annotTool;
			var cursor = o._cursorMode;
			var measurement = o._measurementDrawing;
			var calibrating = o._calibratingMeasurement;
			bool painter = o._formatPainterActive;
			var status = o.TxtStatus.Text;
			bool menuEnabled = o.MenuSnapContent.IsEnabled;
			_restoreTool = () =>
			{
				o._annotTool = tool;
				o._cursorMode = cursor;
				o._measurementDrawing = measurement;
				o._calibratingMeasurement = calibrating;
				o._formatPainterActive = painter;
				o.MenuSnapContent.IsEnabled = menuEnabled;
				RefreshTools();
				o.TxtStatus.Text = status;
			};
			o._cursorMode = CursorMode.Select;
			o.MenuSnapContent.IsEnabled = false;
			o._annotTool = null;
			o._formatPainterActive = o._calibratingMeasurement = false;
			o._measurementDrawing = null;
			o._snapIndicator = null;
			o.DrawDrawingSnapMarker();
			RefreshTools();
			o.TxtStatus.Text = DraftText("点选对齐 · Enter 完成 · Esc 取消","Pick matches · Enter to apply · Esc to cancel");

			void RefreshTools()
			{
				foreach (var b in o.AnnotToolButtons) b.IsChecked = (string)b.Tag == o._annotTool;
				foreach (var b in o._draftButtons) b.IsChecked = (string)b.Tag == o._annotTool;
				o.SyncLayerPick(o._annotTool);
				o.RefreshModeUi();
				o.SyncViewToolbar();
				if (o.IsCoolGrayTheme) UiCommand.Start(() => o.ApplyAnnotIconsAsync());
			}
		}

		private void ToggleAlignment()
		{
			if (Aligning) { CancelAlignment(); return; }
			_align.IsChecked = false;
			if (!Mounted || !CanHandoff() || Problem()!=null || _drag!=null) return;
			_align.IsChecked = true;
			AlignmentSnap = true;
			_picks = new(CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token),_view,A);
			A.Host.Children.Add(_picks.Left.Marks);
			B.Host.Children.Add(_picks.Right.Marks);
			SuspendTool();
			_pointActions.Visibility = Visibility.Visible;
			LayoutMode();
			_owner.RootGrid.UpdateLayout();
			A.Host.Focus(FocusState.Programmatic);
		}

		private void EndAlignment()
		{
			_align.IsChecked = false;
			if (_picks is not { } picks) return;
			EndDrag();
			HideSnapWindow();
			_picks = null;
			picks.Confirmation?.Hide();
			picks.Lifetime.Cancel();
			picks.Lifetime.Dispose();
			A.Host.Children.Remove(picks.Left.Marks);
			B.Host.Children.Remove(picks.Right.Marks);
			_pointActions.Visibility = Visibility.Collapsed;
			var restore = _restoreTool;
			_restoreTool = null;
			if (!_owner._shutdownRequested) restore?.Invoke();
		}

		internal void CancelAlignment()
		{
			if (!Aligning) return;
			EndAlignment();
			LayoutMode();
			if (Editing) _owner.Scroller.Focus(FocusState.Programmatic);
		}

		internal void UndoAlignmentPoint()
		{
			if (_picks is not { Confirmation:null } picks || !picks.History.TryPop(out var side)) return;
			var points = picks.For(side).Points;
			points.RemoveAt(points.Count-1);
			if (points.Count<2) picks.Prompted=false;
			TargetPane(side);
			RefreshAlignment();
			AlignmentHint();
			side.Host.Focus(FocusState.Programmatic);
		}

		private bool TryRegistration(out ReviewRegistration result)
		{
			result = default;
			return _picks is { } picks && ReviewRegistration.TryFit(picks.Left.Points,picks.Right.Points,out result);
		}

		private void FinishAlignment()
		{
			if (_picks is not { Confirmation:null } picks || !CanHandoff() || Problem()!=null ||
				!TryRegistration(out var match)) return;
			HideSnapWindow();
			UiCommand.Start(()=>ConfirmAlignmentAsync(picks,match),ex=>Message(ex.Message));
		}

		private async Task ConfirmAlignmentAsync(PointSession picks,ReviewRegistration match)
		{
			int count = picks.Left.Points.Count;
			string summary = DraftText($"已选 {count} 组对应点。以 A 图为基准调整 B 图，完成后恢复同步平移和缩放。",
				$"{count} pairs selected. Align B to A and resume linked pan and zoom.");
			var content = new StackPanel { Spacing=10 };
			content.Children.Add(new TextBlock { Text=summary,TextWrapping=TextWrapping.Wrap,MaxWidth=390,
				HorizontalAlignment=HorizontalAlignment.Left,FontSize=UiTypography.Body });
			var values = FlatLabel(DraftText($"B 图比例  {match.Scale*100:0.##}%     旋转角度  {match.Angle*180/Math.PI:0.##}°",
				$"B scale  {match.Scale*100:0.##}%     Rotation  {match.Angle*180/Math.PI:0.##}°"));
			values.Margin = new Thickness(9,6,9,6);
			content.Children.Add(FlatFrame(_owner,values));
			var dialog = new ContentDialog
			{
				Tag="ReviewAlignmentConfirm", Content=content,
				PrimaryButtonText=DraftText("确认对齐","Align"),
				SecondaryButtonText=DraftText("继续取点","Keep picking"),
				CloseButtonText=DraftText("取消对齐","Cancel"),
				DefaultButton=ContentDialogButton.Primary
			};
			MovableDialog.Enable(dialog,DraftText("确认点选对齐","Confirm alignment"));
			picks.Confirmation=dialog;
			picks.Prompted=true;
			ContentDialogResult answer;
			try { answer=await DialogHost.ShowAsync(dialog,_owner.RootGrid); }
			finally { picks.Confirmation=null; }
			if (_closed || !Mounted || _picks!=picks) return;
			if (answer==ContentDialogResult.None) { CancelAlignment(); return; }
			if (answer==ContentDialogResult.Secondary)
			{
				picks.Target.Host.Focus(FocusState.Programmatic);
				AlignmentHint();
				return;
			}
			if (!CanHandoff() || Problem()!=null) return;
			SetSheetScale(match.Scale);
			_angle = match.Angle;
			// Keep the area the user located in A. Neither temporary B navigation
			// nor any display zoom enters the physical registration.
			_view = picks.Left.View with { OffsetX=match.X, OffsetY=match.Y };
			EndAlignment();
			LayoutMode();
			if (Editing) _owner.Scroller.Focus(FocusState.Programmatic);
		}

		private void AlignmentHint()
		{
			if (_picks is not { } picks) return;
			int a = picks.Left.Points.Count, b = picks.Right.Points.Count;
			_progress.Text = $"A {a}   B {b}  ";
			_undoPoint.IsEnabled = picks.History.Count>0;
			_applyPoints.IsEnabled = TryRegistration(out _);
			string hint;
			if (a!=b)
			{
				string next = (a>b?"B":"A")+(Math.Min(a,b)+1);
				hint = DraftText($"请取对应点 {next}，两图按编号配对。",$"Pick {next} next. Match points by number.");
			}
			else if (a<2) hint = DraftText("两图独立平移和缩放，每图按相同顺序取至少两点。","Pan and zoom separately. Pick at least two points per sheet in order.");
			else if (!_applyPoints.IsEnabled) hint = DraftText("点位无法对齐，请检查顺序和间距。","Check point order and spacing.");
			else hint = DraftText("按 Enter 完成对齐，或继续添加对应点。","Press Enter to apply or add more pairs.");
			if (AlignmentSnap && (!picks.Left.Ready || !picks.Right.Ready))
				hint = DraftText("正在准备捕捉…  ","Preparing snaps…  ")+hint;
			else if (!AlignmentSnap)
				hint = DraftText("自由取点  ·  ","Free pick  ·  ")+hint;
			Message(hint+DraftText("  ·  Backspace 撤回 · Esc 取消","  ·  Backspace to undo · Esc to cancel"));
		}

		private void RefreshAlignment(bool rendered=false)
		{
			if (_picks is not { } picks || Problem()!=null) return;
			// Give the first two-pane image priority over both snap indexes.
			HideSnapWindow();
			RefreshSide(A,picks.Left);
			RefreshSide(B,picks.Right);

			void RefreshSide(Side side, PickSheet sheet)
			{
				if (sheet.Generation != side.Generation)
				{
					sheet.Index = null;
					sheet.Ready = false;
					if (rendered)
					{
						sheet.Generation = side.Generation;
						_ = IndexAsync(side,sheet,side.Current!,side.Index,side.Generation,picks.Lifetime.Token);
					}
				}
				var paper = side.Current!.Pages[side.Index];
				var pose = Placement(side);
				sheet.Marks.Children.Clear();
				for (int n=0; n<sheet.Points.Count; n++)
				{
					var pt = sheet.Points[n];
					var screen = pose.Map(new(pt.X/paper.Unit+paper.W/2,pt.Y/paper.Unit+paper.H/2));
					var color = BrushFromArgb(side.Second?0xffb94023:0xff0067b8);
					var ring = new Ellipse { Width=12, Height=12, Stroke=BrushFromArgb(0xffffffff), StrokeThickness=2, Fill=color };
					Canvas.SetLeft(ring,screen.X-6); Canvas.SetTop(ring,screen.Y-6);
					sheet.Marks.Children.Add(ring);
					var label = new Border { Background=color, CornerRadius=new CornerRadius(3), Padding=new Thickness(4,1,4,1),
						Child=new TextBlock { Text=side.Id+(n+1), FontSize=12, Foreground=BrushFromArgb(0xffffffff) } };
					Canvas.SetLeft(label,screen.X+7); Canvas.SetTop(label,screen.Y-21);
					sheet.Marks.Children.Add(label);
				}
			}
		}

		private async Task IndexAsync(Side side,PickSheet target,Sheet sheet,int page,int generation,CancellationToken token)
		{
			try
			{
				using var gate = await PdfiumGate.EnterAsync(token);
				if (token.IsCancellationRequested || side.Current!=sheet || side.Generation!=generation) return;
				var hidden = sheet.Layers.Where(l=>!l.Visible).Select(l=>l.Index).ToArray();
				var index = await Task.Run(()=>ContentSnapIndex.FromPage(sheet.Document,page,hidden,token,displayOrientation:true),token);
				if (!token.IsCancellationRequested && side.Generation==generation) target.Index = index;
			}
			catch (OperationCanceledException) when (token.IsCancellationRequested) { }
			catch (Exception e) { Logger.Info($"[REVIEW] snap index {side.Id}: {e.Message}"); }
			finally
			{
				if (!token.IsCancellationRequested && side.Generation==generation)
				{
					target.Ready = true;
					if (_hover==side) PreviewAlignment(side,_hoverPosition);
					AlignmentHint();
				}
			}
		}

		private readonly Canvas _magnifier = new() { Width=136, Height=100, Background=BrushFromArgb(0xffffffff),
			Clip=new RectangleGeometry { Rect=new Rect(0,0,136,100) }, IsHitTestVisible=false };
		private readonly Image _detail = new() { Stretch=Stretch.Fill };
		private readonly TextBlock _snapLabel = new() { FontSize=12, Foreground=BrushFromArgb(0xffffffff) };
		private readonly Ellipse _target = new() { Width=14, Height=14, StrokeThickness=2, IsHitTestVisible=false };
		private Border? _snapWindow;
		private Side? _hover;
		private Point _hoverPosition;

		private void HideSnapWindow()
		{
			if (_hover == null) return;
			_detailRequest?.Cancel();
			_detailRequest = null;
			_detailTarget = null;
			_hover.Host.Children.Remove(_snapWindow!);
			_hover.Host.Children.Remove(_target);
			_detail.Source = null;
			_hover = null;
		}

		private void PreviewAlignment(Side side, Point position)
		{
			if (!PickPoint(side,position,out var point,out var kind))
			{
				HideSnapWindow();
				return;
			}
			if (_snapWindow == null)
			{
				_magnifier.Children.Add(_detail);
				var accent = BrushFromArgb(0xff0067b8);
				_magnifier.Children.Add(new Line { X1=54, X2=82, Y1=50, Y2=50, Stroke=accent, StrokeThickness=1.5 });
				_magnifier.Children.Add(new Line { X1=68, X2=68, Y1=36, Y2=64, Stroke=accent, StrokeThickness=1.5 });
				var badge = new Border { Child=_snapLabel, Background=BrushFromArgb(0xed203346), Padding=new Thickness(5,2,5,2) };
				Canvas.SetTop(badge,78);
				_magnifier.Children.Add(badge);
				_snapWindow = new Border { Child=_magnifier, BorderThickness=new Thickness(2), BorderBrush=accent,
					IsHitTestVisible=false };
			}
			if (_hover!=side)
			{
				HideSnapWindow();
				_hover = side;
				side.Host.Children.Add(_target);
				side.Host.Children.Add(_snapWindow);
			}
			_hoverPosition = position;
			var xy = Placement(side).Map(point);
			double x = xy.X, y = xy.Y;
			_target.Stroke = BrushFromArgb(kind.Length==0?0xff0067b8:0xff00934d);
			Canvas.SetLeft(_target,x-7);
			Canvas.SetTop(_target,y-7);
			var sheet = _picks!.For(side);
			string label = kind.Length!=0 ? UiText.L(kind) : AlignmentSnap && !sheet.Ready ? DraftText("准备捕捉","Loading")
				: DraftText("自由点","Free");
			_snapLabel.Text = $"{side.Id}{sheet.Points.Count+1}  ·  {label}";
			// Magnify the projected bitmap, including its transient zoom/pan offsets.
			if (_detailTarget is not { } previous || !previous.Equals(point))
			{
				_detailTarget = point;
				_detail.Source = side.Image.Source;
				_detail.Width = side.Image.Width*4;
				_detail.Height = side.Image.Height*4;
				Canvas.SetLeft(_detail,68+(Canvas.GetLeft(side.Image)-x)*4);
				Canvas.SetTop(_detail,50+(Canvas.GetTop(side.Image)-y)*4);
				_detailRequest?.Cancel();
				var request = _detailRequest = CancellationTokenSource.CreateLinkedTokenSource(_picks.Lifetime.Token);
				_ = SharpenDetailAsync(side,point,request);
			}
			var box = SnapWindowBounds(side,sheet,x,y);
			Canvas.SetLeft(_snapWindow,box.X);
			Canvas.SetTop(_snapWindow,box.Y);
		}

		// Prefer the upper-right quadrant. Try the other corners before covering
		// a numbered match, and keep the actual pointer and snap ring exposed.
		private static Rect SnapWindowBounds(Side side,PickSheet sheet,double x,double y)
		{
			double maxX = Math.Max(0,side.Host.ActualWidth-140);
			double maxY = Math.Max(0,side.Host.ActualHeight-104);
			Rect best = default;
			int minCost = int.MaxValue;
			for (int corner=0; corner<4; corner++)
			{
				double left = Math.Clamp((corner&2)==0 ? x+20 : x-160,0,maxX);
				double top = Math.Clamp((corner&1)==0 ? y-124 : y+20,0,maxY);
				int cost = x>=left-12 && x<=left+152 && y>=top-12 && y<=top+116 ? int.MaxValue/2 : 0;
				foreach (FrameworkElement mark in sheet.Marks.Children)
				{
					double mx = Canvas.GetLeft(mark), my = Canvas.GetTop(mark);
					double width = mark is Border ? Math.Max(32,mark.ActualWidth) : 12;
					if (mx+width>=left-4 && mx<=left+144 && my+22>=top-4 && my<=top+108) cost++;
				}
				if (cost>=minCost) continue;
				best = new Rect(left,top,140,104);
				if (cost==0) break;
				minCost = cost;
			}
			return best;
		}

		private CancellationTokenSource? _detailRequest;
		private PdfPoint? _detailTarget;

		// Keep the hover path synchronous. Once the pick settles, replace the
		// stretched preview with a small native render centred on the exact hit.
		private async Task SharpenDetailAsync(Side side,PdfPoint point,CancellationTokenSource request)
		{
			var token = request.Token;
			try
			{
				await Task.Delay(90,token);
				if (request!=_detailRequest || side.Current is not { } sheet || side.Host.XamlRoot==null) return;
				var pose = Placement(side);
				double dpi = Math.Clamp(side.Host.XamlRoot.RasterizationScale,1,4);
				int width = (int)Math.Round(136*dpi), height = (int)Math.Round(100*dpi);
				var focus = (pose with { X=0,Y=0,Scale=pose.Scale*dpi*4 }).Map(point);
				var key = new FrameKey(sheet.Document,side.Index,side.Generation,pose.Scale*dpi*4,
					width/2d-focus.X,height/2d-focus.Y,width,height,false,pose.Angle,_owner._annotationsVisible);
				var raster = await RenderAsync(key,null,token);
				if (request!=_detailRequest || side.Generation!=key.Generation || side.Current!=sheet) return;
				_detail.Source = SpreadBitmap(raster.Pixels,width,height);
				_detail.Width = 136;
				_detail.Height = 100;
				Canvas.SetLeft(_detail,0);
				Canvas.SetTop(_detail,0);
			}
			catch (OperationCanceledException) when (token.IsCancellationRequested) { }
			catch (Exception e) { Logger.Info($"[REVIEW] snap preview: {e.Message}"); }
			finally
			{
				if (request==_detailRequest) _detailRequest=null;
				request.Dispose();
			}
		}

		private bool PickPoint(Side side,Point position,out PdfPoint point,out string kind)
		{
			point = default;
			kind = "";
			if (_picks is not { Confirmation:null } picks || Problem()!=null || Last is not { Split:true } frame ||
				side.Image.Source==null || side.EditingLayers || side.Generation!=(side.Second?frame.Second:frame.First).Key.Generation)
				return false;
			var paper = side.Current!.Pages[side.Index];
			var pose = Placement(side);
			point = pose.Unmap(new(position.X,position.Y));
			if (!InPage(point)) return false;
			var targets = _owner.SnapTargets;
			if (targets==0) targets = ContentSnapIndex.Targets.Intersection | ContentSnapIndex.Targets.Endpoint;
			var index = picks.For(side).Index;
			if (AlignmentSnap && index!=null && index.TrySnap(point,_owner.SnapSensitivity.Value/pose.Scale,out var hit,out var type,targets) && InPage(hit))
			{
				point = hit;
				kind = type;
			}
			return true;
			bool InPage(PdfPoint pt) => pt.X>=0 && pt.X<=paper.W && pt.Y>=0 && pt.Y<=paper.H;
		}

		private void AlignAt(Side side,Point position)
		{
			if (_picks is not { } picks || !PickPoint(side,position,out var point,out _)) return;
			var sheet = picks.For(side);
			if (AlignmentSnap && !sheet.Ready) { AlignmentHint(); return; }
			var paper = side.Current!.Pages[side.Index];
			var centred = new PdfPoint((point.X-paper.W/2)*paper.Unit,(point.Y-paper.H/2)*paper.Unit);
			double pixels = Placement(side).Scale/paper.Unit;
			if (sheet.Points.Any(pt=>Distance(pt,centred)*pixels < 2))
			{
				Message(DraftText("该点已选，请换一个位置，或放大后再选。","Point already selected. Choose another location or zoom in."));
				return;
			}
			TargetPane(side);
			sheet.Points.Add(centred);
			picks.History.Push(side);
			RefreshAlignment();
			AlignmentHint();
			if (!picks.Prompted && _applyPoints.IsEnabled) FinishAlignment();
		}
	}
}
