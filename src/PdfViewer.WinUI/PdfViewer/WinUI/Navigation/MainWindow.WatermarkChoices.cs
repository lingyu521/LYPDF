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
	private static TextBlock MarkText(string text) => new() { Text=text, TextWrapping=TextWrapping.Wrap,
		FontSize=UiTypography.Compact, VerticalAlignment=VerticalAlignment.Center };
	private static StackPanel MarkLine(params UIElement[] elements)
	{
		var line=new StackPanel { Orientation=Orientation.Horizontal,Spacing=6 };
		foreach(var element in elements)line.Children.Add(element);
		return line;
	}
	private static ScrollViewer MarkBar(params UIElement[] items) => new()
	{
		Content=MarkLine(items),HorizontalScrollMode=ScrollMode.Enabled,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
		VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollMode=ScrollMode.Disabled
	};
	private static Grid MarkGrid(string shape,params FrameworkElement[] elements)
	{
		var grid=new Grid { ColumnSpacing=8, RowSpacing=6 };
		bool columns=shape.StartsWith('>');
		foreach(char unit in shape.TrimStart('>'))
		{
			var length=unit=='a'?GridLength.Auto:new GridLength(unit-'0',GridUnitType.Star);
			if(columns)grid.ColumnDefinitions.Add(new(){Width=length});else grid.RowDefinitions.Add(new(){Height=length});
		}
		for(int i=0;i<elements.Length;i++)
		{
			grid.Children.Add(elements[i]);
			if(columns) Grid.SetColumn(elements[i],i);else Grid.SetRow(elements[i],i);
		}
		return grid;
	}
	private static string MarkPages(IEnumerable<MarkItem> items)
	{
		var pages=items.Select(i=>i.Page+1).Distinct().Order().ToArray();
		var parts=new List<string>();
		for(int i=0;i<pages.Length;i++)
		{
			int start=pages[i];
			while(i+1<pages.Length && pages[i+1]==pages[i]+1)i++;
			parts.Add(start==pages[i]?start.ToString():$"{start}–{pages[i]}");
		}
		return string.Join(", ",parts);
	}

	private static string MarkLabel(MarkItem item) => item.Kind switch
	{
		MarkKind.HiddenUrl=>FlatText("隐藏网址","Hidden URL")+" · "+item.Detail,
		MarkKind.Vector when item.Reason==MarkEvidence.TaggedPath=>FlatText("矢量水印","Vector watermark"),
		MarkKind.Link=>FlatText("关联外链","Web link")+" · "+item.Detail,
		MarkKind.Form=>FlatText("矢量 / Form","Form"),
		MarkKind.Annotation=>FlatText("水印批注","Watermark annotation"),
		MarkKind.Image=>FlatText("独立图片","Image"),
		MarkKind.Vector=>item.Rule?.Shape.StartsWith("group:",StringComparison.Ordinal)==true
			?FlatText("矢量组合","Path group"):FlatText("矢量路径","Path"),
		_=>FlatText("受保护内容","Protected content")
	};

	private static string MarkWhy(MarkItem item) => item.Reason switch
	{
		MarkEvidence.Own=>FlatText("LYPDF 水印标记","LYPDF watermark tag"),
		MarkEvidence.Standard=>FlatText("标准水印批注","Standard Watermark annotation"),
		MarkEvidence.Artifact=>FlatText("水印属性及独立绘制块","Watermark property and isolated drawing"),
		MarkEvidence.TaggedPath=>FlatText("独立矢量水印，保留下方扫描图。","Tagged vector watermark. The scan is preserved."),
		MarkEvidence.CoveredUrl=>FlatText("网址被扫描图覆盖。删除后画面应保持不变。","URL behind the scan. Removing it must leave the page unchanged."),
		MarkEvidence.LayeredText=>FlatText("独立文字水印，仅移除本次绘制，保留图层","Independent text watermark. The layer is kept."),
		MarkEvidence.Resource=>FlatText("独立资源标为水印","Watermark metadata on a separate resource"),
		MarkEvidence.Associated=>FlatText("同页位置、来源标记及网址动作相符","Same page, matching area, source and URI action"),
		MarkEvidence.Exact=>FlatText("内容指纹相同，请核对","Same content fingerprint. Review first"),
		MarkEvidence.Similar=>FlatText("外观和布局相近，请逐项核对","Similar appearance and layout. Review each match"),
		MarkEvidence.Unmarked=>item.CanRemove?FlatText("框选样本，未标记","Untagged sample"):FlatText("无水印标记，可框选核对","Untagged. Select a sample to check"),
		MarkEvidence.Repeat=>FlatText("多页重复，需框选确认","Repeated. Select a sample to confirm"),
		MarkEvidence.Header=>FlatText("页眉页脚或结构化内容","Header, footer or tagged content"),
		MarkEvidence.Frame=>FlatText("图框、签章或版面元素","Frame, seal or layout element"),
		MarkEvidence.Scan=>FlatText("整页图像，不修改像素","Full page scan. No pixel editing"),
		MarkEvidence.Layer=>FlatText("图层元素，保留原有显隐关系","Layer visibility must be preserved"),
		MarkEvidence.AmbiguousLink=>FlatText("链接来源不明或存在多重关联","Link source or association is uncertain"),
		MarkEvidence.Unsupported=>FlatText("本页结构无法安全分析，跳过","Cannot safely parse this page. Skipped"),
		MarkEvidence.Nested=>FlatText("深层嵌套，不删除外层图形","Nested content. Container protected"),
		MarkEvidence.Tiled=>FlatText("平铺内容待人工核对","Tiled artwork. Review manually"),
		_=>FlatText("内容混合或受保护，无法独立分离","Mixed or protected content cannot be isolated")
	};

	// One check box per group and a navigable list for single calls, including
	// repeated references on the same page. Links never outlive their parent selection.
	private sealed class MarkChoices
	{
		private readonly MainWindow owner;
		private readonly Action changed;
		private readonly ListView groups=new(){Name="WatermarkGroups",SelectionMode=ListViewSelectionMode.Single};
		private readonly ComboBox instances=new(){Name="WatermarkInstance",HorizontalAlignment=HorizontalAlignment.Stretch,MinWidth=0};
		private readonly CheckBox instance=FlatCheck(FlatText("此项","This item"),false);
		private readonly TextBlock reason=MarkText("");
		private readonly List<(CheckBox Check,MarkItem[] Items,Image Thumb)> rows=[];
		private HashSet<string> picked=[];
		private bool filling,pickOnly;
		private readonly TextBlock pageInfo=MarkText("");
		private readonly StackPanel pager;
		private MarkItem[][] partition=[];
		private int slice;
		private const int GroupLimit=60;
		public readonly Grid View;
		private MarkItem[] Current => groups.SelectedIndex>=0 && groups.SelectedIndex<rows.Count?rows[groups.SelectedIndex].Items:[];
		public MarkItem? Target => Current.ElementAtOrDefault(instances.SelectedIndex);
		public MarkChoices(MainWindow host,Action onChange)
		{
			owner=host;changed=onChange;
			groups.SelectionChanged+=(_,_)=>{if(!filling)SetRow();};
			instances.SelectionChanged+=(_,_)=>{if(!filling)Sync();};
			instance.Click+=(_,_)=>{if(Target is {} t)Toggle([t],instance.IsChecked==true);};
			AutomationProperties.SetName(instances,FlatText("逐项核对","Review instances"));
			AutomationProperties.SetName(groups,FlatText("候选分组","Candidate groups"));
			var nav=MarkGrid(">a1aa",FlatAction("‹",()=>Move(-1)),instances,FlatAction("›",()=>Move(1)),instance);
			reason.Foreground=owner.ContractBrush("MutedFg");
			pager=MarkLine(FlatAction("‹",()=>ShowSlice(slice-1,null)),pageInfo,FlatAction("›",()=>ShowSlice(slice+1,null)));
			pager.Visibility=Visibility.Collapsed;
			View=MarkGrid("1aaa",groups,pager,nav,reason);
		}
		private void Move(int delta)
		{
			if(Current.Length!=0)instances.SelectedIndex=(instances.SelectedIndex+Current.Length+delta)%Current.Length;
		}
		public void Fill(IEnumerable<MarkItem> items,HashSet<string> selection,string? focus=null,bool pickSample=false)
		{
			picked=selection;pickOnly=pickSample;
			partition=items.GroupBy(i=>i.Group).OrderBy(g=>g.First().Confidence)
				.ThenBy(g=>g.First().Kind==MarkKind.Link).ThenByDescending(g=>g.Count()).Select(g=>g.ToArray()).ToArray();
			int index=focus==null?0:Array.FindIndex(partition,row=>row.Any(item=>item.Id==focus));
			ShowSlice(Math.Max(0,index)/GroupLimit,focus);
		}
		private void ShowSlice(int index,string? focus)
		{
			filling=true;
			int last=Math.Max(0,(partition.Length-1)/GroupLimit);
			slice=Math.Clamp(index,0,last);
			pager.Visibility=last>0?Visibility.Visible:Visibility.Collapsed;
			pageInfo.Text=FlatText($"分组 {slice+1} / {last+1}",$"Groups {slice+1} / {last+1}");
			instance.Visibility=pickOnly?Visibility.Collapsed:Visibility.Visible;
			groups.Items.Clear();rows.Clear();
			int target=0;
			foreach(var entries in partition.Skip(slice*GroupLimit).Take(GroupLimit))
			{
				var value=entries[0];
				string rank=value.Confidence switch {MarkConfidence.Explicit=>FlatText("明确水印","Confirmed"),
					MarkConfidence.Possible=>FlatText("疑似水印","Possible"),_=>FlatText("建议保留","Keep")};
				string pages=MarkPages(entries);
				var check=FlatCheck("",false);
				if(pickOnly)check.Visibility=Visibility.Collapsed;
				var thumb=new Image{Width=44,Height=34,Stretch=Stretch.Uniform,Visibility=Visibility.Collapsed};
				var head=MarkText($"{rank} · {MarkLabel(value)} × {entries.Length}");
				var hint=MarkText(FlatText("页 ","p. ")+(pages.Length>32?pages[..30]+"…":pages));
				hint.Foreground=owner.ContractBrush("MutedFg");
				var detail=new StackPanel{Children={head,hint}};
				var grid=MarkGrid(">aa1",check,thumb,detail);
				ToolTipService.SetToolTip(grid,MarkWhy(value)+"\n"+pages);
				AutomationProperties.SetName(check,head.Text);
				int rowIndex=rows.Count;
				if(focus!=null && entries.Any(x=>x.Id==focus))target=rowIndex;
				check.Click+=(_,_)=>{filling=true;groups.SelectedIndex=rowIndex;filling=false;
					Toggle(entries,check.IsChecked==true);SetRow();};
				rows.Add((check,entries,thumb));
				groups.Items.Add(new ListViewItem{Content=grid,HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(4,3,4,3)});
			}
			groups.SelectedIndex=rows.Count>0?target:-1;
			SetRow(focus);
		}
		private void SetRow(string? focus=null)
		{
			filling=true;
			var items=Current;
			instances.ItemsSource=items.Select((x,i)=>FlatText($"第 {x.Page+1} 页 · {i+1}/{items.Length}",$"Page {x.Page+1} · {i+1}/{items.Length}")).ToList();
			instances.SelectedIndex=items.Length==0?-1:Math.Max(0,Array.FindIndex(items,x=>x.Id==focus));
			filling=false;Sync();
		}
		private bool Enabled(MarkItem item)=>item.CanRemove && (item.Parent==null || picked.Contains(item.Parent));
		private void Toggle(MarkItem[] items,bool add)
		{
			foreach(var i in items)
				if(add && Enabled(i))picked.Add(i.Id);else picked.Remove(i.Id);
			foreach(var row in partition)
				if(row[0].Kind==MarkKind.Link)
					foreach(var link in row)if(!Enabled(link))picked.Remove(link.Id);
			Sync();
		}
		public MarkItem[] Thumbnails()=>rows.Where(r=>r.Thumb.Source==null && r.Items[0].Kind!=MarkKind.Protected)
			.Select(r=>r.Items[0]).Take(10).ToArray();
		public void Thumb(MarkItem target,ImageSource source)
		{
			var row=rows.FirstOrDefault(x=>x.Items[0].Group==target.Group);
			if(row.Thumb!=null){row.Thumb.Source=source;row.Thumb.Visibility=Visibility.Visible;}
		}
		public void Sync()
		{
			foreach(var row in rows)
			{
				int selected=row.Items.Count(i=>picked.Contains(i.Id));
				row.Check.IsEnabled=row.Items.Any(Enabled);
				row.Check.IsChecked=selected==0?false:selected==row.Items.Length?true:null;
			}
			instance.IsEnabled=Target is {} t && Enabled(t);
			instance.IsChecked=Target is {} i && picked.Contains(i.Id);
			reason.Text=Target==null?FlatText("本范围内没有可列出的候选项","No candidates in this range"):MarkWhy(Target);
			changed();
		}
	}
}
