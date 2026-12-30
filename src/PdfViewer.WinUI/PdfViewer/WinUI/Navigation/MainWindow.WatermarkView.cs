// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PdfViewer.Annotations;
using PdfViewer.Services.Watermarks;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;
using WinRT.Interop;
using IOPath = System.IO.Path;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private static WriteableBitmap MarkBitmap(RenderedBitmap bitmap,MarkBox? crop=null)
	{
		int x=0,y=0,w=bitmap.Width,h=bitmap.Height;
		if(crop is {} b && b.Valid)
		{
			x=Math.Clamp((int)(b.X*w)-2,0,w-1);y=Math.Clamp((int)(b.Y*h)-2,0,h-1);
			w=Math.Clamp((int)Math.Ceiling(b.Width*w)+4,1,w-x);
			h=Math.Clamp((int)Math.Ceiling(b.Height*h)+4,1,h-y);
		}
		var result=new WriteableBitmap(w,h);
		using var data=System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsStream(result.PixelBuffer);
		for(int i=0;i<h;i++)data.Write(bitmap.Pixels,((y+i)*bitmap.Width+x)*4,w*4);
		result.Invalidate();
		return result;
	}

	private sealed class MarkViewport
	{
		private sealed class Pane
		{
			internal readonly Canvas Area=new(){Background=new SolidColorBrush(Microsoft.UI.Colors.Transparent)};
			internal readonly Image Drawing=new(){Stretch=Stretch.Fill};
			internal readonly Border Highlight=new(){BorderBrush=new SolidColorBrush(Microsoft.UI.Colors.DodgerBlue),
				BorderThickness=new Thickness(2),IsHitTestVisible=false,Visibility=Visibility.Collapsed};
			internal readonly Grid View;
			internal readonly TextBlock Caption;
			internal Pane(string label)
			{
				Area.Children.Add(Drawing);Area.Children.Add(Highlight);
				Caption=MarkText(label);View=MarkGrid("a1",Caption,Area);
				AutomationProperties.SetName(Area,label);
			}
			public (double X,double Y) Map(Windows.Foundation.Point p) =>
				(Math.Clamp((p.X-Canvas.GetLeft(Drawing))/Drawing.Width,0,1),
				 Math.Clamp((p.Y-Canvas.GetTop(Drawing))/Drawing.Height,0,1));
		}
		private readonly Pane left=new(FlatText("原图","Original")),right=new(FlatText("删除预览","After removal"));
		private readonly Grid images;
		private readonly ComboBox mode=OutputChoice("",FlatText("双图对比","Compare"),FlatText("原图","Original"),FlatText("删除预览","After"));
		private readonly TextBlock zoomText=MarkText("100%");
		private double x=.5,y=.5,zoom=1,aspect=1;
		private MarkBox? box,drag,hot;
		private readonly Microsoft.UI.Xaml.Shapes.Rectangle hotspot=new()
		{
			Stroke=new SolidColorBrush(Microsoft.UI.Colors.DarkOrange),StrokeThickness=2,
			StrokeDashArray=new DoubleCollection{4,2},Visibility=Visibility.Collapsed,IsHitTestVisible=false
		};
		private bool output;
		public void ShowReview()
		{
			output=false;Select(false);mode.SelectedIndex=0;mode.Visibility=Visibility.Visible;
			Clear(true);UpdateMode();
		}
		public void ShowOutput()
		{
			output=true;Select(false);mode.SelectedIndex=1;mode.Visibility=Visibility.Collapsed;
			Clear(true);UpdateMode();
		}
		public void Hotspot(MarkBox? bounds,bool remove)
		{
			hot=bounds;
			left.Caption.Text=(output?FlatText("处理结果","Result"):FlatText("原图","Original"))+
				(hot==null?"":remove?FlatText(" · 虚线热点拟删除"," · Dashed link to remove"):FlatText(" · 虚线热点保留"," · Dashed link retained"));
			Layout();
		}
		private Pane? active;
		private Windows.Foundation.Point start;
		private bool selecting;
		public Action<MarkBox>? Pick;
		public readonly Grid View;
		public bool Selecting=>selecting;
		internal Canvas Source=>left.Area;
		internal bool HasAfter=>right.Drawing.Source!=null;
		public MarkViewport(MainWindow owner)
		{
			left.Area.Children.Add(hotspot);
			mode.Header=null;mode.MinWidth=0;mode.Name="WatermarkCompare";
			images=MarkGrid(">11",left.View,right.View);
			images.Background=owner.ContractBrush("HeaderBg");
			images.Padding=new Thickness(8);
			mode.SelectionChanged+=(_,_)=>UpdateMode();
			View=MarkGrid("a1",MarkBar(mode,FlatAction("−",()=>Zoom(.75)),zoomText,FlatAction("+",()=>Zoom(1.35)),
				FlatAction(FlatText("整页","Fit"),()=>Focus(null)),FlatAction(FlatText("放大目标","Locate"),()=>Focus(box))),images);
			left.Area.Name="WatermarkOriginal";right.Area.Name="WatermarkResult";
			foreach(var p in new[]{left,right})
			{
				p.Area.SizeChanged+=(_,_)=>Layout();
				p.Area.PointerWheelChanged+=(_,e)=>
				{
					var point=e.GetCurrentPoint(p.Area);
					if(!Ready(p))return;
					var at=p.Map(point.Position);
					double old=zoom;Zoom(point.Properties.MouseWheelDelta>0?1.25:.8);
					x=Math.Clamp(at.X+(x-at.X)*old/zoom,0,1);y=Math.Clamp(at.Y+(y-at.Y)*old/zoom,0,1);
					Layout();e.Handled=true;
				};
				p.Area.PointerPressed+=(_,e)=>
				{
					var point=e.GetCurrentPoint(p.Area);
					if(!Ready(p) || !point.Properties.IsLeftButtonPressed)return;
					start=point.Position;active=p;p.Area.CapturePointer(e.Pointer);e.Handled=true;
				};
				p.Area.PointerMoved+=(_,e)=>
				{
					if(active!=p)return;
					var q=e.GetCurrentPoint(p.Area).Position;
					if(selecting)drag=Bounds(p,start,q);
					else
					{
						x=Math.Clamp(x-(q.X-start.X)/p.Drawing.Width,0,1);
						y=Math.Clamp(y-(q.Y-start.Y)/p.Drawing.Height,0,1);
						start=q;
					}
					Layout();e.Handled=true;
				};
				p.Area.PointerReleased+=(_,e)=>
				{
					if(active!=p)return;
					var chosen=Bounds(p,start,e.GetCurrentPoint(p.Area).Position);
					active=null;drag=null;p.Area.ReleasePointerCapture(e.Pointer);e.Handled=true;
					if(selecting && chosen.Valid)Pick?.Invoke(chosen);
					Layout();
				};
				p.Area.PointerCaptureLost+=(_,_)=>{if(active==p){active=null;drag=null;Layout();}};
			}
		}
		private static bool Ready(Pane p)=>p.Drawing.Source!=null && p.Drawing.Width>0 && p.Drawing.Height>0;
		private static MarkBox Bounds(Pane p,Windows.Foundation.Point a,Windows.Foundation.Point b)
		{
			var u=p.Map(a);var v=p.Map(b);
			return new(Math.Min(u.X,v.X),Math.Min(u.Y,v.Y),Math.Abs(u.X-v.X),Math.Abs(u.Y-v.Y));
		}
		public void Select(bool value)
		{
			selecting=value;mode.IsEnabled=!value;
			if(value)mode.SelectedIndex=1;
			else if(mode.SelectedIndex==1)mode.SelectedIndex=0;
			Layout();
		}
		private void UpdateMode()
		{
			left.View.Visibility=mode.SelectedIndex==2?Visibility.Collapsed:Visibility.Visible;
			right.View.Visibility=mode.SelectedIndex==1?Visibility.Collapsed:Visibility.Visible;
			images.ColumnDefinitions[0].Width=new GridLength(mode.SelectedIndex==2?0:1,GridUnitType.Star);
			images.ColumnDefinitions[1].Width=new GridLength(mode.SelectedIndex==1?0:1,GridUnitType.Star);
			Layout();
		}
		public void Clear(bool all)
		{
			hotspot.Visibility=Visibility.Collapsed;hot=null;
			if(all)left.Drawing.Source=null;
			right.Drawing.Source=null;right.Highlight.Visibility=Visibility.Collapsed;
		}
		public void Set(WriteableBitmap original,WriteableBitmap? edited,MarkBox? target,bool focus)
		{
			left.Drawing.Source=original;right.Drawing.Source=edited;
			aspect=(double)original.PixelWidth/original.PixelHeight;box=target;
			if(focus)Focus(hot is {} link && target is {} b ? b.Union(link) : target);else Layout();
		}
		private void Focus(MarkBox? region)
		{
			x=y=.5;zoom=1;
			if(region is {} b && b.Valid)
			{
				x=b.X+b.Width/2;y=b.Y+b.Height/2;
				zoom=Math.Clamp(.68/Math.Max(b.Width,b.Height),1,16);
			}
			Layout();
		}
		private void Zoom(double factor){zoom=Math.Clamp(zoom*factor,1,32);Layout();}
		private void Layout()
		{
			zoomText.Text=$"{zoom*100:0}%";
			foreach(var p in new[]{left,right})
			{
				double w=p.Area.ActualWidth,h=p.Area.ActualHeight;
				if(w<=0 || h<=0)continue;
				p.Area.Clip=new RectangleGeometry{Rect=new Windows.Foundation.Rect(0,0,w,h)};
				double dw=Math.Min(w,h*aspect)*zoom,dh=dw/aspect;
				double ox=dw<=w?(w-dw)/2:Math.Clamp(w/2-x*dw,w-dw,0);
				double oy=dh<=h?(h-dh)/2:Math.Clamp(h/2-y*dh,h-dh,0);
				p.Drawing.Width=dw;p.Drawing.Height=dh;
				Canvas.SetLeft(p.Drawing,ox);Canvas.SetTop(p.Drawing,oy);
				if(p==left)
				{
					hotspot.Visibility=Visibility.Collapsed;
					if(hot is {} hbox && p.Drawing.Source!=null)
					{
						Canvas.SetLeft(hotspot,ox+hbox.X*dw);
						Canvas.SetTop(hotspot,oy+hbox.Y*dh);
						hotspot.Width=hbox.Width*dw;hotspot.Height=hbox.Height*dh;
						hotspot.Visibility=Visibility.Visible;
					}
				}
				if((drag??box) is {} b && p.Drawing.Source!=null && (p==left || drag!=null))
				{
					p.Highlight.Visibility=Visibility.Visible;
					Canvas.SetLeft(p.Highlight,ox+b.X*dw-2);Canvas.SetTop(p.Highlight,oy+b.Y*dh-2);
					p.Highlight.Width=b.Width*dw+4;p.Highlight.Height=b.Height*dh+4;
				}
				else p.Highlight.Visibility=Visibility.Collapsed;
			}
		}
	}
}
