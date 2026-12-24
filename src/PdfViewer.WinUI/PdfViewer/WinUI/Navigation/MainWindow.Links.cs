using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Localization;
using PdfViewer.Services.App;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;
using Windows.Foundation;
using Windows.System;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed record LinkClick(PdfDocument Document, int Page, int Version, uint Pointer, Point Start, PdfPoint Position);
	private sealed record LinkRow(PdfLinkAnnotation Link, string Label, string? IgnoreKey = null);
	private enum LinkCommand { Close, Add, Edit, Redraw, Delete, DeleteWatermark, Locate, Open }
	private LinkClick? _linkClick;
	private (PdfDocument Document, int Version, int Page, IReadOnlyList<PdfLinkAnnotation> Links)? _linkReadCache;
	private bool _linkWorkflow;

	private void InitializeLinkMenu()
	{
		MenuDocumentLinks.Items.Add(MenuItem(UiText.L("新建链接…"), () =>
			_ = ObserveReaderWorkAsync(RunLinkWorkflowAsync(create: true), "LINK-CREATE")));
		MenuDocumentLinks.Items.Add(MenuItem(UiText.L("管理链接…"), () =>
			_ = ObserveReaderWorkAsync(RunLinkWorkflowAsync(create: false), "LINK-MANAGE")));
	}

	private bool LinkEditAvailable => !_shutdownRequested && !_pageEditInFlight && !_historyRunning &&
		_restoreInFlight == 0 && !_saveRunning && !_saveRecoveryActive && !_eraseInFlight && !_flattenInFlight &&
		!_colorWorkflowRunning && !_documentOutputBusy && !_contentEditBusy && _contentTextEditor == null && !_overlayOn;

	private async Task RunLinkWorkflowAsync(bool create)
	{
		if (_linkWorkflow || DialogHost.IsOpen || _bookmarkPick != null || _doc is not { IsDisposed: false })
		{
			if (_doc == null)
			{
				TxtStatus.Text = UiText.L("请先打开 PDF，并结束当前操作。");
			}
			return;
		}
		TabSession session = _s;
		_linkWorkflow = true;
		try
		{
			if (create)
			{
				if (LinkEditAvailable && !SignedDocumentEditingBlocked())
				{
					await CreateLinkAsync(session);
				}
				return;
			}
			bool currentOnly = false;
			int? selectedPage = null;
			int? selectedIndex = null;
			while (session == _s && session.Doc is { IsDisposed: false } document)
			{
				var request = await ShowLinkManagerAsync(session, document, currentOnly, selectedPage, selectedIndex);
				currentOnly = request.CurrentOnly;
				PdfLinkAnnotation? link = request.Links.Count == 1 ? request.Links[0] : null;
				if (request.Command == LinkCommand.Close || session != _s || document != _doc)
				{
					break;
				}
				if (request.Command == LinkCommand.Locate && link != null)
				{
					await LocateLinkAsync(link);
					return;
				}
				if (request.Command == LinkCommand.Open && link != null)
				{
					await FollowLinkAsync(link.Target);
					return;
				}
				if (!LinkEditAvailable || SignedDocumentEditingBlocked())
				{
					break;
				}
				selectedPage = link?.Page;
				selectedIndex = link?.Index;
				switch (request.Command)
				{
					case LinkCommand.Add:
						await CreateLinkAsync(session);
						break;
					case LinkCommand.Edit when link is { IsAnnotation: true }:
						if (await ShowLinkEditorAsync(document, link.Target) is { } updated)
						{
							if (updated.Kind != link.Target.Kind || updated.Page != link.Target.Page ||
								!string.Equals(updated.Address, link.Target.Address, StringComparison.Ordinal))
							{
								await ChangeLinkAsync(session, document, link.Page, link.Index, null, updated, false);
							}
						}
						break;
					case LinkCommand.Redraw when link is { IsAnnotation: true }:
						if (await PickLinkAreaAsync(session, document, link.Page) is { } area)
						{
							await ChangeLinkAsync(session, document, link.Page, link.Index, area, null, false);
						}
						break;
					case LinkCommand.DeleteWatermark:
						if (await ShowLinkWatermarkRemovalAsync(session, document, request.Links[0].Target.Address!,
							request.WatermarkPages))
						{
							return;
						}
						break;
					case LinkCommand.Delete when request.Links.Count != 0:
						if (await ApplyLinkChangeAsync(session, document, UiText.LF($"删除 {request.Links.Count} 条链接注解"),
							bytes => PdfLinks.DeleteAnnotations(document, bytes, request.Links)))
						{
							selectedIndex = null;
						}
						break;
				}
			}
		}
		catch (Exception error)
		{
			TxtStatus.Text = UiText.L("链接操作失败，原文件已保留。");
			Logger.Warn("[LINK] " + error);
		}
		finally
		{
			_linkWorkflow = false;
		}
	}

	private async Task<(LinkCommand Command, IReadOnlyList<PdfLinkAnnotation> Links, bool CurrentOnly, int WatermarkPages)> ShowLinkManagerAsync(
		TabSession session, PdfDocument document, bool currentOnly, int? selectedPage, int? selectedIndex)
	{
		int page = _page;
		int version = document.ContentVersion;
		bool editable = LinkEditAvailable && !document.HasSignatures;
		TextLinkIgnoreStore? ignoreStore = GetTextLinkIgnoreStore(session);
		var filter = new CheckBox { Name = "PdfLinkCurrentOnly", Content = UiText.L("仅显示当前页"), IsChecked = currentOnly };
		var showIgnored = new CheckBox { Name = "PdfLinkShowIgnored", Content = UiText.L("显示已忽略网址") };
		var selectAll = new Button { Name = "PdfLinkSelectAll", Content = UiText.L("全选") };
		var filters = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
		filters.Children.Add(filter);
		filters.Children.Add(showIgnored);
		filters.Children.Add(selectAll);
		var rows = new ListView
		{
			Name = "PdfLinkList",
			SelectionMode = ListViewSelectionMode.Extended,
			DisplayMemberPath = nameof(LinkRow.Label),
			Height = Math.Clamp(DialogHost.ComputeMaxHeight(RootGrid.XamlRoot) * 0.52, 150, 430)
		};
		var summary = new TextBlock { Text = UiText.L("正在读取链接…"), TextWrapping = TextWrapping.Wrap };
		var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
		var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
		var body = new StackPanel { Spacing = 8, MinWidth = 465 };
		var dialog = new ContentDialog { Content = body, CloseButtonText = UiText.L("关闭") };
		MovableDialog.Enable(dialog, UiText.L("管理 PDF 链接"));
		body.Children.Add(filters);
		body.Children.Add(summary);
		body.Children.Add(rows);
		body.Children.Add(options);
		body.Children.Add(actions);
		using var cancel = new CancellationTokenSource();
		var all = new List<LinkRow>();
		IReadOnlyList<PdfLinkAnnotation> chosen = Array.Empty<PdfLinkAnnotation>();
		var ignored = new HashSet<string>();
		bool loaded = false;
		bool savingPreferences = false;
		LinkCommand command = LinkCommand.Close;
		int watermarkPages = 0;

		Button add = ButtonFor(options, "新建链接", "PdfLinkAdd", LinkCommand.Add);
		Button edit = ButtonFor(options, "编辑目标", "PdfLinkEdit", LinkCommand.Edit);
		Button redraw = ButtonFor(options, "重选区域", "PdfLinkRedraw", LinkCommand.Redraw);
		Button delete = ButtonFor(options, "删除所选链接", "PdfLinkDelete", LinkCommand.Delete);
		ToolTipService.SetToolTip(delete, UiText.L("可删除链接注解，或选择同一网址的透明记录并另存副本。"));
		var ignore = new Button { Name = "PdfLinkIgnore", Content = UiText.L("忽略所选文字网址") };
		var restore = new Button { Name = "PdfLinkRestoreIgnored", Content = UiText.L("恢复所选网址") };
		actions.Children.Add(ignore);
		actions.Children.Add(restore);
		Button locate = ButtonFor(actions, "定位原链接", "PdfLinkLocate", LinkCommand.Locate);
		Button open = ButtonFor(actions, "打开链接目标", "PdfLinkOpen", LinkCommand.Open);
		UpdateButtons();
		rows.SelectionChanged += (_, _) => UpdateButtons();
		filter.Checked += (_, _) => RefreshRows();
		filter.Unchecked += (_, _) => RefreshRows();
		showIgnored.Checked += (_, _) => RefreshRows(autoSelect: false);
		showIgnored.Unchecked += (_, _) => RefreshRows(autoSelect: false);
		selectAll.Click += (_, _) => rows.SelectAll();
		ignore.Click += (_, _) => _ = ChangeIgnoredAsync(true);
		restore.Click += (_, _) => _ = ChangeIgnoredAsync(false);
		dialog.Opened += (_, _) => _ = LoadAsync();
		await DialogHost.ShowAsync(dialog, RootGrid);
		cancel.Cancel();
		return (command, chosen, filter.IsChecked == true, watermarkPages);

		Button ButtonFor(StackPanel row, string label, string name, LinkCommand action)
		{
			var button = new Button { Name = name, Content = UiText.L(label) };
			button.Click += (_, _) =>
			{
				var selection = SelectedLinks();
				LinkCommand requested = action;
				if (requested == LinkCommand.Delete)
				{
					requested = DeleteCommand(selection);
					if (requested == LinkCommand.Close)
					{
						return;
					}
					if (requested == LinkCommand.DeleteWatermark)
					{
						string address = selection[0].Target.Address!;
						watermarkPages = all.Where(item => IsInvisibleLinkText(item.Link) &&
							item.Link.Target.Address == address).Select(item => item.Link.Page).Distinct().Count();
					}
				}
				chosen = requested == LinkCommand.Delete ? selection.Where(link => link.IsAnnotation).ToArray() : selection;
				command = requested;
				dialog.Hide();
			};
			row.Children.Add(button);
			return button;
		}

		PdfLinkAnnotation[] SelectedLinks() => rows.SelectedItems.OfType<LinkRow>().Select(item => item.Link).ToArray();

		void UpdateButtons()
		{
			var selection = rows.SelectedItems.OfType<LinkRow>();
			LinkRow? item = rows.SelectedItems.Count == 1 ? rows.SelectedItem as LinkRow : null;
			PdfLinkAnnotation? link = item?.Link;
			add.IsEnabled = !savingPreferences && editable;
			edit.IsEnabled = redraw.IsEnabled = !savingPreferences && editable && link is { IsAnnotation: true };
			delete.IsEnabled = !savingPreferences && editable && DeleteCommand(SelectedLinks()) != LinkCommand.Close;
			locate.IsEnabled = !savingPreferences && link != null && link.Area.Width > 0 && link.Area.Height > 0;
			open.IsEnabled = !savingPreferences && link != null && !IsIgnored(item!) && CanFollowLink(link.Target);
			ignore.IsEnabled = !savingPreferences && ignoreStore != null &&
				selection.Any(row => row.IgnoreKey != null && !IsIgnored(row));
			restore.IsEnabled = !savingPreferences && selection.Any(IsIgnored);
			restore.Visibility = showIgnored.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
			selectAll.IsEnabled = !savingPreferences && rows.Items.Count != 0;
			rows.IsEnabled = filter.IsEnabled = !savingPreferences;
			showIgnored.IsEnabled = !savingPreferences && loaded && ignored.Count != 0;
		}

		bool IsIgnored(LinkRow row) => row.IgnoreKey is { } key && ignored.Contains(key);

		void RefreshRows(bool autoSelect = true)
		{
			if (!loaded)
			{
				return;
			}
			var show = all.Where(row => (filter.IsChecked != true || row.Link.Page == page) &&
				(showIgnored.IsChecked == true || !IsIgnored(row)))
				.Select(row => IsIgnored(row) ? row with { Label = UiText.LF($"已忽略 · {row.Label}") } : row).ToArray();
			var prior = rows.SelectedItems.OfType<LinkRow>().Select(row => row.Link).ToHashSet();
			rows.ItemsSource = show;
			foreach (LinkRow row in show.Where(row => prior.Contains(row.Link)))
			{
				rows.SelectedItems.Add(row);
			}
			if (autoSelect && rows.SelectedItems.Count == 0)
			{
				rows.SelectedItem = show.FirstOrDefault(row =>
					(row.Link.Page == selectedPage && row.Link.Index == selectedIndex)) ?? show.FirstOrDefault();
			}
			summary.Text = show.Length == 0 ? UiText.L("未发现链接或文字网址。") : UiText.LF($"共 {show.Length} 个链接");
			UpdateButtons();
		}

		async Task ChangeIgnoredAsync(bool hide)
		{
			string[] keys = rows.SelectedItems.OfType<LinkRow>()
				.Where(row => row.IgnoreKey != null && IsIgnored(row) != hide).Select(row => row.IgnoreKey!).ToArray();
			if (savingPreferences || ignoreStore == null || keys.Length == 0)
			{
				return;
			}

			savingPreferences = true;
			UpdateButtons();
			try
			{
				ignored = await Task.Run(() => ignoreStore.Update(keys, hide));
				if (!cancel.IsCancellationRequested)
				{
					if (ignored.Count == 0)
					{
						showIgnored.IsChecked = false;
					}
					RefreshRows(autoSelect: false);
					summary.Text = hide ? UiText.LF($"已在 LYPDF 忽略 {keys.Length} 条文字网址。") :
						UiText.LF($"已恢复 {keys.Length} 条文字网址。");
				}
			}
			catch (Exception error)
			{
				if (!cancel.IsCancellationRequested)
				{
					summary.Text = UiText.L("无法保存文字网址的忽略设置。");
				}
				Logger.Warn("[LINK-IGNORE] " + error);
			}
			finally
			{
				savingPreferences = false;
				if (!cancel.IsCancellationRequested)
				{
					UpdateButtons();
				}
			}
		}

		async Task LoadAsync()
		{
			CancellationToken token = cancel.Token;
			var coverage = new PdfTextUrlWatermark.CoveredLookup(document);
			try
			{
				if (ignoreStore != null)
				{
					try { ignored = await Task.Run(ignoreStore.Load, token); }
					catch (Exception error) when (error is not OperationCanceledException)
					{
						Logger.Warn("[LINK-IGNORE-LOAD] " + error);
					}
				}
				for (int index = 0; index < document.PageCount; index++)
				{
					token.ThrowIfCancellationRequested();
					IReadOnlyList<PdfLinkAnnotation> links;
					using (await PdfiumGate.EnterAsync(token))
					{
						if (!LinkDocumentCurrent(session, document, version))
						{
							return;
						}
						int reading = index;
						links = await Task.Run(() => coverage.ReadLinks(reading, token), token);
					}
					all.AddRange(links.Select(link => new LinkRow(link, LinkRowLabel(link),
						link.IsAnnotation ? null : TextLinkIgnoreStore.Key(link))));
					if (!token.IsCancellationRequested && (index + 1) % 16 == 0)
					{
						summary.Text = UiText.LF($"正在读取链接… {index + 1}/{document.PageCount}");
					}
				}
				if (!token.IsCancellationRequested)
				{
					loaded = true;
					RefreshRows();
				}
			}
			catch (OperationCanceledException)
			{
			}
			catch (Exception error)
			{
				if (!token.IsCancellationRequested)
				{
					summary.Text = UiText.L("无法读取 PDF 链接。");
				}
				Logger.Warn("[LINK-LIST] " + error);
			}
		}
	}

	private static bool IsInvisibleLinkText(PdfLinkAnnotation link) =>
		!link.IsAnnotation && !link.Visible && link.Target.Kind == PdfLinkKind.Uri;

	private static LinkCommand DeleteCommand(IReadOnlyList<PdfLinkAnnotation> selection)
	{
		if (selection.Count == 0)
		{
			return LinkCommand.Close;
		}
		if (selection.Any(link => link.IsAnnotation) && !selection.Any(IsInvisibleLinkText))
		{
			return LinkCommand.Delete;
		}
		string? address = selection[0].Target.Address;
		return PdfTextUrlWatermark.TryAddress(address, out _) &&
			selection.All(link => IsInvisibleLinkText(link) && link.Target.Address == address)
			? LinkCommand.DeleteWatermark : LinkCommand.Close;
	}

	private static TextLinkIgnoreStore? GetTextLinkIgnoreStore(TabSession session)
	{
		if (string.IsNullOrEmpty(session.FilePath))
		{
			return null;
		}
		string? testDirectory = Environment.GetEnvironmentVariable("LYPDF_LINKS_PROBE") == "1"
			? Environment.GetEnvironmentVariable("LYPDF_DOCUMENT_COMMANDS_FIXTURES") : null;
		return new(session.FilePath, string.IsNullOrEmpty(testDirectory) ? null :
			System.IO.Path.Combine(testDirectory, "ignored-text-links"));
	}

	private static string LinkRowLabel(PdfLinkAnnotation link)
	{
		var target = link.Target;
		string label = target.Kind switch
		{
			PdfLinkKind.Page => UiText.LF($"跳转至第 {target.Page + 1} 页"),
			PdfLinkKind.Uri => target.Address ?? UiText.L("无效链接目标"),
			_ => string.Join("  ", new[] { target.ActionType ?? UiText.L("其他 PDF 动作"), target.Address }
				.Where(value => !string.IsNullOrWhiteSpace(value)))
		};
		var safeLabel = new string(label.Select(c => char.IsControl(c) ? ' ' : c).ToArray());
		if (!link.IsAnnotation)
		{
			safeLabel = link.Visible ? UiText.LF($"文字网址 · {safeLabel}") : UiText.LF($"不可见文字网址 · {safeLabel}");
		}
		return UiText.LF($"第 {link.Page + 1} 页  ·  {safeLabel}");
	}

	private async Task CreateLinkAsync(TabSession session)
	{
		PdfDocument document = _doc;
		int page = _page;
		if (await PickLinkAreaAsync(session, document, page) is { } area &&
			await ShowLinkEditorAsync(document, null) is { } target)
		{
			await ChangeLinkAsync(session, document, page, null, area, target, false);
		}
	}

	private async Task<PdfRect?> PickLinkAreaAsync(TabSession session, PdfDocument document, int page)
	{
		int version = document.ContentVersion;
		if (!LinkDocumentCurrent(session, document, version) || _bookmarkPick != null)
		{
			return null;
		}
		FinishDrawingAndSelect();
		ExitContentEditing();
		GoToPage(page);
		if (_page != page)
		{
			return null;
		}

		bool hold = _bookmarkViewportHold;
		_bookmarkViewportHold = true;
		_bookmarkPickSession = session;
		_bookmarkPickDocument = document;
		_bookmarkPickPage = page;
		_bookmarkPickVersion = version;
		var pick = new TaskCompletionSource<PdfRect?>(TaskCreationOptions.RunContinuationsAsynchronously);
		_bookmarkPick = pick;
		UpdatePageCursor();
		TxtStatus.Text = UiText.L("框选链接区域。按 Esc 取消。");
		try
		{
			PdfRect? area = await pick.Task;
			return LinkDocumentCurrent(session, document, version) && _page == page ? area : null;
		}
		finally
		{
			_bookmarkViewportHold = hold;
			BookmarkRegionLayer.Children.Clear();
			UpdatePageCursor();
		}
	}

	private async Task<PdfLinkTarget?> ShowLinkEditorAsync(PdfDocument document, PdfLinkTarget? existing)
	{
		var kind = new ComboBox
		{
			Header = UiText.L("链接目标类型"),
			HorizontalAlignment = HorizontalAlignment.Stretch,
			ItemsSource = new[] { UiText.L("本文件页面"), UiText.L("网页或电子邮件") },
			SelectedIndex = existing?.Kind == PdfLinkKind.Uri ? 1 : 0
		};
		var page = new TextBox
		{
			Name = "PdfLinkTargetPage",
			Header = UiText.LF($"目标页码（1–{document.PageCount}）"),
			Text = ((existing?.Page >= 0 ? existing.Page : _page) + 1).ToString(CultureInfo.CurrentCulture)
		};
		var address = new TextBox
		{
			Name = "PdfLinkTargetUri",
			Header = UiText.L("链接地址"),
			PlaceholderText = "https://example.com",
			Text = existing?.Kind == PdfLinkKind.Uri ? existing.Address ?? "" : ""
		};
		var error = DialogTheme.Load<TextBlock>(
			"<TextBlock xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TextWrapping='Wrap' Foreground='{ThemeResource DangerFg}' />", RootGrid);
		var content = new StackPanel { Spacing = 10, MinWidth = 370 };
		foreach (UIElement item in new UIElement[] { kind, page, address, error })
		{
			content.Children.Add(item);
		}
		var dialog = new ContentDialog
		{
			Content = content,
			PrimaryButtonText = UiText.L("确定"),
			CloseButtonText = UiText.L("取消"),
			DefaultButton = ContentDialogButton.Primary
		};
		MovableDialog.Enable(dialog, UiText.L(existing == null ? "新建链接" : "编辑链接目标"));
		kind.SelectionChanged += (_, _) => UpdateFields();
		UpdateFields();
		PdfLinkTarget? result = null;
		dialog.PrimaryButtonClick += (_, args) =>
		{
			if (kind.SelectedIndex == 0 && int.TryParse(page.Text, out int target) && target >= 1 && target <= document.PageCount)
			{
				result = new PdfLinkTarget(PdfLinkKind.Page, target - 1);
			}
			else if (kind.SelectedIndex == 1 && PdfLinks.TryUri(address.Text, out Uri? uri))
			{
				result = new PdfLinkTarget(PdfLinkKind.Uri, Address: uri!.AbsoluteUri);
			}
			else
			{
				args.Cancel = true;
				error.Text = kind.SelectedIndex == 0 ? UiText.L("请输入有效的目标页码。") :
					UiText.L("请输入有效的 http、https 或 mailto 地址。");
			}
		};
		return await DialogHost.ShowAsync(dialog, RootGrid) == ContentDialogResult.Primary ? result : null;

		void UpdateFields()
		{
			page.Visibility = kind.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
			address.Visibility = kind.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
			error.Text = "";
		}
	}

	private bool LinkDocumentCurrent(TabSession session, PdfDocument doc, int version) =>
		!_shutdownRequested && session == _s && doc == _doc && !doc.IsDisposed && doc.ContentVersion == version;

	private Task<bool> ChangeLinkAsync(TabSession session, PdfDocument document, int page, int? index,
		PdfRect? area, PdfLinkTarget? target, bool delete)
	{
		string description = delete ? UiText.L("删除链接") : index.HasValue ? UiText.L("修改链接") : UiText.L("新建链接");
		return ApplyLinkChangeAsync(session, document, description,
			bytes => PdfLinks.Change(document, bytes, page, index, area, target, delete));
	}

	private async Task<bool> ApplyLinkChangeAsync(TabSession session, PdfDocument document, string description,
		Func<byte[], byte[]> apply)
	{
		int version = document.ContentVersion;
		if (!LinkDocumentCurrent(session, document, version) || !LinkEditAvailable || SignedDocumentEditingBlocked())
		{
			return false;
		}
		_pageEditInFlight = true;
		try
		{
			DocumentHistoryFrame before;
			byte[] changed;
			using (await PdfiumGate.EnterAsync())
			{
				if (!LinkDocumentCurrent(session, document, version))
				{
					return false;
				}
				byte[] original = await Task.Run(() => SnapshotBytes(document)
					?? throw new IOException("Could not save a link edit snapshot."));
				before = CaptureDocumentHistoryFrame(session, original);
				changed = await Task.Run(() => apply(original));
			}
			DocumentHistoryFrame after = before with { Pdf = changed };
			await RestoreDocumentHistoryFrameAsync(session, after, document, version, () =>
			{
				session.Undo.RegisterHeavyType(typeof(ContentEditSnapshotCommand));
				session.Undo.Push(new ContentEditSnapshotCommand(description,
					() => RestoreDocumentHistoryFrameAsync(session, after),
					() => RestoreDocumentHistoryFrameAsync(session, before)));
				SyncTabs();
			});
			TxtStatus.Text = UiText.LF($"已{description}，可撤销，保存后写入 PDF。");
			return true;
		}
		catch (Exception error)
		{
			TxtStatus.Text = UiText.L("链接操作失败，原文件已保留。");
			Logger.Warn("[LINK-EDIT] " + error);
			return false;
		}
		finally
		{
			_pageEditInFlight = false;
		}
	}

	private async Task LocateLinkAsync(PdfLinkAnnotation link)
	{
		GoToPage(link.Page);
		if (_page != link.Page || link.Area.Width <= 0 || link.Area.Height <= 0)
		{
			return;
		}
		PdfDocument owner = _doc;
		var frame = DialogTheme.Load<Microsoft.UI.Xaml.Shapes.Rectangle>(
			"<Rectangle xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Stroke='{ThemeResource Accent}' StrokeThickness='2' StrokeDashArray='3,2' IsHitTestVisible='False' />", RootGrid);
		RootGrid.UpdateLayout();
		frame.Width = ViewportZoomMath.PtToDip(link.Area.Width);
		frame.Height = ViewportZoomMath.PtToDip(link.Area.Height);
		frame.StrokeThickness = 2 / Math.Max(0.01, _zoom);
		double left = ViewportZoomMath.PtToDip(link.Area.X);
		double top = ViewportZoomMath.PtToDip(link.Area.Y);
		Canvas.SetLeft(frame, left);
		Canvas.SetTop(frame, top);
		BookmarkRegionLayer.Children.Add(frame);
		Point center = BookmarkRegionLayer.TransformToVisual(WorkspaceHost)
			.TransformPoint(new Point(left + frame.Width / 2, top + frame.Height / 2));
		Scroller.ChangeView(Math.Max(0, center.X - Scroller.ViewportWidth / 2),
			Math.Max(0, center.Y - Scroller.ViewportHeight / 2), null, disableAnimation: true);
		await Task.Delay(TimeSpan.FromSeconds(3));
		if (_doc == owner)
		{
			BookmarkRegionLayer.Children.Remove(frame);
		}
	}

	private bool ReadingLinkEnabled => _doc is { IsDisposed: false } && !_shutdownRequested && !_linkWorkflow &&
		!DialogHost.IsOpen && !_overlayOn && !_contentEditOn && _annotTool == null && !_formatPainterActive &&
		!_spacePan && _bookmarkPick == null && _imageLeaderSource == null && !_pageEditInFlight;

	private void RememberReadingLinkPress(PointerRoutedEventArgs e)
	{
		_linkClick = null;
		if (!ReadingLinkEnabled || e.KeyModifiers != VirtualKeyModifiers.None)
		{
			return;
		}
		Point content = e.GetCurrentPoint(ContentHost).Position;
		if (!InContentBox(content) || HitTestAnnot(content) != null)
		{
			return;
		}
		(double x, double y) = ToPagePt(content);
		if (double.IsFinite(x) && double.IsFinite(y) && x >= 0 && y >= 0)
		{
			_linkClick = new LinkClick(_doc, _page, _doc.ContentVersion, e.Pointer.PointerId,
				e.GetCurrentPoint(Scroller).Position, new PdfPoint(x, y));
		}
	}

	private void UpdateReadingLinkPress(PointerRoutedEventArgs e)
	{
		if (_linkClick is { } click && click.Pointer == e.Pointer.PointerId &&
			Dist(click.Start, e.GetCurrentPoint(Scroller).Position) > 4)
		{
			_linkClick = null;
		}
	}

	private void ReleaseReadingLinkPress(PointerRoutedEventArgs e)
	{
		UpdateReadingLinkPress(e);
		var click = _linkClick;
		_linkClick = null;
		var point = e.GetCurrentPoint(Scroller);
		if (click != null && click.Pointer == e.Pointer.PointerId && ReadingLinkEnabled &&
			!point.Properties.IsLeftButtonPressed && !point.Properties.IsMiddleButtonPressed &&
			e.KeyModifiers == VirtualKeyModifiers.None)
		{
			_ = ObserveReaderWorkAsync(FollowReadingLinkAsync(click), "LINK-FOLLOW");
		}
	}

	private async Task FollowReadingLinkAsync(LinkClick click)
	{
		TabSession session = _s;
		var link = await ReadLinkAtAsync(session, click.Document, click.Page, click.Version, click.Position);
		if (link != null && ReadingLinkEnabled && LinkDocumentCurrent(session, click.Document, click.Version) && _page == click.Page)
		{
			await FollowLinkAsync(link.Target);
		}
	}

	private async Task<PdfLinkAnnotation?> ReadLinkAtAsync(TabSession session, PdfDocument document, int page, int version, PdfPoint point)
	{
		bool Current() => LinkDocumentCurrent(session, document, version) && _page == page;
		if (!Current())
		{
			return null;
		}
		var key = (document, version, page);
		if (_linkReadCache is not { } cached || (cached.Document, cached.Version, cached.Page) != key)
		{
			using (await PdfiumGate.EnterAsync())
			{
				if (!Current())
				{
					return null;
				}
				var links = await Task.Run(() => PdfLinks.ReadPageWithText(document, page));
				cached = (document, version, page, links);
				if (Current())
				{
					_linkReadCache = cached;
				}
			}
		}
		if (!Current())
		{
			return null;
		}
		var annotation = cached.Links.LastOrDefault(item => item.IsAnnotation && item.Contains(point));
		if (annotation != null)
		{
			return annotation;
		}
		var inferred = cached.Links.Where(item => !item.IsAnnotation && item.Contains(point)).ToArray();
		if (inferred.Length == 0)
		{
			return null;
		}
		var ignoreStore = GetTextLinkIgnoreStore(session);
		if (ignoreStore == null)
		{
			return inferred[^1];
		}
		try
		{
			var ignored = await Task.Run(ignoreStore.Load);
			return Current() ? inferred.LastOrDefault(item => !ignored.Contains(TextLinkIgnoreStore.Key(item))) : null;
		}
		catch (Exception error)
		{
			Logger.Warn("[LINK-IGNORE-HIT] " + error);
			return null;
		}
	}

	private async Task<bool> ShowLinkContextMenuAsync(Point content, Point position)
	{
		if (!ReadingLinkEnabled || !InContentBox(content))
		{
			return false;
		}
		TabSession session = _s;
		PdfDocument document = _doc;
		int page = _page;
		int version = document.ContentVersion;
		(double x, double y) = ToPagePt(content);
		if (!double.IsFinite(x) || !double.IsFinite(y))
		{
			return false;
		}
		try
		{
			if (await ReadLinkAtAsync(session, document, page, version, new PdfPoint(x, y)) is not { } link ||
				!ReadingLinkEnabled || _page != page || !LinkDocumentCurrent(session, document, version))
			{
				return false;
			}
			ClearEmbeddedImageSelection();
			_ctxMenu = CreateLinkContextMenu(session, document, version, link);
			_ctxMenu.ShowAt(Scroller, new FlyoutShowOptions { Position = position });
			return true;
		}
		catch (Exception error)
		{
			Logger.Warn("[LINK-CONTEXT] " + error);
			return false;
		}
	}

	private MenuFlyout CreateLinkContextMenu(TabSession session, PdfDocument document, int version, PdfLinkAnnotation link)
	{
		var menu = new MenuFlyout();
		menu.Items.Add(MenuItem(UiText.L("打开链接目标"), () =>
		{
			if (LinkDocumentCurrent(session, document, version))
			{
				_ = ObserveReaderWorkAsync(FollowLinkAsync(link.Target), "LINK-CONTEXT-OPEN");
			}
		}, CanFollowLink(link.Target)));
		if (link.IsAnnotation)
		{
			menu.Items.Add(MenuItem(UiText.L("删除链接"), () =>
			{
				if (LinkDocumentCurrent(session, document, version))
				{
					_ = ObserveReaderWorkAsync(ChangeLinkAsync(session, document, link.Page, link.Index, null, null, true),
						"LINK-CONTEXT-DELETE");
				}
			}, LinkEditAvailable && !document.HasSignatures));
		}
		menu.Items.Add(MenuItem(UiText.L("管理链接…"), () =>
		{
			if (LinkDocumentCurrent(session, document, version))
			{
				_ = ObserveReaderWorkAsync(RunLinkWorkflowAsync(create: false), "LINK-CONTEXT-MANAGE");
			}
		}));
		return menu;
	}

	private static bool CanFollowLink(PdfLinkTarget target) =>
		target.Kind == PdfLinkKind.Page || (target.Kind == PdfLinkKind.Uri && PdfLinks.TryUri(target.Address, out _));

	private async Task FollowLinkAsync(PdfLinkTarget target)
	{
		if (target.Kind == PdfLinkKind.Page)
		{
			await NavigateBookmarkAsync(BmItem.FromOutline(new OutlineItem
			{
				Title = UiText.L("PDF 链接"),
				Page = target.Page,
				Destination = target.Destination
			}));
		}
		else if (target.Kind == PdfLinkKind.Uri && PdfLinks.TryUri(target.Address, out Uri? uri))
		{
			if (!await Launcher.LaunchUriAsync(uri!))
			{
				TxtStatus.Text = UiText.L("系统无法打开链接。");
			}
		}
		else
		{
			TxtStatus.Text = UiText.L("此链接动作无法在阅读器中打开。");
		}
	}
}
