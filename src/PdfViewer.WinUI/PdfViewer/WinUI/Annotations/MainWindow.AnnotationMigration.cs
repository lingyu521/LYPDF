// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Annotations;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private ContentDialog? _migrationDialog;
	private sealed record MigrationVersion(TabSession Session, PdfDocument Document, int Content, long Revision)
	{
		internal static MigrationVersion Capture(TabSession s) => new(s, s.Doc!, s.Doc!.ContentVersion, s.AnnotationPreviewRevision);
		internal bool Current => Session.Doc == Document && !Document.IsDisposed && Document.ContentVersion == Content &&
			Session.AnnotationPreviewRevision == Revision;
	}

	private void MenuMigrateAnnotations_Click(object sender, RoutedEventArgs e) => RunWindowCommand(ShowMigrationAsync);
	private Task ShowMigrationAsync() => ShowAnnotationPageBatchAsync(true, false, migrate: true);

	private async Task ShowAnnotationPageBatchAsync(bool allPages, bool fromList, bool migrate = false)
	{
		bool Blocked() => CannotStartFlatten || _annotationApplyDialog != null || DialogHost.IsOpen ||
			_doc is not { IsDisposed: false } || SignedDocumentEditingBlocked();
		if (Blocked()) return;
		FinishInlineText();
		if (_contentTextEditor != null && !await CompleteContentTextAsync()) return;
		if (Blocked()) return;
		var destination = MigrationVersion.Capture(_s);
		TabSession[] sources = [];
		HashSet<string>? selection = null;
		if (migrate)
		{
			sources = _book.Sessions.Where(s => s != _s && s.Doc is { IsDisposed: false } && s.Doc != _doc).ToArray();
			if (sources.Length == 0)
			{
				await DialogHost.ShowAsync(new ContentDialog { Title = FlatText("批注迁移", "Migrate annotations"),
					CloseButtonText = UiText.L("关闭"),
					Content = FlatText("请在同一窗口打开两份 PDF，切换到接收批注的文档，再选择「批注迁移」。",
						"Open both PDFs in this window. Switch to the destination and choose Migrate annotations.") }, RootGrid);
				return;
			}
		}
		else
		{
			try { selection = GetSelectedAnnotationSet(fromList).Select(a => a.Id).ToHashSet(StringComparer.Ordinal); }
			catch (InvalidOperationException ex) { TxtStatus.Text = ex.Message; return; }
			if (selection.Count == 0)
			{
				TxtStatus.Text = UiText.L("请先选中要应用的批注或批注组。");
				return;
			}
		}

		var batch = new AnnotationBatchDialog(this, destination, selection, allPages, sources);
		_annotationApplyDialog = batch.Dialog;
		if (migrate) _migrationDialog = batch.Dialog;
		try { await DialogHost.ShowAsync(batch.Dialog, RootGrid); }
		finally
		{
			batch.Stop();
			if (_migrationDialog == batch.Dialog) _migrationDialog = null;
			if (_annotationApplyDialog == batch.Dialog) _annotationApplyDialog = null;
		}
	}

	private sealed partial class AnnotationBatchDialog
	{
		private readonly ComboBox _source = Picker(FlatText("来源文档", "Source PDF"), "migrationSource");
		private readonly ComboBox _mode = Picker(FlatText("对应方式", "Match by"), "migrationMode");
		private readonly ComboBox _scheme = Picker(FlatText("图号来源", "Drawing numbers"), "migrationScheme");
		private readonly ComboBox _kind = Picker(FlatText("批注类型", "Type"), "migrationKind");
		private readonly ComboBox _author = Picker(FlatText("批注作者", "Author"), "migrationAuthor");
		private readonly TextBox _custom = Identify(new TextBox
		{
			Header = FlatText("来源页 = 目标页", "Source = destination"), PlaceholderText = "1-3=5-7, 4=2",
			AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 78
		}, "migrationCustom");
		private readonly TextBlock _hint = Caption();
		private string? _catalogError;
		private MigrationPair[]? _confirmedPairs;
		private MigrationVersion? _confirmedSource;
		internal bool Committed { get; private set; }

		internal void UseConfirmedPairs(MigrationVersion source, MigrationPair[] confirmed)
		{
			if (!Migrating || !source.Current || source != _origin || confirmed.Length == 0) throw FlattenSourceChanged();
			_confirmedSource = source;
			_confirmedPairs = confirmed.ToArray();
			_source.IsEnabled = _mode.IsEnabled = false;
			_mode.ItemsSource = new[] { FlatText("已确认页对", "Confirmed pairs") };
			_mode.SelectedIndex = 0;
			_hint.Text = FlatText($"仅迁移已确认的 {confirmed.Length} 对。下方按旧版页码进一步筛选，取消可返回改配或校正。",
				$"Only the {confirmed.Length} confirmed pairs are included. Filter old page numbers below or cancel to adjust alignment.");
			Invalidate();
		}

		private void SetupMigration(TabSession[] sources)
		{
			foreach (var session in sources)
			{
				var item = new ComboBoxItem { Content = FileCaption(session), Tag = session };
				ToolTipService.SetToolTip(item, session.TabTooltip);
				_source.Items.Add(item);
			}
			_source.SelectedIndex = 0;
			var target = new TextBox { Header = FlatText("目标文档（当前）", "Destination (current)"),
				IsReadOnly = true, Text = FileCaption(_destination.Session) };
			ToolTipService.SetToolTip(target, _destination.Session.TabTooltip);
			_mode.ItemsSource = new[] { FlatText("按页码", "Page number"), FlatText("按图号", "Drawing number"),
				FlatText("自定义", "Custom") };
			_mode.SelectedIndex = 0;
			_scheme.Items.Add(new ComboBoxItem { Content = FlatText("页面标签为图号", "Use page labels") });
			try
			{
				foreach (var s in UsableDrawingSchemes(_owner.DrawingTemplates.ReadCatalog()))
					_scheme.Items.Add(new ComboBoxItem { Content = s.Name, Tag = s.Id });
			}
			catch (Exception ex) { _catalogError = DrawingTemplateError(ex); }
			_scheme.SelectedIndex = 0;
			_filters.Children.Add(Row(_source, target));
			_filters.Children.Add(Row(_mode, _kind, _author));
			_filters.Children.Add(_scheme);
			_filters.Children.Add(_custom);
			_filters.Children.Add(_hint);
			_source.SelectionChanged += (_, _) => ChangeSource();
			_mode.SelectionChanged += (_, _) => UpdateMapping();
			_scheme.SelectionChanged += (_, _) => UpdateMapping();
			_kind.SelectionChanged += (_, _) => Invalidate();
			_author.SelectionChanged += (_, _) => Invalidate();
			_custom.TextChanging += (_, _) => Invalidate();
			ChangeSource();
			UpdateMapping();

			static string FileCaption(TabSession s) => $"{s.DisplayName}  ·  {s.Doc!.PageCount} " + FlatText("页", "pages");
		}

		private void ChangeSource()
		{
			Invalidate();
			if ((_source.SelectedItem as ComboBoxItem)?.Tag is not TabSession { Doc.IsDisposed: false } session) return;
			_origin = MigrationVersion.Capture(session);
			var items = AnnotationFlattenPlan.Inspect(session.AnnotsByPage, []);
			_kind.Items.Clear();
			_author.Items.Clear();
			_kind.Items.Add(new ComboBoxItem { Content = UiText.L("全部类型") });
			_author.Items.Add(new ComboBoxItem { Content = FlatText("全部作者", "All authors") });
			foreach (var key in items.Select(i => i.Kind).Distinct().Order())
				_kind.Items.Add(new ComboBoxItem { Content = FlattenLabel(key).Label, Tag = key });
			foreach (var name in items.SelectMany(i => i.Authors).Distinct().Order())
				_author.Items.Add(new ComboBoxItem { Content = FlattenAuthor(name), Tag = name });
			_kind.SelectedIndex = _author.SelectedIndex = 0;
			_custom.Text = _exclude.Text = "";
			_range.Text = "*";
			_parity.SelectedIndex = 0;
			_scope.SelectedIndex = 1;
		}

		private void UpdateMapping()
		{
			Invalidate();
			_scheme.Visibility = Show(_mode.SelectedIndex == 1);
			_custom.Visibility = Show(_mode.SelectedIndex == 2);
			_hint.Text = _mode.SelectedIndex switch
			{
				1 when _scheme.SelectedIndex == 0 => _catalogError ?? FlatText("完整标签须在两份文件中各自唯一，空白和重复图号将跳过。",
					"Use unique page labels in both PDFs. Blank or duplicate numbers are skipped."),
				1 => FlatText("读取两份图册的图框。只匹配唯一且无需复核的图号。", "Match unique, verified title block numbers in both PDFs."),
				2 => FlatText("两侧页数须相同，目标页不能重复。下方范围继续筛选来源页。", "Use equal ranges and distinct destinations. The filters below apply to source pages."),
				_ => FlatText("按实际页码对应，保留原有批注。按可见页面右下角对齐，保持纸面尺寸。", "Match physical pages. Keep existing annotations, size and distance from the visible bottom right.")
			};
		}

		private async Task<MigrationPair[]> MapAsync(int[] pages, CancellationToken token)
		{
			if (!Migrating) return pages.Select(page => new MigrationPair(_sourcePage, page)).ToArray();
			if (_confirmedPairs != null)
			{
				var selected = pages.ToHashSet();
				return _confirmedPairs.Where(pair => selected.Contains(pair.Source)).ToArray();
			}
			int count = _destination.Document.PageCount;
			if (_mode.SelectedIndex == 2)
			{
				var include = pages.ToHashSet();
				return AnnotationMigration.Custom(_custom.Text, _origin.Document.PageCount, count)
					.Where(pair => include.Contains(pair.Source)).ToArray();
			}
			if (_mode.SelectedIndex == 0) return AnnotationMigration.ByPage(pages, count);
			string? id = (_scheme.SelectedItem as ComboBoxItem)?.Tag as string;
			var left = await Reader.NumbersAsync(_origin, id, FlatText("来源", "Source"), token);
			var right = await Reader.NumbersAsync(_destination, id, FlatText("目标", "Destination"), token);
			return AnnotationMigration.ByNumber(pages, left, right);
		}
		private MigrationReader Reader => new(_owner, Check, UpdateProgress);
	}
}
