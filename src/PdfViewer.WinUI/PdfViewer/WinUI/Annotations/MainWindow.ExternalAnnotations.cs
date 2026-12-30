using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using PdfViewer.Services.App;
using PdfViewer.WinUI.Dialogs;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private PdfDocument? _lastExternalAnnotationRequest;
	private int _lastExternalAnnotationVersion;
	private CancellationTokenSource? _externalAnnotationReadCancel;
	private IReadOnlyList<ExternalPdfAnnotation>? _annotationRowExternalItems;
	private (PdfDocument Document, int Version, ExternalPdfAnnotation Markup)? _externalPointerSelection;
	private Microsoft.UI.Xaml.Shapes.Rectangle? _externalPointerFrame;
	private int _externalPointerPress;

	private ExternalPdfAnnotation? ExternalPointerMarkup => _externalPointerSelection is { } selection &&
		selection.Document == _doc && selection.Version == _doc.ContentVersion && selection.Markup.Page == _page
			? selection.Markup : null;

	private Task PickExternalAnnotationFromHandAsync(Windows.Foundation.Point point, bool showProperties = false) =>
		PickExternalAnnotationFromReadingAsync(point, CursorMode.Hand, showProperties);

	private async Task PickExternalAnnotationFromReadingAsync(Windows.Foundation.Point point, CursorMode mode,
		bool showProperties)
	{
		if (!InContentBox(point))
			return;
		int press = _externalPointerPress;
		if (await HitExternalAnnotationAsync(point, includeInvisibleCadText: false) is not { } hit ||
			press != _externalPointerPress || hit.Target.Session != _s || hit.Target.Document != _doc ||
			hit.Target.Version != _doc.ContentVersion || hit.Annotation.Page != _page ||
			CursorModeNow != mode || _annotTool != null || _contentEditOn || _dragging || _selSpec != null ||
			(mode == CursorMode.Select && hit.Annotation.IsLocked && hit.Annotation.IsCadShxText))
			return;
		SetExternalPointerMarkup(_doc, hit.Annotation);
		if (showProperties)
			ShowExternalStyledLineProperties();
		string title = string.IsNullOrWhiteSpace(hit.Annotation.Subject) ? ExternalAnnotationKind(hit.Annotation.Subtype) : hit.Annotation.Subject;
		TxtStatus.Text = hit.Annotation.IsImageMarkup && hit.Annotation.CanTranslateAsWhole
			? UiText.L("已选中图片批注。可以整体移动，保留原始图片。")
			: hit.Annotation.CanAdopt
			? UiText.L("已选中外部批注。右键选择“转为可编辑批注”可修改图形与样式。")
			: UiText.LF($"已选中批注：{title}");
	}

	private async Task AdoptExternalMarkupAsync(ExternalPdfAnnotation item, bool fromList)
	{
		if (_doc == null || !item.CanAdopt) return;
		AnnotSpec? adopted = null;
		await ApplyExternalAnnotationChangeAsync(_doc, [item], fromList, UiText.L("转为可编辑批注"),
			copy => adopted = copy.AdoptExternalMarkup(item), adoptedAnnotation: () => adopted);
	}

	private void SetExternalPointerMarkup(PdfDocument document, ExternalPdfAnnotation markup)
	{
		ShowAnnotationsForEditing();
		_externalPointerSelection = (document, document.ContentVersion, markup);
		DrawExternalPointerSelection();
		SyncAnnotationListSelection();
		RefreshPropPanel();
	}

	private bool ClearExternalPointerSelection(bool keepListSelection = false)
	{
		_externalPointerPress++;
		if (_externalPointerSelection is not { } selection)
			return false;
		_externalPointerSelection = null;
		RemoveExternalPointerAdornments();
		if (!keepListSelection && selection.Document == _doc && AnnoListPanel != null)
		{
			bool updating = _annoPanelUpdating;
			_annoPanelUpdating = true;
			try
			{
				var row = AnnoListPanel.SelectedItems.OfType<AnnoRow>().FirstOrDefault(item =>
					item.External?.Index == selection.Markup.Index && item.Page == selection.Markup.Page);
				if (row != null)
					AnnoListPanel.SelectedItems.Remove(row);
			}
			finally { _annoPanelUpdating = updating; }
		}
		RefreshPropPanel();
		return true;
	}

	private void DrawExternalPointerSelection()
	{
		RemoveExternalPointerAdornments();
		if (_selSpec != null || ExternalPointerMarkup is not { } markup)
			return;
		var area = markup.Area;
		_externalPointerFrame = CreateAnnotationSelectionFrame(area.X, area.Y, area.X + area.Width, area.Y + area.Height);
		AnnotLayer.Children.Add(_externalPointerFrame);
		AddExternalLineControls(markup);
		PositionExternalPointerAdornments(markup);
	}

	private void RemoveExternalPointerAdornments()
	{
		if (_externalPointerFrame != null)
			AnnotLayer.Children.Remove(_externalPointerFrame);
		_externalPointerFrame = null;
		RemoveExternalLineControls();
	}

	private IReadOnlyList<ExternalPdfAnnotation> ExternalAnnotationsForCurrentDocument()
	{
		PdfDocument? document = _doc;
		if (_shutdownRequested || document == null || document.IsDisposed)
		{
			_externalAnnotationReadCancel?.Cancel();
			_lastExternalAnnotationRequest = null;
			return Array.Empty<ExternalPdfAnnotation>();
		}
		bool newRequest = document != _lastExternalAnnotationRequest || document.ContentVersion != _lastExternalAnnotationVersion;
		if (newRequest)
		{
			_externalAnnotationReadCancel?.Cancel();
			_lastExternalAnnotationRequest = document;
			_lastExternalAnnotationVersion = document.ContentVersion;
		}
		if (document.LoadedExternalAnnotations is { } items)
			return items;
		if (newRequest)
		{
			var cancel = new CancellationTokenSource();
			_externalAnnotationReadCancel = cancel;
			_ = LoadExternalAnnotationsAsync(document, _lastExternalAnnotationVersion, cancel);
		}
		return Array.Empty<ExternalPdfAnnotation>();
	}

	private async Task LoadExternalAnnotationsAsync(PdfDocument document, int version, CancellationTokenSource cancel)
	{
		try
		{
			using (await PdfiumGate.EnterAsync(cancel.Token))
			{
				if (document.IsDisposed || document.ContentVersion != version)
					return;
				await Task.Run(() => document.ReadExternalAnnotations(cancel.Token), cancel.Token);
			}
			if (!_shutdownRequested && !cancel.IsCancellationRequested && _doc == document && document.ContentVersion == version)
			{
				RefreshAnnotationRows();
			}
		}
		catch (OperationCanceledException) when (cancel.IsCancellationRequested)
		{
		}
		catch (Exception error)
		{
			Logger.Exception("Read external annotations", error);
		}
		finally
		{
			if (ReferenceEquals(_externalAnnotationReadCancel, cancel))
				_externalAnnotationReadCancel = null;
			cancel.Dispose();
		}
	}

	private static string ExternalAnnotationKind(int subtype) => subtype switch
	{
		PdfiumNative.FPDF_ANNOT_TEXT => UiText.L("批注便笺"),
		PdfiumNative.FPDF_ANNOT_FREETEXT => ToolName("text"),
		PdfiumNative.FPDF_ANNOT_LINE => ToolName("line"),
		PdfiumNative.FPDF_ANNOT_SQUARE => ToolName("rect"),
		PdfiumNative.FPDF_ANNOT_CIRCLE => ToolName("ellipse"),
		PdfiumNative.FPDF_ANNOT_POLYGON => ToolName("polygon"),
		PdfiumNative.FPDF_ANNOT_POLYLINE => ToolName("polyline"),
		PdfiumNative.FPDF_ANNOT_HIGHLIGHT => ToolName("highlight"),
		PdfiumNative.FPDF_ANNOT_UNDERLINE => ToolName("underline"),
		PdfiumNative.FPDF_ANNOT_SQUIGGLY => ToolName("squiggly"),
		PdfiumNative.FPDF_ANNOT_STRIKEOUT => ToolName("strikeout"),
		PdfiumNative.FPDF_ANNOT_STAMP => ToolName("stamp"),
		PdfiumNative.FPDF_ANNOT_INK => ToolName("pen"),
		24 => UiText.L("水印"),
		_ => UiText.L("外部批注")
	};

	private static AnnoRow CreateExternalAnnotationRow(string key, ExternalPdfAnnotation annotation)
	{
		string kind = ExternalMarkupType(annotation);
		string name = string.IsNullOrWhiteSpace(annotation.Subject) ? kind : annotation.Subject;
		return new AnnoRow
		{
			Key = key,
			Page = annotation.Page,
			External = annotation,
			NameText = name,
			KindText = kind,
			AuthorText = annotation.Author,
			Created = annotation.Created,
			IssueText = annotation.Contents,
			Text = string.Join(" · ", new[] { name, annotation.Author, UiText.L("外部批注"), annotation.Contents }
				.Where(value => !string.IsNullOrWhiteSpace(value))),
			Locked = annotation.IsLocked,
			SwatchColor = annotation.Color
		};
	}

	private bool MatchesExternalAnnotationFilter(AnnoRow row)
	{
		string kind = (AnnoFilterKind.SelectedItem as AnnotationFilterChoice)?.Key ?? "all";
		if (kind is not ("all" or "annotation") ||
			AnnoFilterCategory.SelectedItem is AnnotationFilterChoice { Key.Length: > 0 } ||
			AnnoFilterUnit.SelectedItem is AnnotationFilterChoice { Key.Length: > 0 })
			return false;
		string search = AnnoFilterSearch.Text.Trim();
		return search.Length == 0 || row.Text.Contains(search, StringComparison.CurrentCultureIgnoreCase) ||
			row.KindText.Contains(search, StringComparison.CurrentCultureIgnoreCase);
	}

	private void LocateExternalAnnotation(ExternalPdfAnnotation annotation)
	{
		if (_doc is not { } doc || doc.LoadedExternalAnnotations?.Contains(annotation) != true &&
			!ReferenceEquals(ExternalPointerMarkup, annotation))
			return;
		if (annotation.Page != _page)
			GoToPage(annotation.Page);
		if (annotation.Page != _page || doc != _doc || annotation.Area.Width <= 0 && annotation.Area.Height <= 0)
			return;
		SelectAnnot(null);
		SetExternalPointerMarkup(doc, annotation);
		FitAnnotationArea(annotation.Area);
		DrawExternalPointerSelection();
	}

	private ExternalPdfAnnotation[] ExternalLockSelection(ExternalPdfAnnotation item, bool fromList)
	{
		if (!fromList)
			return [item];
		var rows = AnnoListPanel.SelectedItems.OfType<AnnoRow>().ToArray();
		return rows.Any(row => row.External == item) && rows.All(row => row.External is { IsReply: false })
			? rows.Select(row => row.External!).ToArray() : [item];
	}

	private ExternalPdfAnnotation[] ExternalDeleteRows()
	{
		var rows = AnnoListPanel.SelectedItems.OfType<AnnoRow>().ToArray();
		return rows.Any(r => r.External == null) ? [] : rows.Select(r => r.External!).ToArray();
	}

	private bool HandleExternalDeleteKey(Windows.System.VirtualKey key)
	{
		ExternalPdfAnnotation[] selection;
		if (ClipboardListFocus())
		{
			if (!AnnoListPanel.SelectedItems.OfType<AnnoRow>().Any(row => row.External != null)) return false;
			selection = ExternalDeleteRows();
		}
		else if (ExternalPointerMarkup is { } pointer && _selSpec == null)
			selection = [pointer];
		else return false;
		if (key == Windows.System.VirtualKey.Delete)
			RunWindowCommand(() => DeleteExternalSelectionAsync(selection));
		return true;
	}

	private async Task DeleteExternalSelectionAsync(ExternalPdfAnnotation[] selection)
	{
		if (!AnnotationOrderAvailable || _doc is not { } document) return;
		if (selection.Length == 0 || !document.CanDeleteExternalAnnotations(selection))
		{
			TxtStatus.Text = ExtractText("请仅选择未锁定且无关联的独立外部批注。", "Select only independent, unlocked external annotations.");
			return;
		}
		var session = _s;
		bool applied = await ApplyExternalAnnotationChangeAsync(document, selection, true,
			UiText.L("删除所选批注"), copy => copy.DeleteExternalAnnotations(selection), deletion: true);
		if (applied && session == _s)
			TxtStatus.Text = ExtractText($"已删除 {selection.Length} 条外部批注，可撤销。",
				$"Deleted {selection.Length} external annotations. You can undo this action.");
	}

	private void ClearDeletedSelection()
	{
		// Annotation slots shift on deletion. Never reselect the old index, including on redo.
		_externalAnnotationOrder = null;
		ClearExternalPointerSelection(keepListSelection: true);
		_annotationListCrossPageSelection = false;
		bool updating = _annoPanelUpdating;
		_annoPanelUpdating = true;
		try { AnnoListPanel?.SelectedItems.Clear(); }
		finally { _annoPanelUpdating = updating; }
	}

	private async Task<bool> ChangeExternalAnnotationLocksAsync(ExternalPdfAnnotation[] selection, bool locked, bool fromList)
	{
		if (!AnnotationOrderAvailable || _doc is not { CanChangeExternalAnnotationLocks: true } document ||
			selection.Length == 0 || selection.Any(item => item.IsReply))
			return false;
		selection = selection.Where(item => item.IsLocked != locked).Distinct().ToArray();
		if (selection.Length == 0)
			return false;
		var active = _s;
		bool applied = await ApplyExternalAnnotationChangeAsync(document, selection, fromList,
			locked ? UiText.L("锁定批注") : UiText.L("解锁批注"),
			copy => copy.SetExternalAnnotationLocks(selection, locked));
		if (applied && active == _s)
			TxtStatus.Text = locked ? UiText.LF($"已锁定 {selection.Length} 条批注，可撤销。")
				: UiText.LF($"已解锁 {selection.Length} 条批注，可撤销。");
		return applied;
	}

	private async Task ShowExternalAnnotationPropertiesAsync(ExternalPdfAnnotation item, Func<bool> current, bool fromList)
	{
		if (DialogHost.IsOpen || !current() || _doc is not { } document)
			return;
		bool editable = AnnotationOrderAvailable && document.CanChangeExternalAnnotationLocks && !item.IsReply && !item.IsLocked;
		(bool Stroke, bool Fill) colorOptions = default;
		if (editable)
		{
			using (await PdfiumGate.EnterAsync())
			{
				if (DialogHost.IsOpen || _doc != document || !current() || document.IsDisposed)
					return;
				colorOptions = document.ReadExternalAnnotationColorOptions(item);
			}
		}
		var subject = new TextBox
		{
			Name = "ExternalAnnotationSubject",
			Header = UiText.L("批注主题"),
			Text = item.Subject,
			IsReadOnly = !editable,
			MaxLength = ViewerPreferences.AnnotationAuthorMaximumLength
		};
		var note = new TextBox
		{
			Name = "ExternalAnnotationContents",
			Header = DraftText("问题描述", "Issue description"),
			Text = item.Contents,
			AcceptsReturn = true,
			TextWrapping = TextWrapping.Wrap,
			MaxHeight = 160,
			MaxLength = 16000,
			IsReadOnly = !editable || !item.CanEditContents
		};
		var details = new List<string>();
		AddDetail("批注类型", ExternalMarkupType(item));
		AddDetail("批注作者", item.Author);
		AddDetail("创建时间", item.Created?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
		AddDetail("修改时间", item.Modified?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
		if (!colorOptions.Stroke)
			AddDetail("线条颜色", ColorText(item.StrokeColor));
		if (!colorOptions.Fill)
			AddDetail("填充颜色", ColorText(item.FillColor));
		AddDetail("线宽", item.LineWidth?.ToString("0.##", CultureInfo.InvariantCulture) is { } width ? width + " pt" : null);
		AddDetail("线型", !string.IsNullOrWhiteSpace(item.StyledLineName) ? item.StyledLineName : item.LineStyle switch
		{
			PdfMarkupLineStyle.Solid => UiText.L("实线"),
			PdfMarkupLineStyle.Dashed => UiText.L("虚线"),
			PdfMarkupLineStyle.Cloudy => UiText.L("修订云线"),
			_ => null
		});
		AddDetail("不透明度", item.StrokeOpacity?.ToString("P0", CultureInfo.CurrentCulture));
		AddDetail("填充不透明度", item.FillOpacity?.ToString("P0", CultureInfo.CurrentCulture));
		var panel = new StackPanel { MinWidth = 360, Spacing = 12 };
		panel.Children.Add(new TextBlock { Text = string.Join("\n", details), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
		panel.Children.Add(subject);
		if (item.CanEditContents || !string.IsNullOrWhiteSpace(item.Contents))
			panel.Children.Add(note);
		TextBox? stroke = colorOptions.Stroke ? ColorField("ExternalAnnotationStroke", "线条颜色", item.StrokeColor) : null;
		TextBox? fill = colorOptions.Fill ? ColorField("ExternalAnnotationFill", "填充颜色", item.FillColor) : null;
		if (stroke != null || fill != null)
		{
			var fields = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
			if (stroke != null)
				fields.Children.Add(stroke);
			if (fill != null)
				fields.Children.Add(fill);
			panel.Children.Add(fields);
		}
		var dialog = new ContentDialog
		{
			Tag = "externalAnnotationProperties",
			Title = UiText.L("批注属性"),
			Content = new ScrollViewer { Content = panel, MaxHeight = 440 },
			PrimaryButtonText = editable ? UiText.L("确定") : "",
			CloseButtonText = UiText.L(editable ? "取消" : "关闭")
		};
		if (stroke != null)
			stroke.TextChanged += ValidateColors;
		if (fill != null)
			fill.TextChanged += ValidateColors;
		MovableDialog.Enable(dialog, UiText.L("批注属性"));
		LocalScrollDialog.Enable(dialog);
		if (await DialogHost.ShowAsync(dialog, RootGrid) != ContentDialogResult.Primary || !editable || !current())
			return;
		string value = subject.Text.Replace("\0", "").Trim();
		string? contents = item.CanEditContents ? note.Text.Replace("\0", "") : null;
		uint? newStroke = ChangedColor(stroke, item.StrokeColor);
		uint? newFill = ChangedColor(fill, item.FillColor);
		if (value == item.Subject && (contents == null || contents == item.Contents) && newStroke == null && newFill == null)
			return;
		var session = _s;
		if (await ApplyExternalAnnotationChangeAsync(document, [item], fromList, UiText.L("批注属性"),
			copy => copy.SetExternalAnnotationDetails(item, value, contents, newStroke, newFill)) && session == _s)
			TxtStatus.Text = UiText.L("批注属性已更新。");

		void ValidateColors(object sender, TextChangedEventArgs args) => dialog.IsPrimaryButtonEnabled =
			(stroke == null || ColorEditor.TryHex(stroke.Text, out _)) && (fill == null || ColorEditor.TryHex(fill.Text, out _));
		static uint? ChangedColor(TextBox? input, uint? oldColor) => input != null &&
			ColorEditor.TryHex(input.Text, out uint color) && oldColor != color ? color : null;
		static TextBox ColorField(string name, string label, uint? color) => new()
		{
			Name = name, Header = UiText.L(label), Text = ColorText(color) ?? "", PlaceholderText = "#RRGGBB",
			MinWidth = 116, MaxLength = 7
		};
		static string? ColorText(uint? color) => color.HasValue ? $"#{color.Value & 0xFFFFFF:X6}" : null;
		void AddDetail(string label, string? value)
		{
			if (!string.IsNullOrWhiteSpace(value))
				details.Add($"{UiText.L(label)}  {value}");
		}
	}

	private async Task<bool> ApplyExternalAnnotationChangeAsync(PdfDocument document, ExternalPdfAnnotation[] selection,
		bool fromList, string command, Action<PdfDocument> change, bool restorePointerSelection = false,
		Func<AnnotSpec?>? adoptedAnnotation = null, bool deletion = false)
	{
		if (!AnnotationOrderAvailable || _doc != document || !document.CanChangeExternalAnnotationLocks)
			return false;
		var session = _s;
		int version = document.ContentVersion;
		int initialPress = _externalPointerPress;
		_pageEditInFlight = true;
		try
		{
			DocumentHistoryFrame before;
			byte[] changed;
			using (await PdfiumGate.EnterAsync())
			{
				if (session != _s || document != _doc || document.IsDisposed || document.ContentVersion != version)
					return false;
				byte[] original = await Task.Run(() => SnapshotBytes(document)
					?? throw new IOException(UiText.L("无法建立撤销快照。")));
				before = CaptureDocumentHistoryFrame(session, original);
				changed = await Task.Run(() =>
				{
					using var copy = new PdfDocument(original, document.FilePath);
					change(copy);
					return SnapshotBytes(copy) ?? throw new IOException(UiText.L("无法保存批注属性。"));
				});
			}
			var after = before with { Pdf = changed };
			var adopted = adoptedAnnotation?.Invoke();
			if (adopted != null)
			{
				int page = selection.Single().Page;
				var pages = new Dictionary<int, (List<AnnotSpec> List, List<AnnotSpec> Members)>(before.Annotations);
				if (!pages.TryGetValue(page, out var entries)) entries = ([], []);
				if (entries.Members.Any(s => s.Id == adopted.Id))
					throw new IOException("Duplicate annotation identity.");
				pages[page] = (entries.List, [.. entries.Members, adopted]);
				after = after with { Annotations = pages, Values = session.HistoryValues.Capture(
					pages.ToDictionary(p => p.Key, p => p.Value.Members)) };
			}
			bool applied = false;
			await RestoreDocumentHistoryFrameAsync(session, after, document, version, () =>
			{
				applied = true;
				_externalAnnotationOrder = null;
				session.Undo.RegisterHeavyType(typeof(DocumentSnapshotCommand));
				session.Undo.Push(new DocumentSnapshotCommand(command,
					() => RestoreAsync(after), () => RestoreAsync(before)));
				SyncTabs();
			}, preserveCurrentPage: restorePointerSelection);
			if (applied)
				await RestoreSelectionAsync(document, restorePointerSelection ? selection.Single() : null, initialPress);
			if (applied && adopted != null && session == _s && initialPress == _externalPointerPress && selection[0].Page == _page)
			{
				SelectAnnot(adopted);
				ShowPointerAnnotationProperties();
			}
			return applied;
		}
		catch (Exception error)
		{
			Logger.Exception("External annotation properties", error);
			if (session == _s)
				TxtStatus.Text = deletion ? ExtractText("无法删除，批注可能已更改或受保护。", "Cannot delete. Annotations may have changed or be protected.")
					: UiText.L("批注属性修改失败。");
			return false;
		}
		finally
		{
			_pageEditInFlight = false;
		}

		async Task RestoreAsync(DocumentHistoryFrame frame)
		{
			var previous = session.Doc;
			var pointer = session == _s ? ExternalPointerMarkup : null;
			int press = _externalPointerPress;
			await RestoreDocumentHistoryFrameAsync(session, frame, preserveCurrentPage: restorePointerSelection);
			await RestoreSelectionAsync(previous, pointer, press);
		}

		async Task RestoreSelectionAsync(PdfDocument? previous, ExternalPdfAnnotation? pointer, int press)
		{
			if (deletion && session == _s) ClearDeletedSelection();
			if ((!fromList && !restorePointerSelection) || session != _s || _doc is not { IsDisposed: false } live)
				return;
			using (await PdfiumGate.EnterAsync())
			{
				if (session != _s || live != _doc || live.IsDisposed)
					return;
				await Task.Run(() => live.ReadExternalAnnotations());
			}
			if (_doc != live || session != _s)
				return;
			RefreshAnnotationRows();
			if (deletion)
			{
				ClearDeletedSelection();
				return;
			}
			if (restorePointerSelection)
			{
				if (_externalPointerPress != press)
					pointer = _externalPointerSelection is { } latest &&
						(latest.Document == previous || latest.Document == live) ? latest.Markup : null;
				if (_selSpec == null && pointer is { } original && original.Page == _page &&
					live.LoadedExternalAnnotations?.FirstOrDefault(item => item.Page == original.Page &&
						item.Index == original.Index && item.Subtype == original.Subtype) is { } moved)
					SetExternalPointerMarkup(live, moved);
				return;
			}
			var slots = selection.Select(item => (item.Page, item.Index)).ToHashSet();
			bool updating = _annoPanelUpdating;
			_annoPanelUpdating = true;
			try
			{
				foreach (var row in _annotationRows.Where(row => row.External is { } item && slots.Contains((item.Page, item.Index))))
					if (!AnnoListPanel.SelectedItems.Contains(row))
						AnnoListPanel.SelectedItems.Add(row);
			}
			finally
			{
				_annoPanelUpdating = updating;
			}
		}
	}
}
