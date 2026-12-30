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
			void Primary(ContentDialog sender,ContentDialogButtonClickEventArgs e){e.Cancel=true;if(!Busy && Dialog.IsPrimaryButtonEnabled)Submit();}
			void Closing(ContentDialog sender,ContentDialogClosingEventArgs e)
			{
				if(!Busy){Closed=true;StopPreview();return;}
				e.Cancel=true;stop?.Cancel();Status.Text=FlatText("正在取消…","Canceling…");
			}
			Dialog.PrimaryButtonClick+=Primary;
			Dialog.Closing+=Closing;
			detach+=()=>{Dialog.PrimaryButtonClick-=Primary;Dialog.Closing-=Closing;};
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
				detach?.Invoke();detach=null;
				Release();
				host.Content=null;Dialog.Content=null;
			}
		}
		protected Action? detach;
		protected virtual void Release(){}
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
					Status.Text=e.Message=="Too many candidates for a safe preview."?
						FlatText("候选总数超限，请缩小文档范围后重试。","Too many candidates. Try a smaller document."):
						e is UnauthorizedAccessException?FlatText("文档已签名或受限，请先检查编辑权限。","Signed or restricted. Check edit permissions."):e.Message;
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
		private TabSession session;
		private PdfDocument doc;
		private int version,current;
		private readonly int pageCount;
		private string? copySource,copyIdentity;
		private readonly TextBlock targetName;
		private AnnotationSaveState annots;
		private string bookmarks;
		private readonly string? identity;
		private string? diskHash;
		private readonly ComboBox scope=OutputChoice("",FlatText("所有页","All pages"),FlatText("当前页","Current page"),
			FlatText("指定页","Page range"),FlatText("缩略图选中页","Selected thumbnails"));
		private readonly TextBox range=new(){Name="RemoveWatermarkRange",PlaceholderText="1, 3-5",Width=110,Visibility=Visibility.Collapsed};
		private readonly TextBox exclude=new(){Name="WatermarkExclude",Width=110,PlaceholderText=FlatText("排除页码","Exclude")};
		private readonly CheckBox links=FlatCheck(FlatText("同时删除对应超链接","Also remove matching hyperlinks"),false);
		private readonly CheckBox copy=FlatCheck(FlatText("另存副本","Save a copy"),false);
		private readonly TextBox pageNumber=new(){Width=58,Name="WatermarkPage"};
		private readonly Button match,only,matchPage,resume;
		private readonly FrameworkElement header;
		private bool resultMode,single;
		private string report="";
		private MarkPlan? samplePlan;
		private string? sampleId;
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

		protected override void Release()
		{
			view.Pick=null;view.Clear(true);choices.Clear();
			cached=null;lastFocus=null;plan=automatic=samplePlan=null;review=null;before=null;
			doc=null!;session=null!;bookmarks="";annots=default!;
			picked.Clear();allowed=[];selected=[];
			if(!Batch)Rule=null;
		}

		private void Wire(Microsoft.UI.Xaml.Controls.Primitives.ButtonBase control,Action action)
		{
			void Click(object sender,RoutedEventArgs e)=>action();
			control.Click+=Click;
			detach+=()=>control.Click-=Click;
		}

		private Button Command(string label,Action action)
		{
			var button=FlatAction(label,static()=>{});
			Wire(button,action);
			return button;
		}

		internal MarkReviewPanel(MainWindow owner,TabSession tab,PdfDocument source) :
			base(owner,FlatText("识别与删除水印","Find and remove watermarks"),"watermarkReview")
		{
			session=tab;doc=source;pageCount=source.PageCount;version=source.ContentVersion;current=page=owner._page;
			annots=AnnotationSaveState.Capture(tab.AnnotsByPage);
			bookmarks=System.Text.Json.JsonSerializer.Serialize(tab.PendingBookmarks);
			identity=Identity(tab.FilePath);
			choices=new(owner,()=>{pageOnly=false;Update();},links);
			links.Name="WatermarkRemoveLinks";
			AutomationProperties.SetAutomationId(links,links.Name);
			Wire(links,()=>
			{
				if(plan==null)return;
				MarkPlan.SyncLinks(plan.Items,picked,links.IsChecked==true);
				choices.Sync();
			});
			view=new(owner){Pick=Pick};
			copy.IsChecked=tab.RequiresSaveAs;copy.IsEnabled=!tab.RequiresSaveAs;
			Wire(copy,Update);
			scope.Name="RemoveWatermarkScope";scope.Header=null;scope.MinWidth=0;
			AutomationProperties.SetName(scope,FlatText("应用页面","Pages"));
			void ScopeChanged(object sender,SelectionChangedEventArgs e){range.Visibility=scope.SelectedIndex==2?Visibility.Visible:Visibility.Collapsed;Filter();}
			void FilterChanged(object sender,TextChangedEventArgs e)=>Filter();
			scope.SelectionChanged+=ScopeChanged;
			range.TextChanged+=FilterChanged;exclude.TextChanged+=FilterChanged;
			detach+=()=>{scope.SelectionChanged-=ScopeChanged;range.TextChanged-=FilterChanged;exclude.TextChanged-=FilterChanged;};
			only=Command(FlatText("仅删除此处","This occurrence only"),OnlyHere);
			only.Name="WatermarkOnlyHere";AutomationProperties.SetAutomationId(only,only.Name);
			only.IsEnabled=false;
			match=Command(FlatText("全文匹配","Find matches"),Match);match.Name="WatermarkFind";
			matchPage=Command(FlatText("本页匹配","Match on page"),MatchPage);
			matchPage.Name="WatermarkFindPage";AutomationProperties.SetAutomationId(matchPage,matchPage.Name);
			resume=Command(FlatText("从此处继续处理","Continue here"),ContinueReview);
			resume.Name="WatermarkContinue";AutomationProperties.SetAutomationId(resume,resume.Name);
			resume.Visibility=Visibility.Collapsed;
			targetName=MarkText(session.DisplayName);
			var sampleButton=Command(FlatText("框选样本","Select sample"),StartPick);sampleButton.Name="WatermarkSample";
			var reset=Command(FlatText("自动识别","Auto detect"),()=>{if(automatic!=null)Use(automatic,null,false);else Start();});
			pageNumber.Text=(page+1).ToString();
			void PageKey(object sender,Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e){if(e.Key==Windows.System.VirtualKey.Enter){e.Handled=true;Go();}}
			pageNumber.KeyDown+=PageKey;detach+=()=>pageNumber.KeyDown-=PageKey;
			header=MarkGrid("aa",MarkBar(scope,range,exclude,links,copy),MarkBar(reset,sampleButton,only,matchPage,match));
			var navigation=MarkBar(Command("‹",()=>Page(page-1)),pageNumber,MarkText("/ "+doc.PageCount),
				Command("›",()=>Page(page+1)),Command(FlatText("跳转","Go"),Go),resume,targetName);
			var right=MarkGrid("1a",view.View,navigation);
			var content=MarkGrid(Width<690?"45":">37",choices.View,right);
			Build(MarkGrid("a1",header,content));
			Dialog.SecondaryButtonText=FlatText("批量处理…","Batch…");
			void BatchClick(ContentDialog sender,ContentDialogButtonClickEventArgs e){if(Busy || resultMode){e.Cancel=true;return;}Batch=true;}
			Dialog.SecondaryButtonClick+=BatchClick;detach+=()=>Dialog.SecondaryButtonClick-=BatchClick;
			Dialog.PrimaryButtonText=FlatText("删除所选","Remove selected");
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
			if(Busy && !resultMode && !token.IsCancellationRequested)Status.Text=FlatText($"正在检查第 {n} / {doc.PageCount} 页",$"Checking page {n} / {doc.PageCount}");
		});
		private void Use(MarkPlan result,MarkRule? rule,bool sampling,bool empty=false)
		{
			choices.Excluded.Clear();single=false;samplePlan=sampling?result:null;sampleId=null;
			plan=result;Rule=rule;sample=sampling;view.Select(false);pageOnly=false;
			picked.Clear();
			links.IsChecked=false;
			foreach(var item in plan.Items.Where(i=>!empty && !sample && rule==null && i.DefaultSelected))picked.Add(item.Id);
			Status.Text=sampling?FlatText("选中独立对象后，可仅删除此处、匹配本页或全文。框选范围不会被擦除。","Pick an isolated object for a single preview or find matches. The rectangle is only a filter."):
				rule!=null?FlatText("请勾选要删除的匹配项，未勾选的对象会保留。","Check the matches to remove. All others are kept."):
				FlatText("超链接默认保留，勾选后仅删除对应项。无标记内容请框选。透明网址可右击原链接单独检查。","Links are kept by default. Opt in to remove matching links only. Select a sample for untagged artwork. Right-click a transparent URL to inspect it separately.");
			Filter();
		}
		private void Filter()
		{
			if(plan==null || resultMode)return;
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
			if(int.TryParse(pageNumber.Text,out int n) && n>=1 && n<=pageCount)Page(n-1);
			else pageNumber.Text=(page+1).ToString();
		}
		private void Page(int value)
		{
			if(Busy)return;
			page=Math.Clamp(value,0,pageCount-1);pageOnly=true;lastFocus=null;Update();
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
				if(result.Items.Count==0)Status.Text=FlatText("没有独立图形。混绘、未核实图案和扫描像素受保护。","No isolated artwork. Mixed art, unknown patterns and scan pixels are protected.");
			});
		}
		private void OnlyHere()
		{
			if(Busy || resultMode || view.Selecting || !sample || plan==null || review==null ||
				choices.Target is not {} target || !allowed.Contains(target.Page) || !review.CanOnlyHere(plan,target.Id))return;
			var one=review.OnlyHere(plan,target.Id);
			StopPreview();sampleId=target.Id;sample=false;single=true;pageOnly=false;page=target.Page;
			plan=one;picked.Clear();picked.Add(target.Id);links.IsChecked=false;
			Status.Text=FlatText("只处理所选对象。确认删除预览后再提交。","Only the selected object. Check the preview before confirming.");
			Filter();
		}
		private void Match()=>Find(false);
		private void MatchPage()=>Find(true);
		private void Find(bool local)
		{
			var target=single?samplePlan?.Items.FirstOrDefault(i=>i.Id==sampleId):choices.Target;
			if(view.Selecting || !(single || sample) || target is not { CanRemove:true,Rule:{} rule } || review==null)return;
			Run(local?FlatText("本页匹配…","Matching page…"):FlatText("全文匹配…","Matching across pages…"),async token=>
			{
				using var gate=await PdfiumGate.EnterAsync(token);
				var progress=Report(token);
				var result=await Task.Run(()=>review.Scan(token,progress,rule:rule,matchPage:local?target.Page:null),token);
				Use(result,rule,false);
			});
		}

		protected override void StopPreview()
		{
			preview?.Cancel();preview=null;showingPreview=false;
		}
		protected override void Update()
		{
			if(Busy || Closed || plan==null || review==null && !resultMode)return;
			StopPreview();
			var target=pageOnly?null:choices.Target;
			if(target!=null)page=target.Page;
			if(resultMode)
			{
				pageNumber.Text=(page+1).ToString();
				Dialog.IsPrimaryButtonEnabled=false;
				Summary.Text=report;
				var source=preview=new CancellationTokenSource();
				_ = ShowResultPage(source,plan,page,target);
				return;
			}
			only.IsEnabled=!view.Selecting && sample && target!=null && allowed.Contains(target.Page) && review!.CanOnlyHere(plan,target.Id);
			matchPage.IsEnabled=match.IsEnabled=!view.Selecting && (single || sample && target is { CanRemove:true,Rule:not null });
			if(links.IsChecked!=true)MarkPlan.SyncLinks(plan.Items,picked,false);
			selected=sample || view.Selecting?[]:plan.Select(picked,allowed);
			var taken=selected.ToHashSet();
			var chosen=plan.Items.Where(i=>taken.Contains(i.Id)).ToArray();
			int linkCount=chosen.Count(i=>i.Kind==MarkKind.Link);
			bool margin=chosen.Any(i=>i.Kind==MarkKind.MarginText || i.Rule?.IsTile==true);
			int hidden=chosen.Count(i=>i.Kind==MarkKind.HiddenUrl);
			int marks=chosen.Length-linkCount-hidden;
			// Follow the remaining selection without changing the row the user can recheck.
			if(margin && !pageOnly && !chosen.Any(i=>i.Page==page))
			{
				target=chosen.First(i=>i.Kind==MarkKind.MarginText || i.Rule?.IsTile==true);
				page=target.Page;
			}
			pageNumber.Text=(page+1).ToString();
			int here=chosen.Count(i=>i.Page==page);
			string totals=single?FlatText($"第 {chosen.FirstOrDefault()?.Page+1} 页 · 1 处水印",$"Page {chosen.FirstOrDefault()?.Page+1} · 1 mark"):FlatText($"范围 {allowed.Length} 页 · 拟删除 {marks} 处水印", $"{allowed.Length} pages · {marks} marks");
			if(hidden>0)totals+=FlatText($"、{hidden} 条隐藏网址",$", {hidden} hidden URLs");
			totals+=FlatText($"、{linkCount} 条超链接 · 本页 {here} 项。",$", {linkCount} hyperlinks · {here} items here. ");
			if(links.IsChecked==true && plan.Items.Any(i=>i.Reason==MarkEvidence.ReviewLink && i.Parent!=null && taken.Contains(i.Parent) && !taken.Contains(i.Id)))
				totals+=FlatText("疑似链接须逐条确认。","Confirm possible links individually. ");
			else if(links.IsChecked!=true)totals+=FlatText("保留超链接。","Hyperlinks retained. ");
			else if(linkCount==0)totals+=plan.Items.Any(i=>i.Kind==MarkKind.Link && i.CanRemove && i.Parent!=null && taken.Contains(i.Parent))
				?FlatText("已排除对应超链接。","Matching links excluded. ")
				:FlatText("未找到可安全删除的对应超链接。","No safe matching links. ");
			Summary.Text=sample?FlatText($"框内候选 {plan.Items.Count} 项，选择一个样本",$"{plan.Items.Count} candidates. Choose a sample."):
				selected.Length==0?FlatText("未选择水印","No marks selected"):totals+
				(copy.IsChecked==true?FlatText("写入新副本，保留原件","New copy, original kept"):FlatText("可一次撤销或重做，保存后写入。","Undo or redo in one step. Save to persist."));
			if(plan.Items.Any(i=>i.Reason==MarkEvidence.Limit && (sample || allowed.Contains(i.Page))))
				Summary.Text+=FlatText(" · 部分页面超限，未核实的候选不加入删除。"," · Limit reached. Unverified candidates are excluded.");
			Dialog.PrimaryButtonText=copy.IsChecked==true?FlatText("另存副本…","Save a copy…"):FlatText("删除所选","Remove selected");
			Dialog.IsPrimaryButtonEnabled=false;
			var tokenSource=preview=new CancellationTokenSource();
			_ = PreviewAsync(tokenSource,review!,plan,page,target,selected,margin || single);
		}
		private async Task PreviewAsync(CancellationTokenSource source,WatermarkReview snapshot,MarkPlan list,int number,MarkItem? target,string[] ids,bool margin)
		{
			var token=source.Token;
			try
			{
				view.Clear(cached?.Page!=number);
				var hotspot=target?.Kind==MarkKind.Link?target:list.Items.FirstOrDefault(i=>i.Kind==MarkKind.Link && i.Page==number &&
					(target==null?i.Parent!=null && ids.Contains(i.Parent):i.Parent==target.Id));
				var outline=target?.Kind==MarkKind.Link && target.Parent!=null
					?list.Items.FirstOrDefault(i=>i.Id==target.Parent)?.Bounds:target?.Bounds;
				view.Hotspot(hotspot?.Bounds,hotspot!=null && ids.Contains(hotspot.Id));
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
				view.Set(saved.Source,null,outline,focus);
				if(target!=null && target.Bounds.Area<.12)choices.Thumb(target,MarkBitmap(saved.Image,target.Bounds));
				var edited=saved.Source;
				bool changed=list.Select(ids,[number]).Length>0;
				if(changed)
				{
					var result=await Task.Run(()=>snapshot.Preview(number,1800,list,ids,token),token);
					token.ThrowIfCancellationRequested();edited=MarkBitmap(result);
				}
				token.ThrowIfCancellationRequested();
				lastFocus=target?.Id;
				view.Set(saved.Source,edited,outline,false);
				showingPreview=!margin || changed;
				Dialog.IsPrimaryButtonEnabled=ids.Length!=0 && showingPreview;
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
					output=await FilePickers.PickSavePdfAsync(Owner,FilePickers.DirOf(copySource??session.FilePath),
						IOPath.GetFileNameWithoutExtension(copySource??session.DisplayName)+"-clean");
					if(output==null)throw new OperationCanceledException();
				}
				await Commit(output,token);
			});
		}

		private async Task Commit(string? output,CancellationToken token)
		{
			if(plan==null || (before==null && copySource==null) || review==null || sample || resultMode || selected.Length==0 ||
				output==null && (session.RequiresSaveAs || copySource!=null))
				throw FlattenSourceChanged();
			if(output!=null && File.Exists(output))throw new IOException(FlatText("文件已存在，请选择新文件名。","Choose a new file name."));
			Check();
			var ids=selected.ToArray();
			var kept=choices.Excluded.ToHashSet();
			var pages=allowed.ToHashSet();
			var excluded=string.IsNullOrWhiteSpace(exclude.Text)?null:PdfAssembly.ParsePages(exclude.Text,pageCount).ToHashSet();
			foreach(var i in plan.Items)
				if(i.CanRemove && !pages.Contains(i.Page) && (picked.Contains(i.Id) || excluded?.Contains(i.Page)==true))kept.Add(i.Id);
			var progress=Report(token);
			MarkPlan result;
			byte[] bytes;
			using(await PdfiumGate.EnterAsync(token))
			{
				Check();
				bytes=await Task.Run(()=>review.Apply(plan,ids,token,progress),token);
				Status.Text=FlatText("正在复查处理后的内容…","Checking the resulting document…");
				result=await Task.Run(()=>review.Recheck(bytes,plan,ids,token,kept),token);
			}
			token.ThrowIfCancellationRequested();
			Check();
			using var copyGuard=OpenCopy();
			if(copyGuard!=null)await CheckDigest(copyGuard,review.Hash,token);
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
					copyIdentity=Identity(output);
					Owner.TxtStatus.Text=FlatText("已另存副本　","Copy saved  ")+output;
				}
				catch(Exception e){copyIdentity=null;Owner.TxtStatus.Text=FlatText("副本已写入，请检查　","Written with a warning  ")+output+" · "+e.Message;}
				copySource=output;
				Results(result,ids,true);
				return;
			}
			var original=before!;
			var after=original with {Pdf=bytes};
			await Owner.RestoreDocumentHistoryFrameAsync(session,after,doc,version,
				History(Owner,session,original,after),cancellation:token,preserveCurrentPage:true);
			doc=session.Doc!;version=doc.ContentVersion;
			annots=AnnotationSaveState.Capture(session.AnnotsByPage);
			bookmarks=System.Text.Json.JsonSerializer.Serialize(session.PendingBookmarks);
			before=after;
			Owner.SyncTabs();
			Owner.TxtStatus.Text=FlatText($"已移除 {ids.Length} 项，尚未保存。可撤销，按 Ctrl+S 保存。",$"Removed {ids.Length} items. Undo available. Ctrl+S to save.");
			Results(result,ids,false);
		}

		private static Action History(MainWindow host,TabSession tab,DocumentHistoryFrame original,DocumentHistoryFrame after) => ()=>
		{
			tab.Undo.RegisterHeavyType(typeof(WatermarkHistoryCommand));
			tab.Undo.Push(new WatermarkHistoryCommand(()=>host.RestoreDocumentHistoryFrameAsync(tab,after),
				()=>host.RestoreDocumentHistoryFrameAsync(tab,original),removing:true));
		};

		private FileStream? OpenCopy()
		{
			if(copySource==null)return null;
			if(copyIdentity==null || Identity(copySource)!=copyIdentity)throw FlattenSourceChanged();
			return File.OpenRead(copySource);
		}

		private static async Task CheckDigest(Stream input,string? expected,CancellationToken token)
		{
			if(Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(input,token))!=expected)
				throw FlattenSourceChanged();
		}

		private void ContinueReview()
		{
			if(!resultMode || Busy || plan is not {ReadOnlyResult:true} result)return;
			int number=page;
			var focus=choices.Target;
			Run(FlatText("核对处理结果…","Checking result…"),async token=>
			{
				Check();
				var next=result.ContinueReview();
				using var source=identity!=null?File.OpenRead(session.FilePath!):null;
				if(source!=null)await CheckDigest(source,diskHash,token);
				using var saved=OpenCopy();
				if(saved!=null)await CheckDigest(saved,next.Review.Hash,token);
				token.ThrowIfCancellationRequested();
				Check();
				if(!ReferenceEquals(plan,result) || !resultMode || Closed)throw FlattenSourceChanged();
				scope.SelectedIndex=2;range.Text=(number+1).ToString();exclude.Text="";
				copy.IsChecked=session.RequiresSaveAs || saved!=null;copy.IsEnabled=copy.IsChecked!=true;
				current=number;
				Dialog.Title=FlatText("识别与删除水印","Find and remove watermarks");
				Dialog.SecondaryButtonText=saved==null?FlatText("批量处理…","Batch…"):"";
				header.Visibility=Visibility.Visible;resume.Visibility=Visibility.Collapsed;
				view.ShowReview();cached=null;lastFocus=null;
				review=next.Review;automatic=next.Plan;
				resultMode=false;
				Use(automatic,null,false,true);
				page=number;
				pageOnly=focus?.Page!=number || focus.Disposition==MarkDisposition.Removed;
				Status.Text=saved==null?FlatText("已从处理后页面继续，请重新勾选。","Review the updated page and select again."):
					FlatText("正在处理副本，只能另存为新文件。","Reviewing a copy. Save to a new file only.");
			});
		}

		private void Results(MarkPlan result,string[] ids,bool savedCopy)
		{
			var taken=ids.ToHashSet();
			int removedLinks=plan!.Items.Count(i=>taken.Contains(i.Id) && i.Kind==MarkKind.Link);
			resultMode=true;StopPreview();
			selected=[];picked.Clear();Rule=null;automatic=samplePlan=null;review=null;if(savedCopy)before=null;
			plan=result;cached=null;lastFocus=null;pageOnly=false;
			header.Visibility=Visibility.Collapsed;
			Dialog.PrimaryButtonText=Dialog.SecondaryButtonText="";
			Dialog.IsPrimaryButtonEnabled=false;
			Dialog.Title=FlatText("处理后复核","Review results");
			resume.Visibility=Visibility.Visible;resume.IsEnabled=!savedCopy || copyIdentity!=null;
			targetName.Text=savedCopy?FlatText("副本 · ","Copy · ")+IOPath.GetFileName(copySource):session.DisplayName;
			int Count(MarkDisposition d)=>result.Items.Count(i=>i.Disposition==d);
			int retained=Count(MarkDisposition.RetainedLink),skipped=Count(MarkDisposition.Unverified);
			int remaining=Count(MarkDisposition.Suspected),kept=Count(MarkDisposition.Kept),scan=Count(MarkDisposition.Scan);
			report=(savedCopy?FlatText("新副本","New copy"):FlatText("当前文档 · 尚未保存","Current document · unsaved"))+
				FlatText($" · 已删水印 {ids.Length-removedLinks}、链接 {removedLinks}。主动保留 {kept}、疑似残留 {remaining}、保留热点 {retained}、无法核实 {skipped}、扫描底图范围 {scan}。",
					$" · Removed {ids.Length-removedLinks} marks and {removedLinks} links. Kept {kept}, possible {remaining}, hotspots {retained}, unchecked {skipped}, scans {scan}.");
			Summary.Text=report;
			Status.Text=savedCopy?Owner.TxtStatus.Text:FlatText("可选择条目定位。关闭后可撤销或按 Ctrl+S 保存。","Select an item to locate it. Close to undo or save with Ctrl+S.");
			view.ShowOutput();
			choices.Fill(result.Items,picked,null,true);
		}

		private async Task ShowResultPage(CancellationTokenSource source,MarkPlan result,int number,MarkItem? target)
		{
			var token=source.Token;
			try
			{
				view.Clear(cached?.Page!=number);
				view.Hotspot(target?.Kind==MarkKind.Link?target.Bounds:null,false);
				if(cached?.Page!=number)
				{
					await Task.Delay(75,token);
					using var gate=await PdfiumGate.EnterAsync(token);
					var raw=await Task.Run(()=>result.ResultPage(number,1800,token),token);
					token.ThrowIfCancellationRequested();
					cached=(number,raw,MarkBitmap(raw));
				}
				view.Set(cached.Value.Source,null,target?.Bounds,true);
			}
			catch(OperationCanceledException){}
			catch(Exception e){if(!token.IsCancellationRequested)Status.Text=FlatText("结果页显示失败。","Could not display result. ")+e.Message;}
			finally{if(preview==source)preview=null;source.Dispose();}
		}
	}
}
