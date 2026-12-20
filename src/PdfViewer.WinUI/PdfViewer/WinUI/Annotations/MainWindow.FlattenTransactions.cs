// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using PdfViewer.Services.Annotations;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private enum ShxAction { None, Clean, Convert }
	private enum FlattenScope { Page, Document, Batch }

	private sealed record FlattenFile(string Path, string Identity, string Hash, int Pages,
		List<FlattenItem> Items, bool Hidden, TabSession? Session, PdfDocument? Source, int Version,
		AnnotationSaveState? State, string? Bookmarks, string Label, int Helpers = 0, int OtherShx = 0, ShxAction Shx = ShxAction.None);

	private void FlattenCommand_Loaded(object sender, RoutedEventArgs e)
	{
		if (sender is MenuFlyoutItem item) item.IsEnabled = _doc != null && !_flattenInFlight;
	}

	private void ShowFlattenMenu()
	{
		var flyout = new MenuFlyout();
		foreach (var (template, scope) in new[] { (CmdMenuFlattenPage, FlattenScope.Page),
			(CmdMenuFlattenAll, FlattenScope.Document), (CmdMenuFlattenBatch, FlattenScope.Batch) })
		{
			if (scope == FlattenScope.Batch) flyout.Items.Add(new MenuFlyoutSeparator());
			var command = new MenuFlyoutItem { Text = template.Text, IsEnabled = scope == FlattenScope.Batch || _doc != null };
			command.Click += async (_, _) => await ShowFlattenAsync(scope);
			flyout.Items.Add(command);
		}
		flyout.ShowAt(BtnFlatten);
	}

	private bool CannotStartFlatten => _flattenInFlight || _historyRunning || _eraseInFlight || _layerEditBusy ||
		_pageEditInFlight || _saveRunning || _annotationApplyBusy || _contentEditBusy || _documentOutputBusy || _shutdownRequested;

	private static string FlatText(string zh, string en) => DraftText(zh, en);
	private static InvalidOperationException FlattenSourceChanged() =>
		new(FlatText("文档或批注已变化，请重新预检。", "The document or annotations changed. Review the selection again."));

	private async Task<FlattenFile> InspectFlattenAsync(string path, TabSession? session, ShxAction action = ShxAction.None, CancellationToken token = default)
	{
		await _gate.WaitAsync(token);
		try
		{
			var source = session?.Doc;
			if (session != null && (source == null || source.IsDisposed || !_book.Sessions.Contains(session)))
				throw FlattenSourceChanged();
			int current = session?.CurrentPage ?? 0;
			return await Task.Run(() =>
			{
				using var disk = source == null ? new PdfDocument(path) : null;
				var doc = source ?? disk!;
				if (!doc.AllowsEditRecovery || doc.HasSignatures)
					throw new InvalidOperationException(FlatText("已签名或受限，跳过", "Signed or restricted document"));
				var external = doc.ReadExternalAnnotations(token);
				var annotations = session?.AnnotsByPage ?? AnnotPdfReader.Read(doc);
				bool shx = action != ShxAction.None;
				int helpers = action switch
				{
					ShxAction.Convert => external.Count(PdfShxTextLayer.CanConvert),
					ShxAction.Clean => external.Count(PdfShxTextLayer.IsHelper),
					_ => 0
				};
				var items = shx ? [] : AnnotationFlattenPlan.InspectDocument(doc, annotations, external, token);
				var layers = shx ? [] : PdfLayers.Read(doc).Where(l => l.Name == "LY-Marks").ToList();
				if (layers.Count > 1 || layers.Any(l => l.Locked))
					throw new InvalidOperationException(FlatText("LY-Marks 图层重名或已锁定", "Duplicate or locked LY-Marks layer"));
				return new FlattenFile(path, AssemblyMergeDestination.ExistingIdentity(path) ?? path, doc.GetOriginalSha256(),
					doc.PageCount, items, layers.Any(l => !l.Visible), session, source, doc.ContentVersion,
					session == null ? null : AnnotationSaveState.Capture(annotations),
					session == null ? null : JsonSerializer.Serialize(session.PendingBookmarks),
					session == null || current < 0 || current >= doc.PageCount ? "" : doc.GetPageLabel(current),
					helpers, shx ? external.Count(a => a.IsCadShxText) - helpers : 0, action);
			}, token);
		}
		finally { _gate.Release(); }
	}

	private Task CleanShxAsync() => ProcessShxAsync(ShxAction.Clean);

	private async Task ProcessShxAsync(ShxAction action)
	{
		bool convert = action == ShxAction.Convert;
		if (CannotStartFlatten || _doc == null || SignedDocumentEditingBlocked()) return;
		_flattenInFlight = true;
		try
		{
			FinishInlineText();
			var file = await InspectFlattenAsync(_s.FilePath ?? "", _s, action);
			if (file.Source != _doc || _shutdownRequested) return;
			string title = convert ? FlatText("将 SHX 辅助批注转换为隐藏文字", "Convert SHX comments to hidden text")
				: FlatText("清理 SHX 辅助批注", "Clean up SHX comments");
			string message = convert ? FlatText(
				$"{_s.DisplayName} · 共 {file.Pages} 页\n\n可转换 {file.Helpers} 条 SHX 辅助批注，另有 {file.OtherShx} 条保留。",
				$"{_s.DisplayName} · {file.Pages} pages\n\n{file.Helpers} SHX comments can be converted. {file.OtherShx} will be kept.")
				: FlatText(
					$"{_s.DisplayName} · 共 {file.Pages} 页\n\n可清理 {file.Helpers} 条不可见的 AutoCAD SHX 辅助批注，另有 {file.OtherShx} 条保留。",
					$"{_s.DisplayName} · {file.Pages} pages\n\n{file.Helpers} invisible AutoCAD SHX comments can be removed. {file.OtherShx} will be kept.");
			if (file.Helpers > 0)
				message += convert ? FlatText(
					"\n\n在原位置写入可搜索的隐藏文字，移除对应批注。同位置重复文字只写一次。将同时保存当前修改，本次会话可撤销。",
					"\n\nWrite searchable hidden text in place and remove the corresponding comments. Exact duplicates at the same location are written once. All edits will be saved. You can undo in this session.")
					: FlatText("\n\n图纸字形和普通批注保留。删除辅助文字可能影响搜索。将同时保存当前修改，本次会话可撤销。",
					"\n\nDrawing geometry and regular annotations stay intact. Removing text hints may affect search. All edits will be saved. You can undo in this session.");
			var dialog = new ContentDialog { Title = title, Tag = convert ? "convertInvisibleShx" : "cleanInvisibleShx",
				Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 460 },
				PrimaryButtonText = file.Helpers == 0 ? "" : convert ? FlatText("转换并保存", "Convert and save") : FlatText("清理并保存", "Remove and save"),
				CloseButtonText = file.Helpers == 0 ? UiText.L("关闭") : UiText.L("取消"), DefaultButton = ContentDialogButton.Close };
			if (await DialogHost.ShowAsync(dialog, RootGrid) != ContentDialogResult.Primary || file.Helpers == 0) return;
			TxtStatus.Text = convert ? FlatText("正在写入 SHX 隐藏文字…", "Writing hidden SHX text…")
				: FlatText("正在清理 SHX 辅助批注…", "Removing SHX comments…");
			await PrepareFlattenAsync(file, null, null, null, default);
			if (await PersistAndReloadAsync(title, file.Source))
				TxtStatus.Text = convert
					? FlatText($"已将 {file.Helpers} 条 SHX 辅助批注转换为隐藏文字。", $"Converted {file.Helpers} SHX comments to hidden text.")
					: FlatText($"已清理 {file.Helpers} 条 SHX 辅助批注。", $"Removed {file.Helpers} SHX comments.");
		}
		catch (Exception ex) { TxtStatus.Text = ex.Message; Logger.Warn("[SHX] " + ex); }
		finally { _flattenInFlight = false; }
	}

	private void CheckFlattenSource(FlattenFile file, bool inPlace)
	{
		if (_shutdownRequested) throw new OperationCanceledException();
		if (file.Session is not { } session) return;
		if (!_book.Sessions.Contains(session) || (inPlace && session != _s) || file.Source != session.Doc ||
			session.Doc == null || session.Doc.IsDisposed || session.Doc.ContentVersion != file.Version ||
			!file.State!.Matches(session.AnnotsByPage) || file.Bookmarks != JsonSerializer.Serialize(session.PendingBookmarks))
			throw FlattenSourceChanged();
	}

	// Only session saves are staged. Independent copies never enter the tab book or its undo history.
	private async Task PrepareFlattenAsync(FlattenFile file, FlattenSelection? selection, string? output,
		IProgress<int>? progress, CancellationToken token)
	{
		if (file.Shx == ShxAction.None
			? selection == null || !selection.IsFor(file.Items) || selection.Selected.IsEmpty
			: selection != null || file.Helpers == 0) throw FlattenSourceChanged();
		bool inPlace = output == null;
		await _gate.WaitAsync(token);
		PdfDocument? work = null;
		try
		{
			CheckFlattenSource(file, inPlace);
			if (inPlace && (file.Source == null || _stagedEdits.ContainsKey(file.Source))) throw FlattenSourceChanged();
			work = await Task.Run(() => file.Session != null ? EditableSnapshot(file.Source!, file.Session) : new PdfDocument(file.Path), token);
			if (!work.AllowsEditRecovery || work.PageCount != file.Pages || file.Session == null &&
				(work.GetOriginalSha256() != file.Hash || (AssemblyMergeDestination.ExistingIdentity(file.Path) ?? file.Path) != file.Identity))
				throw FlattenSourceChanged();
			Dictionary<int, HashSet<string>> removed = [];
			PdfShxTextLayer? conversion = null;
			var before = inPlace ? CaptureDocumentHistoryFrame(file.Session!, SaveFlattenBytes(work)) : null;
			await Task.Run(() =>
			{
				if (file.Shx == ShxAction.Convert)
					conversion = PdfShxTextLayer.Convert(work, file.Helpers, token);
				else if (file.Shx == ShxAction.Clean)
					RemoveShxHelpers(work, file.Helpers, token);
				else
					removed = BurnFlattenSelection(work, selection!, progress, token);
			}, token);
			token.ThrowIfCancellationRequested();
			CheckFlattenSource(file, inPlace);
			if (inPlace)
			{
				_stagedEdits.Add(file.Source!, new StagedEdit(work, [], FlattenBefore: before,
					PersistedBookmarks: file.Session!.PendingBookmarks, RemovedByPage: removed, ShxConversion: conversion));
				work = null;
				return;
			}
			await Task.Run(() =>
			{
				using var check = work.CreateSavedSnapshot(output!, FlatText("无法写入副本。", "Cannot write copy."));
				if (check.PageCount != file.Pages) throw FlattenSourceChanged();
				var after = AnnotPdfReader.Read(check);
				if (removed.Any(p => after.TryGetValue(p.Key, out var keep) && keep.Any(a => p.Value.Contains(a.Id))))
					throw FlattenSourceChanged();
				token.ThrowIfCancellationRequested();
				Directory.CreateDirectory(Path.GetDirectoryName(output!)!);
				AssemblyMergeDestination.SaveDocument(null, output!, true, check);
			}, token);
		}
		finally { work?.Dispose(); _gate.Release(); }
	}

	private static byte[] SaveFlattenBytes(PdfDocument doc)
	{
		using var stream = new MemoryStream();
		if (!PdfiumSave.SaveTo(doc.DocPtr, stream).ok) throw new IOException(UiText.L("无法创建扁平化撤销快照。"));
		return stream.ToArray();
	}

	private static void RemoveShxHelpers(PdfDocument doc, int expected, CancellationToken token)
	{
		var helpers = doc.ReadExternalAnnotations(token).Where(PdfShxTextLayer.IsHelper).ToArray();
		if (helpers.Length != expected) throw FlattenSourceChanged();
		foreach (var group in helpers.GroupBy(a => a.Page))
		{
			token.ThrowIfCancellationRequested();
			var page = PdfiumNative.FPDF_LoadPage(doc.DocPtr, group.Key);
			if (page == 0) throw FlattenSourceChanged();
			try
			{
				foreach (int index in group.Select(a => a.Index).OrderDescending())
					if (PdfiumNative.FPDFPage_RemoveAnnot(page, index) == 0) throw FlattenSourceChanged();
			}
			finally { PdfiumNative.FPDF_ClosePage(page); }
			doc.InvalidatePageHandle();
		}
	}

	private static bool RegenerateFlattenText(PdfDocument doc, int pageIndex, nint page, AnnotSpec mark)
	{
		if (!mark.HasCallout || !mark.WrapText || !mark.TextFrame)
			return RegenerateText(mark, keepFrameSize: true);

		var lines = new List<FormattedTextOutlineProvider.LinePlacement>();
		var outline = FormattedTextOutlineProvider.Get(mark, lines);
		if (outline == null || mark.Pts.Count == 0) return false;
		// Translate the regenerated text in frame coordinates before rotation.
		double offset = lines.Count == 0 ? 0 : RevuCalloutBaseline.Offset(doc, pageIndex, page, mark,
			lines.Select(l => l.Start).ToArray(), lines[0].Baseline, outline.Polys);
		SetTextFrameDimensions(mark, outline.MaxX, outline.MaxY, TextFrameDimensions(mark));
		mark.TextOutline = TextContours(mark, outline, offset);
		return true;
	}

	private Dictionary<int, HashSet<string>> BurnFlattenSelection(PdfDocument doc, FlattenSelection selection,
		IProgress<int>? progress, CancellationToken token)
	{
		token.ThrowIfCancellationRequested();
		var all = AnnotPdfReader.Read(doc);
		var fills = new Dictionary<(int Page, string Id), FlattenPath>();
		var current = AnnotationFlattenPlan.InspectDocument(doc, all, doc.ReadExternalAnnotations(token), token, fills);
		if (!selection.TryResolve(current, out var removed)) throw FlattenSourceChanged();
		var paths = selection.ResolvePaths(current).ToLookup(p => p.Page);
		var before = AnnotationSaveState.Capture(all);
		var keep = new Dictionary<int, List<AnnotSpec>>(all);
		foreach (var (i, ids) in removed.OrderBy(p => p.Key))
		{
			token.ThrowIfCancellationRequested();
			progress?.Report(i + 1);
			var marks = all.GetValueOrDefault(i) ?? [];
			var ordered = paths[i].ToArray();
			foreach (var path in ordered)
				if (!ids.Remove(path.Id)) throw FlattenSourceChanged();
			if (marks.Count(a => ids.Contains(a.Id)) != ids.Count) throw FlattenSourceChanged();
			var draw = marks.Where(a => ids.Contains(a.Id) && a.Type != "reply").ToArray();
			if (marks.Any(a => ids.Contains(a.Id) && (a.Locked || a.PageMeasurementScale != null))) throw FlattenSourceChanged();
			var (width, height) = doc.GetMediaBox(i);
			var page = PdfiumNative.FPDF_LoadPage(doc.DocPtr, i);
			if (page == 0) throw FlattenSourceChanged();
			try
			{
				var originals = RevuGroupFlattening.FindOriginals(doc, i, page, draw);
				int next = 0;
				foreach (var mark in draw)
				{
					token.ThrowIfCancellationRequested();
					while (next < ordered.Length && ordered[next].Precedes(mark))
						ordered[next++].Insert(doc.DocPtr, page);
					if (fills.TryGetValue((i, mark.Id), out var fill))
					{
						fill.Insert(doc.DocPtr, page);
						continue;
					}
					if (originals.TryGetValue(mark.Id, out int index) &&
						RevuGroupFlattening.TryInsert(doc.DocPtr, page, index, mark)) continue;
					// Revu can supply a FreeText box without the reader's cached glyph outlines.
					// Regenerate only on the private snapshot, preserving the recorded frame.
					if (mark.Type == "text" && mark.RasterBgra == null && mark.TextOutline is not { Count: > 0 } &&
						!string.IsNullOrWhiteSpace(mark.Text) && !RegenerateFlattenText(doc, i, page, mark))
						throw new IOException(FlatText($"第 {i+1} 页文字轮廓生成失败，已保留原件。", $"Cannot draw text on page {i+1}. Original preserved."));
					if (mark.Measurement != null) PrepareMeasurementLabel(mark);
					if (!FlattenAnnotation(page, doc.DocPtr, mark, width, height, 0))
						throw new IOException(FlatText($"第 {i+1} 页写入失败，已保留整份文件。", $"Could not flatten page {i+1}. File unchanged."));
				}
				while (next < ordered.Length) ordered[next++].Insert(doc.DocPtr, page);
				if (PdfiumNative.FPDFPage_GenerateContent(page) == 0)
					throw new IOException(UiText.LF($"第 {i + 1} 页内容生成失败，未删除源注释。"));
			}
			finally { PdfiumNative.FPDF_ClosePage(page); }
			doc.InvalidatePageHandle();
			keep[i] = marks.Where(a => !ids.Contains(a.Id)).ToList();
		}
		token.ThrowIfCancellationRequested();
		var delta = before.Apply(doc, AnnotationSaveState.Capture(keep), keep);
		if (delta.Removed != removed.Values.Sum(ids => ids.Count)) throw FlattenSourceChanged();
		// Managed edits may renumber slots. Re-identify native paths by page, unique name and appearance.
		foreach (var group in paths)
		{
			token.ThrowIfCancellationRequested();
			FlattenPath.RemoveDrawn(doc, group.Key, group.ToArray());
		}
		return removed;
	}
}
