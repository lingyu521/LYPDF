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
		MarkKind.Removed=>item.Detail==nameof(MarkKind.Link)?FlatText("超链接","Hyperlink"):FlatText("水印","Watermark"),
		MarkKind.MarginText=>FlatText("疑似文字水印 · 待确认","Possible text watermark")+" · "+item.Detail,
		MarkKind.HiddenUrl=>FlatText("隐藏网址","Hidden URL")+" · "+item.Detail,
		MarkKind.Vector when item.Reason==MarkEvidence.TaggedPath=>FlatText("矢量水印","Vector watermark"),
		MarkKind.Link when item.Reason==MarkEvidence.ReviewLink=>FlatText("疑似链接 · 逐条确认","Confirm link individually")+" · "+item.Detail,
		MarkKind.Link when item.Reason==MarkEvidence.RetainedLink=>FlatText("保留热点","Retained hotspot")+" · "+item.Detail,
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
		_ when item.Disposition==MarkDisposition.Removed=>FlatText("已从输出中移除，定位显示原位置。","Removed. Shows the original location."),
		_ when item.Disposition==MarkDisposition.Kept=>FlatText("已取消勾选或排除该页，复查仍在。","Deselected or excluded. Still present."),
		_ when item.Disposition==MarkDisposition.RetainedLink=>FlatText("处理后热点仍有效，未选中或不能安全关联。","Hotspot remains. Not selected or not safely associated."),
		MarkEvidence.Limit=>FlatText("对象过密或解析超限，未核实部分保留。","Density or scan limit reached. Unverified objects are kept."),
		_ when item.Rule?.IsTile==true=>item.CanRemove?FlatText("独立水印证据和规则阵列均已核对。可取消单枚。","Watermark evidence and grid verified. Uncheck individual tiles."):
			FlatText("框选一枚，再选本页或全文匹配。","Select one tile, then match on this page or across pages."),
		_ when item.Reason==MarkEvidence.Tiled=>FlatText("排列或水印证据不足，保留。","Insufficient grid or watermark evidence. Kept."),
		_ when item.Kind==MarkKind.MarginText=>FlatText("独立文字可能含正文、图签或工程标注，请核对位置和内容。","Check the text and location for body text, titles and notes."),
		MarkEvidence.Own=>FlatText("LYPDF 水印标记","LYPDF watermark tag"),
		MarkEvidence.Standard=>FlatText("标准水印批注","Standard Watermark annotation"),
		MarkEvidence.Artifact=>FlatText("水印属性及独立绘制块","Watermark property and isolated drawing"),
		MarkEvidence.TaggedPath=>FlatText("独立矢量水印，保留下方扫描图。","Tagged vector watermark. The scan is preserved."),
		MarkEvidence.CoveredUrl=>FlatText("网址被扫描图覆盖。删除后画面应保持不变。","URL behind the scan. Removing it must leave the page unchanged."),
		MarkEvidence.LayeredText=>FlatText("独立文字水印，仅移除本次绘制，保留图层","Independent text watermark. The layer is kept."),
		MarkEvidence.Resource=>FlatText("独立资源标为水印","Watermark metadata on a separate resource"),
		MarkEvidence.ReviewLink=>FlatText("同域名热点，证据有限。先选水印并开启链接选项，再逐条确认。","Same host. Select the mark, enable links and confirm this hotspot individually."),
		MarkEvidence.RetainedLink=>FlatText("处理后仍有外链。仅定位，不打开。","External link still present. Locate only."),
		MarkEvidence.MarginLink=>FlatText("同页唯一外链，域名、方向、覆盖和跨页位置均匹配。","Unique link on this page. Host, orientation, overlap and repeated position match."),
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
		_=>FlatText("内容混合或受保护，无法独立分离","Mixed or protected content cannot be isolated")
	};

	// One check box per group and a navigable list for single calls, including
	// repeated references on the same page. Links never outlive their parent selection.
	private sealed class MarkChoices
	{
		private readonly MainWindow owner;
		private Action? changed;
		private readonly CheckBox linkOption;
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
		public readonly HashSet<string> Excluded=[];
		private int slice,offset;
		private const int WindowSize=96;
		private const int GroupLimit=60;
		public readonly Grid View;
		private MarkItem[] Current => groups.SelectedIndex>=0 && groups.SelectedIndex<rows.Count?rows[groups.SelectedIndex].Items:[];
		public MarkItem? Target => instances.SelectedIndex<0?null:Current.ElementAtOrDefault(offset+instances.SelectedIndex);
		public MarkChoices(MainWindow host,Action onChange,CheckBox removeLinks)
		{
			owner=host;changed=onChange;linkOption=removeLinks;
			AutomationProperties.SetAutomationId(instance,"WatermarkInstanceCheck");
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
		public void Clear()
		{
			changed=null;filling=true;
			foreach(var row in rows)row.Thumb.Source=null;
			rows.Clear();partition=[];picked=[];Excluded.Clear();instances.ItemsSource=null;groups.Items.Clear();
		}
		private void Move(int delta)
		{
			if(Current.Length==0)return;
			int index=(offset+instances.SelectedIndex+Current.Length+delta)%Current.Length;
			if(index<offset || index>=offset+WindowSize)SetRow(Current[index].Id);
			else instances.SelectedIndex=index-offset;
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
				rank=value.Disposition switch
				{
					MarkDisposition.Removed=>FlatText("已删","Removed"),
					MarkDisposition.Kept=>FlatText("主动保留","Kept"),
					MarkDisposition.Suspected=>FlatText("疑似残留","Possible remainder"),
					MarkDisposition.Unverified=>FlatText("无法核实","Unverified"),
					MarkDisposition.Scan=>FlatText("扫描底图范围","Scan area"),
					MarkDisposition.RetainedLink=>FlatText("保留热点","Retained hotspot"),
					_=>rank
				};
				if(value.Rule?.IsTile==true)rank+=FlatText(" · 平铺"," · Tiles");
				string pages=MarkPages(entries);
				var check=FlatCheck("",false);
				if(pickOnly || value.Reason==MarkEvidence.ReviewLink)check.Visibility=Visibility.Collapsed;
				var thumb=new Image{Width=44,Height=34,Stretch=Stretch.Uniform,Visibility=Visibility.Collapsed};
				var head=MarkText($"{rank} · {MarkLabel(value)} × {entries.Length}");
				head.MaxLines=3;head.TextTrimming=TextTrimming.CharacterEllipsis;
				var hint=MarkText(FlatText("页 ","p. ")+(pages.Length>32?pages[..30]+"…":pages));
				hint.Foreground=owner.ContractBrush("MutedFg");
				var detail=new StackPanel{Children={head,hint}};
				var grid=MarkGrid(">aa1",check,thumb,detail);
				ToolTipService.SetToolTip(grid,MarkLabel(value)+"\n"+MarkWhy(value)+"\n"+pages);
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
			int index=focus==null?0:Math.Max(0,Array.FindIndex(items,x=>x.Id==focus));
			offset=index/WindowSize*WindowSize;
			instances.ItemsSource=items.Skip(offset).Take(WindowSize).Select((x,i)=>
				FlatText($"第 {x.Page+1} 页 · {offset+i+1}/{items.Length}",$"Page {x.Page+1} · {offset+i+1}/{items.Length}")).ToList();
			instances.SelectedIndex=items.Length==0?-1:index-offset;
			filling=false;Sync();
		}
		private bool Enabled(MarkItem item)=>item.CanRemove && (item.Kind!=MarkKind.Link || linkOption.IsChecked==true) && (item.Parent==null || picked.Contains(item.Parent));
		private void Toggle(MarkItem[] items,bool add)
		{
			foreach(var i in items)
				{
				if(add && Enabled(i) && (i.Reason!=MarkEvidence.ReviewLink || items.Length==1))
				{picked.Add(i.Id);Excluded.Remove(i.Id);}
				else if(picked.Remove(i.Id))Excluded.Add(i.Id);
			}
			var parents=items.Where(i=>i.Kind!=MarkKind.Link).Select(i=>i.Id).ToHashSet();
			MarkPlan.SyncLinks(partition.SelectMany(row=>row),picked,linkOption.IsChecked==true,parents);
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
				row.Check.IsEnabled=!pickOnly && row.Items[0].Reason!=MarkEvidence.ReviewLink && row.Items.Any(Enabled);
				row.Check.IsChecked=selected==0?false:selected==row.Items.Length?true:null;
			}
			instance.Content=Target?.Reason==MarkEvidence.ReviewLink?FlatText("确认此链接","Confirm link"):FlatText("此项","This item");
			instance.IsEnabled=!pickOnly && Target is {} t && Enabled(t);
			instance.IsChecked=Target is {} i && picked.Contains(i.Id);
			reason.Text=Target==null?FlatText("本范围内没有可列出的候选项","No candidates in this range"):
				(Current.Length>WindowSize?FlatText($"已载入 {offset+1}–{Math.Min(Current.Length,offset+WindowSize)}，箭头可跨段。",$"Loaded {offset+1}–{Math.Min(Current.Length,offset+WindowSize)}. Use arrows for more. "):"")+
				(Target.Kind==MarkKind.MarginText && Target.Rule?.IsTile!=true && Current.Length>1 && Current.Any(x=>x.Rule?.Fingerprint!=Target.Rule?.Fingerprint)
					?FlatText("主体相似，请逐页核对位置、日期及编号。","Similar text. Check placement, dates and numbers. "):"")+MarkWhy(Target);
			changed?.Invoke();
		}
	}
}
