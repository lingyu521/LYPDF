// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;
using Windows.ApplicationModel.DataTransfer;
using WinRT.Interop;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task ShowFlattenAsync(FlattenScope scope)
	{
		if (CannotStartFlatten || DialogHost.IsOpen ||
			(scope != FlattenScope.Batch && (_doc == null || SignedDocumentEditingBlocked()))) return;
		_flattenInFlight = true;
		try
		{
			FinishInlineText();
			var panel = new FlattenPanel(this, scope);
			await panel.ShowAsync();
		}
		catch (Exception error)
		{
			Logger.Warn("[Flatten] " + error);
			TxtStatus.Text = error.Message;
		}
		finally { _flattenInFlight = false; }
	}

	// Public properties support WinUI's virtualized runtime data template.
	public sealed record FlattenPreviewLine(string File, string Page, string Type, string Author, string Outcome, string Help);

	private sealed class FlattenPanel
	{
		private readonly MainWindow _owner;
		private readonly FlattenScope _scope;
		private readonly int _page;
		private readonly string _mine;
		private bool _narrow;
		internal readonly ContentDialog _dialog;
		private readonly FlatFilter _kinds, _authors;
		private readonly Grid _form = FlatGrid(-1);
		private readonly Grid _workspace = FlatGrid(-1, -1);
		private readonly Grid _documents = FlatGrid(-1);
		private readonly Grid _tabs = FlatGrid(-1, -1, -1);
		private readonly List<Microsoft.UI.Xaml.Controls.Primitives.ToggleButton> _switches = [];
		private readonly StackPanel _files = new() { Spacing = 2, Padding = new Thickness(8,2,24,2) };
		private readonly ScrollViewer _fileScroll = new() { Tag = "flatFiles", HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
			HorizontalContentAlignment = HorizontalAlignment.Stretch };
		private readonly ScrollViewer _host = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalContentAlignment = HorizontalAlignment.Stretch,
			VerticalContentAlignment = VerticalAlignment.Stretch };
		private readonly StackPanel _result = new() { Spacing = 6, Padding = new Thickness(0,0,24,0) };
		private readonly ScrollViewer _report = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Visibility = Visibility.Collapsed };
		private readonly TextBlock _summary = FlatLabel("", true);
		private readonly TextBlock _notice = Caption("");
		private readonly TextBlock _status = Caption("");
		private readonly TextBlock _output = FlatLabel("");
		private readonly TextBlock _fileCount = FlatLabel("", true);
		private readonly StackPanel _drop = new();
		private readonly TextBlock _filename = FlatLabel("");
		private readonly TextBlock _scopeLabel = FlatLabel("", true);
		private readonly RadioButton _copy = SaveOption(FlatText("另存完整副本", "Save a full copy"));
		private readonly RadioButton _original = SaveOption(FlatText("保存到原文件", "Save to original"));
		private readonly CheckBox _recursive = FlatCheck(FlatText("含子文件夹", "Subfolders"), false);
		private readonly Grid _preview = new() { Visibility = Visibility.Collapsed };
		private readonly Button _details;
		private Button? _clearFiles, _reset;
		private Grid? _head;
		private int _section;
		private bool _compact;
		private bool Reviewing => _preview.Visibility == Visibility.Visible;
		internal readonly List<Row> _rows = [];
		private readonly ProgressBar _progress = new() { IsIndeterminate = true, Visibility = Visibility.Collapsed };
		private CancellationTokenSource? _operation;
		private bool _finished;
		private string? _folder;
		private bool Batch => _scope == FlattenScope.Batch;
		private bool Copy => Batch || _copy.IsChecked == true;
		private bool Busy => _operation != null;

		internal sealed class Row(string path, FlattenFile? file, string range, string? error = null)
		{
			internal readonly string Path = path;
			internal readonly FlattenFile? File = file;
			internal readonly string? Error = error;
			internal string Range = range;
			internal TextBox? RangeInput;
			internal Grid? View;
			internal CheckBox? Active;
			internal TextBlock? Source;
			internal Button? Remove;
			internal bool Enabled = file != null;
			internal bool Invalid;
			internal HashSet<int> Pages = [];
			internal FlattenSelection Plan = FlattenSelection.Empty;
			internal ImmutableArray<FlattenItem> Selected => Plan.Selected;
			internal bool InScope => Enabled && !Invalid && File != null;
			internal string? Output;
			internal readonly TextBlock Status = Caption("");
		}

		private static TextBlock Caption(string text) => new() { Text = text, FontSize = UiTypography.Compact, TextWrapping = TextWrapping.Wrap };
		private static StackPanel Line(params UIElement[] children)
		{
			var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
			foreach (var item in children) line.Children.Add(item);
			return line;
		}

		private static RadioButton SaveOption(string label) => new() { Content = label,
			FontSize = UiTypography.Compact, MinWidth = 0, MinHeight = 28, GroupName = "FlattenSave" };

		public FlattenPanel(MainWindow owner, FlattenScope scope)
		{
			_owner = owner;
			_scope = scope;
			_page = owner._page;
			_mine = AnnotationFlattenPlan.Author(owner._viewerPreferences.EffectiveAnnotationAuthor);
			_dialog = new ContentDialog
			{
				Title = (scope switch { FlattenScope.Page => FlatText("扁平化当前页", "Flatten current page"), FlattenScope.Document => FlatText("扁平化当前文档", "Flatten current document"),
					_ => FlatText("扁平化自定义文档", "Flatten selected documents") }).TrimEnd('…'),
				Tag = "flatten" + scope, DefaultButton = ContentDialogButton.None,
				PrimaryButtonStyle = (Style)Application.Current.Resources["AccentButtonStyle"],
				CloseButtonText = UiText.L("取消"), IsPrimaryButtonEnabled = false
			};
			_kinds = new(owner, false, _mine, Recount);
			_authors = new(owner, true, _mine, Recount);
			_details = FlatAction(FlatText("查看明细", "Review details"), TogglePreview);
			_details.Tag = "flatDetails";
			BuildLayout();
			_dialog.PrimaryButtonClick += (sender, args) =>
			{
				args.Cancel = true;
				if (!Busy && !_finished) _ = ProcessAsync();
			};
			_dialog.Closing += (_, args) =>
			{
				if (!Busy) return;
				args.Cancel = true;
				_operation!.Cancel();
				_status.Text = FlatText("正在停止…", "Stopping…");
			};
		}

		private void BuildLayout()
		{
			var root = _owner.RootGrid.XamlRoot;
			double width = Math.Clamp((root?.Size.Width ?? 1000) - 52, 320, Batch ? 872 : 780);
			double height = Math.Clamp(DialogHost.ComputeMaxHeight(root, 48) - 132, 230, Batch ? 550 : 384);
			_dialog.Resources["ContentDialogMaxWidth"] = width;
			_dialog.Resources["ContentDialogMinWidth"] = width;
			var layout = FlatGrid(-1);
			layout.Height = height;
			layout.MinHeight = Math.Min(height, 290);
			layout.MinWidth = Math.Min(width - 54, 350);
			FlatRows(layout, 1, 0, 0);
			_form.RowSpacing = 8;
			FlatRows(_form, 0, 1, 0);
			var header = new StackPanel { Spacing = 6 };
			if (!Batch)
			{
				var file = FlatGrid(-1, 0);
				file.ColumnSpacing = 12;
				_filename.Foreground = _owner.ContractBrush("MutedFg");
				FlatPut(file, _filename);
				FlatPut(file, _scopeLabel, 1);
				header.Children.Add(file);
			}
			_tabs.ColumnSpacing = 4;
			if (!Batch) _tabs.ColumnDefinitions.RemoveAt(2);
			if (Batch) AddTab(FlatText("文档", "Files"));
			AddTab(FlatText("批注类型", "Types"));
			AddTab(FlatText("批注作者", "Authors"));
			header.Children.Add(_tabs);
			FlatPut(_form, header);

			FlatRows(_workspace, 0, 1);
			_workspace.ColumnSpacing = 16;
			if (Batch)
			{
				FlatRows(_documents, 0, 1);
				_documents.RowSpacing = 5;
				AddBatchControls();
				FlatPut(_workspace, _documents);
				Grid.SetColumnSpan(_documents, 2);
			}
			FlatPut(_workspace, _kinds.View, 0, 1);
			FlatPut(_workspace, _authors.View, 1, 1);
			FlatPut(_form, _workspace, 0, 1);
			FlatPut(_form, _preview, 0, 1);

			var footer = new StackPanel { Spacing = 5 };
			var summary = FlatGrid(-1, 0);
			summary.ColumnSpacing = 8;
			_summary.Tag = "flatSummary";
			_summary.TextWrapping = TextWrapping.Wrap;
			AutomationProperties.SetLiveSetting(_summary, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
			FlatPut(summary, _summary);
			FlatPut(summary, _details, 1);
			footer.Children.Add(summary);
			if (Batch)
			{
				var folder = FlatGrid(0, -1, 0);
				folder.ColumnSpacing = 8;
				_reset = FlatAction(FlatText("恢复默认", "Reset"), () => { _folder = null; Recount(); }, true);
				FlatPut(folder, FlatAction(FlatText("输出目录…", "Output folder…"), PickDestination));
				FlatPut(folder, _output, 1);
				FlatPut(folder, _reset, 2);
				footer.Children.Add(folder);
			}
			else
			{
				_original.IsChecked = true;
				_original.Click += (_, _) => Recount();
				_copy.Click += (_, _) => Recount();
				_copy.Tag = "flatCopy";
				_original.Tag = "flatOriginal";
				footer.Children.Add(new ToolbarFlowPanel { Spacing = 18, Children = { _original, _copy } });
			}
			_notice.Foreground = _owner.ContractBrush("MutedFg");
			_notice.Tag = "flatNotice";
			footer.Children.Add(_notice);
			FlatPut(_form, footer, 0, 2);
			_host.Content = _form;
			FlatPut(layout, _host);
			_report.Content = _result;
			FlatPut(layout, _report);
			_progress.Height = 3;
			FlatPut(layout, _progress, 0, 1);
			_status.Tag = "flatStatus";
			_status.MaxLines = 3;
			_status.TextTrimming = TextTrimming.CharacterEllipsis;
			_status.IsTextSelectionEnabled = true;
			_status.Visibility = Visibility.Collapsed;
			_status.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
			{
				_status.Visibility = _status.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
				ToolTipService.SetToolTip(_status, _status.Text);
			});
			FlatPut(layout, _status, 0, 2);
			_dialog.Content = layout;
			LocalScrollDialog.Enable(_dialog);
			_form.SizeChanged += (_, e) => Reflow(e.NewSize.Width, e.NewSize.Height);
			Reflow(width - 50, height);

			void AddTab(string caption)
			{
				int index = _switches.Count;
				var tab = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton
				{
					Content = caption, HorizontalAlignment = HorizontalAlignment.Stretch, Tag = "flatSection" + index,
					MinWidth = 0, Padding = new Thickness(4,3,4,4), FontSize = UiTypography.Compact
				};
				tab.Click += (_, _) => { _section = index; ArrangeSections(); };
				_switches.Add(tab);
				FlatPut(_tabs, tab, index);
			}
		}

		private void Reflow(double width, double height)
		{
			if (width <= 0 || height <= 0) return;
			double scale = new Windows.UI.ViewManagement.UISettings().TextScaleFactor;
			bool narrow = width < 644 * scale;
			bool compact = narrow || Batch && height < 444 * scale;
			if (_narrow != narrow)
			{
				_narrow = narrow;
				if (Batch) DrawRows();
			}
			_compact = compact;
			ArrangeSections();
		}

		private void ArrangeSections()
		{
			for (int i = 0; i < _switches.Count; i++) _switches[i].IsChecked = i == _section;
			_tabs.Visibility = _compact && !Reviewing ? Visibility.Visible : Visibility.Collapsed;
			_workspace.Visibility = Reviewing ? Visibility.Collapsed : Visibility.Visible;
			bool emptyBatch = Batch && _rows.Count == 0;
			if (emptyBatch) { _section = 0; _tabs.Visibility = Visibility.Collapsed; }
			bool showFiles = Batch && (!_compact || _section == 0);
			_documents.Visibility = showFiles ? Visibility.Visible : Visibility.Collapsed;
			_workspace.RowSpacing = !_compact && Batch && !emptyBatch ? 9 : 0;
			_workspace.RowDefinitions[0].Height = showFiles ? new GridLength(0.85, GridUnitType.Star) : new GridLength(0);
			_workspace.RowDefinitions[1].Height = emptyBatch || _compact && showFiles ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
			_kinds.View.Visibility = !emptyBatch && (!_compact || _section == (Batch ? 1 : 0)) ? Visibility.Visible : Visibility.Collapsed;
			_authors.View.Visibility = !emptyBatch && (!_compact || _section == (Batch ? 2 : 1)) ? Visibility.Visible : Visibility.Collapsed;
			Grid.SetColumn(_authors.View, _compact ? 0 : 1);
			Grid.SetColumnSpan(_kinds.View, _compact ? 2 : 1);
			Grid.SetColumnSpan(_authors.View, _compact ? 2 : 1);
		}

		public async Task ShowAsync()
		{
			if (Batch)
			{
				Refresh();
				await DialogHost.ShowAsync(_dialog, _owner.RootGrid, margin: 48);
				return;
			}

			var session = _owner._s;
			_filename.Text = session.DisplayName;
			ToolTipService.SetToolTip(_filename, session.FilePath ?? session.DisplayName);
			if (session.RequiresSaveAs) { _original.IsChecked = false; _original.IsEnabled = false; _copy.IsChecked = true; }
			// Show the scope immediately, even when enumeration is waiting for the PDF gate.
			Refresh();
			Begin();
			_summary.Text = FlatText("正在检查批注…", "Checking annotations…");
			_scopeLabel.Text = _scope == FlattenScope.Page
				? FlatText($"第 {_page + 1} 页", $"Page {_page + 1}") : FlatText("全部页面", "All pages");
			var shown = DialogHost.ShowAsync(_dialog, _owner.RootGrid, margin: 48);
			var token = _operation!.Token;
			bool close = false;
			try
			{
				var file = await _owner.InspectFlattenAsync(session.FilePath ?? "", session, token: token);
				close = token.IsCancellationRequested || file.Source != _owner._doc || _owner._shutdownRequested || _page != _owner._page;
				if (!close)
				{
					string scope = _scope == FlattenScope.Page
						? FlatText($"第 {_page + 1} / {file.Pages} 页  {file.Label}", $"Page {_page + 1} of {file.Pages}  {file.Label}")
						: FlatText($"全部 {file.Pages} 页", $"All {file.Pages} pages");
					_scopeLabel.Text = scope;
					ToolTipService.SetToolTip(_scopeLabel, scope);
					_rows.Add(new(file.Path, file, _scope == FlattenScope.Page ? (_page + 1).ToString() : "*"));
				}
			}
			catch (OperationCanceledException) when (token.IsCancellationRequested) { close = true; }
			catch (Exception error)
			{
				Logger.Warn("[Flatten] " + error);
				_summary.Text = FlatText("无法检查批注", "Could not check annotations");
				_summary.Foreground = _owner.ContractBrush("DangerFg");
				_status.Text = error.Message;
			}
			finally { End(); }
			if (close) _dialog.Hide();
			else if (_rows.Count != 0) Refresh();
			await shown;
		}

		private string? Folder(string title) => Win32FileDialog.OpenFile(WindowNative.GetWindowHandle(_owner),
			_folder ?? FilePickers.DirOf(_owner._docPath), UiText.L("文件夹"), "*", title, pickFolder: true);

		private void PickDestination()
		{
			try { if (Folder(UiText.L("输出文件夹")) is { } path) { _folder = path; Recount(); } }
			catch (Exception e) { _status.Text = e.Message; }
		}

		private void AddBatchControls()
		{
			var add = FlatAction(FlatText("添加文件…", "Add files…"), () => _ = CollectAsync(async () =>
			{
				var picker = new Windows.Storage.Pickers.FileOpenPicker();
				InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(_owner));
				picker.FileTypeFilter.Add(".pdf");
				return (await picker.PickMultipleFilesAsync()).Select(f => f.Path);
			}));
			var tabs = FlatAction(FlatText("加入已打开文件", "Add open files"), () => _ = CollectAsync(() =>
				Task.FromResult(_owner._book.Sessions.Where(s => s.Doc != null).Select(s => s.FilePath ?? ""))));
			var folder = FlatAction(FlatText("添加文件夹…", "Add folder…"), () => _ = CollectAsync(async () =>
			{
				var path = Folder(FlatText("添加文件夹", "Add folder"));
				if (path == null) return [];
				bool deep = _recursive.IsChecked == true;
				return await Task.Run(() => Directory.EnumerateFiles(path, "*.pdf", new EnumerationOptions
				{
					RecurseSubdirectories = deep, IgnoreInaccessible = true,
					AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
				}).Where(p => !Path.GetRelativePath(path, p).Split(Path.DirectorySeparatorChar).Contains("扁平化")
					&& (_folder == null || !p.StartsWith(_folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))).ToArray());
			}));
			_clearFiles = FlatAction(FlatText("清空文件", "Clear files"), () => { _rows.Clear(); _status.Text = ""; DrawRows(); Refresh(); }, true);
			var actions = new ToolbarFlowPanel { Spacing = 6, Children = { _fileCount, add, tabs, folder, _recursive, _clearFiles } };
			_fileCount.Margin = new Thickness(0,0,6,0);
			FlatPut(_documents, actions);
			var table = FlatGrid(-1);
			FlatRows(table, 0, 1);
			_head = FileGrid(false);
			_head.Padding = new Thickness(8,5,24,5);
			_head.Background = _owner.ContractBrush("HeaderBg");
			string[] names = [FlatText("文件名", "File"), FlatText("页数 · 来源", "Pages · Source"),
				FlatText("处理页码", "Page range"), FlatText("预检结果", "Preview")];
			for (int i = 0; i < names.Length; i++)
			{
				var name = FlatLabel(names[i]);
				name.Foreground = _owner.ContractBrush("HeaderFg");
				FlatPut(_head, name, i);
			}
			FlatPut(table, _head);
			_fileScroll.Content = _files;
			AutomationProperties.SetName(_fileScroll, FlatText("待处理文档", "Documents to process"));
			FlatPut(table, _fileScroll, 0, 1);
			var hint = Caption("");
			hint.Text = FlatText("可一次添加多份文档，再分别设置处理页码。", "Add multiple files and choose a page range for each.");
			hint.TextAlignment = TextAlignment.Center;
			hint.HorizontalAlignment = HorizontalAlignment.Center;
			hint.VerticalAlignment = VerticalAlignment.Center;
			hint.Foreground = _owner.ContractBrush("MutedFg");
			hint.IsHitTestVisible = false;
			var dropTitle = FlatLabel(FlatText("将 PDF 拖到这里", "Drop PDFs here"), true);
			dropTitle.HorizontalAlignment = HorizontalAlignment.Center;
			var dropIcon = DialogTheme.Load<PathIcon>("<PathIcon xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Width='32' Height='36' Foreground='{ThemeResource MutedFg}' Data='M2 1 H17 L25 9 V16 H23 V10 H16 V3 H4 V31 H17 V33 H2 Z M18 4 V8 H22 Z M22 17 H24 V22 H29 V24 H24 V29 H22 V24 H17 V22 H22 Z M8 13 H18 V15 H8 Z M8 18 H14 V20 H8 Z'/>", _owner.RootGrid);
			_drop.Spacing = 7;
			_drop.HorizontalAlignment = HorizontalAlignment.Center;
			_drop.VerticalAlignment = VerticalAlignment.Center;
			_drop.Margin = new Thickness(12,0,12,0);
			_drop.IsHitTestVisible = false;
			_drop.Children.Add(dropIcon);
			_drop.Children.Add(dropTitle);
			_drop.Children.Add(hint);
			FlatPut(table, _drop, 0, 1);
			FlatPut(_documents, FlatFrame(_owner, table), 0, 1);
			_dialog.AllowDrop = true;
			_dialog.AddHandler(UIElement.DragOverEvent, (DragEventHandler)((_, e) =>
			{
				if (!Busy && !_finished && e.DataView.Contains(StandardDataFormats.StorageItems))
				{ e.AcceptedOperation = DataPackageOperation.Copy; e.Handled = true; }
			}), true);
			_dialog.AddHandler(UIElement.DropEvent, (DragEventHandler)(async (_, e) =>
			{
				if (Busy || _finished || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
				e.Handled = true;
				var deferral = e.GetDeferral();
				try { await CollectAsync(async () => await DroppedFilePathsAsync(e.DataView)); }
				finally { deferral.Complete(); }
			}), true);
			DrawRows();
		}

		private void Begin()
		{
			_operation = new CancellationTokenSource();
			_progress.Visibility = Visibility.Visible;
			_host.IsEnabled = false;
			_dialog.CloseButtonText = FlatText("停止", "Stop");
			_dialog.IsPrimaryButtonEnabled = false;
			_status.Text = "";
			_result.Children.Clear();
		}
		private void End()
		{
			_progress.Visibility = Visibility.Collapsed;
			_host.IsEnabled = true;
			if (!_finished) _dialog.CloseButtonText = UiText.L("取消");
			_operation?.Dispose();
			_operation = null;
		}

		internal async Task CollectAsync(Func<Task<IEnumerable<string>>> pick, List<Row>? retries = null)
		{
			if (Busy || _finished) return;
			Begin();
			try
			{
				var token = _operation!.Token;
				var ids = _rows.Select(r => r.File?.Identity ?? r.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
				bool unsaved = false;
				int duplicates = 0;
				foreach (string input in await pick())
				{
					token.ThrowIfCancellationRequested();
					if (string.IsNullOrEmpty(input)) { unsaved = true; continue; }
					if (!Path.GetExtension(input).Equals(".pdf", StringComparison.OrdinalIgnoreCase)) continue;
					string path = Path.GetFullPath(input);
					_status.Text = FlatText("预检中 · ", "Checking · ") + Path.GetFileName(path);
					try
					{
						var identity = AssemblyMergeDestination.ExistingIdentity(path) ?? path;
						if (!ids.Add(identity)) { duplicates++; continue; }
						var session = _owner._book.Sessions.FirstOrDefault(s => s.Doc != null && s.FilePath != null &&
							(s.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase) || AssemblyMergeDestination.ExistingIdentity(s.FilePath) == identity));
						var file = await _owner.InspectFlattenAsync(path, session, token: token);
						_rows.Add(new(path, file, retries?.FirstOrDefault(r => r.Path == path)?.Range ?? FlatText("全部", "All")));
					}
					catch (Exception e) when (e is not OperationCanceledException)
					{ _rows.Add(new(path, null, "", e.Message)); }
				}
				_status.Text = unsaved ? FlatText("未命名文档请先保存。", "Save untitled documents first.") :
					duplicates == 0 ? "" : FlatText($"已跳过 {duplicates} 个重复文件。", $"Skipped {duplicates} duplicate files.");
			}
			catch (OperationCanceledException) { _status.Text = FlatText("预检已停止", "Check stopped"); }
			catch (Exception e) { _status.Text = e.Message; }
			finally { End(); DrawRows(); Refresh(); }
		}

		private static Grid FileGrid(bool narrow)
		{
			var grid = narrow ? FlatGrid(-1, 90, -1, 30) : FlatGrid(-1, 110, 118, 165, 30);
			grid.ColumnSpacing = 6;
			return grid;
		}

		private void DrawRows()
		{
			bool any = _rows.Count > 0;
			ArrangeSections();
			_drop.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
			_head!.Visibility = any && !_narrow ? Visibility.Visible : Visibility.Collapsed;
			_clearFiles!.IsEnabled = any;
			var keep = _rows.Select(r => r.View).ToHashSet();
			foreach (var old in _files.Children.OfType<Grid>().Where(g => !keep.Contains(g)).ToArray())
				_files.Children.Remove(old);
			for (int i = 0; i < _rows.Count; i++)
			{
				var row = _rows[i];
				if (row.View != null && row.View.ColumnDefinitions.Count == (_narrow ? 4 : 5)) continue;
				if (row.View != null)
				{
					row.View.Children.Clear();
					_files.Children.Remove(row.View);
				}
				if (row.Active == null) CreateFileControls(row);
				var grid = row.View = FileGrid(_narrow);
				grid.MinHeight = 34;
				if (_narrow)
				{
					FlatRows(grid, 0, 0);
					grid.RowSpacing = 2;
					grid.Padding = new Thickness(0,2,0,5);
				}
				Grid.SetColumnSpan(row.Active!, _narrow ? 3 : 1);
				FlatPut(grid, row.Active!);
				FlatPut(grid, row.Source!, _narrow ? 0 : 1, _narrow ? 1 : 0);
				FlatPut(grid, row.RangeInput!, _narrow ? 1 : 2, _narrow ? 1 : 0);
				FlatPut(grid, row.Status, _narrow ? 2 : 3, _narrow ? 1 : 0);
				Grid.SetColumnSpan(row.Status, _narrow ? 2 : 1);
				FlatPut(grid, row.Remove!, _narrow ? 3 : 4);
				_files.Children.Insert(i, grid);
			}
		}

		private void CreateFileControls(Row row)
		{
			var file = row.File;
			string name = Path.GetFileName(row.Path);
			var active = row.Active = FlatCheck(name, row.Enabled);
			active.Content = FlatLabel(name);
			active.IsEnabled = file != null;
			AutomationProperties.SetName(active, name);
			ToolTipService.SetToolTip(active, row.Path);
			var range = row.RangeInput = new TextBox { Text = row.Range, MinHeight = 30, FontSize = UiTypography.Compact,
				Padding = new Thickness(6,5,4,3), VerticalContentAlignment = VerticalAlignment.Center, PlaceholderText = "1,3-5", IsEnabled = row.Enabled, Tag = "flatRange",
				VerticalAlignment = VerticalAlignment.Center };
			AutomationProperties.SetName(range, FlatText("处理页码 · ", "Page range · ") + name);
			ToolTipService.SetToolTip(range, FlatText("输入全部、单页或范围，例如 1,3-5", "Enter All, a page or a range such as 1,3-5"));
			active.Click += (_, _) =>
			{
				row.Enabled = active.IsChecked == true;
				range.IsEnabled = row.Enabled;
				Refresh();
			};
			range.TextChanging += (input, _) =>
			{
				if (row.Range == input.Text) return;
				row.Range = input.Text;
				_status.Text = "";
				Refresh();
			};
			var remove = row.Remove = FlatAction("", () =>
			{
				int index = _rows.IndexOf(row);
				if (index < 0) return;
				_status.Text = "";
				_rows.RemoveAt(index);
				DrawRows();
				Refresh();
				if (_rows.Count > 0) _rows[Math.Min(index, _rows.Count - 1)].Remove?.Focus(FocusState.Programmatic);
			}, true);
			remove.Content = DialogTheme.Load<PathIcon>("<PathIcon xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Width='11' Height='11' Data='M0 1 L1 0 L5 4 L9 0 L10 1 L6 5 L10 9 L9 10 L5 6 L1 10 L0 9 L4 5 Z'/>", _owner.RootGrid);
			remove.Tag = "flatRemove";
			AutomationProperties.SetName(remove, FlatText("移除 ", "Remove ") + name);
			ToolTipService.SetToolTip(remove, FlatText("移除 ", "Remove ") + name);
			var source = file == null ? "—" : file.Pages + " · " + (file.Session == null ? FlatText("磁盘", "Disk") :
				file.Session.HasUnsavedChanges ? FlatText("含修改", "Edited") : FlatText("已打开", "Open"));
			row.Source = FlatLabel(source);
			row.Source.Foreground = _owner.ContractBrush("MutedFg");
			row.Status.TextWrapping = TextWrapping.NoWrap;
			row.Status.TextTrimming = TextTrimming.CharacterEllipsis;
			row.Status.VerticalAlignment = VerticalAlignment.Center;
		}

		private void Refresh()
		{
			var available = new List<(Row Row, FlattenItem Mark)>();
			foreach (var row in _rows)
			{
				row.Invalid = row.Enabled && row.File != null && !AnnotationFlattenPlan.TryPages(row.Range, row.File.Pages, out row.Pages);
				if (row.InScope)
					available.AddRange(FlattenSelection.InScope(row.File!.Items, row.Pages)
						.Where(i => i.Protection == FlattenProtection.None).Select(i => (row, i)));
			}
			var types = new List<FlatChoice>();
			foreach (var group in available.GroupBy(t => t.Mark.Kind))
			{
				var (category, label) = FlattenLabel(group.Key);
				types.Add(new(group.Key, label, category, group.Count(), label));
			}
			_kinds.Update(types.OrderBy(c => c.Group).ThenBy(c => c.Label).ToList());
			var authors = new List<FlatChoice>();
			foreach (var group in available.SelectMany(t => t.Mark.Authors.Concat(t.Mark.ReplyAuthors).Distinct()
				.Select(author => (t.Row, t.Mark, Author: author))).GroupBy(a => a.Author, StringComparer.Ordinal))
			{
				string label = FlattenAuthor(group.Key);
				if (_mine != "" && group.Key == _mine) label += FlatText("（我）", " (me)");
				int mixed = group.Count(t => t.Mark.Authors.Length > 1 && t.Mark.Authors.Contains(group.Key));
				int replies = group.Sum(t => t.Mark.ReplyAuthors.Count(name => name == group.Key));
				if (mixed != 0) label += FlatText($" · 组 {mixed}", $" · groups {mixed}");
				if (replies != 0) label += FlatText($" · 回复 {replies}", $" · replies {replies}");
				string hint = string.Join("\n", group.GroupBy(t => t.Row).Select(g =>
					Path.GetFileName(g.Key.Path) + "   ·   " + string.Join(", ", g.Select(t => t.Mark.Page + 1).Distinct().Order())));
				authors.Add(new(group.Key, label, "", group.Count(t => t.Mark.Authors.Length == 1 && t.Mark.Authors[0] == group.Key), hint));
			}
			_authors.Update(authors.OrderByDescending(c => c.Key == _mine).ThenBy(c => c.Label).ToList());
			Recount();
		}

		private void Recount()
		{
			var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			int total = 0, count = 0, replies = 0, touched = 0;
			foreach (var row in _rows)
			{
				row.Plan = row.InScope
					? FlattenSelection.ByFilters(row.File!.Items, row.Pages, _kinds.Selected, _authors.Selected)
					: FlattenSelection.Empty;
				row.Output = null;
				int n = row.Selected.Length;
				total += row.Plan.Decisions.Length;
				count += n;
				replies += row.Plan.ReplyCount;
				touched += row.Plan.PageCount;
				row.Status.Text = row.Error ?? (!row.Enabled ? FlatText("未选", "Skipped") :
					row.Invalid ? FlatText("页码无效", "Invalid range") : n == 0 ? FlatText("无匹配项", "No matches") :
					FlatText($"处理 {n} · 保留 {row.Plan.KeptCount}", $"Flatten {n} · Keep {row.Plan.KeptCount}"));
				if (Batch)
				{
					row.Status.Foreground = _owner.ContractBrush(row.Error != null || row.Invalid ? "DangerFg" : "PanelFg");
					var range = row.RangeInput!;
					if (row.Invalid)
					{
						range.BorderBrush = _owner.ContractBrush("DangerFg");
						row.Status.Text = FlatText($"请输入 1–{row.File!.Pages} 的页码", $"Use pages 1–{row.File!.Pages}");
					}
					else range.ClearValue(Control.BorderBrushProperty);
					AutomationProperties.SetHelpText(range, row.Invalid ? row.Status.Text : "");
					ToolTipService.SetToolTip(row.Status, row.Status.Text);
				}
				if (!Batch || n == 0) continue;
				string dir = _folder ?? Path.Combine(Path.GetDirectoryName(row.Path)!, "扁平化");
				string stem = Path.GetFileNameWithoutExtension(row.Path) + "_扁平化";
				string path = Path.Combine(dir, stem + ".pdf");
				for (int k = 2; File.Exists(path) || Directory.Exists(path) || !reserved.Add(path); k++)
					path = Path.Combine(dir, $"{stem} ({k}).pdf");
				row.Output = path;
				ToolTipService.SetToolTip(row.Status, path);
			}
			_fileCount.Text = FlatText($"文档 {_rows.Count(r => r.Enabled)} / {_rows.Count}", $"Files {_rows.Count(r => r.Enabled)} / {_rows.Count}");
			_output.Text = _folder ?? FlatText("各原文件所在目录的「扁平化」子文件夹", "A subfolder beside each source PDF");
			ToolTipService.SetToolTip(_output, _output.Text);
			if (_reset != null) _reset.IsEnabled = _folder != null;
			bool invalid = _rows.Any(r => r.Invalid);
			_summary.Text = invalid ? FlatText("请先更正标红的页码", "Correct the highlighted page ranges") :
				Batch && _rows.Count == 0 ? FlatText("尚未添加文档", "No documents added") :
				Batch && !_rows.Any(r => r.Enabled) ? FlatText("请选择要处理的文档", "Select documents to process") :
				total == 0 ? FlatText("当前范围内没有批注", "No annotations in this range") :
				FlatText($"扁平化 {count} 项   ·   保留 {total-count} 项   ·   涉及 {touched} 页", $"Flatten {count}   ·   Keep {total-count}   ·   {touched} pages");
			_summary.Foreground = _owner.ContractBrush(invalid ? "DangerFg" : "PanelFg");
			_details.IsEnabled = Reviewing || total > 0 && !invalid;
			var notes = new List<string>();
			int overlap = _rows.Sum(r => r.Plan.Decisions.Count(d => d.Reason == FlattenProtection.Stacking));
			if (overlap > 0) notes.Add(FlatText($"为保持原有叠放顺序，已保留 {overlap} 项批注或批注组。", $"Kept {overlap} items to preserve stacking order."));
			if (replies != 0) notes.Add(FlatText($"将随父批注移除 {replies} 条回复。", $"Removes {replies} linked replies."));
			if (_rows.Any(r => r.Selected.Length > 0 && r.File!.Hidden))
				notes.Add(FlatText("LY-Marks 图层已隐藏，输出后仍保持隐藏。", "LY-Marks will remain hidden."));
			if (!Copy) notes.Add(FlatText("同时保存其他未保存的修改。本次会话可撤销。", "Also saves pending changes. Undo is available in this session."));
			else if (Batch) notes.Add(FlatText("保留原件和所有页面。副本重名时自动编号。", "All pages are copied. Originals are kept. Duplicate names are numbered."));
			else notes.Add(FlatText("保留原件和所有页面，仅固定所选批注。", "Keeps originals and all pages. Only selected annotations are flattened."));
			_notice.Text = string.Join("  ", notes);
			_dialog.PrimaryButtonText = Batch ? FlatText($"生成副本（{_rows.Count(r => r.Selected.Length > 0)} 份）", $"Save copies ({_rows.Count(r => r.Selected.Length > 0)})") :
				Copy ? FlatText($"另存副本（{count} 项）", $"Save copy ({count})") :
				FlatText($"扁平化并保存（{count}）", $"Flatten and save ({count})");
			_dialog.IsPrimaryButtonEnabled = !Busy && !_finished && count > 0 && !_rows.Any(r => r.Invalid);
			if (Reviewing) ShowPreview();
		}

		private void TogglePreview()
		{
			if (Reviewing)
			{
				_preview.Children.Clear();
				_preview.Visibility = Visibility.Collapsed;
				_details.Content = FlatText("查看明细", "Review details");
				_status.Text = "";
			}
			else
			{
				_preview.Visibility = Visibility.Visible;
				_details.Content = FlatText("返回筛选", "Back to filters");
				ShowPreview();
			}
			ArrangeSections();
		}

		private void ShowPreview()
		{
			_preview.Children.Clear();
			var descriptions = new List<(FlattenPreviewLine Line, Row Row, int Page)>();
			foreach (var row in _rows.Where(r => r.Enabled))
			{
				if (Batch)
				{
					string path = row.Path + (row.Output == null ? "" : "\n→ " + row.Output);
					descriptions.Add((new(Path.GetFileName(row.Path), "", "", "", "", path), row, -1));
				}
				foreach (var group in row.Plan.Decisions.GroupBy(d => (d.Item.Page, d.Item.Kind,
					Author: string.Join("、", d.Item.Authors.Select(FlattenAuthor)), Result: d.Reason)))
				{
					var (page, type, author, reason) = group.Key;
					string outcome = reason switch
					{
						FlattenProtection.None => FlatText("扁平化", "Flatten"),
						FlattenProtection.Stacking => FlatText("保留下层批注，避免遮挡", "Underlying mark kept, avoiding overlap"),
						FlattenProtection.Incomplete => FlatText("组不完整或标识重复", "Incomplete or ambiguous"),
						FlattenProtection.Locked => FlatText("已锁定", "Locked"),
						FlattenProtection.GroupAuthor => FlatText("组内作者未全选", "Mixed authors"),
						FlattenProtection.ReplyAuthor => FlatText("回复作者未选", "Unselected reply author"),
						FlattenProtection.Author or FlattenProtection.Type => FlatText("不符合筛选", "Filtered out"),
						_ => FlatText("不支持，保留", "Unsupported, kept")
					};
					string kind = $"{FlattenLabel(type).Label} × {group.Count()}";
					string help = $"{page+1}   {kind}   {author}   ·   {outcome}";
					descriptions.Add((new("", (page + 1).ToString(), kind, author, outcome, help), row, page));
				}
			}
			var table = FlatGrid(-1);
			FlatRows(table, 0, 1);
			var header = FlatGrid(52, -1, -1, -1.25);
			header.Background = _owner.ContractBrush("HeaderBg");
			header.ColumnSpacing = 8;
			header.Padding = new Thickness(10,5,24,5);
			string[] titles = [FlatText("页码", "Page"), FlatText("类型 × 数量", "Type × count"),
				FlatText("作者", "Author"), FlatText("处理结果", "Result")];
			for (int i = 0; i < titles.Length; i++)
			{
				var label = FlatLabel(titles[i]);
				label.Foreground = _owner.ContractBrush("HeaderFg");
				FlatPut(header, label, i);
			}
			FlatPut(table, header);
			var itemStyle = new Style(typeof(ListViewItem));
			itemStyle.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 28.0));
			itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
			itemStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
			var list = new ListView
			{
				Tag = "flatPreview", IsItemClickEnabled = true, SelectionMode = ListViewSelectionMode.None,
				ItemContainerStyle = itemStyle,
				ItemTemplate = (DataTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load("""
					<DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
					  <Grid Padding="10,4,24,4" ColumnSpacing="8" ToolTipService.ToolTip="{Binding Help}">
					    <Grid.ColumnDefinitions><ColumnDefinition Width="52"/><ColumnDefinition/><ColumnDefinition/><ColumnDefinition Width="1.25*"/></Grid.ColumnDefinitions>
					    <TextBlock Grid.ColumnSpan="4" Text="{Binding File}" FontWeight="SemiBold" FontSize="{ThemeResource UiCompactFontSize}" TextTrimming="CharacterEllipsis"/>
					    <TextBlock Text="{Binding Page}" FontSize="{ThemeResource UiCompactFontSize}" TextTrimming="CharacterEllipsis" Tag="flatDetailPage"/>
					    <TextBlock Grid.Column="1" Text="{Binding Type}" FontSize="{ThemeResource UiCompactFontSize}" TextTrimming="CharacterEllipsis"/>
					    <TextBlock Grid.Column="2" Text="{Binding Author}" FontSize="{ThemeResource UiCompactFontSize}" TextTrimming="CharacterEllipsis"/>
					    <TextBlock Grid.Column="3" Text="{Binding Outcome}" FontSize="{ThemeResource UiCompactFontSize}" TextTrimming="CharacterEllipsis"/>
					  </Grid>
					</DataTemplate>
					"""),
				ItemsSource = descriptions.Select(item => item.Line).ToArray()
			};
			ScrollViewer.SetHorizontalScrollMode(list, ScrollMode.Disabled);
			ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
			FlatPut(table, list, 0, 1);
			list.ItemClick += (_, e) =>
			{
				int at = descriptions.FindIndex(entry => ReferenceEquals(entry.Line, e.ClickedItem));
				if (at < 0) return;
				var target = descriptions[at];
				if (target.Page >= 0 && target.Row.File?.Source == _owner._doc && _owner._doc != null) _owner.GoToPage(target.Page);
				_status.Text = target.Line.Help;
			};
			AutomationProperties.SetName(list, FlatText("处理明细", "Processing details"));
			_preview.Children.Add(FlatFrame(_owner, table));
		}

		internal async Task ProcessAsync()
		{
			if (Busy || _finished) return;
			// A queued text notification must never let the previous page range reach the writer.
			// If the control differs from the preview, recompute and require a fresh confirmation.
			if (Batch && _rows.Any(row => row.RangeInput != null && row.RangeInput.Text != row.Range))
			{
				foreach (var row in _rows)
					if (row.RangeInput != null) row.Range = row.RangeInput.Text;
				Refresh();
				_status.Text = FlatText("页码已改变，请核对后重新确认。", "Page ranges changed. Review and confirm again.");
				return;
			}
			if (!_dialog.IsPrimaryButtonEnabled || _rows.Any(row => row.Invalid)) return;
			var jobs = _rows.Where(r => r.Selected.Length > 0).Select(r => (Row: r, File: r.File!, r.Plan, r.Output)).ToArray();
			if (jobs.Length == 0) return;
			Begin();
			var token = _operation!.Token;
			var failed = new List<Row>();
			int warnings = 0, completed = 0, skipped = _rows.Count - jobs.Length, actual = 0, partial = 0;
			if (Batch)
				foreach (var skippedRow in _rows.Where(r => r.Selected.Length == 0))
					_result.Children.Add(Caption(Path.GetFileName(skippedRow.Path) + " · " + skippedRow.Status.Text));
			bool copy = Copy;
			try
			{
				if (!Batch && copy)
				{
					var row = jobs[0].Row;
					row.Output = Win32FileDialog.SelectNewPdfPath(WindowNative.GetWindowHandle(_owner),
						FilePickers.DirOf(row.Path), Path.GetFileNameWithoutExtension(row.File!.Session!.DisplayName) + "_扁平化",
						FlatText("生成扁平化副本", "Save flattened copy"));
					if (row.Output == null) return;
					if (File.Exists(row.Output)) throw new IOException(FlatText("目标已存在，请使用新文件名。", "Choose an unused filename."));
				}
				int index = 0;
				foreach (var (row, file, plan, output) in jobs)
				{
					if (token.IsCancellationRequested) break;
					string? destination = copy ? (Batch ? output : row.Output) : null;
					string step = $"{++index} / {jobs.Length}    {Path.GetFileName(row.Path)}";
					_status.Text = step;
					int jobIndex = index;
					var progress = new Progress<int>(page =>
					{
						if (Busy && !token.IsCancellationRequested && index == jobIndex)
							_status.Text = step + FlatText($" · 第 {page} 页", $" · Page {page}");
					});
					bool committed = false;
					try
					{
						if (copy && destination == null) throw FlattenSourceChanged();
						await _owner.PrepareFlattenAsync(file, plan, destination, progress, token);
						string? warning = null;
						if (!copy)
						{
							var result = await _owner.PersistDocumentAsync(UiText.L("扁平化注释"), file.Source);
							if (!result.Completed && !result.DiskPublished) throw new IOException(_owner.TxtStatus.Text);
							if (result.DiskPublished && !result.Completed) warning = _owner.TxtStatus.Text;
						}
						committed = true;
						completed++;
						actual += plan.Selected.Length;
						if (plan.KeptCount > 0) partial++;
						if (warning != null)
						{
							_result.Children.Add(Caption(Path.GetFileName(row.Path) + " · " + warning));
							warnings++;
						}
						if (copy)
						{
							string path = destination!;
							var label = Caption(path);
							label.IsTextSelectionEnabled = true;
							_result.Children.Add(label);
							_result.Children.Add(Line(FlatAction(FlatText("打开副本", "Open copy"), () =>
							{
								_dialog.Hide();
								_owner.RunWindowCommand(async () => { await _owner.OpenPdfAsync(path); });
							}), FlatAction(FlatText("打开目录", "Open folder"), () => _owner.OpenOutputFolder(Path.GetDirectoryName(path)!))));
						}
					}
					catch (OperationCanceledException) when (!committed && token.IsCancellationRequested)
					{
						if (Batch) _result.Children.Add(Caption(Path.GetFileName(row.Path) + FlatText(" · 已取消，未输出", " · Cancelled, no output")));
						break;
					}
					catch (Exception e)
					{
						// A report/UI failure after publication must never queue another write.
						if (committed) warnings++;
						else failed.Add(row);
						Logger.Warn("[Flatten] " + e);
						_result.Children.Add(Caption(Path.GetFileName(row.Path) + " · " + e.Message));
					}
				}
				_finished = true;
				int pending = jobs.Length - completed - failed.Count;
				if (Batch)
					foreach (var job in jobs.Skip(index))
						_result.Children.Add(Caption(Path.GetFileName(job.Row.Path) + FlatText(" · 未执行", " · Not started")));
				_status.Text = Batch ? FlatText($"成功 {completed} 份（部分保留 {partial}） · 跳过 {skipped} · 失败 {failed.Count} · 取消或未执行 {pending} · 已扁平化 {actual} 项",
					$"{completed} saved ({partial} partial) · {skipped} skipped · {failed.Count} failed · {pending} cancelled or pending · {actual} flattened") :
					failed.Count > 0 ? FlatText("未能完成扁平化，请检查下方提示。", "Flattening failed. Review the error.") :
					pending > 0 ? FlatText("已停止，未保存。", "Stopped without saving.") :
					FlatText($"已扁平化 {actual} 项。", $"Flattened {actual} items.");
				if (warnings != 0)
					_status.Text += FlatText($" · {warnings} 份已写入，请核对下方提示。", $" · {warnings} written with warnings. Review below.");
				_owner.TxtStatus.Text = _status.Text;
				_host.Visibility = Visibility.Collapsed;
				_report.Visibility = Visibility.Visible;
				_dialog.PrimaryButtonText = "";
				_dialog.CloseButtonText = UiText.L("关闭");
				if (Batch && failed.Count > 0)
				{
					var retry = FlatAction(FlatText("重新预检失败项", "Recheck failed files"), () =>
					{
						_finished = false;
						_host.Visibility = Visibility.Visible;
						_report.Visibility = Visibility.Collapsed;
						if (Reviewing) TogglePreview();
						_dialog.CloseButtonText = UiText.L("取消");
						_rows.Clear();
						_ = CollectAsync(() => Task.FromResult(failed.Select(r => r.Path)), failed);
					});
					retry.Tag = "flatRetryFailed";
					_result.Children.Add(retry);
				}
				if (!copy && completed > 0) _owner.DispatcherQueue.TryEnqueue(() => _dialog.Hide());
			}
			catch (Exception e) { _status.Text = e.Message; Logger.Warn("[Flatten] " + e); }
			finally { End(); if (!_finished) Recount(); }
		}
	}
}
