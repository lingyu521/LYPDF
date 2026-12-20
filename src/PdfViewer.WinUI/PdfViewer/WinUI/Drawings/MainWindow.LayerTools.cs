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

	private const int LayerTintBoxDip = 14;
	private bool PickingTintLayers => _annotTool == "layer-tint";
	private readonly List<PdfLayer> _pickedTintLayers = new();
	private (PdfDocument? Document, int Version, int Page) _tintSource;
	private Task _pendingTintPick = Task.CompletedTask;
	private int _tintGeneration;
	private bool _completingTint;

	private void ResetTintPick()
	{
		_tintGeneration++;
		_pickedTintLayers.Clear();
		_tintSource = default;
		_completingTint = false;
		_layerPickCancellation?.Cancel();
		HideCrosshair();
	}

	private void ShowTintSelection(string note = "")
	{
		int count = _pickedTintLayers.Count;
		string state = count == 0 ? DraftText("方框点选图层", "Pick layers with the box") :
			DraftText($"已选 {count} 层", $"{count} selected") + " · " +
			string.Join("、", _pickedTintLayers.TakeLast(3).Select(l => l.Name));
		TxtStatus.Text = state + DraftText(" · 继续点选，Enter 或右键染色，退格撤回，Esc 取消",
			" · Pick more, Enter or right-click to recolor, Backspace to remove last, Esc to cancel") + note;
	}

	private Task QueueTintPickAsync(PdfPoint point)
	{
		if (_completingTint || !PickingTintLayers || _doc == null) return Task.CompletedTask;
		var key = (_doc, _doc.ContentVersion, _page);
		if (_tintSource != key)
		{
			ResetTintPick();
			_tintSource = key;
		}
		int generation = _tintGeneration;
		double radius = LayerTintBoxDip / (2 * ViewportZoomMath.PtToDip(Math.Max(.01, _zoom)));
		var previous = _pendingTintPick;
		return _pendingTintPick = PickAsync();

		async Task PickAsync()
		{
			await previous;
			if (generation == _tintGeneration && PickingTintLayers && key == (_doc, _doc?.ContentVersion, _page))
				await ApplyLayerToolAsync("layer-tint", point, radius);
		}
	}

	private async Task CompleteTintPickAsync()
	{
		if (!PickingTintLayers || _completingTint) return;
		int generation = _tintGeneration;
		_completingTint = true;
		try
		{
			await _pendingTintPick;
			if (generation != _tintGeneration || !PickingTintLayers) return;
			if (_pickedTintLayers.Count == 0 || _doc == null || _tintSource != (_doc, _doc.ContentVersion, _page))
			{
				ResetTintPick();
				ShowTintSelection();
				return;
			}
			var picked = _pickedTintLayers.ToArray();
			FinishDrawingAndSelect();
			await ColorProcessAsync(layerScope: picked.Select(l => l.Index).ToArray(),
				layerName: string.Join("、", picked.Select(l => l.Name)));
		}
		finally { if (generation == _tintGeneration) _completingTint = false; }
	}

	private bool _pickingLayer;
	private CancellationTokenSource? _layerPickCancellation;
	private static bool IsLayerPick(string? tool) => tool is "layer-hide" or "layer-isolate" or "layer-tint";

	private static void NameLayerCommand(MenuFlyoutItem menu, ButtonBase button, string title)
	{
		menu.Text = title;
		AutomationProperties.SetName(button, title);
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
		if (tool != "layer-tint" && _tintSource.Document != null) ResetTintPick();
		if (!IsLayerPick(tool))
		{
			_layerPickCancellation?.Cancel();
			return;
		}
		string action = tool == "layer-hide" ? MenuLayerHide.Text : tool == "layer-isolate" ? MenuLayerIsolate.Text : MenuLayerTint.Text;
		TxtStatus.Text = action + DraftText(" · 单击图纸中的对象，Esc 取消", " · Click an object on the drawing or Esc to cancel");
		if (tool == "layer-tint" && _doc != null)
		{
			if (_tintSource != (_doc, _doc.ContentVersion, _page))
			{
				ResetTintPick();
				_tintSource = (_doc, _doc.ContentVersion, _page);
			}
			ShowTintSelection();
		}
		Scroller.Focus(FocusState.Programmatic);
	}

	private void LayerTool_Click(object sender, RoutedEventArgs e)
	{
		if (sender is not FrameworkElement { Tag: string tool } || _doc == null || _pickingLayer || _layerEditBusy ||
			DialogHost.IsOpen || _overlayOn || SignedDocumentEditingBlocked())
		{
			SyncLayerPick(_annotTool);
			return;
		}
		if (IsLayerPick(tool))
		{
			if (_annotTool == tool)
			{
				if (PickingTintLayers && _pickedTintLayers.Count > 0) RunWindowCommand(CompleteTintPickAsync);
				else FinishDrawingAndSelect();
				return;
			}
			FinishDrawingAndSelect();
			SetAnnotTool(tool);
			return;
		}
		FinishDrawingAndSelect();
		RunWindowCommand(() => ApplyLayerToolAsync(tool, null));
	}

	private async Task ApplyLayerToolAsync(string tool, PdfPoint? point, double? tintRadius = null)
	{
		if (_doc is not { IsDisposed: false } doc || _pickingLayer || _layerEditBusy || _overlayOn ||
			_saveRunning || _pageEditInFlight || _historyRunning || _colorWorkflowRunning || SignedDocumentEditingBlocked()) return;
		var session = _s;
		int version = doc.ContentVersion, page = _page;
		double tolerance = 3.5 / Math.Max(.01, DrawingPixelsPerPoint);
		bool Current() => !_shutdownRequested && session == _s && doc == _doc && !doc.IsDisposed &&
			doc.ContentVersion == version && _page == page && (!point.HasValue || _annotTool == tool);
		_pickingLayer = true;
		try
		{
			List<PdfLayer> layers;
			LayerObjectHit? hit;
			IReadOnlyList<LayerObjectHit>? touched = null;
			using var cancel = _layerPickCancellation = new CancellationTokenSource();
			using (await PdfiumGate.EnterAsync(cancel.Token))
			{
				if (!Current()) return;
				(layers,hit) = await Task.Run(() =>
				{
					var list = PdfLayers.Read(doc);
					if (tool == "layer-tint" && point is { } center && tintRadius.HasValue)
					{
						touched = LayerObjectPicker.PickAll(doc, page, center, tintRadius.Value, list, cancel.Token);
						return (list, (LayerObjectHit?)null);
					}
					return (list, point is { } p ? LayerObjectPicker.Pick(doc, page, p, tolerance, list, cancel.Token) : null);
				});
			}
			if (!Current()) return;
			if (layers.Count == 0)
			{
				FinishDrawingAndSelect();
				TxtStatus.Text = DraftText("此 PDF 没有可用图层。", "This PDF has no layers.");
				return;
			}
			if (tool == "layer-tint")
			{
				if (touched == null || cancel.IsCancellationRequested) return;
				int before = _pickedTintLayers.Count;
				foreach (var item in touched)
					if (!item.Locked && !_pickedTintLayers.Any(l => l.Index == item.Layer.Index))
						_pickedTintLayers.Add(item.Layer);
				ShowTintSelection(touched.Count == 0 ? DraftText(" · 未命中", " · No hit") :
					touched.All(h => h.Locked) ? DraftText(" · 图层已锁定", " · Locked layers") :
					before == _pickedTintLayers.Count ? DraftText(" · 已选过", " · Already selected") : "");
				return;
			}
			if (point.HasValue && hit == null)
			{
				TxtStatus.Text = DraftText("未命中可见图层对象。请重新点选，或按 Esc 取消。", "No visible layered object here. Try again or press Esc.");
				return;
			}
			if (hit != null && tool != "layer-isolate" && (hit.Locked || (tool == "layer-hide" && hit.Layer.ViewReadOnly)))
			{
				TxtStatus.Text = hit.Layer.Name + DraftText(" · 图层锁定或只读，请重新点选。", " · Locked or read-only layer. Pick again.");
				return;
			}
			_layerPickCancellation = null;
			if (point.HasValue) FinishDrawingAndSelect();
			bool show = tool == "all-on";
			var keep = tool == "layer-isolate" ? hit!.Membership : null;
			int[] targets = tool == "layer-hide" ? [hit!.Layer.Index] : LayerObjectPicker.VisibilityTargets(layers, show, keep);
			int skipped = tool == "layer-hide" ? 0 : layers.Count(l => (l.Locked || l.ViewReadOnly) &&
				l.Visible != show && (keep == null || !keep.Contains(l.Index)));
			string summary = tool switch
			{
				"layer-hide" => MenuLayerHide.Text + " · " + hit!.Layer.Name,
				"layer-isolate" => MenuLayerIsolate.Text + " · " + hit!.Layer.Name,
				_ => show ? MenuLayerOn.Text : MenuLayerOff.Text
			};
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
		catch (OperationCanceledException) { }
		catch (Exception e) { if (session == _s) TxtStatus.Text = DraftText("图层操作失败 · ", "Layer operation failed · ") + e.Message; }
		finally { _layerPickCancellation = null; _pickingLayer = false; }
	}
}
