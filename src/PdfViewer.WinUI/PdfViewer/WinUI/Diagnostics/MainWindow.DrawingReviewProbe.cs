// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using PdfViewer.WinUI.Dialogs;
using Windows.Foundation;
using Windows.System;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed partial class DrawingReview
	{
		internal bool ProbePalette() =>
			_layout.Background == _owner.ContractBrush("ReviewSurface") &&
			_drawer.Background == _owner.ContractBrush("ReviewDrawer") &&
			_focus.BorderBrush == _owner.ContractBrush("ReviewFocus") &&
			_modes[Mode].IsChecked == true && Active.Edit.IsChecked == true &&
			_owner.Scroller.Background is SolidColorBrush { Color.A:0 };
		internal string ProbeStatus => _status.Text;
		internal string ProbeZoom => _zoom.Text;
		internal NumberBox ProbeScaleBox => _ratio;
		internal void ProbeHold()
		{
			_inside = true;
			_pointer = new Point(A.Host.ActualWidth/2,A.Host.ActualHeight/2);
			Hold(true);
		}
		internal bool ProbeReady => _picks is { Left.Ready:true, Right.Ready:true } && Last is { Split:true } && !Busy;
		internal void ProbeStart() => ToggleAlignment();
		internal void ProbeFinish() => FinishAlignment();
		internal ContentDialog? ProbeConfirmation => _picks?.Confirmation;
		internal object ProbeNavigation => new { left=ViewFor(A),right=ViewFor(B),shared=_view,shown=_ratio.Value,
			scale=_sheetScale,angle=_angle,first=Last?.View,second=Last?.SecondView,busy=Busy,mode=Mode.ToString() };
		internal void ProbeFitPair()
		{
			TargetPane(A);
			Fit();
			TargetPane(B);
			Fit();
		}
		internal bool ProbeCanFinish => _applyPoints.IsEnabled;
		internal int ProbePickCount => _picks?.History.Count ?? 0;
		internal bool ProbeMagnifier => _hover!=null && _detail.Source!=null;
		internal bool ProbeClearWindow()
		{
			if (_snapWindow==null || _hover==null || _picks==null) return false;
			var window = new Rect(Canvas.GetLeft(_snapWindow),Canvas.GetTop(_snapWindow),140,104);
			if (window.X<0 || window.Y<0 || window.Right>_hover.Host.ActualWidth+.01 ||
				window.Bottom>_hover.Host.ActualHeight+.01) return false;
			foreach (FrameworkElement mark in _picks.For(_hover).Marks.Children)
			{
				var r=new Rect(Canvas.GetLeft(mark),Canvas.GetTop(mark),mark.ActualWidth,mark.ActualHeight);
				r.Intersect(window);
				if (!r.IsEmpty) return false;
			}
			return !window.Contains(_hoverPosition);
		}
		internal bool ProbeDetailReady => ProbeMagnifier && _detail.Width==136 && _detail.Height==100 && _detailRequest==null;
		internal bool ProbeHit(Side side,double x,double y,out PdfPoint hit) =>
			PickPoint(side,ProbeScreen(side,x,y),out hit,out var kind) && kind.Length!=0;
		internal bool ProbeHasLines => _picks is { Left.Index.SegmentCount:>0, Right.Index.SegmentCount:>0 };
		internal bool ProbeRealMatches()
		{
			foreach (var side in new[]{A,B})
			{
				var page = side.Current!.Pages[side.Index];
				foreach (var start in new[]{.32,.68})
				{
					bool found = false;
					for (int i=0; i<35 && !found; i++)
					for (int j=0; j<12 && !found; j++)
					{
						double x = page.W*(start+.005*j), y = page.H*(.33+.01*i);
						if (!ProbeHit(side,x,y,out _)) continue;
						ProbePick(side,x,y);
						found = true;
					}
					if (!found) return false;
				}
			}
			return ProbeCanFinish;
		}
		internal Point ProbeScreen(Side side,double x,double y)
		{
			var pt = Placement(side).Map(new(x,y));
			return new Point(pt.X,pt.Y);
		}
		internal void ProbePick(Side side,double x,double y,bool hover=false)
		{
			var pt = ProbeScreen(side,x,y);
			PreviewAlignment(side,pt);
			if (!hover) AlignAt(side,pt);
		}
		internal void ProbeAlignment()
		{
			var k = _view.Scale;
			ProbePick(A,207,188);
			ProbePick(A,357,188);
			ProbePick(B,207+22/k,188+31/k);
			ProbePick(B,357+22/k,188+31/k);
		}
		internal void ProbeReset() => ResetAlignment();
		internal void ProbeScale(double scale) => _ratio.Value=scale;
		internal Task ProbeBrowse(string path, Side side) => ChooseFileAsync(side,path);
	}

	private async Task RunDrawingReviewProbeAsync(string directory)
	{
		if (Environment.GetEnvironmentVariable("LYPDF_EDITABLE_REVIEW_TRIAL") == "1")
		{
			await RunEditableReviewTrialAsync(directory);
			return;
		}
		string PathFor(string name) => Path.Combine(directory,name);
		var checks = new List<string>();
		void Check(bool value, string step)
		{
			RegionCheck(value, step);
			checks.Add(step);
			File.AppendAllText(PathFor("steps.log"),step + Environment.NewLine);
		}
		async Task Capture(FrameworkElement element, string name)
		{
			if (!name.Contains("guide-",StringComparison.Ordinal)) await Task.Delay(140);
			else RootGrid.UpdateLayout();
			await CaptureDialogAsync(element,PathFor(name+".png"));
		}
		async Task Answer(DrawingReview review,string button,string label,string? image=null)
		{
			await RegionWaitAsync(()=>review.ProbeConfirmation is { IsLoaded:true } && DialogHost.IsOpen,label+" dialog");
			var dialog=review.ProbeConfirmation!;
			Check(review.Aligning && !review.Editing && dialog.Tag as string=="ReviewAlignmentConfirm",label+" waits for confirmation");
			if (image!=null) await Capture(dialog,image);
			await ClickDocumentProbeDialogAsync(()=>review.ProbeConfirmation,button);
			await RegionWaitAsync(()=>review.ProbeConfirmation==null && !DialogHost.IsOpen,label+" dialog closed");
			Check(review.Aligning==(button=="SecondaryButton"),label+" result");
		}
		async Task CheckNumericFocus(NumberBox box, string name)
		{
			box.ApplyTemplate();
			RootGrid.UpdateLayout();
			var editor = TypographyVisuals(box).OfType<TextBox>().First();
			var root = RootGrid.XamlRoot;
			var existing = VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Where(p => p.IsOpen).ToHashSet();
			Check(box.IsEnabled && editor.Focus(FocusState.Keyboard), name+" accepts keyboard focus");
			await Task.Delay(180);
			Check(ReferenceEquals(Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root),editor) &&
				box.SpinButtonPlacementMode == NumberBoxSpinButtonPlacementMode.Hidden &&
				!VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(p => p.IsOpen && !existing.Contains(p)),
				name+" focus opens no popup");
		}
		async Task Frame(DrawingReview w)
		{
			await Task.Delay(100);
			await RegionWaitAsync(()=>w.Last != null && !w.Busy && !w.A.Changing && !w.B.Changing &&
				!w.A.EditingLayers && !w.B.EditingLayers,"review frame");
		}
		async Task CheckVisibilityPicks(PdfPoint first, PdfPoint second, string fixture)
		{
			async Task<PdfLayer[]> State()
			{
				using var gate = await PdfiumGate.EnterAsync();
				return PdfLayers.Read(_doc!).ToArray();
			}

			var original = await State();
			int before = _undo.UndoCount;
			foreach (var button in new[] { BtnLayerHide, BtnLayerIsolate })
			{
				bool isolate = button == BtnLayerIsolate;
				string name = $"{fixture} {button.Tag}";
				LayerTool_Click(button,new RoutedEventArgs());
				Check(PickingLayers && !_multiLayerPick && _pickedLayers.Count==0,name+" defaults to single");
				Check(AnnotPointerPressed((first.X,first.Y),controlDown:true),name+" Ctrl first click");
				await _pendingLayerPick;
				Check(_multiLayerPick && _pickedLayers.Count>0,name+" Ctrl activates multi-pick");
				int count = _pickedLayers.Count;
				await QueueLayerPickAsync(first);
				Check(_pickedLayers.Count==count,name+" duplicate pick ignored");
				Check(HandleLayerPickKey(VirtualKey.Back) && _pickedLayers.Count==count-1,name+" remove last");
				Check(HandleLayerPickKey(VirtualKey.Escape) && !_multiLayerPick && !PickingLayers &&
					_undo.UndoCount==before && (await State()).SequenceEqual(original),name+" cancel without changing visibility");

				ActivateLayerTool(button,multiple:true);
				var start = Scroller.TransformToVisual(CrosshairLayer).TransformPoint(default);
				PositionCrosshair(new Point(start.X+120,start.Y+110));
				Check(button.IsChecked==true && _multiLayerPick && _primaryCrosshair?.HasPlus==true,
					name+" right-click action starts box with plus");
				var one = QueueLayerPickAsync(first);
				var two = QueueLayerPickAsync(second);
				await Task.WhenAll(one,two);
				var ids = _pickedLayers.Select(hit=>hit.Layer.Index).ToHashSet();
				var keep = _pickedLayers.SelectMany(hit=>hit.Membership).ToHashSet();
				Check(ids.Count>=2 && ids.Count==_pickedLayers.Count && _undo.UndoCount==before &&
					(await State()).SequenceEqual(original),name+$" queues {ids.Count} distinct layers without editing");
				var expected = original.Select(layer=>layer.Visible && !layer.Locked && !layer.ViewReadOnly &&
					(isolate ? !keep.Contains(layer.Index) : ids.Contains(layer.Index)) ? layer with {Visible=false} : layer).ToArray();
				Check(!expected.SequenceEqual(original),name+" has neighbors to distinguish hide from isolate");
				Check(isolate ? HandleLayerPickKey(VirtualKey.Enter) : HandleLayerPickRightTap(),name+" accepts confirmation");
				await RegionWaitAsync(()=>!PickingLayers && !_layerEditBusy,name+" applied");
				Check(!_multiLayerPick && _pickedLayers.Count==0 && _undo.UndoCount==before+1 &&
					(await State()).SequenceEqual(expected),name+" exact visibility in one command");
				await _undo.UndoAsync();
				Check((await State()).SequenceEqual(original),name+" one undo restores every layer");
				await _undo.RedoAsync();
				Check((await State()).SequenceEqual(expected),name+" one redo restores selection result");
				await _undo.UndoAsync();
				Check((await State()).SequenceEqual(original) && _undo.UndoCount==before,name+" original restored");
			}
		}
		async Task ProbeDuplicateLayers()
		{
			static void Toggle(CheckBox check) =>
				((IToggleProvider)new CheckBoxAutomationPeer(check).GetPattern(PatternInterface.Toggle)).Toggle();
			static int Difference(byte[] before,byte[] after)
			{
				if (before.Length!=after.Length) throw new InvalidOperationException("Frame dimensions changed");
				int count=0;
				for (int i=0; i<before.Length; i+=4)
					if (!before.AsSpan(i,4).SequenceEqual(after.AsSpan(i,4))) count++;
				return count;
			}
			SetContinuousReading(false);
			GoToFitPage(0);
			await WaitForTextProbeLayoutAsync();
			_ = ShowDrawingReviewAsync(ReviewMode.Overlay);
			await RegionWaitAsync(()=>_review?.Surface.IsLoaded==true,"review opened");
			var w=_review!;
			async Task Ready()
			{
				await Task.Delay(180);
				for (int i=0; i<900; i++)
				{
					if (w.Last?.Blend!=null && !w.Busy && !w.A.Changing && !w.B.Changing &&
						!w.A.EditingLayers && !w.B.EditingLayers && w.A.LayerPage==w.A.Index &&
						w.B.LayerPage==w.B.Index) return;
					await Task.Delay(100);
				}
				throw new TimeoutException(w.ProbeStatus);
			}
			await Ready();
			var layers=w.A.Current!.Layers;
			var targets=layers.Where(l=>l.Name=="WALL").Select(l=>l.Index).ToArray();
			var a=w.A;
			var b=w.B;
			int ia=targets.Single(a.Checks.ContainsKey), ib=targets.Single(b.Checks.ContainsKey);
			Check(a.Index==0 && b.Index==1 && ia!=ib && targets.Length>1 &&
				!a.Checks.ContainsKey(ib) && !b.Checks.ContainsKey(ia),"same label resolved by sheet membership");
			int countA=a.Checks.Count, countB=b.Checks.Count;
			Check(a.PageLayers!=null && b.PageLayers!=null && countA<layers.Count && countB<layers.Count,
				"both lists limited to the current page");
			if (Environment.GetEnvironmentVariable("LYPDF_DUPLICATE_LAYERS_PROBE")=="1")
			{
				var columns=layers.Where(l=>l.Name=="Column").Select(l=>l.Index).ToArray();
				var note=layers.Single(l=>l.Name=="NoteLayer").Index;
				Check(columns.Length==2 && columns.All(id=>a.Checks.TryGetValue(id,out var row) &&
					row.Content is TextBlock text && text.Text.EndsWith($"#{id+1}")) &&
					b.Checks.ContainsKey(columns[0]) && !b.Checks.ContainsKey(columns[1]),
					"distinct numbers for same-page duplicates and one shared layer");
				Check(a.Checks[columns[1]].IsChecked==false && a.Checks.ContainsKey(note) && !b.Checks.ContainsKey(note),
					"initially hidden and annotation-only layers remain accessible");
				Toggle(a.Checks[columns[1]]);
				await Ready();
				Check(a.Checks[columns[1]].IsChecked==true && a.Checks[columns[0]].IsChecked==true,
					"reveal one duplicate without changing its neighbor");
				Toggle(a.Checks[columns[1]]);
				await Ready();
			}
			a.Filter.Text=b.Filter.Text="WALL";
			SelectPanelTab(4);
			await RegionWaitAsync(()=>LayerRows.Children.Count==layers.Count,"document layer list");
			await Ready();
			bool Marked(int id) => RegionControls<CheckBox>(LayerRows).SingleOrDefault(c=>Equals(c.Tag,id))?.Content
				is TextBlock label && (label.Text.StartsWith("本页") || label.Text.StartsWith("Page ·"));
			HashSet<int> Shown() => LayerRows.Children.OfType<Grid>().Where(row=>row.Visibility==Visibility.Visible)
				.Select(row=>(int)row.Tag).ToHashSet();
			void SwitchScope() =>
				((IToggleProvider)new ToggleSwitchAutomationPeer(LayerPageOnly).GetPattern(PatternInterface.Toggle)).Toggle();
			var rowsA=a.Checks.Keys.ToHashSet();
			var rowsB=b.Checks.Keys.ToHashSet();
			Check(LayerPageOnly.IsOn && LayerPageOnly.ActualWidth>0 && Shown().SetEquals(rowsA) &&
				LayerListScroll.Visibility==Visibility.Visible,"default page-only scope matches A and includes hidden layers");
			HashSet<int> Matching(string name,HashSet<int>? scope=null) => layers
				.Where(l=>(scope==null || scope.Contains(l.Index)) && l.Name.Contains(name,StringComparison.OrdinalIgnoreCase))
				.Select(l=>l.Index).ToHashSet();
			async Task Search(string text,HashSet<int> expected)
			{
				// Exercise the native TextChanged handler, as in the A/B search checks.
				LayerSearchBox.Text=text;
				await RegionWaitAsync(()=>LayerSearchBox.Text==text && Shown().SetEquals(expected),"left layer search "+text);
			}
			var wallA=Matching("WALL",rowsA);
			var wallB=Matching("WALL",rowsB);
			var wallAll=Matching("WALL");
			Check(LayerSearchBox.IsEnabled && LayerSearchBox.PlaceholderText.Contains(countA.ToString()) &&
				LayerSearchBox.Focus(FocusState.Keyboard),"search has a keyboard focus target and shows page scope");
			SelectLayers("all");
			await Search("  wAlL  ",wallA);
			Check(_selectedLayerIndices.SetEquals(wallA) && !Shown().Contains(ib) && a.Filter.Text=="WALL" &&
				b.Filter.Text=="WALL","partial case-insensitive search trims spaces and removes hidden selections");
			SelectLayers("invert");
			Check(_selectedLayerIndices.Count==0,"invert applies to matches only");
			SwitchScope();
			Check(Shown().SetEquals(wallAll) && LayerSearchBox.Text.Trim()=="wAlL" &&
				LayerSearchBox.PlaceholderText.Contains(layers.Count.ToString()),"same search expands to the entire document");
			SelectLayers("all");
			Check(_selectedLayerIndices.SetEquals(wallAll),"document select all is limited to matching rows");
			await Capture(RootGrid,"search-all");
			SwitchScope();
			Check(_selectedLayerIndices.SetEquals(wallA) && Shown().SetEquals(wallA),
				"same search narrows to page A without stale selections");
			await Search("__absent__",new HashSet<int>());
			SelectLayers("all");
			Check(_selectedLayerIndices.Count==0 && LayerSearchEmpty.Visibility==Visibility.Visible &&
				a.Filter.Text=="WALL" && b.Filter.Text=="WALL","empty results are explicit and leave A/B searches alone");
			await Search("",rowsA);
			Check(LayerSearchEmpty.Visibility==Visibility.Collapsed,"clearing the search restores all page rows");
			if (Matching("图框",rowsA).Count>0)
			{
				await Search("图框",Matching("图框",rowsA));
				await Capture(RootGrid,"search-zh");
				SwitchScope();
				Check(Shown().SetEquals(Matching("图框")),"Chinese search expands to all title blocks");
				SwitchScope();
				await Search("",rowsA);
			}
			var priorWidth=SidePanelColumn.Width.Value;
			SetPanelWidth(260);
			RootGrid.UpdateLayout();
			Check(LayerPageOnly.ActualWidth>0 && LayerPageOnly.TransformToVisual(PanelLayersHost)
				.TransformPoint(new Point(LayerPageOnly.ActualWidth,0)).X<=PanelLayersHost.ActualWidth+1,
				"page scope toggle fits minimum panel width");
			Check(LayerSearchBox.ActualWidth>150 && LayerSearchBox.TransformToVisual(PanelLayersHost)
				.TransformPoint(new Point(LayerSearchBox.ActualWidth,0)).X<=PanelLayersHost.ActualWidth+1,
				"search fits the narrow panel");
			await Capture(RootGrid,"panel-compact");
			await Search("WALL",wallA);
			await Capture(RootGrid,"search-compact");
			await Search("",rowsA);
			SetPanelWidth(priorWidth);
			RootGrid.UpdateLayout();
			await Ready();
			SelectLayers("all");
			Check(_selectedLayerIndices.SetEquals(rowsA),"select all is limited to current page");
			SelectLayers("invert");
			Check(_selectedLayerIndices.Count==0,"invert excludes off-page rows");
			SelectLayers("invert");
			Check(_selectedLayerIndices.SetEquals(rowsA),"second invert selects only current page rows");
			SwitchScope();
			Check(!LayerPageOnly.IsOn && Shown().Count==layers.Count && Marked(ia) && !Marked(ib),
				"document panel identifies A layer and shows all definitions when unfiltered");
			SelectLayers("all");
			Check(_selectedLayerIndices.Count==layers.Count,"document-wide selection when scope is off");
			await Capture(RootGrid,"panel-all");
			SwitchScope();
			Check(Shown().SetEquals(rowsA) && _selectedLayerIndices.SetEquals(rowsA),
				"switching scope removes off-page batch selections");
			SelectLayers("none");
			var original=w.Last!;
			await Capture(RootGrid,"merged-on");
			Toggle(a.Checks[ia]);
			await Ready();
			var first=w.Last!;
			int changedA=Difference(original.First.Pixels,first.First.Pixels);
			int blendA=Difference(original.Blend!,first.Blend!);
			Check(changedA>0 && blendA>0 && Difference(original.Second.Pixels,first.Second.Pixels)==0 &&
				a.Checks[ia].IsChecked==false && b.Checks[ib].IsChecked==true,"A off affects only A and the composite");
			Toggle(b.Checks[ib]);
			await Ready();
			var both=w.Last!;
			int changedB=Difference(first.Second.Pixels,both.Second.Pixels);
			int blendB=Difference(first.Blend!,both.Blend!);
			Check(changedB>0 && blendB>0 && Difference(first.First.Pixels,both.First.Pixels)==0 &&
				b.Checks[ib].IsChecked==false,"B off affects only B and the composite");
			await Capture(RootGrid,"merged-off");
			Toggle(a.Checks[ia]);
			Toggle(b.Checks[ib]);
			await Ready();
			Check(Difference(original.Blend!,w.Last!.Blend!)==0 && a.Overrides.Count==0 && b.Overrides.Count==0,
				"rechecking both rows exactly restores the original overlay");
			await Search("wall",wallA);
			SelectLayers("all");
			Check(w.Activate(b),"activate B");
			await Ready();
			Check(LayerSearchBox.Text=="wall" && Shown().SetEquals(wallB) && _selectedLayerIndices.IsSubsetOf(wallB),
				"search follows active sheet B");
			await Search("",rowsB);
			Check(Shown().SetEquals(rowsB) && _selectedLayerIndices.IsSubsetOf(rowsB),
				"document panel follows B and clears hidden selections");
			SelectLayers("none");
			await Capture(RootGrid,"panel-review-b");
			if (b.Current!.Pages.Length>2)
			{
				b.Page.Value=3;
				await Ready();
				Check(b.Index==2 && !b.Checks.ContainsKey(ib) && b.Filter.Text.Length==0 &&
					Shown().SetEquals(b.Checks.Keys),"switch sheet drops stale rows");
				b.Page.Value=2;
				await Ready();
				Check(b.Index==1 && b.Checks.Count==countB && b.Checks.ContainsKey(ib) && Shown().SetEquals(rowsB),
					"return restores correct rows");
			}
			using (await PdfiumGate.EnterAsync())
				Check(PdfLayers.Read(_doc!).Where(l=>targets.Contains(l.Index)).All(l=>l.Visible) && !_s.HasUnsavedChanges,
					"temporary layer choices leave the source unchanged");
			w.Close(true);
			GoToFitPage(0);
			bool Filtered(int page,HashSet<int> expected) => _page==page && !_panelUsagePending &&
				LayerListScroll.Visibility==Visibility.Visible && Shown().SetEquals(expected);
			await RegionWaitAsync(()=>Filtered(0,rowsA),"reader A page layers");
			await Capture(RootGrid,"panel-page-1");
			await Search("WALL",wallA);
			await Capture(RootGrid,"search-page-1");
			GoToFitPage(1);
			await RegionWaitAsync(()=>Filtered(1,wallB),"reader B filtered layers");
			Check(LayerSearchBox.Text=="WALL" && Shown().Contains(ib) && !Shown().Contains(ia),
				"search follows a normal page turn");
			await Capture(RootGrid,"search-page-2");
			SwitchScope();
			Check(Shown().SetEquals(wallAll) && Marked(ib) && !Marked(ia),"document search keeps current-page markers");
			await Capture(RootGrid,"search-document");
			SwitchScope();
			await Search("",rowsB);
			await RegionWaitAsync(()=>Filtered(1,rowsB),"reader B page layers");
			Check(LayerPageOnly.IsOn && !Shown().Contains(ia) && Shown().Contains(ib),
				"ordinary page turn refreshes current page layers");
			await Capture(RootGrid,"panel-page-2");
			SwitchScope();
			Check(Shown().Count==layers.Count && !Marked(ia) && Marked(ib),"document scope retains B marker");
			GoToFitPage(0);
			await RegionWaitAsync(()=>Marked(ia) && !Marked(ib),"reader A page markers");
			Check(!LayerPageOnly.IsOn && Shown().Count==layers.Count,"reader tracks page without hiding document layers");
			SwitchScope();
			if (Environment.GetEnvironmentVariable("LYPDF_DUPLICATE_LAYERS_PROBE")=="1")
			{
				GoToFitPage(2);
				await RegionWaitAsync(()=>Filtered(2,new HashSet<int>()),"empty page layer list");
				SelectLayers("all");
				Check(_selectedLayerIndices.Count==0 && LayerMessage.Text.Contains("0"),
					"page without layers has zero selectable rows");
				SwitchScope();
				Check(Shown().Count==layers.Count,"document layers remain reachable from a blank page");
				SwitchScope();
			}
			GoToFitPage(1);
			GoToFitPage(0);
			GoToFitPage(1);
			await RegionWaitAsync(()=>Filtered(1,rowsB),"reader rapid switch");
			await Task.Delay(280);
			Check(Filtered(1,rowsB) && !_s.HasUnsavedChanges,"rapid page switches discard stale lists without editing PDF");
			// Exercise the panel command with page filtering still on. Read back
			// actual saved pixels, not just the range returned by the dialog.
			// ia and ib above are exact OCG-name matches. Search results may also include CURTAIN-WALL.
			{
				var eye = RegionControls<CheckBox>(LayerRows).Single(c=>Equals(c.Tag,ib));
				Check(eye.Template==(ControlTemplate)RootGrid.Resources["LayerVisibilityEye"] && eye.IsChecked==true,"eye visibility template");
				_selectedLayerIndices.Add(ib);
				LayerColor_Click(LayerColorButton,new RoutedEventArgs());
				await RegionWaitAsync(()=>_colorDialog?.IsLoaded==true,"layer panel color dialog");
				var tint = (ColorProcessDialog)_colorDialog!;
				tint.TestTargetEditor.SetValue(0xffff0000);
				Check(tint.TryBuildOptions(out var local,out var current,out _) && current.SequenceEqual([1]) &&
					local.Mode==ColorProcessMode.UnifiedColor && local.LayerIndices!.SequenceEqual([ib]),"panel defaults to current sheet");
				await Capture(tint,"panel-tint-default");
				tint.SetRangeForTest(2,"1");
				Check(tint.TryBuildOptions(out var custom,out var onlyFirst,out _) && onlyFirst.SequenceEqual([0]) &&
					custom.LayerSourcePage==1,"custom range excludes original sheet");
				tint.SetRangeForTest(0);
				Check(tint.TryBuildOptions(out var entire,out var allPages,out _) && allPages.Count==_doc!.PageCount &&
					entire.LayerSourcePage==1,"all sheets keeps source identity");
				await Capture(tint,"panel-tint");
				tint.Hide();
				await RegionWaitAsync(()=>!_colorWorkflowRunning,"panel dialog dismissed");
				var originalBytes=File.ReadAllBytes(PathFor("layers.pdf"));
				using (await PdfiumGate.EnterAsync())
				{
					var results=await Task.Run(() =>
					{
						using var originalFile=new PdfDocument(originalBytes,"before.pdf");
						byte[] Render(PdfDocument pdf,int index)
						{
							var (width,height)=pdf.GetPageSize(index);
							return pdf.RenderReviewRegion(index,1200/Math.Max(width,height),0,0,
								(int)Math.Ceiling(width*1200/Math.Max(width,height)),(int)Math.Ceiling(height*1200/Math.Max(width,height))).Pixels!;
						}
						var first=Render(originalFile,0); var second=Render(originalFile,1);
						int[] Probe(string name,List<int> pages,ColorProcessingOptions options)
						{
							using var test=new PdfDocument(originalBytes,"test.pdf");
							var stats=new ColorProcessingEngine(test).Process(pages,options);
							var bytes=SnapshotBytes(test)!;
							File.WriteAllBytes(PathFor("tint-"+name+".pdf"),bytes);
							using var result=new PdfDocument(bytes,"result.pdf");
							return [Difference(first,Render(result,0)),Difference(second,Render(result,1)),stats.PagesRewritten];
						}
						return new[] { Probe("current",current,local),Probe("custom",onlyFirst,custom),Probe("all",allPages,entire) };
					});
					File.WriteAllText(PathFor("tint-scope.json"),JsonSerializer.Serialize(results));
					Check(results[0] is [0,>0,1],"current sheet only after reopening");
					Check(results[1] is [>0,0,1],"other sheet only after reopening");
					Check(results[2] is [>0,>0,>=2],"distinct same-name layers across sheets after reopening");
				}
			}
			File.WriteAllText(PathFor("search-layers.json"),JsonSerializer.Serialize(new {
				wallA=wallA.Count,wallB=wallB.Count,wallAll=wallAll.Count,
				titleBlockA=Matching("图框",rowsA).Count,titleBlockAll=Matching("图框").Count}));
			File.WriteAllText(PathFor("page-layers.json"),JsonSerializer.Serialize(new {total=layers.Count,
				unique=layers.Select(l=>l.Name).Distinct().Count(),targets,countA,countB,ia,ib,changedA,changedB,blendA,blendB}));
			if (Environment.GetEnvironmentVariable("LYPDF_DUPLICATE_LAYERS_PROBE")=="1")
			{
				GoToFitPage(0);
				await WaitForTextProbeLayoutAsync();
				await CheckVisibilityPicks(new PdfPoint(120,110),new PdfPoint(170,280),"duplicate names");
			}
		}
		async Task CheckReviewThemes(DrawingReview review)
		{
			var saved = CmbTheme.SelectedIndex;
			var before = review.Last!;
			var accents = new HashSet<Windows.UI.Color>();
			try
			{
				foreach (var (index, name) in new[] { (1,"light"), (2,"dark"), (3,"cool-gray") })
				{
					ApplyThemeSelection(index);
					RootGrid.UpdateLayout();
					await Frame(review);
					string id = $"review-{name}-{review.Mode}";
					if (review.Mode == ReviewMode.Lens) review.ProbeHold();
					await Capture(RootGrid,id);
					review.Hold(false);
					var surface = ((SolidColorBrush)review.Surface.Background).Color;
					Check(review.ProbePalette() && (_lastThemeHighContrast ||
						(surface is { A:255, R:0xE5, G:0xDC, B:0xD1 } && surface==ContractBrush("ReviewDrawer").Color &&
						accents.Add(ContractBrush("ReviewSelected").Color) &&
						surface != ContractBrush("PageAreaBg").Color &&
						surface != ContractBrush("PanelBg").Color)),id+" separate workspace and transparent editor");
					var now = review.Last!;
					Check(before.First.Pixels.AsSpan().SequenceEqual(now.First.Pixels) &&
						before.Second.Pixels.AsSpan().SequenceEqual(now.Second.Pixels) &&
						before.Blend.AsSpan().SequenceEqual(now.Blend),id+" unchanged sheet pixels");
				}
			}
			finally
			{
				ApplyThemeSelection(saved);
				await Frame(review);
			}
		}
		static int Center(DrawingReview.Raster r) => ((r.Key.Height/2)*r.Key.Width+r.Key.Width/2)*4;
		async Task<bool> Visible(bool walls, bool equipment)
		{
			using var gate = await PdfiumGate.EnterAsync();
			var layers = PdfLayers.Read(_doc!);
			return layers.Count == 2 && layers.Single(l=>l.Name=="Walls").Visible == walls &&
				layers.Single(l=>l.Name=="Equipment").Visible == equipment;
		}
		static bool IsTinted(PdfDocument pdf)
		{
			var pixels = pdf.RenderReviewRegion(0,1,0,0,600,400).Pixels!;
			int wall = (110*600+120)*4, equipment = (280*600+430)*4;
			return pixels[wall+2] > 200 && pixels[wall] < 35 && pixels[equipment+2] < 35;
		}
		try
		{
			if (Environment.GetEnvironmentVariable("LYPDF_REVIEW_WORKFLOW") == "1")
			{
				var origin = PathFor("source.pdf");
				var destination = PathFor("target.pdf");
				await ProbeReviewEditingAsync(origin, destination, "workflow", Check, Frame, Capture);
				await ProbeReviewMigrationAsync(origin, destination, directory, Check);
				File.WriteAllText(PathFor("review.json"), JsonSerializer.Serialize(new { Passed = true, checks }));
				Environment.Exit(0);
				return;
			}
			if (File.Exists(PathFor("layers.pdf")))
			{
				await ProbeDuplicateLayers();
				File.WriteAllText(PathFor("review.json"),JsonSerializer.Serialize(new {Passed=true,checks}));
				Environment.Exit(0);
				return;
			}
			PdfPoint? planPoint = null, secondPlanPoint = null;
			int? pickedLayer = null;
			string set = PathFor("set.pdf");
			Check(_doc?.FilePath == set && _doc.PageCount == 2 && await Visible(true,true),"synthetic OCG set loaded");
			var digest = SHA256.HashData(File.ReadAllBytes(set));
			SetContinuousReading(false);
			GoToFitPage(0);
			await WaitForTextProbeLayoutAsync();
			await ApplyReviewedButtonIconsAsync();
			await ApplyReviewedMenuIconsAsync();
			await Capture(DrawingToolbar,"drawing-bar");
			await Capture(LayerToolbar,"layer-bar");
			Check(new Microsoft.UI.Xaml.Controls.Primitives.ButtonBase[] {BtnReviewSplit,BtnReviewLens,BtnReviewOverlay,
				BtnLayerOn,BtnLayerOff,BtnLayerHide,BtnLayerIsolate,BtnLayerTint}.All(b=>b.Content is Image {Source:not null} && b.ActualWidth>0) &&
				new[] {MenuReviewSplit,MenuReviewLens,MenuReviewOverlay,MenuLayerOn,MenuLayerOff,MenuLayerHide,MenuLayerIsolate,MenuLayerTint}
					.All(i=>DrawingMenu.Items.Contains(i) && i.Text.Length>0 && i.Icon!=null),"eight toolbar icons and drawing menu entries");
			Check(BtnLayerOn.IsEnabled && MenuLayerTint.IsEnabled && MenuLayerIsolate.Text.Length>0,"layer commands enabled");
			var pickButtons = new[] { BtnLayerHide, BtnLayerIsolate, BtnLayerTint };
			foreach (var button in pickButtons)
				Check(ToolTipService.GetToolTip(button) is string hint && hint.Contains("Ctrl") &&
					LayerToolbar.Children.OfType<FrameworkElement>().Count(b=>Equals(b.Tag,button.Tag))==1,
					$"one {button.Tag} button explains Ctrl multi-pick");
			var layout = _toolbarLayout;
			bool prior = _toolbarTestMode;
			try
			{
				_toolbarTestMode = true;
				_toolbarLayout = ToolbarLayout.Defaults();
				foreach (var dock in new[] {ToolbarDock.Right,ToolbarDock.Floating,ToolbarDock.Top})
				{
					SetToolbarDock("Layers",dock);
					await Task.Delay(140);
					RootGrid.UpdateLayout();
					var frame = _toolbarFrames["Layers"];
					Check(Placement("Layers").Dock==dock && frame.Content==LayerToolbarScroll &&
						frame.Shell.ActualWidth>20 && frame.Shell.ActualHeight>20 &&
						LayerToolbar.Children.OfType<Microsoft.UI.Xaml.Controls.Primitives.ButtonBase>()
							.Count(b=>b.ActualWidth>=24 && b.ActualHeight>=24 && b.IsLoaded)==5,"five commands at "+dock);
				}
				Check(pickButtons.All(b=>!CanShowToolbarAreaContext((Image)b.Content,LayerToolbar)) &&
					CanShowToolbarAreaContext((Image)BtnLayerOn.Content,LayerToolbar) &&
					CanShowToolbarAreaContext((Image)BtnLayerOff.Content,LayerToolbar),
					"only the three pick buttons reserve their toolbar right click");
				SetToolbarVisibility("Layers",false);
				Check(!Placement("Layers").Visible && MenuLayerTint.IsEnabled,"menu available with hidden layer bar");
			}
			finally
			{
				_toolbarLayout=layout;
				ApplyToolbarLayout(save:false);
				_toolbarTestMode=prior;
			}
			await ProbeDrawingGuidesAsync(null,"guide-reader",Check,Capture,PathFor("guide-preferences.json"));
			var initialSession=_s;
			var running = ShowDrawingReviewAsync(ReviewMode.Split);
			await RegionWaitAsync(()=>_review?.Surface.IsLoaded==true,"review opened");
			var w = _review!;
			await Frame(w);
			Check(w.A.Index==0 && w.B.Index==1 && w.A.Current!.Document != w.B.Current!.Document &&
				w.A.Current.Document != _doc && w.Last!.Split,"same set, independent pages");
			await Capture(w.Surface,"split");
			await ProbeDrawingGuidesAsync(w,"guide-split",Check,Capture);
			await CheckNumericFocus(w.A.Page,"page A");
			await Capture(w.Surface,"page-focus");
			await CheckNumericFocus(w.B.Page,"page B");
			Scroller.Focus(FocusState.Programmatic);
			var prev = w.Last!;
			w.Pan(14,18,false);
			w.Zoom(1.5,30,20);
			await Frame(w);
			var now = w.Last!;
			Check(now.View.Scale>prev.View.Scale && now.First.Key.Density == now.Second.Key.Density &&
				now.First.Key.Left == now.Second.Key.Left && now.First.Key.Left != prev.First.Key.Left,"linked pan and zoom");
			bool savedSnap = MenuSnapContent.IsChecked;
			SetAnnotTool("rect");
			w.ProbeStart();
			await RegionWaitAsync(()=>w.ProbeReady,"both snap indexes built");
			Check(w.Aligning && !w.Editing && _annotTool==null && CursorModeNow==CursorMode.Select &&
				TglModeSelect.IsChecked==true && TglContentSnap.IsChecked==true,"temporary selection and snapping");
			Check(w.ProbeHit(w.A,161,141,out var snapped) && Distance(snapped,new(160,140))<.001 &&
				w.ProbeHit(w.B,396,141,out snapped) && Distance(snapped,new(395,140))<.001,"each view snaps to its own vectors");
			w.ToggleAlignmentSnap();
			Check(TglContentSnap.IsChecked==false && !w.ProbeHit(w.A,161,141,out _),"temporary free pick");
			w.ToggleAlignmentSnap();
			var pickInitial = w.Last!;
			var oldB = w.B.Image.Source;
			var bLocation=w.ProbeScreen(w.B,395,140);
			w.Pan(13,-7,false,w.A);
			w.Zoom(1.15,12,30,w.A);
			Check(Canvas.GetLeft(w.B.Image)==0 && Canvas.GetTop(w.B.Image)==0 &&
				w.ProbeScreen(w.B,395,140)==bLocation,"A transient navigation leaves B projected in place");
			await Frame(w);
			Check(w.Last!.View!=pickInitial.View && w.Last.SecondView==pickInitial.SecondView &&
				w.Last.Second==pickInitial.Second && w.B.Image.Source==oldB,"A pan and zoom keep B camera and raster");
			w.ProbePick(w.A,161,141);
			var pickedA=w.Last;
			var oldA=w.A.Image.Source;
			var aLocation=w.ProbeScreen(w.A,160,140);
			w.Zoom(1.08,4,-33,w.B);
			w.Pan(-11,16,true,w.B);
			await Frame(w);
			Check(w.Last!.SecondView!=pickedA.SecondView && w.Last.View==pickedA.View && w.Last.First==pickedA.First &&
				w.A.Image.Source==oldA && w.ProbeScreen(w.A,160,140)==aLocation && w.ProbePickCount==1,
				"B pan and zoom preserve A raster and first pick");
			Check(w.ProbeZoom.StartsWith("B ",StringComparison.Ordinal),"zoom readout follows the last pane");
			w.ProbePick(w.B,159,139);
			w.ProbeFinish();
			Check(w.Aligning && !w.ProbeCanFinish && w.ProbePickCount==2,"one pair cannot commit");
			w.ProbePick(w.A,160,140);
			Check(w.ProbePickCount==2,"reject duplicate snap");
			w.ProbePick(w.A,395,140);
			w.ProbePick(w.B,396,140,true);
			Check(!w.ProbeCanFinish && w.ProbeMagnifier && w.ProbeConfirmation==null,"magnifier and no prompt before fourth pick");
			await RegionWaitAsync(()=>w.ProbeDetailReady,"sharpen synthetic snap preview");
			Check(w.ProbeClearWindow(),"snap preview fits without covering prior points");
			await Capture(RootGrid,"alignment-snap");
			w.ProbePick(w.B,396,140);
			Check(w.ProbeCanFinish,"two pairs enable apply");
			var beforeContinue=w.Last!;
			await Answer(w,"SecondaryButton","fourth point continue","confirm-alignment");
			Check(w.ProbePickCount==4 && w.Last!.View==beforeContinue.View && w.Last.SecondView==beforeContinue.SecondView,
				"continue preserves both independent views and all picks");
			w.UndoAlignmentPoint();
			Check(!w.ProbeCanFinish && w.ProbePickCount==3,"undo only last pick");
			w.ProbePick(w.B,396,140);
			await Answer(w,"CloseButton","replaced fourth point cancel");
			await Frame(w);
			Check(w.Editing && !w.Aligning && _annotTool=="rect" && TglAnnotRect.IsChecked==true &&
				TglContentSnap.IsChecked==savedSnap && w._view==now.View,"cancel restores tool snap and registration");
			SetAnnotTool(null);
			SetCursorMode(CursorMode.Hand);
			w.ProbeStart();
			await RegionWaitAsync(()=>w.ProbeReady,"translation snaps ready");
			w.Zoom(1.26,10,18,w.B);
			w.Pan(-8,4,false,w.B);
			await Frame(w);
			w.ProbeAlignment();
			await Answer(w,"PrimaryButton","translation apply");
			await Frame(w);
			Check(w.Last!.View==w.Last.SecondView && w.Last.View.Scale==now.View.Scale,
				"temporary B zoom does not enter the match");
			Check(Math.Abs(w.Last!.View.OffsetX*w.Last.View.Scale+22)<1 &&
				Math.Abs(w.Last.View.OffsetY*w.Last.View.Scale+31)<1,"two-point registration");
			Check(w.Editing && CursorModeNow==CursorMode.Hand && TglContentSnap.IsChecked==savedSnap,
				"apply restores hand and snap state");
			// Synchronisation preserves the registered relative scale, including
			// sub-pixel differences introduced by the two independent screen picks.
			var synced=w.Last;
			w.Pan(-7,12,false,w.A);
			w.Zoom(1.3,25,-16,w.B);
			await Frame(w);
			var expectedView=synced.View.Move(-7,12).ZoomAt(1.3,25,-16);
			Check(w.Last!.View==expectedView && w.Last.SecondView==expectedView &&
				Math.Abs(w.Last.First.Key.Density/synced.First.Key.Density-1.3)<1e-8 &&
				Math.Abs(w.Last.Second.Key.Density/synced.Second.Key.Density-1.3)<1e-8,
				"pan and zoom linked after alignment");
			File.WriteAllText(PathFor("alignment-scale.json"),JsonSerializer.Serialize(new {
				beforeA=synced.First.Key.Density,beforeB=synced.Second.Key.Density,
				afterA=w.Last.First.Key.Density,afterB=w.Last.Second.Key.Density }));
			var beforeShift = w.Last;
			w.Pan(4,9,true);
			await Frame(w);
			Check(beforeShift.First.Key.Left == w.Last!.First.Key.Left && w.Last.Second.Key.Left != w.Last.First.Key.Left,"shift registration");
			w.ProbeReset();
			w.Switch(ReviewMode.Lens);
			await Frame(w);
			w.Fit();
			await Frame(w);
			w.ProbeStart();
			await RegionWaitAsync(()=>w.ProbeReady,"lens snap panes");
			w.ProbeFitPair();
			await Frame(w);
			w.ProbePick(w.A,1,1,true);
			Check(w.ProbeClearWindow(),"upper left preview fits");
			w.ProbePick(w.B,599,399,true);
			Check(w.ProbeClearWindow(),"lower right preview fits");
			w.ProbePick(w.A,160,140);
			w.ProbePick(w.B,160,140);
			w.ProbePick(w.A,395,140);
			w.ProbePick(w.B,395,140);
			await Answer(w,"SecondaryButton","lens fourth point");
			w.ProbePick(w.A,330,255);
			w.ProbePick(w.B,330,255);
			Check(w.ProbePickCount==6 && w.ProbeCanFinish && w.ProbeConfirmation==null,"three point pairs");
			w.ProbeFinish();
			await Answer(w,"PrimaryButton","manual apply three pairs");
			await Frame(w);
			Check(w.Mode==ReviewMode.Lens && !w.Last!.Split && w.Editing,"lens restored after three pairs");
			w.Fit();
			await Frame(w);
			w.ProbeHold();
			Check(w._lens.Visibility==Visibility.Visible && w.Last!.First.Pixels[Center(w.Last.First)]>245 &&
				w.Last.Second.Pixels[Center(w.Last.Second)]<10,"peek B on A");
			await Capture(w.Surface,"lens");
			var screen = new RenderTargetBitmap();
			await screen.RenderAsync(w.A.Host);
			byte[] displayed = (await screen.GetPixelsAsync()).ToArray();
			int width = screen.PixelWidth, height = screen.PixelHeight;
			int left = width/2, right = left, top = height/2, bottom = top;
			bool Dark(int x,int y) => displayed[(y*width+x)*4] < 80;
			while (left>0 && Dark(left-1,height/2)) left--;
			while (right<width-1 && Dark(right+1,height/2)) right++;
			while (top>0 && Dark(width/2,top-1)) top--;
			while (bottom<height-1 && Dark(width/2,bottom+1)) bottom++;
			Check(right-left>15 && bottom-top>15 && Math.Abs(left+right+1-width)<=3 && Math.Abs(top+bottom+1-height)<=3,
				$"visual lens registration within 1.5px ({left+right+1-width}, {top+bottom+1-height} half-pixels)");
			w.Hold(false);
			Check(w._lens.Visibility==Visibility.Collapsed,"release restores A");
			w.Switch(ReviewMode.Overlay);
			await Frame(w);
			w.Fit();
			await Frame(w);
			await Capture(w.Surface,"overlay");
			Check(w.Activate(w.B),"set B as original overlay edit target");
			await Frame(w);
			SetAnnotTool("line");
			w.ProbeStart();
			await RegionWaitAsync(()=>w.ProbeReady,"overlay snap panes");
			w.ProbeFitPair();
			await Frame(w);
			w.ProbePick(w.A,300,100);
			w.ProbePick(w.A,300,300);
			w.ProbePick(w.B,200,200);
			w.ProbePick(w.B,400,200);
			Check(w.ProbeCanFinish,"two points per sheet in grouped order");
			await Answer(w,"PrimaryButton","grouped overlay picks");
			await Frame(w);
			Check(w.Overlay && w.Editing && w.Active==w.B && _annotTool=="line" &&
				Math.Abs(w.Last!.Second.Key.Angle-Math.PI/2)<.0001,"registered rotation and B editing restored");
			var rk = w.Last!.Second.Key;
			int rx=(int)Math.Round(rk.Left-272*rk.Density), ry=(int)Math.Round(rk.Top+440*rk.Density);
			var onPaper = ContentHost.TransformToVisual(w.A.Host).TransformPoint(new(440*_zoom*4/3,272*_zoom*4/3));
			var projected = w.ProbeScreen(w.B,440,272);
			Check(rx>=0 && rx<rk.Width && ry>=0 && ry<rk.Height && w.Last.Second.Pixels[(ry*rk.Width+rx)*4]<25 &&
				Math.Abs(projected.X-onPaper.X)<1 && Math.Abs(projected.Y-onPaper.Y)<1,"rotated B ink matches the editable surface");
			bool wasGrid = _gridVisible;
			_gridVisible=true;
			w.RefreshGrids();
			Check(w.A.GuideGrid.Layer.Visibility==Visibility.Visible &&
				((PathGeometry)((Microsoft.UI.Xaml.Shapes.Path)w.A.GuideGrid.Layer.Children[0]).Data).Figures.Count>0,
				"rotated grid projects on active paper");
			_gridVisible=wasGrid;
			w.ProbeStart();
			await RegionWaitAsync(()=>w.ProbeReady,"second alignment on rotated view");
			Check(w.ProbeHit(w.B,396,141,out var rotatedHit) && Distance(rotatedHit,new(395,140))<.001,
				"previous B registration is inverted before snapping");
			w.CancelAlignment();
			await Frame(w);
			SetAnnotTool(null);
			w.Activate(w.A);
			w.ProbeReset();
			await Frame(w);
			await CheckNumericFocus(w.ProbeScaleBox,"relative scale");
			await Capture(w.Surface,"scale-focus");
			Scroller.Focus(FocusState.Programmatic);
			w.A.Ink.SetValue(0xffff0000);
			w.B.Ink.SetValue(0xff0000ff);
			w.A.Opacity.Value=w.B.Opacity.Value=100;
			await Frame(w);
			int at = Center(w.Last!.Second);
			Check(w.Last.Blend![at]==255 && w.Last.Blend[at+2]==0,"blue B ink");
			w.A.Show.IsChecked=false;
			w.B.Opacity.Value=0;
			w.Request();
			await Frame(w);
			Check(w.Last!.Blend!.All(x=>x==255),"hidden A and transparent B");
			w.A.Show.IsChecked=true;
			w.B.Opacity.Value=100;
			int equip = w.B.Current!.Layers.Single(l=>l.Name=="Equipment").Index;
			await w.LayerAsync(w.B,equip,false);
			await Frame(w);
			Check(w.Last!.Second.Pixels[at]==255 && w.A.Current!.Layers.Single(l=>l.Index==equip).Visible &&
				await Visible(true,true),"B layer hidden independently of A and source");
			w.ProbeStart();
			await RegionWaitAsync(()=>w.ProbeReady,"snap hidden layer");
			Check(!w.ProbeHit(w.B,270,170,out _),"hidden equipment cannot attract the pointer");
			w.CancelAlignment();
			await Frame(w);
			await w.LayerAsync(w.B,equip,true);
			await Frame(w);
			Check(w.Last!.Second.Pixels[at]<10,"B layer restored");
			// A restored preview checkbox must not force B on after a document layer edit.
			await ApplyLayerToolAsync("all-off",null);
			await Frame(w);
			Check(await Visible(false,false),"overlay toolbar closes document layers");
			Check(w.Last!.Second.Pixels[at]==255 && w.Last.Blend![at]==255 &&
				w.B.Checks[equip].IsChecked==false,"overlay toolbar hides restored B layer in final blend");
			await w.LayerAsync(w.B, equip, true);
			await Frame(w);
			Check(w.Last!.Second.Pixels[at]<10 && !w.A.Current!.Layers.Single(l => l.Index == equip).Visible,
				"preview can locally show a layer hidden by document");
			await ApplyLayerToolAsync("all-off",null);
			await Frame(w);
			Check(w.Last!.Second.Pixels[at]==255 && w.Last.Blend![at]==255 && w.B.Checks[equip].IsChecked==false,
				"toolbar also clears temporary show when document was already off");
			await _undo.UndoAsync();
			await Frame(w);
			Check(await Visible(true,true) && w.Last!.Second.Pixels[at]<10 && w.B.Checks[equip].IsChecked==true,
				"overlay layer undo refreshes the visible reference");
			void ToggleLayer(CheckBox check) =>
				((IToggleProvider)new CheckBoxAutomationPeer(check).GetPattern(PatternInterface.Toggle)).Toggle();
			ToggleLayer(w.B.Checks[equip]);
			await Frame(w);
			Check(w.B.Checks[equip].IsChecked==false && w.Last!.Second.Pixels[at]==255 &&
				w.Last.Blend![at]==255 && await Visible(true,true), "B checkbox removes equipment from blend without editing source");
			ToggleLayer(w.B.Checks[equip]);
			await Frame(w);
			Check(w.B.Checks[equip].IsChecked==true && w.Last!.Second.Pixels[at]<10,
				"B checkbox restores equipment in overlay");
			int walls = w.B.Current!.Layers.Single(l => l.Name == "Walls").Index;
			ToggleLayer(w.B.Checks[walls]);
			ToggleLayer(w.B.Checks[equip]);
			await Frame(w);
			Check(w.Last!.Second.Pixels.All(p=>p==255) && w.B.Checks.Values.All(c=>c.IsChecked==false) &&
				w.Last.First.Pixels.Any(p=>p==0), "rapid B layer clicks both applied without affecting A");
			ToggleLayer(w.B.Checks[equip]);
			ToggleLayer(w.B.Checks[walls]);
			await Frame(w);
			Check(w.B.Overrides.Count == 0 && w.Last!.Second.Pixels[at]<10, "restoring the source clears preview overrides");
			SelectPanelTab(4);
			await RegionWaitAsync(()=>LayerRows.Children.Count==2,"main layer panel");
			RootGrid.UpdateLayout();
			Check(LayerListScroll.Background!=null && LayerRows.Children.OfType<Grid>().All(r=>r.ActualHeight<=25) &&
				w.B.Checks.Values.All(c=>c.ActualHeight<=23), "compact main and overlay layer rows");
			ToggleLayer(RegionControls<CheckBox>(LayerRows).Single(c=>Equals(c.Tag,equip)));
			await RegionWaitAsync(()=>!_layerEditBusy && _s.Undo.NextUndoDescription!=null, "main panel visibility changed");
			await Frame(w);
			Check(await Visible(true,false) && w.Last!.Second.Pixels[at]==255 && w.Last.Blend![at]==255,
				"main panel visibility refreshes overlay");
			await Capture(RootGrid,"layers-hidden");
			await _undo.UndoAsync();
			await Frame(w);
			Check(await Visible(true,true) && w.Last!.Second.Pixels[at]<10, "main panel undo restores overlay");
			SelectPanelTab(0);
			w.B.Page.Value=1;
			await Task.Delay(120);
			Check(w.Last==null,"duplicate page rejected");
			w.B.Page.Value=2;
			await Frame(w);
			await w.ProbeBrowse(PathFor("a.pdf"),w.A);
			await Frame(w);
			await w.ProbeBrowse(PathFor("b.pdf"),w.B);
			await Frame(w);
			foreach (var mode in Enum.GetValues<ReviewMode>())
			{
				w.Switch(mode);
				await Frame(w);
				Check(w.A.Current!.Pages.Length==1 && w.B.Current!.Pages.Length==1 &&
					w.Last!.Split==(mode==ReviewMode.Split) && (w.Last.Blend!=null)==(mode==ReviewMode.Overlay) &&
					w.Last.Second.Pixels[Center(w.Last.Second)]<10,"two single PDFs "+mode);
			}
			if (File.Exists(PathFor("real-a.pdf")) && File.Exists(PathFor("real-b.pdf")))
			{
				await w.ProbeBrowse(PathFor("real-a.pdf"),w.A);
				await Frame(w);
				await w.ProbeBrowse(PathFor("real-b.pdf"),w.B);
				await Frame(w);
				foreach (var mode in Enum.GetValues<ReviewMode>())
				{
					w.Switch(mode);
					await Frame(w);
					w.Fit();
					await Frame(w);
					Check(w.Last!.First.Pixels.Any(p=>p<200) && w.Last.Second.Pixels.Any(p=>p<200) &&
						(mode!=ReviewMode.Overlay || w.Last.Blend!.Any(p=>p<200)), "engineering plans "+mode);
					if (mode==ReviewMode.Lens) w.ProbeHold();
					await Capture(w.Surface,"plans-"+mode);
					w.Hold(false);
					await CheckReviewThemes(w);
					w.Pan(10,-18,false);
					w.Zoom(2,30,60);
					await Frame(w);
				}
				var originalMode=w.Mode;
				w.ProbeStart();
				await RegionWaitAsync(()=>w.ProbeReady,"engineering snap panes");
				w.ProbeFitPair();
				await Frame(w);
				var stable=w.Last!;
				w.Pan(13,-10,false,w.A);
				w.Zoom(1.22,0,0,w.A);
				await Frame(w);
				Check(w.Last!.Second==stable.Second && w.Last.View!=stable.View,"real plan A navigation leaves B unchanged");
				var reference=w.Last;
				w.Pan(-17,8,false,w.B);
				w.Zoom(1.55,0,0,w.B);
				await Frame(w);
				Check(w.Last!.First==reference.First && w.Last.SecondView!=reference.SecondView,
					"real plan B navigation leaves A unchanged");
				Check(w.ProbeHasLines && w.ProbeRealMatches(),"two snapped pairs on real engineering plans");
				await Answer(w,"SecondaryButton","engineering plans continue","plans-confirm-alignment");
				w.ProbePick(w.B,w.B.Current!.Pages[0].W*.42,w.B.Current.Pages[0].H*.55,true);
				await RegionWaitAsync(()=>w.ProbeDetailReady,"sharpen engineering snap preview");
				Check(w.ProbeDetailReady,"snap window has an independent sharp render");
				Check(w.ProbeClearWindow(),"engineering snap preview avoids B1 and B2");
				await Capture(RootGrid,"plans-align-points");
				var priorToConfirm=w.ProbeNavigation;
				w.ProbeFinish();
				await Answer(w,"PrimaryButton","engineering plans apply");
				var confirmed=w.ProbeNavigation;
				await Frame(w);
				File.WriteAllText(PathFor("navigation.json"),JsonSerializer.Serialize(new {
					expected=reference.View, priorToConfirm, confirmed, rendered=w.ProbeNavigation }));
				Check(w.Last!.View==w.Last.SecondView && w.Last.View.Scale==reference.View.Scale &&
					w.Last.View.X==reference.View.X && w.Last.View.Y==reference.View.Y,"real plans relink at A's view");
				Check(w.Editing && w.Mode==originalMode && w.Overlay && !w.Aligning && w.Last!.Blend!=null,
					"engineering overlay restored after applying matches");
				w.ProbeReset();
				await Frame(w);
				w.Pan(10,-18,false);
				w.Zoom(2,30,60);
				await Frame(w);
				var plan = w.A.Current!;
				File.WriteAllText(PathFor("plan-layers.txt"), $"A {plan.Layers.Count} B {w.B.Current!.Layers.Count}");
				if (w.A.Checks.Count > 5)
				{
					w.A.Filter.Text = "___no_matches___";
					await RegionWaitAsync(()=>w.A.Empty.Visibility==Visibility.Visible,"no filter matches");
					Check(w.B.Filter.Text.Length==0 && w.B.Empty.Visibility!=Visibility.Visible,"independent layer search");
					var firstRow = plan.Layers.First(l=>w.A.Checks.ContainsKey(l.Index));
					w.A.Filter.Text = firstRow.Name.ToLowerInvariant();
					await RegionWaitAsync(()=>w.A.Empty.Visibility!=Visibility.Visible,"matching search");
					Check(w.A.Checks[firstRow.Index].Visibility==Visibility.Visible,"filter by partial name");
					w.A.Filter.Text = "";
				}
				if (plan.Layers.Any(l=>l.Visible && !l.Locked && !l.ViewReadOnly) && plan.Document.GetPageRotation(0)==0)
				{
					var first = w.Last!.First;
					var second = w.Last.Second;
					var key = first.Key;
					using (await PdfiumGate.EnterAsync())
					{
						await Task.Run(() =>
						{
							// Reuse an exact hit in the fit-page view, where the fallback
							// screen tolerance covers a different set of nearby lines.
							int candidates = 0;
							for (int i=0; i<6 && secondPlanPoint==null && candidates<40; i++)
							{
								int x = key.Width/2 + (i-3)*key.Width/20;
								for (int y=key.Height/3; y<2*key.Height/3; y++)
								{
									if (first.Pixels[(y*key.Width+x)*4]>110) continue;
									var p = new PdfPoint((x+.5-key.Left)/key.Density,(y+.5-key.Top)/key.Density);
									if (++candidates > 40) break;
									var hit = LayerObjectPicker.Pick(plan.Document,0,p,.12,plan.Layers);
									if (hit is {Locked:false,Layer.ViewReadOnly:false})
									{
										if (planPoint == null)
										{
											planPoint=p;
											pickedLayer=hit.Layer.Index;
											break;
										}
										if (hit.Layer.Index != pickedLayer)
										{
											secondPlanPoint = p;
											break;
										}
										y += 8;
									}
								}
							}
						});
					}
					Check(planPoint!=null,"pick a rendered line on engineering plan");
					var beforeBlend = w.Last!.Blend!;
					ToggleLayer(w.A.Checks[pickedLayer!.Value]);
					await Frame(w);
					Check(!w.Last!.First.Pixels.SequenceEqual(first.Pixels) && w.Last.Second.Pixels==second.Pixels &&
						!w.Last.Blend!.SequenceEqual(beforeBlend) && w.A.Checks[pickedLayer.Value].IsChecked==false,
						"engineering plan layer changes A pixels and final blend only");
					await Capture(RootGrid,"plans-layer-off");
					ToggleLayer(w.A.Checks[pickedLayer.Value]);
					await Frame(w);
					Check(w.Last!.Blend!.SequenceEqual(beforeBlend) && w.Last.Second.Pixels==second.Pixels,
						"engineering plan checkbox restores original blend");
					SelectPanelTab(4);
					await RegionWaitAsync(()=>LayerRows.Children.Count==plan.Layers.Count, "engineering layer list");
					RootGrid.UpdateLayout();
					Check(w.A.LayerList.ActualHeight >= 44 && w.B.LayerList.ActualHeight >= 44 &&
						Math.Abs(w.A.LayerList.ActualHeight - w.B.LayerList.ActualHeight) < 2,
						"both engineering layer lists have equal visible space");
					await Capture(RootGrid,"plans-layer-on");
					SelectPanelTab(0);
				}
			}
			w.Close(true);
			await running;
			Check(IsCoolGrayTheme ? Scroller.Background == ContractBrush("PageAreaBg") :
				Scroller.ReadLocalValue(Control.BackgroundProperty) == DependencyProperty.UnsetValue,
				"reader background restored on exit");
			await ActivateSessionAsync(initialSession);
			Check(!_s.HasUnsavedChanges && digest.SequenceEqual(SHA256.HashData(File.ReadAllBytes(set))),"sources unchanged after review");
			await ApplyLayerToolAsync("all-off",null);
			Check(await Visible(false,false),"all off");
			await _undo.UndoAsync();
			Check(await Visible(true,true),"undo all off");
			await _undo.RedoAsync();
			Check(await Visible(false,false),"redo all off");
			await ApplyLayerToolAsync("all-on",null);
			Check(await Visible(true,true),"all on");
			LayerTool_Click(BtnLayerHide,new RoutedEventArgs());
			Check(!_multiLayerPick && PickingLayers,"hide starts in single mode");
			await QueueLayerPickAsync(new PdfPoint(300,200));
			Check(_annotTool=="layer-hide" && await Visible(true,true),"unpainted area does not select outline bounds");
			Check(AnnotPointerPressed((120,110)),"drawing surface handles pick");
			AnnotPointerReleased((120,110));
			await RegionWaitAsync(()=>!PickingLayers && !_layerEditBusy,"wall pick complete");
			Check(await Visible(false,true),"pick and hide wall");
			await ApplyLayerToolAsync("all-on",null);
			LayerTool_Click(MenuLayerIsolate,new RoutedEventArgs());
			Check(!_multiLayerPick && PickingLayers,"isolate menu starts in single mode");
			await QueueLayerPickAsync(new PdfPoint(430,280));
			Check(await Visible(false,true),"isolate transformed form by inherited OCG");
			await _undo.UndoAsync();
			Check(await Visible(true,true),"undo isolation");
			ActivateLayerTool(BtnLayerHide,multiple:true);
			await QueueLayerPickAsync(new PdfPoint(120,110));
			LayerTool_Click(BtnLayerIsolate,new RoutedEventArgs());
			Check(_annotTool=="layer-isolate" && !_multiLayerPick && _pickedLayers.Count==0 && await Visible(true,true),
				"switching tools clears picks without hiding anything");
			await QueueLayerPickAsync(new PdfPoint(430,280),controlDown:true);
			GoToFitPage(1);
			Check(_pickedLayers.Count==0 && await Visible(true,true),"page change cancels pending isolation");
			if (PickingLayers) HandleLayerPickKey(VirtualKey.Escape);
			GoToFitPage(0);
			await WaitForTextProbeLayoutAsync();
			LayerTool_Click(BtnLayerTint,new RoutedEventArgs());
			GoToFitPage(0);
			await WaitForTextProbeLayoutAsync();
			using (await PdfiumGate.EnterAsync())
			{
				var source = PdfLayers.Read(_doc!);
				var bothHits = LayerObjectPicker.PickAll(_doc!,0,new PdfPoint(510,84),5,source);
				Check(bothHits.Count==2 && LayerObjectPicker.PickAll(_doc!,0,new PdfPoint(510,84),1,source).Count==0,
					"pick box finds both touching layers without selecting empty space");
				var center = new PdfPoint(507,84);
				Check(LayerObjectPicker.PickAll(_doc!,0,center,7,source).Count==2 &&
					LayerObjectPicker.Pick(_doc!,0,center,7,source)?.Layer.Name=="Walls",
					"single pick prefers the center over a second layer at the box edge");
				var locked = source.Select(l=>l with {Locked=l.Name=="Walls"}).ToArray();
				Check(LayerObjectPicker.Pick(_doc!,0,center,7,locked)?.Locked==true,
					"locked center remains protected without falling through to an adjacent layer");
			}
			var pointerOrigin = Scroller.TransformToVisual(CrosshairLayer).TransformPoint(default);
			PositionCrosshair(new Point(pointerOrigin.X+120,pointerOrigin.Y+110));
			Check(_cadCursorShown && PickingLayers && !_multiLayerPick && _primaryCrosshair?.HasPlus==false,
				"single box cursor when CAD guides are disabled");
			await Capture(RootGrid,"tint-cursor");
			await QueueLayerPickAsync(new PdfPoint(300,200));
			Check(PickingLayers && !_multiLayerPick && _colorDialog==null && !_completingLayerPick,
				"single miss leaves tool ready without opening a dialog");
			Check(AnnotPointerPressed((120,110),controlDown:true),"Ctrl click switches before the first pick");
			await _pendingLayerPick;
			PositionCrosshair(new Point(pointerOrigin.X+120,pointerOrigin.Y+110));
			Check(_multiLayerPick && _primaryCrosshair?.HasPlus==true && _pickedLayers.Count==1 && _colorDialog==null,
				"Ctrl selects the first layer and displays a plus");
			await Capture(RootGrid,"tint-cursor-multi");
			Check(AnnotPointerPressed((430,280)),"second pick without Ctrl");
			await _pendingLayerPick;
			Check(_pickedLayers.Count==2 && _colorDialog==null && TxtStatus.Text.Contains("2"),
				"multi-pick remains active after releasing Ctrl");
			Check(HandleLayerPickKey(VirtualKey.Back) && _pickedLayers.Single().Layer.Name=="Walls",
				"Backspace removes the last layer");
			Check(HandleLayerPickKey(VirtualKey.Escape) && !PickingLayers && !_multiLayerPick &&
				_pickedLayers.Count==0 && !BtnLayerTint.IsChecked.GetValueOrDefault(),"Esc clears the multi-pick");
			LayerTool_Click(MenuLayerTint,new RoutedEventArgs());
			Check(PickingLayers && !_multiLayerPick,"menu starts in single mode");
			Task interrupted;
			using (await PdfiumGate.EnterAsync())
			{
				interrupted = QueueLayerPickAsync(new PdfPoint(120,110));
				Check(HandleLayerPickKey(VirtualKey.Escape),"Esc while the single hit is pending");
			}
			await interrupted;
			Check(!PickingLayers && _colorDialog==null && _pickedLayers.Count==0,"no stale dialog after cancellation");
			ActivateLayerTool(BtnLayerTint,multiple:true);
			Check(PickingLayers && _multiLayerPick && BtnLayerTint.IsChecked==true,"toolbar secondary action starts multi-pick");
			var firstTint = QueueLayerPickAsync(new PdfPoint(120,110));
			var secondTint = QueueLayerPickAsync(new PdfPoint(430,280));
			await Task.WhenAll(firstTint,secondTint);
			await QueueLayerPickAsync(new PdfPoint(120,110));
			Check(_pickedLayers.Count==2 && _colorDialog==null,"multiple picks accumulate distinct layers before completion");
			Check(HandleLayerPickKey(VirtualKey.Enter),"Enter completes multiple picks");
			await RegionWaitAsync(()=>_colorDialog?.IsLoaded==true,"multiple layer dialog");
			var multiDialog = (ColorProcessDialog)_colorDialog!;
			Check(multiDialog.TryBuildOptions(out var multi,out var currentOnly,out _) &&
				multi.LayerIndices?.Length==2 && currentOnly.SequenceEqual([0]),"multi-layer current page default");
			multiDialog.Hide();
			await RegionWaitAsync(()=>!_colorWorkflowRunning && !DialogHost.IsOpen,"multi dialog closed");
			Check(_pickedLayers.Count==0 && !PickingLayers && !_multiLayerPick,"dismissal clears pending picks");
			LayerTool_Click(BtnLayerTint,new RoutedEventArgs());
			PositionCrosshair(new Point(pointerOrigin.X+120,pointerOrigin.Y+110));
			Check(!_multiLayerPick && _primaryCrosshair?.HasPlus==false,"single cursor restored on next activation");
			Check(AnnotPointerPressed((120,110)),"tint receives actual document coordinates");
			await RegionWaitAsync(()=>_colorDialog?.IsLoaded==true,"single click opens tint without Enter");
			var d = (ColorProcessDialog)_colorDialog!;
			d.TestTargetEditor.SetValue(0xffff0000);
			Check(d.TryBuildOptions(out var opt,out var pages,out _) && opt.Mode==ColorProcessMode.UnifiedColor &&
				opt.LayerIndices?.Length==1 && pages.SequenceEqual([0]),"picked layer defaults to current page");
			d.SetRangeForTest(0);
			Check(d.TryBuildOptions(out opt,out pages,out _) && opt.LayerIndices?.Length==1 &&
				pages.SequenceEqual([0,1]),"tint limited to picked layer across pages");
			d.SetRangeForTest(1);
			await RegionWaitAsync(()=>d.HasPreview,"tint preview");
			await Capture(d,"tint");
			await ClickDocumentProbeDialogAsync(()=>d,"PrimaryButton");
			await RegionWaitAsync(()=>!_colorWorkflowRunning && !DialogHost.IsOpen,"single tint applied");
			using (await PdfiumGate.EnterAsync())
			{
				Check(IsTinted(_doc!),"tint only wall pixels");
				var other = _doc!.RenderReviewRegion(1,1,0,0,600,400).Pixels!;
				Check(other[(100*600+40)*4+2]<128,"shared layer unchanged outside current page");
			}
			await _undo.UndoAsync();
			using (await PdfiumGate.EnterAsync()) Check(!IsTinted(_doc!),"undo tint");
			await _undo.RedoAsync();
			await RegionWaitAsync(()=>_s.BookmarkReadOperations==0,"document ready");
			Check(await SaveCurrentPdfAsync(),"save layer tint");
			using (await PdfiumGate.EnterAsync())
			{
				using var pdf = new PdfDocument(set);
				Check(IsTinted(pdf),"saved layer tint persists");
			}
			if (planPoint is { } point)
			{
				string real = PathFor("real-a.pdf");
				var before = SHA256.HashData(File.ReadAllBytes(real));
				Check(await OpenPdfAsync(real),"open independent engineering plan copy");
				SetContinuousReading(false);
				GoToFitPage(0);
				await WaitForTextProbeLayoutAsync();
				LayerTool_Click(BtnLayerTint,new RoutedEventArgs());
				Check(AnnotPointerPressed((point.X,point.Y)),"engineering plan accepts single tint click");
				await RegionWaitAsync(()=>_colorDialog?.IsLoaded==true,"engineering plan single tint opened");
				var planDialog=(ColorProcessDialog)_colorDialog!;
				Check(planDialog.TryBuildOptions(out var selected,out var scope,out _) &&
					selected.LayerIndices?.Length==1 && selected.LayerIndices[0]==pickedLayer && scope.SequenceEqual([0]),
					"engineering plan opens the exact center layer on current page only");
				await RegionWaitAsync(()=>planDialog.HasPreview,"engineering plan tint preview");
				planDialog.Hide();
				await RegionWaitAsync(()=>!_colorWorkflowRunning && !DialogHost.IsOpen,"engineering plan tint canceled");
				LayerTool_Click(BtnLayerHide,new RoutedEventArgs());
				Check(AnnotPointerPressed((point.X,point.Y)),"real plan surface accepts pick");
				await RegionWaitAsync(()=>!PickingLayers && !_layerEditBusy,"engineering pick complete");
				using (await PdfiumGate.EnterAsync())
					Check(!PdfLayers.Read(_doc!).Single(l=>l.Index==pickedLayer).Visible,"hide picked engineering layer");
				await _undo.UndoAsync();
				using (await PdfiumGate.EnterAsync())
					Check(PdfLayers.Read(_doc!).Single(l=>l.Index==pickedLayer).Visible,"restore engineering layer");
				if (secondPlanPoint is { } otherPoint) await CheckVisibilityPicks(point, otherPoint, "engineering plan");
				Check(before.SequenceEqual(SHA256.HashData(File.ReadAllBytes(real))),"engineering plan bytes unchanged");
			}
			await ProbeReviewEditingAsync(PathFor("a.pdf"),PathFor("b.pdf"),"pair",Check,Frame,Capture);
			await ProbeReviewEditingAsync(set,set,"set",Check,Frame,Capture);
			if (planPoint!=null)
				await ProbeReviewEditingAsync(PathFor("real-a.pdf"),PathFor("real-b.pdf"),"plans",Check,Frame,Capture);
			if (File.Exists(PathFor("real-set.pdf")))
				await ProbeReviewEditingAsync(PathFor("real-set.pdf"),PathFor("real-set.pdf"),"sheets",Check,Frame,Capture);
			File.WriteAllText(PathFor("review.json"),JsonSerializer.Serialize(new {Passed=true,checks}));
			Environment.Exit(0);
		}
		catch (Exception e)
		{
			File.WriteAllText(PathFor("review.json"),JsonSerializer.Serialize(new {Passed=false,checks,Error=e.ToString(),
				Status=TxtStatus.Text+" "+_review?.ProbeStatus}));
			Environment.Exit(1);
		}
	}
}
