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
	private async Task ShowRemoveWatermarkAsync()
	{
		if(CannotStartFlatten || DialogHost.IsOpen)return;
		try
		{
			FinishInlineText();
			MarkRule? rule=null;
			if(_doc!=null)
			{
				var review=new MarkReviewPanel(this,_s,_doc);
				await review.Show();
				if(!review.Batch)return;
				rule=review.Rule;
			}
			if(!_shutdownRequested)await new MarkBatchPanel(this,rule).Show();
		}
		catch(Exception ex){TxtStatus.Text=ex.Message;Logger.Warn("[Watermark] "+ex);}
	}

	private abstract class MarkPanel
	{
		protected readonly MainWindow Owner;
		internal readonly ContentDialog Dialog;
		protected readonly TextBlock Summary=MarkText(""),Status=MarkText("");
		protected readonly ProgressBar Progress=new(){IsIndeterminate=true,Visibility=Visibility.Collapsed,Height=3};
		protected readonly double Width;
		protected Grid Body=null!;
		private readonly ContentControl host=new(){HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch,IsTabStop=false};
		protected bool Closed,Busy;
		private CancellationTokenSource? stop;
		protected MarkPanel(MainWindow owner,string title,string tag)
		{
			Owner=owner;
			Width=Math.Clamp((owner.RootGrid.XamlRoot?.Size.Width??1080)-46,320,1130);
			Dialog=new ContentDialog{Title=title,Tag=tag,IsPrimaryButtonEnabled=false,CloseButtonText=FlatText("关闭","Close"),
				DefaultButton=ContentDialogButton.None,PrimaryButtonStyle=(Style)Application.Current.Resources["AccentButtonStyle"]};
			Dialog.Resources["ContentDialogMaxWidth"]=Width;
			Dialog.Resources["ContentDialogMinWidth"]=Width;
			Status.Name="RemoveWatermarkStatus";Status.Foreground=Owner.ContractBrush("MutedFg");
			Status.MaxLines=2;Status.TextTrimming=TextTrimming.CharacterEllipsis;
			Dialog.PrimaryButtonClick+=(_,e)=>{e.Cancel=true;if(!Busy && Dialog.IsPrimaryButtonEnabled)Submit();};
			Dialog.Closing+=(_,e)=>
			{
				if(!Busy){Closed=true;StopPreview();return;}
				e.Cancel=true;stop?.Cancel();Status.Text=FlatText("正在取消…","Canceling…");
			};
		}
		protected void Build(Grid body)
		{
			Body=body;
			host.Content=body;
			var root=MarkGrid("1aaa",host,Progress,Summary,Status);
			root.Height=Math.Clamp(DialogHost.ComputeMaxHeight(Owner.RootGrid.XamlRoot,48)-136,226,670);
			Dialog.Content=root;
		}
		internal async Task Show()
		{
			Owner._documentOutputDialog=Dialog;
			if(WatermarkProbeMode)Owner._watermarkTestPanel=this;
			try
			{
				var task=DialogHost.ShowAsync(Dialog,Owner.RootGrid,margin:48);
				Start();
				await task;
			}
			finally
			{
				Closed=true;StopPreview();Owner._documentOutputDialog=null;Owner._watermarkTestPanel=null;
			}
		}
		protected virtual void Start(){}
		protected virtual void StopPreview(){}
		protected abstract void Submit();
		protected abstract void Update();
		protected void Run(string message,Func<CancellationToken,Task> task)
		{
			if(Closed || Busy)return;
			StopPreview();
			Busy=true;Owner._documentOutputBusy=true;Body.IsHitTestVisible=false;
			host.IsEnabled=false;
			Dialog.IsPrimaryButtonEnabled=false;Dialog.IsSecondaryButtonEnabled=false;
			Dialog.CloseButtonText=FlatText("取消","Cancel");
			Progress.Visibility=Visibility.Visible;Status.Text=message;
			stop=new();Owner._documentOutputCancel=stop;
			Owner._documentOutputTask=Execute();
			async Task Execute()
			{
				await Task.Yield();
				try{await task(stop!.Token);}
				catch(OperationCanceledException){Status.Text=FlatText("已取消，已完成的副本保留。","Canceled. Completed copies are kept.");}
				catch(Exception e)
				{
					Status.Text=e is UnauthorizedAccessException?FlatText("文档已签名或受限，请先检查编辑权限。","Signed or restricted. Check edit permissions."):e.Message;
					Logger.Warn("[Watermark] "+e);
				}
				finally
				{
					Busy=false;Owner._documentOutputBusy=false;Body.IsHitTestVisible=true;
					host.IsEnabled=true;
					Dialog.IsSecondaryButtonEnabled=true;Dialog.CloseButtonText=FlatText("关闭","Close");
					stop!.Dispose();stop=null;Owner._documentOutputCancel=null;Owner._documentOutputTask=null;
					Progress.Visibility=Visibility.Collapsed;
					if(Closed || Owner._shutdownRequested)Dialog.Hide();
					else Update();
				}
			}
		}
	}

	private sealed partial class MarkReviewPanel : MarkPanel
	{
		private readonly TabSession session;
		private readonly PdfDocument doc;
		private readonly int version,current;
		private readonly AnnotationSaveState annots;
		private readonly string bookmarks;
		private readonly string? identity;
		private string? diskHash;
		private readonly ComboBox scope=OutputChoice("",FlatText("所有页","All pages"),FlatText("当前页","Current page"),
			FlatText("指定页","Page range"),FlatText("缩略图选中页","Selected thumbnails"));
		private readonly TextBox range=new(){Name="RemoveWatermarkRange",PlaceholderText="1, 3-5",Width=110,Visibility=Visibility.Collapsed};
		private readonly TextBox exclude=new(){Name="WatermarkExclude",Width=110,PlaceholderText=FlatText("排除页码","Exclude")};
		private readonly CheckBox copy=FlatCheck(FlatText("另存副本","Save a copy"),false);
		private readonly TextBox pageNumber=new(){Width=58,Name="WatermarkPage"};
		private readonly Button match;
		private readonly MarkChoices choices;
		private readonly MarkViewport view;
		private readonly HashSet<string> picked=[];
		private int page;
		private MarkPlan? plan,automatic;
		private WatermarkReview? review;
		private DocumentHistoryFrame? before;
		private bool sample;
		private int[] allowed=[];
		private string[] selected=[];
		private CancellationTokenSource? preview;
		private (int Page,RenderedBitmap Image,WriteableBitmap Source)? cached;
		private string? lastFocus;
		private bool pageOnly;
		private bool showingPreview;
		internal bool Batch;
		internal MarkRule? Rule;

		internal MarkReviewPanel(MainWindow owner,TabSession tab,PdfDocument source) :
			base(owner,FlatText("识别与删除水印","Find and remove watermarks"),"watermarkReview")
		{
			session=tab;doc=source;version=source.ContentVersion;current=page=owner._page;
			annots=AnnotationSaveState.Capture(tab.AnnotsByPage);
			bookmarks=System.Text.Json.JsonSerializer.Serialize(tab.PendingBookmarks);
			identity=Identity(tab.FilePath);
			choices=new(owner,()=>{pageOnly=false;Update();});
			view=new(owner){Pick=Pick};
			copy.IsChecked=tab.RequiresSaveAs;copy.IsEnabled=!tab.RequiresSaveAs;
			copy.Click+=(_,_)=>Update();
			scope.Name="RemoveWatermarkScope";scope.Header=null;scope.MinWidth=0;
			AutomationProperties.SetName(scope,FlatText("应用页面","Pages"));
			scope.SelectionChanged+=(_,_)=>{range.Visibility=scope.SelectedIndex==2?Visibility.Visible:Visibility.Collapsed;Filter();};
			range.TextChanged+=(_,_)=>Filter();exclude.TextChanged+=(_,_)=>Filter();
			match=FlatAction(FlatText("全文匹配","Find matches"),Match);match.Name="WatermarkFind";
			var sampleButton=FlatAction(FlatText("框选样本","Select sample"),StartPick);sampleButton.Name="WatermarkSample";
			var reset=FlatAction(FlatText("自动识别","Auto detect"),()=>{if(automatic!=null)Use(automatic,null,false);else Start();});
			pageNumber.Text=(page+1).ToString();
			pageNumber.KeyDown+=(_,e)=>{if(e.Key==Windows.System.VirtualKey.Enter){e.Handled=true;Go();}};
			var header=MarkBar(scope,range,exclude,reset,sampleButton,match,copy);
			var navigation=MarkBar(FlatAction("‹",()=>Page(page-1)),pageNumber,MarkText("/ "+doc.PageCount),
				FlatAction("›",()=>Page(page+1)),FlatAction(FlatText("跳转","Go"),Go),MarkText(session.DisplayName));
			var right=MarkGrid("1a",view.View,navigation);
			var content=MarkGrid(Width<690?"45":">37",choices.View,right);
			Build(MarkGrid("a1",header,content));
			Dialog.SecondaryButtonText=FlatText("批量处理…","Batch…");
			Dialog.SecondaryButtonClick+=(_,e)=>{if(Busy){e.Cancel=true;return;}Batch=true;};
			Dialog.PrimaryButtonText=FlatText("确认删除","Remove selected");
		}

		private static string? Identity(string? path)=>string.IsNullOrEmpty(path)?null:AssemblyMergeDestination.ExistingIdentity(path);
		private void Check()
		{
			if(Owner._shutdownRequested || session!=Owner._s || session.Doc!=doc || doc.IsDisposed || doc.ContentVersion!=version ||
				!annots.Matches(session.AnnotsByPage) || bookmarks!=System.Text.Json.JsonSerializer.Serialize(session.PendingBookmarks) ||
				Identity(session.FilePath)!=identity)throw FlattenSourceChanged();
		}

		protected override void Start()
		{
			Run(FlatText("正在识别水印及关联链接…","Checking artwork and links…"),async token=>
			{
				Check();
				using(await PdfiumGate.EnterAsync(token))
				{
					Check();
					if(doc.HasSignatures || !doc.AllowsEditRecovery || !PdfTextUrlWatermark.CanModifyPageContent(doc))
						throw new UnauthorizedAccessException();
					if(identity!=null)
					{
						using var file=File.OpenRead(session.FilePath!);
						diskHash=Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(file,token));
					}
					var raw=await Task.Run(()=>SnapshotBytes(doc)??throw new IOException(),token);
					before=Owner.CaptureDocumentHistoryFrame(session,raw);
					bool pending=session.HasManagedAnnotationChanges || session.PendingBookmarks!=null;
					review=await Task.Run(()=>
					{
						using var work=pending?Owner.EditableSnapshot(doc,session,raw):null;
						return WatermarkReview.Capture(work??doc,token);
					},token);
				}
				var progress=Report(token);
				using(await PdfiumGate.EnterAsync(token))
					automatic=await Task.Run(()=>review.Scan(token,progress),token);
				Check();Use(automatic,null,false);
			});
		}

		private IProgress<int> Report(CancellationToken token)=>new Progress<int>(n=>
		{
			if(Busy && !token.IsCancellationRequested)Status.Text=FlatText($"正在检查第 {n} / {doc.PageCount} 页",$"Checking page {n} / {doc.PageCount}");
		});
		private void Use(MarkPlan result,MarkRule? rule,bool sampling)
		{
			plan=result;Rule=rule;sample=sampling;view.Select(false);pageOnly=false;
			picked.Clear();
			foreach(var item in plan.Items.Where(i=>!sample && rule==null && i.DefaultSelected))picked.Add(item.Id);
			Status.Text=sampling?FlatText("从左侧选择实际对象，再点“全文匹配”。框选范围不会被擦除。","Pick an object, then find matches. The rectangle is only a filter."):
				rule!=null?FlatText("请勾选要删除的匹配项，未勾选的对象会保留。","Check the matches to remove. All others are kept."):
				FlatText("外链可单独保留。无标记内容请框选。透明网址可右击原链接单独检查。","Links are optional. Select a sample for untagged artwork. Right-click a transparent URL to inspect it separately.");
			Filter();
		}
		private void Filter()
		{
			if(plan==null)return;
			try
			{
				if(scope.SelectedIndex==2 && string.IsNullOrWhiteSpace(range.Text))throw new ArgumentException(FlatText("请输入页码范围","Enter a page range"));
				var pages=Owner.OutputPages(scope,range,current,doc.PageCount);
				if(!string.IsNullOrWhiteSpace(exclude.Text))pages=pages.Except(PdfAssembly.ParsePages(exclude.Text,doc.PageCount)).ToArray();
				allowed=pages;
				var set=allowed.ToHashSet();
				choices.Fill(plan.Items.Where(x=>sample || set.Contains(x.Page)),picked,choices.Target?.Id,sample);
			}
			catch(Exception e){allowed=[];selected=[];Dialog.IsPrimaryButtonEnabled=false;Summary.Text=e.Message;StopPreview();view.Clear(true);}
		}
		private void Go()
		{
			if(int.TryParse(pageNumber.Text,out int n) && n>=1 && n<=doc.PageCount)Page(n-1);
			else pageNumber.Text=(page+1).ToString();
		}
		private void Page(int value)
		{
			if(Busy)return;
			page=Math.Clamp(value,0,doc.PageCount-1);pageOnly=true;lastFocus=null;Update();
		}
		private void StartPick()
		{
			if(review==null || Busy)return;
			view.Select(true);pageOnly=true;Update();
			Status.Text=FlatText("在原图上拖框，选择一个独立对象。滚轮可放大。","Drag on the original to select artwork. Use the wheel to zoom.");
		}
		private void Pick(MarkBox box)
		{
			if(review==null || Busy)return;
			int number=page;
			Run(FlatText("检查选区…","Inspecting selection…"),async token=>
			{
				using var gate=await PdfiumGate.EnterAsync(token);
				var result=await Task.Run(()=>review.Scan(token,samplePage:number,sample:box),token);
				Use(result,null,true);
				if(result.Items.Count==0)Status.Text=FlatText("没有独立图形。复杂文字、平铺或扫描像素不支持拆除。","No isolated artwork. Complex text, tiles and scanned pixels are unsupported.");
			});
		}
		private void Match()
		{
			if(choices.Target is not { CanRemove:true,Rule:{} rule } || review==null)return;
			Run(FlatText("全文匹配…","Matching across pages…"),async token=>
			{
				using var gate=await PdfiumGate.EnterAsync(token);
				var progress=Report(token);
				var result=await Task.Run(()=>review.Scan(token,progress,rule:rule),token);
				Use(result,rule,false);
			});
		}

		protected override void StopPreview()
		{
			preview?.Cancel();preview=null;showingPreview=false;
		}
		protected override void Update()
		{
			if(Busy || Closed || plan==null || review==null)return;
			StopPreview();
			var target=pageOnly?null:choices.Target;
			if(target!=null)page=target.Page;
			pageNumber.Text=(page+1).ToString();
			match.IsEnabled=sample && target is { CanRemove:true,Rule:not null };
			selected=sample || view.Selecting?[]:plan.Select(picked,allowed);
			var taken=selected.ToHashSet();
			int links=plan.Items.Count(i=>i.Kind==MarkKind.Link && taken.Contains(i.Id));
			int hidden=plan.Items.Count(i=>i.Kind==MarkKind.HiddenUrl && taken.Contains(i.Id));
			string totals=hidden>0
				?FlatText($"范围 {allowed.Length} 页　删除 {selected.Length-links-hidden} 处水印、{hidden} 条隐藏网址、{links} 条外链　",
					$"{allowed.Length} pages · {selected.Length-links-hidden} marks, {hidden} hidden URLs and {links} links · ")
				:FlatText($"范围 {allowed.Length} 页　删除 {selected.Length-links} 处水印、{links} 条外链　", $"{allowed.Length} pages · {selected.Length-links} marks and {links} links · ");
			Summary.Text=sample?FlatText($"框内候选 {plan.Items.Count} 项，选择一个样本",$"{plan.Items.Count} candidates. Choose a sample."):
				totals+
				(copy.IsChecked==true?FlatText("写入新副本，保留原件","New copy, original kept"):FlatText("当前文档可撤销，保存后写入","Undoable until closed. Save to persist."));
			Dialog.PrimaryButtonText=copy.IsChecked==true?FlatText("另存副本…","Save a copy…"):FlatText("确认删除","Remove selected");
			Dialog.IsPrimaryButtonEnabled=false;
			var tokenSource=preview=new CancellationTokenSource();
			_ = PreviewAsync(tokenSource,review,plan,page,target,selected);
		}
		private async Task PreviewAsync(CancellationTokenSource source,WatermarkReview snapshot,MarkPlan list,int number,MarkItem? target,string[] ids)
		{
			var token=source.Token;
			try
			{
				view.Clear(cached?.Page!=number);
				await Task.Delay(95,token);
				using(await PdfiumGate.EnterAsync(token))
				{
				if(cached?.Page!=number)
				{
					var raw=await Task.Run(()=>snapshot.Preview(number,1800,token:token),token);
					token.ThrowIfCancellationRequested();
					cached=(number,raw,MarkBitmap(raw));
				}
				var saved=cached.Value;
				bool focus=lastFocus!=target?.Id;
				view.Set(saved.Source,null,target?.Bounds,focus);
				if(target!=null && target.Bounds.Area<.12)choices.Thumb(target,MarkBitmap(saved.Image,target.Bounds));
				var edited=saved.Source;
				if(list.Select(ids,[number]).Length>0)
				{
					var result=await Task.Run(()=>snapshot.Preview(number,1800,list,ids,token),token);
					token.ThrowIfCancellationRequested();edited=MarkBitmap(result);
				}
				token.ThrowIfCancellationRequested();
				lastFocus=target?.Id;
				view.Set(saved.Source,edited,target?.Bounds,false);
				showingPreview=true;Dialog.IsPrimaryButtonEnabled=ids.Length!=0;
				}
				await FillThumbnails(snapshot,token);
			}
			catch(OperationCanceledException){}
			catch(Exception e){if(!token.IsCancellationRequested)Status.Text=FlatText("无法安全预览，未修改原件。","Preview could not be verified. ")+e.Message;}
			finally{if(preview==source)preview=null;source.Dispose();}
		}

		private async Task FillThumbnails(WatermarkReview snapshot,CancellationToken token)
		{
			// Tiny crops only. Release the native gate between pages so a new preview can take priority.
			foreach(var pageItems in choices.Thumbnails().GroupBy(x=>x.Page))
			{
				await Task.Delay(35,token);
				try
				{
					RenderedBitmap bitmap;
					using(await PdfiumGate.EnterAsync(token))
						bitmap=await Task.Run(()=>snapshot.Preview(pageItems.Key,300,token:token),token);
					token.ThrowIfCancellationRequested();
					foreach(var item in pageItems)choices.Thumb(item,MarkBitmap(bitmap,item.Bounds));
				}
				catch(IOException){ /* The full preview still performs strict checks on selection. */ }
			}
		}

		protected override void Submit()
		{
			if(!showingPreview || selected.Length==0)return;
			Run(FlatText("正在重建并核验所选页面…","Verifying selected pages…"),async token=>
			{
				string? output=null;
				if(copy.IsChecked==true)
				{
					output=await FilePickers.PickSavePdfAsync(Owner,FilePickers.DirOf(session.FilePath),
						IOPath.GetFileNameWithoutExtension(session.DisplayName)+"-clean");
					if(output==null)throw new OperationCanceledException();
				}
				await Commit(output,token);
				Closed=true;
			});
		}

		private async Task Commit(string? output,CancellationToken token)
		{
			if(plan==null || before==null || review==null || sample || selected.Length==0 || session.RequiresSaveAs && output==null)
				throw FlattenSourceChanged();
			if(output!=null && File.Exists(output))throw new IOException(FlatText("文件已存在，请选择新文件名。","Choose a new file name."));
			Check();
			var ids=selected.ToArray();
			var progress=Report(token);
			byte[] bytes;
			using(await PdfiumGate.EnterAsync(token))
			{
				Check();
				bytes=await Task.Run(()=>review.Apply(plan,ids,token,progress),token);
			}
			token.ThrowIfCancellationRequested();
			Check();
			using var guard=identity!=null?File.OpenRead(session.FilePath!):null;
			if(guard!=null)
			{
				var hash=await System.Security.Cryptography.SHA256.HashDataAsync(guard,token);
				if(Convert.ToHexString(hash)!=diskHash)throw FlattenSourceChanged();
			}
			Check();
			if(output!=null)
			{
				await Task.Run(()=>AtomicFile.WriteNew(output,s=>{s.Write(bytes);token.ThrowIfCancellationRequested();}),token);
				try
				{
					await Task.Run(()=>WatermarkBatch.VerifyOutput(output,bytes));
					Owner.TxtStatus.Text=FlatText("已另存副本　","Copy saved  ")+output;
				}
				catch(Exception e){Owner.TxtStatus.Text=FlatText("副本已写入，请检查　","Written with a warning  ")+output+" · "+e.Message;}
				return;
			}
			var original=before;
			var after=original with {Pdf=bytes};
			var host=Owner;var tab=session;
			await Owner.RestoreDocumentHistoryFrameAsync(tab,after,doc,version,()=>
			{
				tab.Undo.RegisterHeavyType(typeof(WatermarkHistoryCommand));
				tab.Undo.Push(new WatermarkHistoryCommand(()=>host.RestoreDocumentHistoryFrameAsync(tab,after),
					()=>host.RestoreDocumentHistoryFrameAsync(tab,original),removing:true));
			},cancellation:token,preserveCurrentPage:true);
			Owner.SyncTabs();
			Owner.TxtStatus.Text=FlatText($"已移除 {ids.Length} 项，可撤销。按 Ctrl+S 保存。",$"Removed {ids.Length} items. Undo available. Ctrl+S to save.");
		}
	}
}
