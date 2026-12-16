// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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

	private sealed class FlattenPanel
	{
		private readonly MainWindow _owner;
		private readonly FlattenScope _scope;
		private readonly int _page;
		private readonly string _mine;
		private readonly bool _narrow;
		internal readonly ContentDialog _dialog;
		private readonly FlatFilter _kinds, _authors;
		private readonly StackPanel _form = new() { Spacing = 8 };
		private readonly StackPanel _files = new() { Spacing = 2 };
		private readonly ContentControl _host = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
		private readonly StackPanel _result = new() { Spacing = 4 };
		private readonly TextBlock _summary = Caption("");
		private readonly TextBlock _notice = Caption("");
		private readonly TextBlock _status = Caption("");
		private readonly TextBlock _output = Caption("");
		private readonly CheckBox _copy = FlatCheck(FlatText("另存完整副本", "Save a full copy"), false);
		private readonly CheckBox _recursive = FlatCheck(FlatText("含子文件夹", "Subfolders"), false);
		private readonly StackPanel _preview = new() { Spacing = 2 };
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
			internal bool Enabled = file != null;
			internal bool Invalid;
			internal HashSet<int> Pages = [];
			internal List<FlattenItem> Items = [];
			internal FlattenItem[] Selected = [];
			internal string? Output;
			internal readonly TextBlock Status = Caption("");
		}

		private static TextBlock Caption(string text) => new() { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap };
		private static StackPanel Line(params UIElement[] children)
		{
			var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
			foreach (var item in children) line.Children.Add(item);
			return line;
		}

		public FlattenPanel(MainWindow owner, FlattenScope scope)
		{
			_owner = owner;
			_scope = scope;
			_page = owner._page;
			_mine = AnnotationFlattenPlan.Author(owner._viewerPreferences.EffectiveAnnotationAuthor);
			double width = Math.Clamp((owner.RootGrid.XamlRoot?.Size.Width ?? 1000) - 70, 320, 780);
			_narrow = width < 695;
			_dialog = new ContentDialog
			{
				Title = (scope switch { FlattenScope.Page => owner.CmdMenuFlattenPage.Text, FlattenScope.Document => owner.CmdMenuFlattenAll.Text,
					_ => FlatText("扁平化注释 · 添加文档", "Flatten annotations · Add documents") }).TrimEnd('…'),
				Tag = "flatten" + scope, DefaultButton = ContentDialogButton.Close,
				CloseButtonText = UiText.L("取消"), IsPrimaryButtonEnabled = false
			};
			_dialog.Resources["ContentDialogMaxWidth"] = width;
			_dialog.Resources["ContentDialogMinWidth"] = width;
			_kinds = new(false, _mine, Recount);
			_authors = new(true, _mine, Recount);
			if (Batch) AddBatchControls();
			var filters = new Grid { ColumnSpacing = 14, RowSpacing = 6 };
			filters.ColumnDefinitions.Add(new ColumnDefinition());
			filters.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			if (_narrow)
			{
				filters.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
				Grid.SetRow(_authors.View, 1);
			}
			else
			{
				filters.ColumnDefinitions.Add(new ColumnDefinition());
				Grid.SetColumn(_authors.View, 1);
			}
			filters.Children.Add(_kinds.View);
			filters.Children.Add(_authors.View);
			_form.Children.Add(filters);
			if (Batch)
			{
				_form.Children.Add(Line(FlatAction(FlatText("统一输出目录…", "Output folder…"), PickDestination),
					FlatAction(FlatText("恢复默认", "Reset"), () => { _folder = null; Recount(); })));
				_form.Children.Add(_output);
			}
			else
			{
				_copy.Click += (_, _) => Recount();
				_form.Children.Add(_copy);
			}
			_summary.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
			_form.Children.Add(_summary);
			_form.Children.Add(_notice);
			var details = FlatAction(FlatText("查看处理明细", "Review details"), TogglePreview);
			_form.Children.Add(details);
			details.Click += (_, _) => details.Content = _preview.Children.Count == 0 ? FlatText("查看处理明细", "Review details") : FlatText("收起明细", "Hide details");
			_form.Children.Add(_preview);
			_host.Content = _form;
			_status.Visibility = Visibility.Collapsed;
			_status.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
				_status.Visibility = _status.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible);
			_dialog.Content = new ScrollViewer { Content = new StackPanel { Spacing = 5, Children = { _host, _progress, _status, _result } },
				MaxHeight = Math.Max(170, DialogHost.ComputeMaxHeight(owner.RootGrid.XamlRoot) - 145) };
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

		public async Task ShowAsync()
		{
			if (!Batch)
			{
				var session = _owner._s;
				var file = await _owner.InspectFlattenAsync(session.FilePath ?? "", session);
				if (file.Source != _owner._doc || _owner._shutdownRequested || _page != _owner._page) return;
				string scope = _scope == FlattenScope.Page
					? FlatText($"第 {_page + 1} / {file.Pages} 页  {file.Label}", $"Page {_page + 1} of {file.Pages}  {file.Label}")
					: FlatText($"全部 {file.Pages} 页", $"All {file.Pages} pages");
				_form.Children.Insert(0, Caption($"{session.DisplayName}    ·    {scope}"));
				_rows.Add(new(file.Path, file, _scope == FlattenScope.Page ? (_page + 1).ToString() : "*"));
				if (session.RequiresSaveAs) { _copy.IsChecked = true; _copy.IsEnabled = false; }
			}
			Refresh();
			await DialogHost.ShowAsync(_dialog, _owner.RootGrid);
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
			var clear = FlatAction(FlatText("清空", "Clear"), () => { _rows.Clear(); DrawRows(); Refresh(); });
			var actions = Line(add, tabs);
			_form.Children.Add(actions);
			if (_narrow) _form.Children.Add(Line(folder, _recursive, clear));
			else { actions.Children.Add(folder); actions.Children.Add(_recursive); actions.Children.Add(clear); }
			_form.Children.Add(new ScrollViewer { Content = _files, MaxHeight = 136 });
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
			_dialog.IsPrimaryButtonEnabled = false;
			_status.Text = "";
			_result.Children.Clear();
		}
		private void End()
		{
			_progress.Visibility = Visibility.Collapsed;
			_host.IsEnabled = true;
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
						if (!ids.Add(identity)) continue;
						var session = _owner._book.Sessions.FirstOrDefault(s => s.Doc != null && s.FilePath != null &&
							(s.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase) || AssemblyMergeDestination.ExistingIdentity(s.FilePath) == identity));
						var file = await _owner.InspectFlattenAsync(path, session, token: token);
						_rows.Add(new(path, file, retries?.FirstOrDefault(r => r.Path == path)?.Range ?? FlatText("全部", "All")));
					}
					catch (Exception e) when (e is not OperationCanceledException)
					{ _rows.Add(new(path, null, "", e.Message)); }
				}
				_status.Text = unsaved ? FlatText("未命名文档请先保存。", "Save untitled documents first.") : "";
			}
			catch (OperationCanceledException) { _status.Text = FlatText("预检已停止", "Check stopped"); }
			catch (Exception e) { _status.Text = e.Message; }
			finally { End(); DrawRows(); Refresh(); }
		}

		private Grid FileGrid()
		{
			var grid = new Grid { ColumnSpacing = 5 };
			foreach (var width in (_narrow ? new[] { -1, 83, -1, 30 } : new[] { -2, 90, 104, -2, 30 }))
				grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Abs(width), width < 0 ? GridUnitType.Star : GridUnitType.Pixel) });
			return grid;
		}

		private void DrawRows()
		{
			_files.Children.Clear();
			if (_rows.Count != 0 && !_narrow)
			{
				var head = FileGrid();
				string[] names = [FlatText("文件名", "File"), FlatText("页数 · 来源", "Pages · Source"),
					FlatText("处理页码", "Range"), FlatText("预检结果", "Preview")];
				for (int i = 0; i < names.Length; i++)
				{
					var text = Caption(names[i]);
					text.Opacity = .75;
					Grid.SetColumn(text, i);
					head.Children.Add(text);
				}
				_files.Children.Add(head);
			}
			if (_rows.Count == 0)
				_files.Children.Add(Caption(FlatText("拖入 PDF，或添加文件。页码可填 1,3-5。", "Drop PDFs here or add files. Use page ranges such as 1,3-5.")));
			foreach (var row in _rows)
			{
				var file = row.File;
				var active = FlatCheck("", row.Enabled);
				active.Content = new TextBlock { Text = Path.GetFileName(row.Path), TextTrimming = TextTrimming.CharacterEllipsis };
				active.IsEnabled = file != null;
				active.Click += (_, _) => { row.Enabled = active.IsChecked == true; Refresh(); };
				ToolTipService.SetToolTip(active, row.Path);
				var range = new TextBox { Text = row.Range, MinHeight = 28, FontSize = 13, Padding = new Thickness(5,2,4,2),
					PlaceholderText = "1,3-5", IsEnabled = file != null };
				ToolTipService.SetToolTip(range, FlatText("全部、单页或范围，如 1,3-5", "All, a page or a range such as 1,3-5"));
				row.RangeInput = range;
				range.TextChanging += (input, _) =>
				{
					if (row.Range == input.Text) return;
					row.Range = input.Text;
					Refresh();
				};
				var remove = FlatAction("×", () => { _rows.Remove(row); DrawRows(); Refresh(); });
				ToolTipService.SetToolTip(remove, FlatText("移除", "Remove"));
				var source = file == null ? "—" : file.Pages + " · " + (file.Session == null ? FlatText("磁盘", "Disk") :
					file.Session.HasUnsavedChanges ? FlatText("含修改", "Edited") : FlatText("标签页", "Open"));
				var info = Caption(source);
				var grid = FileGrid();
				grid.MinHeight = 32;
				grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
				if (_narrow) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
				void Put(FrameworkElement element, int col, int small, int line = 1)
				{
					Grid.SetColumn(element, _narrow ? small : col);
					Grid.SetRow(element, _narrow ? line : 0);
					element.VerticalAlignment = VerticalAlignment.Center;
					grid.Children.Add(element);
				}
				Put(active, 0, 0, 0); Put(info, 1, 0); Put(range, 2, 1); Put(row.Status, 3, 2); Put(remove, 4, 3, 0);
				if (_narrow) Grid.SetColumnSpan(active, 3);
				_files.Children.Add(grid);
			}
		}

		private void Refresh()
		{
			var available = new List<(Row Row, FlattenItem Mark)>();
			foreach (var row in _rows)
			{
				row.Invalid = row.Enabled && row.File != null && !AnnotationFlattenPlan.TryPages(row.Range, row.File.Pages, out row.Pages);
				row.Items = row.Enabled && !row.Invalid && row.File != null ? row.File.Items.Where(i => row.Pages.Contains(i.Page)).ToList() : [];
				available.AddRange(row.Items.Where(i => i.Protection == FlattenProtection.None).Select(i => (row, i)));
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

		private FlattenProtection Reason(FlattenItem mark) => mark.Reason(_kinds.Selected, _authors.Selected);
		private void Recount()
		{
			var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			int total = 0, count = 0, replies = 0, touched = 0;
			foreach (var row in _rows)
			{
				row.Selected = row.Items.Where(a => Reason(a) == FlattenProtection.None).ToArray();
				row.Output = null;
				int n = row.Selected.Length;
				total += row.Items.Count;
				count += n;
				replies += row.Selected.Sum(a => a.Replies.Length);
				touched += row.Selected.Select(a => a.Page).Distinct().Count();
				row.Status.Text = row.Error ?? (!row.Enabled ? FlatText("未选", "Skipped") :
					row.Invalid ? FlatText("页码无效", "Invalid range") : n == 0 ? FlatText("无匹配项", "No matches") :
					FlatText($"处理 {n} · 保留 {row.Items.Count-n}", $"Flatten {n} · Keep {row.Items.Count-n}"));
				if (Batch) ToolTipService.SetToolTip(row.Status, row.Error);
				if (!Batch || n == 0) continue;
				string dir = _folder ?? Path.Combine(Path.GetDirectoryName(row.Path)!, "扁平化");
				string stem = Path.GetFileNameWithoutExtension(row.Path) + "_扁平化";
				string path = Path.Combine(dir, stem + ".pdf");
				for (int k = 2; File.Exists(path) || Directory.Exists(path) || !reserved.Add(path); k++)
					path = Path.Combine(dir, $"{stem} ({k}).pdf");
				row.Output = path;
				ToolTipService.SetToolTip(row.Status, path);
			}
			_output.Text = _folder ?? FlatText("各原文件目录下的「扁平化」文件夹 · 同名自动编号", "A separate subfolder per source · Auto-number duplicates");
			_summary.Text = FlatText($"共 {total} 项    拟扁平化 {count} 项（{touched} 页）    保留 {total-count} 项",
				$"{total} total    Flatten {count} on {touched} pages    Keep {total-count}");
			var notes = new List<string>();
			if (replies != 0) notes.Add(FlatText($"将随父批注移除 {replies} 条回复。", $"Removes {replies} linked replies."));
			if (_rows.Any(r => r.Selected.Length > 0 && r.File!.Hidden))
				notes.Add(FlatText("LY-Marks 图层已隐藏，输出后仍保持隐藏。", "LY-Marks will remain hidden."));
			if (!Copy) notes.Add(FlatText("将保存当前文件及其他未保存的修改。本次会话可撤销。", "Saves all pending changes to the file. Undo is available in this session."));
			else notes.Add(FlatText("保留原件和所有页面，仅固定所选批注。", "Keeps originals and all pages. Only selected annotations are flattened."));
			_notice.Text = string.Join("  ", notes);
			_dialog.PrimaryButtonText = Copy ? FlatText($"生成副本（{count}）", $"Save copies ({count})") :
				FlatText($"扁平化并保存（{count}）", $"Flatten and save ({count})");
			_dialog.IsPrimaryButtonEnabled = !Busy && !_finished && count > 0 && !_rows.Any(r => r.Invalid);
			if (_preview.Children.Count > 0) ShowPreview();
		}

		private void TogglePreview()
		{
			if (_preview.Children.Count > 0) _preview.Children.Clear();
			else ShowPreview();
		}

		private void ShowPreview()
		{
			_preview.Children.Clear();
			var descriptions = new List<(string Text, Row Row, int Page)>();
			foreach (var row in _rows.Where(r => r.Enabled))
			{
				descriptions.Add((row.Path + (row.Output == null ? "" : "\n→ " + row.Output), row, -1));
				foreach (var group in row.Items.GroupBy(a => (a.Page, a.Kind, Author: string.Join("、", a.Authors.Select(FlattenAuthor)), Result: Reason(a))))
				{
					var (page, type, author, reason) = group.Key;
					string outcome = reason switch
					{
						FlattenProtection.None => FlatText("扁平化", "Flatten"),
						FlattenProtection.Incomplete => FlatText("组不完整或标识重复", "Incomplete or ambiguous"),
						FlattenProtection.Locked => FlatText("已锁定", "Locked"),
						FlattenProtection.GroupAuthor => FlatText("组内作者未全选", "Mixed authors"),
						FlattenProtection.ReplyAuthor => FlatText("回复作者未选", "Unselected reply author"),
						FlattenProtection.Author or FlattenProtection.Type => FlatText("不符合筛选", "Filtered out"),
						_ => FlatText("不支持，保留", "Unsupported, kept")
					};
					descriptions.Add(($"{page+1}    {FlattenLabel(type).Label} × {group.Count()}    {author}    ·    {outcome}", row, page));
				}
			}
			var list = new ListView { MaxHeight = 185, IsItemClickEnabled = true, SelectionMode = ListViewSelectionMode.None,
				ItemsSource = descriptions.Select((item, index) => $"{index + 1}   {item.Text}").ToArray() };
			list.ItemClick += (_, e) =>
			{
				int at = list.Items.IndexOf(e.ClickedItem);
				if (at < 0) return;
				var target = descriptions[at];
				if (target.Page >= 0 && target.Row.File?.Source == _owner._doc && _owner._doc != null) _owner.GoToPage(target.Page);
				_status.Text = target.Text;
			};
			_preview.Children.Add(list);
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
			var jobs = _rows.Where(r => r.Selected.Length > 0).ToArray();
			if (jobs.Length == 0) return;
			Begin();
			var token = _operation!.Token;
			var failed = new List<Row>();
			int completed = 0, skipped = _rows.Count - jobs.Length, actual = 0, partial = 0;
			if (Batch)
				foreach (var skippedRow in _rows.Where(r => r.Selected.Length == 0))
					_result.Children.Add(Caption(Path.GetFileName(skippedRow.Path) + " · " + skippedRow.Status.Text));
			bool copy = Copy;
			try
			{
				if (!Batch && copy)
				{
					var row = jobs[0];
					row.Output = Win32FileDialog.SelectNewPdfPath(WindowNative.GetWindowHandle(_owner),
						FilePickers.DirOf(row.Path), Path.GetFileNameWithoutExtension(row.File!.Session!.DisplayName) + "_扁平化",
						FlatText("生成扁平化副本", "Save flattened copy"));
					if (row.Output == null) return;
					if (File.Exists(row.Output)) throw new IOException(FlatText("目标已存在，请使用新文件名。", "Choose an unused filename."));
				}
				int index = 0;
				foreach (var row in jobs)
				{
					if (token.IsCancellationRequested) break;
					var file = row.File!;
					string step = $"{++index} / {jobs.Length}    {Path.GetFileName(row.Path)}";
					_status.Text = step;
					int jobIndex = index;
					var progress = new Progress<int>(page =>
					{
						if (Busy && !token.IsCancellationRequested && index == jobIndex)
							_status.Text = step + FlatText($" · 第 {page} 页", $" · Page {page}");
					});
					try
					{
						await _owner.PrepareFlattenAsync(file, row.Selected, copy ? row.Output : null, progress, token);
						if (!copy && !await _owner.PersistAndReloadAsync(UiText.L("扁平化注释"), file.Source))
							throw new IOException(_owner.TxtStatus.Text);
						completed++;
						actual += row.Selected.Length;
						if (row.Items.Count > row.Selected.Length) partial++;
						if (copy)
						{
							string path = row.Output!;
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
					catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
					catch (Exception e)
					{
						failed.Add(row);
						Logger.Warn("[Flatten] " + e);
						_result.Children.Add(Caption(Path.GetFileName(row.Path) + " · " + e.Message));
					}
				}
				_finished = true;
				int pending = jobs.Length - completed - failed.Count;
				_status.Text = Batch ? FlatText($"成功 {completed} 份（部分保留 {partial}） · 跳过 {skipped} · 失败 {failed.Count} · 未执行 {pending} · 已扁平化 {actual} 项",
					$"{completed} saved ({partial} partial) · {skipped} skipped · {failed.Count} failed · {pending} pending · {actual} flattened") :
					FlatText($"已扁平化 {actual} 项。", $"Flattened {actual} items.");
				_owner.TxtStatus.Text = _status.Text;
				_host.Visibility = Visibility.Collapsed;
				_dialog.PrimaryButtonText = "";
				_dialog.CloseButtonText = UiText.L("关闭");
				if (Batch && failed.Count > 0)
					_result.Children.Add(FlatAction(FlatText("重新预检失败项", "Recheck failed files"), () =>
					{
						_finished = false;
						_host.Visibility = Visibility.Visible;
						_dialog.CloseButtonText = UiText.L("取消");
						_rows.Clear();
						_ = CollectAsync(() => Task.FromResult(failed.Select(r => r.Path)), failed);
					}));
				if (!copy && completed > 0) _owner.DispatcherQueue.TryEnqueue(() => _dialog.Hide());
			}
			catch (Exception e) { _status.Text = e.Message; Logger.Warn("[Flatten] " + e); }
			finally { End(); if (!_finished) Recount(); }
		}
	}
}
