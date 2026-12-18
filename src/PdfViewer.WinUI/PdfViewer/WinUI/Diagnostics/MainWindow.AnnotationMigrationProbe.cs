// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using PdfViewer.Annotations;
using PdfViewer.Drawings;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task RunMigrationProbeAsync(string directory)
	{
		string report = Path.Combine(directory, "migration.json");
		var checks = new List<string>();
		void Check(bool value, string step) { RegionCheck(value, step); checks.Add(step); }
		string source = Path.Combine(directory, "source.pdf"), target = Path.Combine(directory, "target.pdf");
		string author = _viewerPreferences.AnnotationAuthor;
		string details = "";
		try
		{
			Check(_doc?.FilePath == source && _doc.PageCount == 2 && _doc.GetPageLabel(0) == "A-101", "isolated source sheets");
			_drawingTemplateProbeDirectory = Path.Combine(directory, "templates");
			DrawingTemplates.Save(new DrawingInfoTemplate
			{
				Name = "A4 QA", DefinitionPaper = new DrawingTemplatePaper("A4",210,297,210,297,0,1),
				Fields = [new DrawingInfoField("drawingNumber", "图号", new PdfRect(-47,-23,43,20))]
			});
			GoToFitPage(0);
			await WaitForTextProbeLayoutAsync();
			var shape = new AnnotSpec { Type = "rect", Pts = [new(55,80), new(154,158)], Note = "独立备注" };
			ApplyAnnoDefault(shape);
			CommitSpec(shape);
			SelectAnnot(shape);
			Check(shape.FillLineWidth == HatchPatternOps.StandardWidth, "standard rectangle pattern width");
			int patterns = 0;
			foreach (var entry in PropHatch.Items.OfType<ComboBoxItem>().Where(i => i.Tag is int).ToArray())
			{
				PropHatch.SelectedItem = entry;
				Check(shape.FillLineWidth == HatchPatternOps.StandardWidth, "standard pattern " + (FillStyles)(int)entry.Tag);
				patterns++;
			}
			Check(patterns > 5, "tested pattern selector");
			PropHatch.SelectedItem = PropHatch.Items.OfType<ComboBoxItem>().First(i => i.Tag is int v && v == (int)FillStyles.Hatch);
			var discussion = ShowAnnotationDiscussionAsync(shape, 0);
			await RegionWaitAsync(() => _annotationDiscussionDialog?.IsLoaded == true, "discussion loaded");
			var dlg = _annotationDiscussionDialog!;
			T Find<T>(ContentDialog d, string tag) where T : FrameworkElement =>
				TypographyVisuals(d).OfType<T>().Single(x => Equals(x.Tag, tag));
			var issue = Find<TextBox>(dlg,"annotationIssueInput");
			var reply = Find<TextBox>(dlg,"annotationReplyInput");
			Check(issue.Text == shape.Note, "legacy contents populate the unified issue field");
			issue.Text = "核对门洞净宽";
			await RegionWaitAsync(() => dlg.IsPrimaryButtonEnabled, "issue-only save enabled");
			await ClickDocumentProbeDialogAsync(() => dlg,"PrimaryButton");
			await RegionWaitAsync(() => shape.IssueText == issue.Text, "standalone issue edit");
			Check(shape.Note == "独立备注" && AnnotsHere.Count == 1, "issue separate from note and replies");
			foreach (string name in new[] { "设计甲", "复核乙" })
			{
				_viewerPreferences.AnnotationAuthor = name;
				reply.Text = name == "设计甲" ? "已调整" : "已复核";
				await RegionWaitAsync(() => dlg.IsPrimaryButtonEnabled, "enable reply");
				await ClickDocumentProbeDialogAsync(() => dlg,"PrimaryButton");
				await RegionWaitAsync(() => AnnotsHere.Any(a => a.ParentId == shape.Id && a.Author == name), "reply by " + name);
			}
			_viewerPreferences.AnnotationAuthor = author;
			await Capture(dlg,"discussion");
			dlg.Hide();
			await discussion;
			var replies = AnnotsHere.Where(a => a.Type == "reply").ToArray();
			Check(replies.Length == 2 && replies[0].Created <= replies[1].Created, "two authors and timestamps");
			RefreshAnnoPanelList();
			Check(_allAnnotationRows.Any(row => row.Spec.Id == shape.Id && row.IssueText == issue.Text && row.ReplyCount == 2), "annotation list issue and thread");
			GoToPage(1);
			await RegionWaitAsync(() => _page == 1,"source page 2");
			foreach (var kind in new[] { AnnotationCallout.None, AnnotationCallout.Arrow, AnnotationCallout.Cloud })
			{
				double y = 90 + (int)kind * 108;
				var a = new AnnotSpec { Type = "text", Text = "问题 " + kind, Note = "保留备注", Callout = kind,
					FontFamily = "SimHei", FontSize = 14, TextFrame = true, Pts = [new(160,y),new(345,y+50)] };
				if (kind != AnnotationCallout.None) a.Pts.AddRange([new(132,y+12),new(80,y+44)]);
				if (kind == AnnotationCallout.Cloud) a.Pts.Add(new(115,y+72));
				Check(RegenerateText(a), "outline " + kind);
				CommitSpec(a);
				var edit = ShowAnnotationDiscussionAsync(a,1);
				await RegionWaitAsync(() => _annotationDiscussionDialog?.IsLoaded == true,"issue preview");
				var box = Find<TextBox>(_annotationDiscussionDialog!,"annotationIssueInput");
				Check(box.IsReadOnly && box.Text == a.Text, "visible text is issue for " + kind);
				_annotationDiscussionDialog!.Hide();
				await edit;
			}
			await RegionWaitAsync(() => _s.BookmarkReadOperations == 0,"source ready");
			Check(await SaveCurrentPdfAsync(), "source saved");
			var sourceSession = _s;
			var digest = SHA256.HashData(File.ReadAllBytes(source));
			Check(await OpenPdfAsync(target) && _doc.GetPageLabel(0) == "A-102", "destination in reversed order");
			var keep = new AnnotSpec { Type = "line", Pts = [new(55,40),new(120,40)] };
			CommitSpec(keep);
			int Count() => _s.AnnotsByPage.Values.Sum(page => page.Count);
			foreach (int mode in new[] { 0, 2, 1, 3 })
			{
				var open = ShowMigrationAsync();
				await RegionWaitAsync(() => _migrationDialog?.IsLoaded == true, "open migration");
				var d = _migrationDialog!;
				var selector = Find<ComboBox>(d, "migrationMode");
				selector.SelectedIndex = mode == 3 ? 1 : mode;
				if (mode == 3) Find<ComboBox>(d,"migrationScheme").SelectedIndex = 1;
				if (mode == 2) Find<TextBox>(d,"migrationCustom").Text = "1=2,2=1";
				Check(!d.IsPrimaryButtonEnabled, "review required " + mode);
				async Task Preview()
				{
					await ClickDocumentProbeDialogAsync(() => d,"SecondaryButton");
					await Task.Delay(240);
					await RegionWaitAsync(() => d.IsSecondaryButtonEnabled, "review completed");
					details = Find<TextBlock>(d, "migrationStatus").Text;
					await Capture(d,"migration-" + mode);
					Check(d.IsPrimaryButtonEnabled, "ready to commit " + mode + " " + details);
				}
				await Preview();
				if (mode == 0)
				{
					var range = Find<TextBox>(d,"migrationRange");
					range.Text = "1";
					await RegionWaitAsync(() => !d.IsPrimaryButtonEnabled,"preview invalidated by a range edit");
					Check(Count() == 1, "preview does not mutate");
					range.Text = "*";
					await Task.Delay(80);
					await Preview();
				}
				await ClickDocumentProbeDialogAsync(() => d, "PrimaryButton");
				await open;
				Check(Count() == 7 && _s.AnnotsByPage[0].Any(a => a.Id == keep.Id), "append without replacing " + mode);
				int to = mode == 0 ? 0 : 1;
				Check(_s.AnnotsByPage[to].Single(a => a.Type == "rect").IssueText == "核对门洞净宽", "matching " + mode);
				await _undo.UndoAsync();
				Check(Count() == 1, "undo entire batch " + mode);
				if (mode == 3) await _undo.RedoAsync();
			}
			await RegionWaitAsync(() => _s.BookmarkReadOperations == 0,"destination ready");
			Check(Count() == 7 && await SaveCurrentPdfAsync(), "redo and save");
			using (await PdfiumGate.EnterAsync())
			{
				using var pdf = new PdfDocument(target);
				var marks = AnnotPdfReader.Read(pdf);
				var rect = marks[1].Single(a => a.Type == "rect");
				Check(rect.Id != shape.Id && rect.Pts.SequenceEqual(shape.Pts) && rect.IssueText == "核对门洞净宽" &&
					rect.Note == "独立备注" && rect.FillLineWidth == HatchPatternOps.StandardWidth,"reopen placement, issue, note and hatch");
				nint page = pdf.OpenPage(1);
				try
				{
					string? contents = null;
					for (int i = 0; i < PdfiumNative.FPDFPage_GetAnnotCount(page); i++)
					{
						nint handle = PdfiumNative.FPDFPage_GetAnnot(page, i);
						if (handle == 0) continue;
						try
						{
							if (AnnotPdfReader.StringValue(handle, "NM") == rect.Id)
								contents = AnnotPdfReader.StringValue(handle, "Contents");
						}
						finally { PdfiumNative.FPDFPage_CloseAnnot(handle); }
					}
					Check(contents == rect.IssueText, "standard PDF contents match the migrated description");
				}
				finally { pdf.ClosePage(page); }
				var thread = marks[1].Where(a => a.ParentId == rect.Id).OrderBy(a => a.Created).ToArray();
				Check(thread.Length == 2 && thread.Select(a => (a.Author,a.Created,a.Text)).SequenceEqual(replies.Select(a => (a.Author,a.Created,a.Text))),
					"reopen both authors, original timestamps, text and new parent links");
				Check(marks[0].Count(a => a.Type == "text" && a.IssueText == "问题 " + a.Callout) == 3, "all text issues reopen");
			}
			Check(!sourceSession.HasUnsavedChanges && digest.SequenceEqual(SHA256.HashData(File.ReadAllBytes(source))),"source bytes unchanged");
			await VerifyRectangularCloudToolsAsync(directory, Check, Capture);
			File.WriteAllText(report, JsonSerializer.Serialize(new { Passed=true, checks, patterns }));
			Environment.Exit(0);
		}
		catch (Exception ex)
		{
			_viewerPreferences.AnnotationAuthor = author;
			File.WriteAllText(report, JsonSerializer.Serialize(new { Passed=false, checks, Error=ex.ToString(), Status=TxtStatus.Text, details }));
			Environment.Exit(1);
		}

		async Task Capture(UIElement element, string name)
		{
			RootGrid.UpdateLayout();
			await Task.Delay(180);
			var bitmap = new RenderTargetBitmap();
			await bitmap.RenderAsync(element);
			File.WriteAllBytes(Path.Combine(directory,name + ".png"), await NativeAnnotationClipboard.EncodePngAsync(
				(await bitmap.GetPixelsAsync()).ToArray(), bitmap.PixelWidth,bitmap.PixelHeight,96,96));
		}
	}
}
