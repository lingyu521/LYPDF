// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Runtime.InteropServices.WindowsRuntime;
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
	private MarkPanel? _watermarkTestPanel;
	private static bool WatermarkProbeMode=>Environment.GetCommandLineArgs().Contains(Program.RenderLifecycleProbeSwitch) &&
		Environment.GetEnvironmentVariable("LYPDF_WATERMARK_REVIEW_PROBE")=="1" &&
		Directory.Exists(Environment.GetEnvironmentVariable("LYPDF_RENDER_LIFECYCLE_FIXTURES"));

	private static async Task WaitMark(Func<bool> condition,Func<string> context)
	{
		for(int i=0;i<1200;i++){if(condition())return;await Task.Delay(75);}
		throw new TimeoutException(context());
	}

	private static async Task CaptureMarks(ContentDialog dialog,string path)
	{
		await Task.Delay(340);dialog.UpdateLayout();
		var bitmap=new RenderTargetBitmap();
		await bitmap.RenderAsync(dialog);
		var png=await NativeAnnotationClipboard.EncodePngAsync((await bitmap.GetPixelsAsync()).ToArray(),
			bitmap.PixelWidth,bitmap.PixelHeight,96,96);
		using var file=new FileStream(path,FileMode.CreateNew);
		await file.WriteAsync(png);
	}

	private sealed partial class MarkReviewPanel
	{
		internal async Task CheckTheme(string directory,int index)
		{
			await WaitMark(()=>!Busy && Dialog.IsPrimaryButtonEnabled && view.HasAfter,()=>Status.Text+" "+Summary.Text);
			var target=plan!.Items.First(x=>x.DefaultSelected && x.Kind!=MarkKind.Link);
			var peer=plan.Items.Last(x=>x.Group==target.Group);
			choices.Fill(plan.Items,picked,peer.Id);
			await WaitMark(()=>showingPreview && page==peer.Page,()=>Status.Text);
			var primary=FindLinkControl<Button>(Dialog,"PrimaryButton");
			RegionCheck(primary.ActualWidth>0 && primary.ActualHeight>0 && view.Source.ActualWidth>0 &&
				view.Source.ActualHeight>0,"preview layout");
			await CaptureMarks(Dialog,IOPath.Combine(directory,"theme-"+index+".png"));
			var heading=FindLinkControl<TextBlock>(Dialog,"MovableDialogTitle").Text;
			RegionCheck(heading==(index==1?"Find and remove watermarks":"识别与删除水印"),"localized heading "+heading);
			InvokeRegionButton(FindLinkControl<Button>(Dialog,"CloseButton"));
		}
		internal async Task<(int Marks,int Links)> Exercise(string directory,Action<string> record)
		{
			await WaitMark(()=>!Busy && Dialog.IsPrimaryButtonEnabled && view.HasAfter,()=>Status.Text+" "+Summary.Text);
			var initial=plan!.Items.Where(x=>x.DefaultSelected).ToArray();
			var parents=initial.Select(i=>i.Id).ToHashSet();
			int linkCount=plan.Items.Count(x=>x.Kind==MarkKind.Link && x.CanRemove && parents.Contains(x.Parent!));
			var first=initial.First(x=>x.Kind!=MarkKind.Link);
			RegionCheck(selected.Length==initial.Length,"automatic selection");
			record("preview");
			await CaptureMarks(Dialog,IOPath.Combine(directory,"preview.png"));
			var mode=FindLinkControl<ComboBox>(Dialog,"WatermarkCompare");
			mode.SelectedIndex=1;mode.SelectedIndex=2;mode.SelectedIndex=0;
			scope.SelectedIndex=1;
			RegionCheck(selected.Length==initial.Count(x=>x.Page==current),"current page");
			scope.SelectedIndex=2;range.Text="1-"+doc.PageCount;
			if(doc.PageCount>1)
			{
				exclude.Text="1";
				await WaitMark(()=>selected.Length==initial.Count(x=>x.Page!=0),()=>Summary.Text);
				exclude.Text="";
			}
			scope.SelectedIndex=0;
			await WaitMark(()=>selected.Length==initial.Length && showingPreview,()=>Status.Text);
			record("scope");
			if(first.Rule!=null && !first.Rule.Shape.StartsWith("group:",StringComparison.Ordinal))
			{
				Page(first.Page);
				await WaitMark(()=>showingPreview,()=>Status.Text);
				InvokeRegionButton(FindLinkControl<Button>(Dialog,"WatermarkSample"));
				await WaitMark(()=>view.Selecting,()=>Status.Text);
				view.Pick!(first.Bounds);
				await WaitMark(()=>!Busy && sample && match.IsEnabled,()=>Status.Text+" "+Summary.Text);
				var target=plan.Items.First(x=>x.Id==first.Id);
				choices.Fill(plan.Items,picked,target.Id);
				InvokeRegionButton(match);
				await WaitMark(()=>!Busy && Rule!=null && !sample,()=>Status.Text);
				RegionCheck(selected.Length==0 && plan.Items.Any(x=>x.Reason==MarkEvidence.Exact),"sample waits for review");
				record("sample "+plan.Items.Count);
				Use(automatic!,null,false);
			}
			var hidden=initial.Where(x=>x.Kind==MarkKind.HiddenUrl).ToArray();
			if(hidden.Length>0)
			{
				choices.Fill(automatic!.Items,picked,hidden[0].Id);
				await WaitMark(()=>showingPreview && page==hidden[0].Page && choices.Target?.Id==hidden[0].Id,()=>Status.Text);
				await CaptureMarks(Dialog,IOPath.Combine(directory,"hidden-url.png"));
				picked.ExceptWith(hidden.Select(x=>x.Id));choices.Sync();
				await WaitMark(()=>showingPreview && selected.Length==initial.Length-hidden.Length,()=>Status.Text);
				record("retain hidden URLs "+hidden.Length);
				Use(automatic!,null,false);
			}
			if(linkCount>0)
			{
				RegionCheck(links.IsChecked==false && selected.Length==initial.Length,"retain links by default");
				links.IsChecked=true;
				MarkPlan.SyncLinks(plan.Items,picked,true);
				choices.Sync();
				record("include matching links");
			}
			await WaitMark(()=>!Busy && Dialog.IsPrimaryButtonEnabled && selected.Length==initial.Length+linkCount,()=>Status.Text);
			InvokeRegionButton(FindLinkControl<Button>(Dialog,"PrimaryButton"));
			await WaitMark(()=>!Busy && (resultMode || !shown()),()=>Status.Text);
			RegionCheck(resultMode && plan?.ReadOnlyResult==true,"output rechecked");
			InvokeRegionButton(FindLinkControl<Button>(Dialog,"CloseButton"));
			await WaitMark(()=>Closed,()=>Status.Text);
			RegionCheck(Closed,"commit "+Status.Text);
			return (initial.Length,linkCount);
			bool shown()=>Dialog.IsLoaded && Owner._watermarkTestPanel==this;
		}
	}

	private sealed partial class MarkBatchPanel
	{
		internal async Task Exercise(string directory,Action<string> record)
		{
			string source=IOPath.Combine(directory,"batch");
			folder=IOPath.Combine(directory,"output");
			Append(service.Queue(WatermarkBatch.Collect(source,folder,true,CancellationToken.None),folder));
			RegionCheck(rows.Count>0,"folder queue");
			await Task.Delay(300);
			InvokeRegionButton(FindLinkControl<Button>(Dialog,"WatermarkInspect"));
			await WaitMark(()=>!Busy && Dialog.IsPrimaryButtonEnabled,()=>Status.Text+" "+Summary.Text);
			await CaptureMarks(Dialog,IOPath.Combine(directory,"batch.png"));
			InvokeRegionButton(FindLinkControl<Button>(Dialog,"PrimaryButton"));
			await WaitMark(()=>!Busy && rows.Any(r=>r.File.Status==MarkStatus.Written),()=>Summary.Text+" "+info.Text);
			foreach(var row in rows)record("batch "+row.File.Status+" "+row.File.Error);
			InvokeRegionButton(FindLinkControl<Button>(Dialog,"CloseButton"));
		}
	}

	private async Task RunWatermarkProbeAsync(string directory)
	{
		string report=IOPath.Combine(directory,"watermark.json");
		var steps=new List<string>();
		void Record(string s){steps.Add(s);File.AppendAllLines(IOPath.Combine(directory,"actions.log"),[s]);}
		try
		{
			await WaitMark(()=>_doc!=null && !_s.WaitingForFirstPage,()=>TxtStatus.Text);
			var source=IOPath.Combine(directory,"source.pdf");
			var output=IOPath.Combine(directory,"result.pdf");
			RegionCheck(string.Equals(IOPath.GetFullPath(_doc!.FilePath),IOPath.GetFullPath(source),StringComparison.OrdinalIgnoreCase)
				&& !File.Exists(output),"new, isolated test path");
			string hash=_doc.GetOriginalSha256();
			int pages=_doc.PageCount;
			Record("opened");
			if(Environment.GetEnvironmentVariable("LYPDF_WATERMARK_THEMES")=="1")
			{
				var initial=PdfViewer.Localization.UiText.CurrentLanguage;
				foreach(int theme in new[]{1,3})
				{
					ApplyThemeSelection(theme);
					PdfViewer.Localization.UiText.Initialize(theme==1?"en-US":"zh-CN");
					await WaitMark(()=>RootGrid.ActualTheme==(theme==1?ElementTheme.Light:ElementTheme.Dark),()=>"theme");
					var panel=new MarkReviewPanel(this,_s,_doc);
					var show=panel.Show();await panel.CheckTheme(directory,theme);await show;
					RegionCheck(_doc.GetOriginalSha256()==hash && !_s.HasUnsavedAnnotations,"cancel leaves session untouched");
					Record("theme "+theme+" cancel");
				}
				PdfViewer.Localization.UiText.Initialize(initial);
				ApplyThemeSelection(2);
			}
			MenuRemoveWatermark_Click(this,new RoutedEventArgs());
			await WaitMark(()=>_watermarkTestPanel is MarkReviewPanel,()=>TxtStatus.Text);
			var review=(MarkReviewPanel)_watermarkTestPanel!;
			var counts=await review.Exercise(directory,Record);
			await WaitMark(()=>!DialogHost.IsOpen,()=>TxtStatus.Text);
			Record("committed");
			async Task<int> Count()
			{
				using var lease=await PdfiumGate.EnterAsync();
				return await Task.Run(()=>WatermarkReview.Capture(_doc!).Scan().Items.Count(x=>x.DefaultSelected));
			}
			RegionCheck(await Count()==0,"clean session");
			await _s.Undo.UndoAsync();
			RegionCheck(await Count()==counts.Marks,"one undo restores the original");
			Record("undo");
			await _s.Undo.RedoAsync();
			RegionCheck(await Count()==0,"one redo");
			Record("redo");
			var saved=await PersistDocumentAsync("Watermark test",_doc,output,createNew:true);
			RegionCheck(saved.DiskPublished,"save new path "+saved.Error);
			RegionCheck(await OpenPdfAsync(output,forceReload:true) && _doc!.PageCount==pages && await Count()==0,"reopen and scan");
			Record("saved and reopened");
			if(Directory.Exists(IOPath.Combine(directory,"batch")))
			{
				var batch=new MarkBatchPanel(this,null);
				var task=batch.Show();await batch.Exercise(directory,Record);await task;
			}
			using var file=File.OpenRead(source);
			RegionCheck(hash==Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file)),"unchanged source");
			File.WriteAllText(report,JsonSerializer.Serialize(new{Passed=true,Pages=pages,counts.Marks,counts.Links,steps}));
			Environment.Exit(0);
		}
		catch(Exception e)
		{
			File.WriteAllText(report,JsonSerializer.Serialize(new{Passed=false,steps,Error=e.ToString(),Status=TxtStatus.Text}));
			Environment.Exit(1);
		}
	}
}
