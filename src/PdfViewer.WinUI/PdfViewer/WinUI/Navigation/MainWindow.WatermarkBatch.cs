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
	private sealed partial class MarkBatchPanel : MarkPanel
	{
		private sealed class Row(MarkFile file)
		{
			public MarkFile File=file;
			public HashSet<string> Picked=[];
			public bool Included=true;
			public Action? Guard;
			public readonly CheckBox Check=FlatCheck("",true);
			public readonly TextBlock Caption=MarkText("");
			public readonly TextBlock Result=MarkText("");
			public readonly ListViewItem Item=new(){Padding=new Thickness(4),HorizontalContentAlignment=HorizontalAlignment.Stretch};
		}
		private readonly List<Row> rows=[];
		private readonly WatermarkBatch service=new(path=>AssemblyMergeDestination.ExistingIdentity(path));
		private readonly ListView files=new(){Name="WatermarkFiles",SelectionMode=ListViewSelectionMode.Single};
		private readonly TextBlock output=MarkText(""),info=MarkText("");
		private readonly MarkRule? rule;
		private readonly MarkChoices choices;
		private readonly CheckBox recurse=FlatCheck(FlatText("含子目录","Subfolders"),false);
		private readonly CheckBox useRule=FlatCheck(FlatText("复用样本","Reuse sample"),false);
		private readonly CheckBox links=FlatCheck(FlatText("关联外链","Related links"),true);
		private readonly Button retry;
		private string? folder;
		private Row? Active=>files.SelectedIndex>=0 && files.SelectedIndex<rows.Count?rows[files.SelectedIndex]:null;
		public MarkBatchPanel(MainWindow owner,MarkRule? sample) :
			base(owner,FlatText("批量识别与删除水印","Batch watermark removal"),"watermarkBatch")
		{
			rule=sample;
			useRule.IsChecked=rule!=null;useRule.IsEnabled=rule!=null;
			useRule.Click+=(_,_)=>Reset();links.Click+=(_,_)=>Links();
			choices=new(owner,Update);
			files.SelectionChanged+=(_,_)=>Select();
			var add=FlatAction(FlatText("添加文件…","Add files…"),()=>Add(false));
			var directory=FlatAction(FlatText("添加文件夹…","Add folder…"),()=>Add(true));
			var dest=FlatAction(FlatText("输出目录…","Output folder…"),Destination);
			var inspect=FlatAction(FlatText("预检","Preflight"),()=>Inspect(false));
			inspect.Name="WatermarkInspect";
			retry=FlatAction(FlatText("重新预检失败项","Recheck failures"),()=>Inspect(true));
			var clear=FlatAction(FlatText("清空","Clear"),()=>{rows.Clear();files.Items.Clear();Select();});
			var strip=MarkBar(add,directory,recurse,dest,clear);
			var filters=MarkBar(inspect,retry,useRule,links);
			info.IsTextSelectionEnabled=true;
			info.MaxLines=3;info.TextTrimming=TextTrimming.CharacterEllipsis;
			output.IsTextSelectionEnabled=true;
			var review=MarkGrid(Width<690?"11":">55",files,choices.View);
			Build(MarkGrid("aa1aa",strip,filters,review,info,output));
			Dialog.PrimaryButtonText=FlatText("确认另存副本","Save selected copies");
			Status.Text=FlatText("默认写入各源文件旁的 LYPDF-Clean 文件夹。未签名且允许编辑的文件才能处理。",
				"New copies go in LYPDF-Clean beside each source. Only unsigned, editable files are processed.");
			Update();
		}

		private string? Folder(string title)=>Win32FileDialog.OpenFile(WindowNative.GetWindowHandle(Owner),
			folder??FilePickers.DirOf(Owner._docPath),FlatText("文件夹","Folder"),"*",title,pickFolder:true);
		private void Destination()
		{
			try
			{
				if(Folder(FlatText("输出目录","Output folder")) is not {} dest)return;
				folder=dest;Reset();
			}
			catch(Exception e){Status.Text=e.Message;}
		}
		private void Reset()
		{
			var completed=rows.Where(r=>r.File.Status is MarkStatus.Written or MarkStatus.WrittenWarning).ToArray();
			var next=service.Queue(rows.Except(completed).Select(r=>r.File.Path),folder,completed.Select(r=>r.File));
			rows.Clear();files.Items.Clear();
			foreach(var row in completed){rows.Add(row);files.Items.Add(row.Item);}
			Append(next);Status.Text=FlatText("设置已更改，请重新预检。","Settings changed. Run preflight again.");
		}
		private void Links()
		{
			foreach(var row in rows.Where(r=>r.File.Status==MarkStatus.Ready))
				foreach(var link in row.File.Items.Where(i=>i.Kind==MarkKind.Link && i.CanRemove))
					if(links.IsChecked==true && row.Picked.Contains(link.Parent!))row.Picked.Add(link.Id);
					else row.Picked.Remove(link.Id);
			choices.Sync();Update();
		}
		private void Add(bool directory)
		{
			Run(FlatText("正在收集文件…","Collecting files…"),async token=>
			{
				IEnumerable<string> paths;
				if(directory)
				{
					var path=Folder(FlatText("添加文件夹","Add folder"));
					if(path==null)throw new OperationCanceledException();
					bool deep=recurse.IsChecked==true;
					paths=WatermarkBatch.Collect(path,folder,deep,token);
				}
				else
				{
					var picker=new Windows.Storage.Pickers.FileOpenPicker();
					InitializeWithWindow.Initialize(picker,WindowNative.GetWindowHandle(Owner));
					picker.FileTypeFilter.Add(".pdf");
					paths=(await picker.PickMultipleFilesAsync()).Select(f=>f.Path).ToArray();
				}
				var prior=rows.Select(r=>r.File).ToList();
				var queue=await Task.Run(()=>service.Queue(paths,folder,prior),token);
				Append(queue);
				Status.Text=FlatText($"新增 {queue.Count} 个文件，重复文件已忽略。请先预检。",$"Added {queue.Count} files. Duplicates ignored. Run preflight.");
			});
		}
		private void Append(IEnumerable<MarkFile> queue)
		{
			foreach(var f in queue)
			{
				var row=new Row(f);
				row.Caption.Text=IOPath.GetFileName(f.Path);row.Result.Foreground=Owner.ContractBrush("MutedFg");
				row.Item.Content=MarkGrid(">a1",row.Check,new StackPanel{Children={row.Caption,row.Result}});
				AutomationProperties.SetName(row.Check,row.Caption.Text);
				row.Check.Click+=(_,_)=>{row.Included=row.Check.IsChecked==true;files.SelectedItem=row.Item;Update();};
				rows.Add(row);files.Items.Add(row.Item);
			}
			if(files.SelectedIndex<0 && rows.Count>0)files.SelectedIndex=0;
			Select();
		}
		private void Select()
		{
			var row=Active;
			choices.Fill(row?.File.Items??[],row?.Picked??[]);
			choices.View.IsHitTestVisible=row?.File.Status==MarkStatus.Ready;
			info.Text=row==null?"":row.File.Path+"\n→ "+row.File.Output+(row.File.Error==""?"":"\n"+row.File.Error);
			ToolTipService.SetToolTip(info,info.Text);
			Update();
		}
		private Action Watch(MarkFile file)
		{
			var tracked=Owner._book.Sessions.Where(s=>!string.IsNullOrEmpty(s.FilePath) &&
				AssemblyMergeDestination.ExistingIdentity(s.FilePath)==file.Identity).Select(s=>(Session:s,Doc:s.Doc,Version:s.Doc?.ContentVersion)).ToList();
			void Check()
			{
				foreach(var state in tracked)
					if(!Owner._book.Sessions.Contains(state.Session) || state.Doc!=state.Session.Doc || state.Doc==null ||
						state.Doc.IsDisposed || state.Doc.ContentVersion!=state.Version || state.Session.HasUnsavedAnnotations ||
						state.Doc.GetOriginalSha256()!=file.Hash)
						throw new IOException(FlatText("打开的文档有未保存或外部更改，请保存后重新预检。","Open document changed. Save it and run preflight again."));
			}
			Check();return Check;
		}
		private void Inspect(bool failedOnly)
		{
			Run(FlatText("正在逐文件预检…","Checking each file…"),async token=>
			{
				var todo=rows.Where(r=>failedOnly?r.File.Retryable:r.File.Status==MarkStatus.NotStarted).ToList();
				var sample=useRule.IsChecked==true?rule:null;
				int count=0;
				foreach(var row in todo)
				{
					token.ThrowIfCancellationRequested();
					Status.Text=FlatText("预检 ","Checking ")+$"{++count}/{todo.Count} · {row.Caption.Text}";
					row.File=await service.InspectAsync(row.File,sample,token);
					if(row.File.Status==MarkStatus.Ready)
					{
						try{row.Guard=Watch(row.File);}
						catch(Exception e){row.File=row.File with{Status=MarkStatus.Changed,Error=e.Message};}
					}
					row.Picked=row.File.Items.Where(x=>x.DefaultSelected && (links.IsChecked==true || x.Kind!=MarkKind.Link)).Select(x=>x.Id).ToHashSet();
					row.Included=row.File.Status==MarkStatus.Ready;
					Update();
				}
				var first=rows.FirstOrDefault(r=>r.File.Status==MarkStatus.Ready);
				if(first!=null)files.SelectedItem=first.Item;
				Select();
				Status.Text=sample==null?FlatText("逐文件检查页码、删除和保留项，确认后另存。","Review pages, removals and retained items before saving."):
					FlatText("已在每份文件重新匹配样本，请逐文件勾选。","Sample matched independently in each file. Check the desired matches.");
			});
		}
		protected override void Submit()
		{
			var jobs=rows.Where(r=>r.File.Status==MarkStatus.Ready).Select(r=>(Row:r,Ids:r.Included?r.File.Selection(r.Picked):Array.Empty<string>())).ToList();
			Run(FlatText("正在写入副本…","Writing copies…"),async token=>
			{
				int n=0;
				foreach(var job in jobs)
				{
					var row=job.Row;
					if(token.IsCancellationRequested)
					{
						row.File=row.File with {Status=MarkStatus.NotStarted};continue;
					}
					Status.Text=$"{++n}/{jobs.Count} · "+row.Caption.Text;
					row.File=await service.WriteAsync(row.File,job.Ids,token,row.Guard);
					Update();
				}
				Select();
				Status.Text=token.IsCancellationRequested?FlatText("已取消，已写入的副本保留。","Canceled. Completed copies kept."):
					FlatText("已完成逐文件处理。可重新预检失败项。","Finished. Failed items can be checked again.");
			});
		}
		private static string State(MarkStatus status)=>status switch
		{
			MarkStatus.NotStarted=>FlatText("未开始","Not started"),MarkStatus.Ready=>FlatText("已预检","Ready"),
			MarkStatus.Skipped=>FlatText("跳过","Skipped"),MarkStatus.Written=>FlatText("成功","Saved"),
			MarkStatus.WrittenWarning=>FlatText("已写入，有警告","Saved with warning"),
			MarkStatus.Changed=>FlatText("源已变化","Changed"),MarkStatus.Canceled=>FlatText("已取消","Canceled"),
			MarkStatus.Restricted=>FlatText("跳过，已签名或受限","Signed or restricted"),
			_=>FlatText("失败","Failed")
		};
		protected override void Update()
		{
			int total=0,targets=0;
			foreach(var row in rows)
			{
				var file=row.File;
				var count=row.Included?file.Selection(row.Picked).Length:0;
				if(file.Status==MarkStatus.Ready && count>0){targets++;total+=count;}
				row.Check.IsChecked=row.Included;row.Check.IsEnabled=file.Status==MarkStatus.Ready;
				var pages=MarkPages(file.Items.Where(i=>i.CanRemove));
				if(pages.Length>34)pages=pages[..32]+"…";
				row.Result.Text=State(file.Status)+(file.Pages==0?"":FlatText($" · {file.Pages} 页 · 选 {count} · 留 {file.Items.Count-count}",
					$" · {file.Pages} pages · {count} picked · {file.Items.Count-count} kept"))+(pages.Length>0?" · "+pages:"");
				ToolTipService.SetToolTip(row.Item,file.Path+"\n→ "+file.Output+"\n"+file.Error);
			}
			output.Text=FlatText("输出　","Output  ")+(folder??FlatText("源目录 / ","Source / ")+WatermarkBatch.FolderName);
			Summary.Text=string.Join("   ",rows.GroupBy(r=>r.File.Status).Select(g=>State(g.Key)+" "+g.Count()))+
				FlatText($"　待写入 {targets} 份，移除 {total} 项",$"   {targets} copies, {total} removals");
			retry.IsEnabled=rows.Any(r=>r.File.Retryable && r.File.Status!=MarkStatus.NotStarted);
			Dialog.IsPrimaryButtonEnabled=!Busy && targets>0 && rows.All(r=>r.File.Status!=MarkStatus.NotStarted);
		}
	}
}
