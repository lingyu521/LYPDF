// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Threading;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.Localization;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.System;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	// Keep native document indices even while filtering the list. A page change
	// must never leave hidden rows selected for merge, delete, lock or color.
	private CancellationTokenSource? _layerLabelRequest;
	private (int Generation,int Page) _layerLabelKey = (-1,-1);
	private int _layerRowsGeneration = -1;
	private IReadOnlySet<int>? _panelPageUsage;
	private bool _panelUsagePending;
	private HashSet<string> _repeatedLayerNames = new(StringComparer.OrdinalIgnoreCase);
	// Names in the current scope, before the user enters a search. Exclude the
	// localized page marker, but allow the numeric suffix of a duplicate row.
	private readonly Dictionary<int,string> _layerSearchLabels = new();

	private void LayerPageOnly_Toggled(object sender,RoutedEventArgs e)
	{
		if (_layerPanelDoc==null || _layerPanelDoc!=_doc || _layerRowsGeneration!=_layerRefreshGeneration) return;
		ApplyLayerPageFilter();
		LayerListScroll.ChangeView(null,0,null,true);
	}

	private void SetLayerPageLabels(IReadOnlySet<int>? used,bool pending=false)
	{
		if (_layerRowsGeneration!=_layerRefreshGeneration || _layerPanelDoc!=_doc) return;
		_panelPageUsage=used;
		_panelUsagePending=pending && _panelLayers.Count!=0;
		ApplyLayerPageFilter();
	}

	private void SetLayerPanelReady(bool ready)
	{
		LayerListScroll.Visibility=ready ? Visibility.Visible : Visibility.Collapsed;
		foreach (var button in LayerCommands.Children.OfType<Button>()) button.IsEnabled=ready;
		if (!ready) LayerSearchEmpty.Visibility=Visibility.Collapsed;
	}

	private void ApplyLayerPageFilter()
	{
		bool only=LayerPageOnly.IsOn;
		bool waiting=only && _panelUsagePending;
		var used=_panelPageUsage;
		int total=_panelLayers.Count;
		SetLayerPanelReady(!waiting);
		_layerSearchLabels.Clear();
		LayerSearchBox.IsEnabled=total!=0;
		LayerSearchEmpty.Visibility=Visibility.Collapsed;
		if (total==0)
		{
			LayerSearchBox.PlaceholderText=DraftText("搜索图层","Search layers");
			LayerMessage.Text=UiText.L("此文件没有 PDF 可选内容图层（OCG）。");
			return;
		}
		if (waiting)
		{
			LayerSearchBox.PlaceholderText=DraftText("搜索本页图层","Search page layers");
			LayerMessage.Text=DraftText("正在读取本页图层…","Reading page layers…");
			return;
		}
		var visible=only ? used : null;
		LayerSearchBox.PlaceholderText=visible!=null
			? DraftText($"搜索本页图层（{visible.Count}）",$"Filter {visible.Count} page layers")
			: DraftText($"搜索全部图层（{total}）",$"Filter all {total} layers");
		AutomationProperties.SetName(LayerSearchBox,LayerSearchBox.PlaceholderText);
		var index=_panelLayers.ToDictionary(l=>l.Index);
		var repeated=visible==null ? _repeatedLayerNames : _panelLayers.Where(l=>visible.Contains(l.Index))
			.GroupBy(l=>l.Name,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()>1)
			.Select(g=>g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
		foreach (var row in LayerRows.Children.OfType<Grid>())
		{
			if (row.Tag is not int id || !index.TryGetValue(id,out var layer)) continue;
			if (visible!=null && !visible.Contains(id)) continue;
			string suffix=repeated.Contains(layer.Name) ? $"  ·  #{id+1}" : "";
			string label=layer.Name+suffix;
			_layerSearchLabels[id]=label;
			if (row.Children.OfType<CheckBox>().FirstOrDefault() is not { Content:TextBlock text } check) continue;
			string prefix=!only && used?.Contains(id)==true ? DraftText("本页 · ","Page · ") : "";
			text.Text=prefix+label;
			AutomationProperties.SetName(check, text.Text + (layer.Visible
				? DraftText(" · 可见，单击隐藏", " · Visible, click to hide")
				: DraftText(" · 已隐藏，单击显示", " · Hidden, click to show")));
			if (!layer.ViewReadOnly) ToolTipService.SetToolTip(check,text.Text);
		}
		ApplyLayerSearch();
	}

	private void LayerSearchBox_TextChanged(object sender,TextChangedEventArgs e)
	{
		if (_layerPanelDoc==null || _layerPanelDoc!=_doc || _layerRowsGeneration!=_layerRefreshGeneration ||
			_panelLayers.Count==0 || (LayerPageOnly.IsOn && _panelUsagePending)) return;
		ApplyLayerSearch();
		LayerListScroll.ChangeView(null,0,null,true);
	}

	private void ApplyLayerSearch()
	{
		string query=LayerSearchBox.Text.Trim();
		int matches=0;
		foreach (var row in LayerRows.Children.OfType<Grid>())
		{
			if (row.Tag is not int id) continue;
			bool show=_layerSearchLabels.TryGetValue(id,out var name) &&
				(query.Length==0 || name.Contains(query,StringComparison.OrdinalIgnoreCase));
			var visibility=show ? Visibility.Visible : Visibility.Collapsed;
			if (row.Visibility!=visibility) row.Visibility=visibility;
			if (show) matches++;
			else if (_selectedLayerIndices.Remove(id))
			{
				// Clear only the batch selection. Never toggle PDF visibility.
				row.Children.OfType<ToggleButton>().First(t=>t is not CheckBox).IsChecked=false;
			}
		}
		int total=_panelLayers.Count;
		int count=_layerSearchLabels.Count;
		bool only=LayerPageOnly.IsOn;
		bool byPage=only && _panelPageUsage!=null;
		LayerSearchEmpty.Visibility=query.Length!=0 && matches==0 ? Visibility.Visible : Visibility.Collapsed;
		if (query.Length!=0)
		{
			string scope=byPage ? DraftText($"第 {_page+1} 页",$"Page {_page+1}") :
				only ? DraftText("本页未知，已搜全文","Page unknown, searched all") : DraftText("全文","Document");
			LayerMessage.Text=DraftText($"{scope} · 匹配 {matches} / {count} 层",$"{scope} · {matches} of {count} layers");
			return;
		}
		LayerMessage.Text=byPage
			? DraftText($"第 {_page+1} 页 {count} 层 · 全文 {total} 层",$"Page {_page+1}: {count} of {total} layers")
			: only ? DraftText($"无法识别本页图层，显示全部 {total} 层",$"Page layers unavailable. Showing all {total} layers.")
			: UiText.LF($"{total} 个图层 · 单击眼睛切换显隐 · 保存后外部阅读器可读取");
	}

	private void MarkReviewPageLayers()
	{
		_layerLabelRequest?.Cancel();
		_layerLabelKey=(-1,-1);
		var side=EditingReview?.Active;
		bool ready=side!=null && side.Current?.Source.Session==_s && side.LayerPage==side.Index &&
			side.LayerDocument==side.Current?.Document;
		SetLayerPageLabels(ready ? side!.PageLayers : null,pending:!ready);
	}

	private async void QueueLayerPageLabels()
	{
		// Review supplies its own active sheet. For normal reading, collect
		// membership only when the layer panel is open, even for unique names.
		if (EditingReview!=null || _doc is not { IsDisposed:false } doc ||
			_layerRowsGeneration!=_layerRefreshGeneration || _layerPanelDoc!=doc ||
			_layerPanelVersion!=doc.ContentVersion || PanelLayersHost.Visibility!=Visibility.Visible ||
			_layerSelectionSession!=_s) return;
		var key=(Generation:_layerRefreshGeneration,Page:_page);
		if (_layerLabelKey==key) return;
		if (LayerPageOnly.IsOn && _layerLabelKey.Page!=key.Page) LayerListScroll.ChangeView(null,0,null,true);
		_layerLabelRequest?.Cancel();
		_layerLabelKey=key;
		SetLayerPageLabels(null,pending:true);
		if (_panelLayers.Count==0) return;
		using var request=_layerLabelRequest=new CancellationTokenSource();
		var token=request.Token;
		var layers=_panelLayers.ToArray();
		bool Current() => !token.IsCancellationRequested && !_shutdownRequested && !doc.IsDisposed &&
			_doc==doc && _layerPanelDoc==doc && _layerPanelVersion==doc.ContentVersion &&
			key==(_layerRefreshGeneration,_page) && EditingReview==null && PanelLayersHost.Visibility==Visibility.Visible;
		try
		{
			await Task.Delay(100,token);
			IReadOnlySet<int>? used;
			using (await PdfiumGate.EnterAsync(token))
			{
				if (!Current()) return;
				used=await Task.Run(()=>PdfLayers.UsedOnPage(doc,key.Page,layers,token),token);
			}
			if (Current()) SetLayerPageLabels(used);
		}
		catch (OperationCanceledException) when (token.IsCancellationRequested) { }
		catch (Exception e)
		{
			Logger.Warn("[LAYER PAGE] "+e);
			if (Current()) SetLayerPageLabels(null);
		}
		finally
		{
			if (_layerLabelRequest==request)
			{
				_layerLabelRequest=null;
				if (!Current()) _layerLabelKey=(-1,-1);
			}
		}
	}

	private const int LayerPickBoxDip = 14;
	private bool PickingLayers => IsLayerPick(_annotTool);
	private readonly List<LayerObjectHit> _pickedLayers = new();
	private IReadOnlyList<PdfLayer> _pickLayerSnapshot = [];
	private (PdfDocument? Document, int Version, int Page, string? Tool) _layerPickSource;
	private Task _pendingLayerPick = Task.CompletedTask;
	private int _layerPickGeneration;
	private bool _completingLayerPick;
	private bool _multiLayerPick;

	private void ResetLayerPick()
	{
		_layerPickGeneration++;
		_multiLayerPick = false;
		_pickedLayers.Clear();
		_pickLayerSnapshot = [];
		_layerPickSource = default;
		_completingLayerPick = false;
		_layerPickCancellation?.Cancel();
		HideCrosshair();
	}

	private void BindLayerPickSource()
	{
		// A first click in the other review pane can switch documents. Forget
		// old hits but never turn that pending multi-pick into an immediate edit.
		bool multiple = _multiLayerPick && _layerPickSource.Tool == _annotTool;
		ResetLayerPick();
		if (_doc == null || !PickingLayers) return;
		_multiLayerPick = multiple;
		_layerPickSource = (_doc, _doc.ContentVersion, _page, _annotTool);
		ShowLayerSelection();
	}

	private void ShowLayerSelection(string note = "")
	{
		string action = _annotTool switch
		{
			"layer-hide" => DraftText("关闭图层", "Hide layers"),
			"layer-isolate" => DraftText("隔离图层", "Isolate layers"),
			_ => DraftText("图层染色", "Recolor layers")
		};
		if (!_multiLayerPick)
		{
			TxtStatus.Text = action + DraftText(" · 单选 · 点选对象，Ctrl + 点选切换多选，Esc 取消",
				" · Single · Pick an object, Ctrl+click for multiple layers, Esc to cancel") + note;
			return;
		}
		int count = _pickedLayers.Count;
		string state = action + DraftText($" · 多选 · 已选 {count} 层", $" · Multiple · {count} selected");
		if (count > 0) state += " · " + string.Join("、", _pickedLayers.TakeLast(3).Select(hit => hit.Layer.Name));
		TxtStatus.Text = state + DraftText(" · 继续点选，Enter 或右键确认，退格撤回，Esc 取消",
			" · Pick more, Enter or right-click to confirm, Backspace to remove last, Esc to cancel") + note;
	}

	private Task QueueLayerPickAsync(PdfPoint point, bool controlDown = false)
	{
		if (_completingLayerPick || !PickingLayers || _doc == null) return Task.CompletedTask;
		string tool = _annotTool!;
		var key = (_doc, _doc.ContentVersion, _page, tool);
		if (_layerPickSource != key) BindLayerPickSource();
		if (controlDown && !_multiLayerPick)
		{
			_multiLayerPick = true;
			ShowLayerSelection();
		}
		int generation = _layerPickGeneration;
		double radius = LayerPickBoxDip / (2 * ViewportZoomMath.PtToDip(Math.Max(.01, _zoom)));
		var previous = _pendingLayerPick;
		// Serialize hit tests, including rapid clicks before Enter. Single selection
		// completes as soon as the first hit is resolved, without a second click.
		_pendingLayerPick = PickAsync();
		return _multiLayerPick ? _pendingLayerPick : CompleteLayerPickAsync();

		async Task PickAsync()
		{
			await previous;
			if (generation == _layerPickGeneration && key == (_doc, _doc?.ContentVersion, _page, _annotTool))
				await ApplyLayerToolAsync(tool, point, radius);
		}
	}

	private async Task CompleteLayerPickAsync()
	{
		if (!PickingLayers || _completingLayerPick) return;
		int generation = _layerPickGeneration;
		_completingLayerPick = true;
		try
		{
			await _pendingLayerPick;
			if (generation != _layerPickGeneration || !PickingLayers) return;
			if (_doc == null || _layerPickSource != (_doc, _doc.ContentVersion, _page, _annotTool))
			{
				SyncLayerPick(_annotTool);
				return;
			}
			// Preserve the miss / locked-layer prompt and let the user pick again.
			if (_pickedLayers.Count == 0) return;
			string tool = _annotTool!;
			var picked = _pickedLayers.ToArray();
			var layers = _pickLayerSnapshot;
			FinishDrawingAndSelect();
			if (tool == "layer-tint")
				await ColorProcessAsync(layerScope: picked.Select(h => h.Layer.Index).ToArray(),
					layerName: string.Join("、", picked.Select(h => h.Layer.Name)));
			else
				await ApplyLayerVisibilityAsync(tool, layers, picked);
		}
		finally { if (generation == _layerPickGeneration) _completingLayerPick = false; }
	}

	private bool HandleLayerPickRightTap()
	{
		if (!PickingLayers) return false;
		if (_pickedLayers.Count == 0 && !_pickingLayer) FinishDrawingAndSelect();
		else RunWindowCommand(CompleteLayerPickAsync);
		return true;
	}

	private bool HandleLayerPickKey(VirtualKey key)
	{
		if (!PickingLayers || key is not (VirtualKey.Enter or VirtualKey.Escape or VirtualKey.Back)) return false;
		if (key == VirtualKey.Escape) FinishDrawingAndSelect();
		else if (key == VirtualKey.Enter) RunWindowCommand(CompleteLayerPickAsync);
		else if (!_pickingLayer && !_completingLayerPick && _pickedLayers.Count != 0)
		{
			_pickedLayers.RemoveAt(_pickedLayers.Count - 1);
			ShowLayerSelection();
		}
		return true;
	}

	private bool _pickingLayer;
	private CancellationTokenSource? _layerPickCancellation;
	private static bool IsLayerPick(string? tool) => tool is "layer-hide" or "layer-isolate" or "layer-tint";

	private static void NameLayerCommand(MenuFlyoutItem menu, ButtonBase button, string title)
	{
		menu.Text = title;
		AutomationProperties.SetName(button, title);
		if (IsLayerPick(button.Tag as string))
			title += DraftText("\n左键单选，右键多选。点选对象时按 Ctrl 也可切换到多选。",
				"\nLeft-click for one layer, right-click for multiple. Ctrl+click an object to switch to multiple.");
		ToolTipService.SetToolTip(button, title);
	}

	private void SyncLayerToolState(bool enabled)
	{
		BtnLayerOn.IsEnabled = BtnLayerOff.IsEnabled = BtnLayerHide.IsEnabled = BtnLayerTint.IsEnabled = BtnLayerIsolate.IsEnabled = enabled;
		MenuLayerOn.IsEnabled = MenuLayerOff.IsEnabled = MenuLayerHide.IsEnabled = MenuLayerTint.IsEnabled = MenuLayerIsolate.IsEnabled = enabled;
	}

	private void SyncLayerPick(string? tool)
	{
		BtnLayerHide.IsChecked = tool == "layer-hide";
		BtnLayerIsolate.IsChecked = tool == "layer-isolate";
		BtnLayerTint.IsChecked = tool == "layer-tint";
		if (!IsLayerPick(tool) || _doc == null)
		{
			if (_layerPickSource.Document != null) ResetLayerPick();
			_layerPickCancellation?.Cancel();
			return;
		}
		if (_layerPickSource != (_doc, _doc.ContentVersion, _page, tool)) BindLayerPickSource();
		else ShowLayerSelection();
		Scroller.Focus(FocusState.Programmatic);
	}

	private void LayerTool_Click(object sender, RoutedEventArgs e) => ActivateLayerTool(sender);

	private void ActivateLayerTool(object sender, bool multiple = false)
	{
		if (sender is not FrameworkElement { Tag: string tool } || _doc == null || _pickingLayer || _layerEditBusy ||
			DialogHost.IsOpen || _overlayOn || SignedDocumentEditingBlocked())
		{
			SyncLayerPick(_annotTool);
			return;
		}
		if (IsLayerPick(tool))
		{
			if (_annotTool == tool && !multiple)
			{
				if (_pickedLayers.Count > 0) RunWindowCommand(CompleteLayerPickAsync);
				else FinishDrawingAndSelect();
				return;
			}
			if (_annotTool != tool)
			{
				FinishDrawingAndSelect();
				SetAnnotTool(tool);
			}
			if (multiple && _annotTool == tool)
			{
				SyncLayerPick(tool);
				_multiLayerPick = true;
				ShowLayerSelection();
			}
			return;
		}
		FinishDrawingAndSelect();
		RunWindowCommand(() => ApplyLayerToolAsync(tool, null));
	}

	private async Task ApplyLayerToolAsync(string tool, PdfPoint? point, double radius = 0)
	{
		if (_doc is not { IsDisposed: false } doc || _pickingLayer || _layerEditBusy || _overlayOn ||
			_saveRunning || _pageEditInFlight || _historyRunning || _colorWorkflowRunning || SignedDocumentEditingBlocked()) return;
		var session = _s;
		int version = doc.ContentVersion, page = _page;
		bool multiple = _multiLayerPick;
		bool Current() => !_shutdownRequested && session == _s && doc == _doc && !doc.IsDisposed &&
			doc.ContentVersion == version && _page == page && (!point.HasValue || _annotTool == tool);
		_pickingLayer = true;
		try
		{
			IReadOnlyList<PdfLayer> layers;
			IReadOnlyList<LayerObjectHit> hits;
			using var cancel = _layerPickCancellation = new CancellationTokenSource();
			using (await PdfiumGate.EnterAsync(cancel.Token))
			{
				if (!Current()) return;
				var snapshot = _pickLayerSnapshot;
				(layers, hits) = await Task.Run(() =>
				{
					// Only managed metadata is reused within a document version and page.
					var list = point.HasValue && snapshot.Count > 0 ? snapshot : PdfLayers.Read(doc);
					IReadOnlyList<LayerObjectHit> found = [];
					if (point is { } center)
					{
						if (multiple) found = LayerObjectPicker.PickAll(doc, page, center, radius, list, cancel.Token);
						else if (LayerObjectPicker.Pick(doc, page, center, radius, list, cancel.Token) is { } hit)
							found = [hit];
					}
					return (list, found);
				});
			}
			if (!Current() || cancel.IsCancellationRequested) return;
			if (layers.Count == 0)
			{
				FinishDrawingAndSelect();
				TxtStatus.Text = DraftText("此 PDF 没有可用图层。", "This PDF has no layers.");
				return;
			}
			if (point == null)
			{
				await ApplyLayerVisibilityAsync(tool, layers, []);
				return;
			}
			_pickLayerSnapshot = layers;
			int before = _pickedLayers.Count;
			bool selectable = false;
			foreach (var hit in hits)
			{
				// Isolation retains the hit, including a protected layer. Hide can only
				// modify writable visibility. Tint keeps its existing content lock rule.
				if (tool != "layer-isolate" && (hit.Locked || (tool == "layer-hide" && hit.Layer.ViewReadOnly))) continue;
				selectable = true;
				int index = _pickedLayers.FindIndex(h => h.Layer.Index == hit.Layer.Index);
				if (index < 0) _pickedLayers.Add(hit);
				else if (tool == "layer-isolate") _pickedLayers[index] = _pickedLayers[index].Merge(hit);
			}
			ShowLayerSelection(hits.Count == 0 ? DraftText(" · 未命中", " · No hit") :
				!selectable ? DraftText(" · 图层锁定或只读", " · Locked or read-only") :
				before == _pickedLayers.Count ? DraftText(" · 已选过", " · Already selected") : "");
		}
		catch (OperationCanceledException) { }
		catch (Exception e) { if (session == _s) TxtStatus.Text = DraftText("图层操作失败 · ", "Layer operation failed · ") + e.Message; }
		finally { _layerPickCancellation = null; _pickingLayer = false; }
	}

	private async Task ApplyLayerVisibilityAsync(string tool, IReadOnlyList<PdfLayer> layers, LayerObjectHit[] picked)
	{
		var session = _s;
		bool show = tool == "all-on";
		if (IsLayerPick(tool) && picked.Length == 0) return;
		var keep = tool == "layer-isolate" ? picked.SelectMany(h => h.Membership).Distinct().ToArray() : null;
		int[] targets = tool == "layer-hide" ? picked.Select(h => h.Layer.Index).ToArray() :
			LayerObjectPicker.VisibilityTargets(layers, show, keep);
		int skipped = tool == "layer-hide" ? 0 : layers.Count(l => (l.Locked || l.ViewReadOnly) &&
			l.Visible != show && (keep == null || !keep.Contains(l.Index)));
		string summary = tool switch
		{
			"layer-hide" => MenuLayerHide.Text,
			"layer-isolate" => MenuLayerIsolate.Text,
			_ => show ? MenuLayerOn.Text : MenuLayerOff.Text
		};
		if (picked.Length == 1) summary += " · " + picked[0].Layer.Name;
		else if (picked.Length > 1) summary += DraftText($" · 已选 {picked.Length} 层", $" · {picked.Length} selected");
		// One visibility command and one undo entry for the whole selection.
		if (targets.Length != 0 && !await EditLayersAsync(targets, PdfLayerEdit.Visibility, show)) return;
		if (session != _s) return;
		// A document may already be off while a preview temporarily shows the layer.
		if (EditingReview is { } review && tool != "layer-hide")
			review.DocumentVisibilityChanged(session, layers.Where(l => !l.Locked && !l.ViewReadOnly &&
				(keep == null || !keep.Contains(l.Index))).Select(l => l.Index).ToArray());
		TxtStatus.Text = summary + (targets.Length == 0 ? DraftText(" · 无需更改", " · No changes") :
			DraftText($" · 已更改 {targets.Length} 个图层，可撤销", $" · {targets.Length} layers changed, undo available")) +
			(skipped == 0 ? "" : DraftText($" · 跳过 {skipped} 个锁定或只读图层", $" · Skipped {skipped} locked or read-only layers"));
	}
}
