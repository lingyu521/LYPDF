// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Localization;
using PdfViewer.WinUI.Dialogs;
using Windows.ApplicationModel.DataTransfer;
using Destination = PdfViewer.WinUI.Dialogs.AssemblyMergeDestination;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed partial class RecoveryPicker
	{
		private readonly MainWindow owner;
		private readonly RecoveryInventory inventory;
		private readonly ComboBox category = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
		private readonly ListView list = new() { SelectionMode = ListViewSelectionMode.Single };
		private readonly StackPanel detail = new() { Spacing = 8 };
		private readonly ScrollViewer scroller = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
		private readonly TextBlock notice = VersionNote("");
		private readonly SemaphoreSlim readGate = new(1, 1);
		private RecoveryRow[] visible = [];
		private int generation;
		private bool stopped;
		private object? preferred;
		private readonly string[] labels =
		[
			FlatText("未保存的文档", "Unsaved documents"), FlatText("原文草稿", "Text drafts"),
			FlatText("中断的保存", "Interrupted saves"), FlatText("历史版本", "History")
		];

		internal ContentDialog Dialog { get; } = new()
		{
			Title = FlatText("文件恢复中心", "Recovery Center"),
			CloseButtonText = FlatText("稍后处理", "Later"), DefaultButton = ContentDialogButton.Close
		};
		internal RecoveryPage Page => (RecoveryPage)Math.Max(0, category.SelectedIndex);
		internal RecoveryRow? Selected { get; private set; }
		internal string Command { get; private set; } = "";
		internal string? Relocated { get; private set; }
		internal LocalPdf? Paired { get; private set; }
		internal Destination.SaveReview? Review { get; private set; }
		internal int VersionIndex { get; private set; } = -1;

		private static T Id<T>(T control, string id) where T : FrameworkElement
		{
			AutomationProperties.SetAutomationId(control, id);
			return control;
		}

		private static Button Tool(string label, string id, Action click)
		{
			var button = Id(new Button { Content = label, Padding = new Thickness(9, 4, 9, 4), FontSize = UiTypography.Compact }, id);
			button.Click += (_, _) => click();
			return button;
		}

		private void Run(string command)
		{
			if (stopped) return;
			Command = command;
			Dialog.Hide();
		}

		private static void Row(Grid grid, FrameworkElement control, double? height = null)
		{
			Grid.SetRow(control, grid.RowDefinitions.Count);
			grid.RowDefinitions.Add(new RowDefinition { Height = height switch
			{
				null => GridLength.Auto,
				0 => new GridLength(1, GridUnitType.Star),
				_ => new GridLength(height.Value)
			} });
			grid.Children.Add(control);
		}

		internal RecoveryPicker(MainWindow window, RecoveryInventory data, RecoveryPage page, object? focus, string? message)
		{
			owner = window;
			inventory = data;
			preferred = focus;
			Id(Dialog, "RecoveryCenterDialog");
			Id(category, "RecoveryCategory");
			Id(list, "RecoveryList");
			Id(detail, "RecoveryDetail");
			Id(notice, "RecoveryNotice");
			AutomationProperties.SetName(category, FlatText("记录类别", "Category"));
			AutomationProperties.SetName(list, FlatText("文件和保护时间", "File and time"));
			Dialog.Opened += (_, _) => RecoveryButtonIds(Dialog, "RecoveryPrimary", "RecoverySecondary", "RecoveryLater");
			Dialog.Resources["ContentDialogMaxWidth"] = 940d;
			var size = owner.RootGrid.XamlRoot.Size;
			var layout = new Grid
			{
				ColumnSpacing = 18, RowSpacing = 8, Width = Math.Clamp(size.Width - 110, 250, 835),
				Height = Math.Clamp(size.Height - 210, 235, 492)
			};
			Dialog.Content = layout;
			var sidebar = new Grid { RowSpacing = 8 };
			var tools = new Grid { ColumnSpacing = 6 };
			tools.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			tools.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			tools.Children.Add(category);
			var refresh = Tool(FlatText("刷新", "Refresh"), "RecoveryRefresh", () => Run("refresh"));
			Grid.SetColumn(refresh, 1);
			tools.Children.Add(refresh);
			Row(sidebar, tools);
			Row(sidebar, list, 0);
			var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
			actions.Children.Add(Tool(FlatText("恢复与备份设置…", "Settings…"), "RecoverySettings", () => Run("settings")));
			actions.Children.Add(Tool(FlatText("原有工具…", "More tools…"), "RecoveryLegacy", () => Run("legacy")));
			Row(sidebar, actions);
			scroller.Content = detail;
			if (layout.Width >= 635)
			{
				layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(258) });
				layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
				layout.Children.Add(sidebar);
				Grid.SetColumn(scroller, 1);
				layout.Children.Add(scroller);
			}
			else
			{
				Row(layout, sidebar, Math.Clamp(layout.Height * .42, 135, 185));
				Row(layout, scroller, 0);
			}
			category.ItemsSource = labels.Select((name, i) => $"{name}  ({data.Rows.Count(r => r.Page == (RecoveryPage)i)})").ToArray();
			category.SelectionChanged += (_, _) => ChooseCategory();
			list.SelectionChanged += async (_, _) => await SelectAsync();
			category.SelectedIndex = (int)page;
			if (!string.IsNullOrWhiteSpace(message)) notice.Text = message;
		}

		internal void Stop()
		{
			stopped = true;
			generation++;
			cached = null;
		}

		private void ChooseCategory()
		{
			if (stopped || category.SelectedIndex < 0) return;
			list.SelectedIndex = -1;
			visible = inventory.Rows.Where(r => r.Page == Page).ToArray();
			list.ItemsSource = visible.Select(r =>
			{
				string file = r.Path == "" ? UiText.L("未命名") : Path.GetFileName(r.Path);
				string label = r.Record switch
				{
					DocumentCheckpoint => r.Earlier ? FlatText("较早编辑", "Earlier edits") : FlatText("批注和书签", "Edits"),
					TextDraftRecord d => FlatText($"第 {d.Origin.Page + 1} 页", $"Page {d.Origin.Page + 1}"),
					LocalPdf { Kind: LocalPdfKind.Snapshot } => FlatText("完整快照", "Snapshot"),
					_ => ""
				};
				return file + Environment.NewLine + $"{r.Time.LocalDateTime:yyyy-MM-dd HH:mm}   {label}";
			}).ToArray();
			if (visible.Length == 0) { ResetDetails(); ShowEmpty(); }
			else
			{
				list.SelectedIndex = Math.Max(0, Array.FindIndex(visible, r => preferred is InterruptedSave save &&
					r.Record is DocumentCheckpoint checkpoint ? LinkedCheckpoint(save, checkpoint) : Equals(r.Record, preferred)));
				if (list.SelectedItem != null) list.ScrollIntoView(list.SelectedItem);
			}
			preferred = null;
		}

		private void ResetDetails()
		{
			generation++;
			Selected = null;
			Review = null;
			VersionIndex = -1;
			Relocated = null;
			Paired = null;
			cached = null;
			Dialog.IsPrimaryButtonEnabled = Dialog.IsSecondaryButtonEnabled = false;
			Dialog.PrimaryButtonText = Dialog.SecondaryButtonText = "";
			detail.Children.Clear();
			scroller.ChangeView(null, 0, null, true);
			if (inventory.Incomplete) detail.Children.Add(VersionNote(FlatText(
				"部分记录暂时无法读取，请稍后刷新。", "Some records are unavailable. Refresh later.")));
			notice.Text = "";
			detail.Children.Add(notice);
		}

		private void ShowEmpty()
		{
			notice.Text = inventory.Rows.Count == 0 ? FlatText("暂无待处理记录或历史版本", "No pending items or history.") :
				Page switch
				{
					RecoveryPage.Documents => FlatText("没有可恢复的文档。", "No unsaved documents."),
					RecoveryPage.Drafts => FlatText("没有可找回的原文草稿。", "No text drafts."),
					RecoveryPage.Saves => FlatText("没有待核对的保存。", "No interrupted saves."),
					_ => FlatText("暂无历史版本。就地保存前会按设置备份原件。", "No history. Original versions are backed up before saving according to your settings.")
				};
			foreach (var group in inventory.Rows.GroupBy(r => r.Page))
			{
				int target = (int)group.Key;
				detail.Children.Add(Tool(FlatText($"查看{labels[target]}（{group.Count()}）", $"View {labels[target]} ({group.Count()})"),
					"RecoveryGo" + group.Key, () => category.SelectedIndex = target));
			}
		}

		private bool Current(int request) => request == generation && !stopped && !owner._shutdownRequested;

		private async Task SelectAsync()
		{
			if (stopped) return;
			ResetDetails();
			int index = list.SelectedIndex, request = generation;
			if (index < 0 || index >= visible.Length) return;
			var row = Selected = visible[index];
			try
			{
				var path = VersionNote(row.Path == "" ? UiText.L("未命名") : row.Path);
				path.IsTextSelectionEnabled = true;
				detail.Children.Add(Id(path, "RecoveryFilePath"));
				detail.Children.Add(VersionNote(FlatText("记录时间", "Recorded") + $"   {row.Time.LocalDateTime:yyyy-MM-dd HH:mm:ss}"));
				Dialog.SecondaryButtonText = FlatText("删除记录…", "Delete record…");
				Dialog.IsSecondaryButtonEnabled = true;
				switch (row.Record)
				{
					case TextDraftRecord draft: ShowDraft(draft); break;
					case InterruptedSave save: await ShowSaveAsync(save, request); break;
					default: await ShowPdfAsync(row); break;
				}
			}
			catch (Exception error) when (error is not OutOfMemoryException)
			{
				if (!Current(request)) return;
				Dialog.IsPrimaryButtonEnabled = Dialog.IsSecondaryButtonEnabled = false;
				notice.Text = FlatText("记录已变化或无法读取，请刷新。", "This record changed or cannot be read. Refresh.");
			}
		}

		private void ShowDraft(TextDraftRecord draft)
		{
			var origin = draft.Origin;
			var hasSource = origin.Source != null && origin.Sha256 != null;
			Dialog.PrimaryButtonText = FlatText("核对并定位原文", "Locate original");
			Dialog.IsPrimaryButtonEnabled = hasSource;
			Dialog.SecondaryButtonText = FlatText("删除草稿…", "Delete draft…");
			notice.Text = hasSource ? FlatText("核对原件后才定位。确认后只填入编辑框。", "Verify the source first. Confirm to restore to the editor only.") :
				FlatText("缺少可核对的原件版本，仅能取出文字。", "Original version unavailable. Copy text only.");
			detail.Children.Add(VersionNote(FlatText($"第 {origin.Page + 1} 页，共 {origin.Pages} 页", $"Page {origin.Page + 1} of {origin.Pages}") +
				"   ·   " + DraftScopeName(origin.Scope)));
			var original = RecoveryTextBox(FlatText("原文摘录", "Original excerpt"), origin.Excerpt ?? "", "TextDraftOriginal");
			original.PlaceholderText = FlatText("旧版记录未存摘录，定位成功后可核对原文。", "No excerpt in this older record. Locate to review.");
			detail.Children.Add(original);
			detail.Children.Add(RecoveryTextBox(FlatText("受保护的草稿", "Protected draft"), draft.State.Text, "TextDraftRecoveryText"));
			var copy = Tool(FlatText("复制草稿文字", "Copy draft text"), "TextDraftCopy", () =>
			{
				try
				{
					var data = new DataPackage();
					data.SetText(draft.State.Text);
					Clipboard.SetContent(data);
					notice.Text = FlatText("已复制草稿文字。", "Draft text copied.");
				}
				catch (Exception) { notice.Text = FlatText("复制失败，请选取文字复制。", "Select the text to copy it."); }
			});
			copy.IsEnabled = draft.State.Text.Length > 0;
			detail.Children.Add(copy);
		}

		private async Task ShowSaveAsync(InterruptedSave save, int request)
		{
			Dialog.IsSecondaryButtonEnabled = false;
			Dialog.PrimaryButtonText = UiText.L("另存副本…");
			Dialog.SecondaryButtonText = UiText.L("标记已核对…");
			notice.Text = UiText.L("正在核对文件，请稍候…");
			var store = owner._recoveryStore;
			var review = await Task.Run(() => Destination.Review(store.Saves, save));
			if (!Current(request)) return;
			Review = review;
			notice.Text = ReviewHeading(review.Result);
			if (review.Result == Destination.Outcome.Published)
				detail.Children.Add(VersionNote(FlatText("新版本已写入，请核对保存后的警告与备份。", "New version written. Review warnings and backups.")));
			foreach (var (name, evidence, path) in new[]
			{
				(UiText.L("目标文件"), review.Target, save.Target),
				(UiText.L("临时文件"), review.Staging, save.Staging),
				(UiText.L("原件备份"), review.Backup, save.Backup)
			})
			{
				var line = VersionNote(name + " · " + ReviewEvidence(evidence) + Environment.NewLine + path);
				line.IsTextSelectionEnabled = true;
				detail.Children.Add(line);
			}
			if (review.Result == Destination.Outcome.Unconfirmed)
				detail.Children.Add(VersionNote(FlatText("结果不明，保留记录。请稍后刷新核对。", "Unconfirmed. Keep this record and check later.")));
			else Dialog.IsSecondaryButtonEnabled = true;
			var choices = review.Versions().Select(v => ReviewEvidence(v.Version) + " · " +
				(v.Path == save.Target ? UiText.L("目标文件") : v.Path == save.Backup ? UiText.L("原件备份") : UiText.L("临时文件"))).ToArray();
			if (choices.Length > 0)
			{
				var picker = Id(new ComboBox { ItemsSource = choices, HorizontalAlignment = HorizontalAlignment.Stretch }, "RecoveryVerifiedVersion");
				picker.SelectionChanged += (_, _) =>
				{
					if (Current(request)) Dialog.IsPrimaryButtonEnabled = (VersionIndex = picker.SelectedIndex) >= 0;
				};
				detail.Children.Add(picker);
				picker.SelectedIndex = 0;
			}
			if (review.Target != Destination.Evidence.Candidate)
			{
				var (pending, fallback) = await Task.Run(() => (store.Protected.HasPendingOriginal(save),
					review.Target == Destination.Evidence.Original && review.Staging != Destination.Evidence.Candidate &&
					store.FindAvailable().Any(record => LinkedCheckpoint(save, record))));
				if (!Current(request)) return;
				if (pending) detail.Children.Add(Tool(FlatText("另存本机暂存原版…", "Save staged original as…"), "RecoveryPendingCopy", () => Run("pending")));
				if (fallback) detail.Children.Add(Tool(FlatText("查看关联的批注和书签", "View associated edits"), "RecoveryLinkedEdits", () => Run("fallback")));
			}
			detail.Children.Add(VersionNote(FlatText("只可另存已核实的副本，不覆盖原件。", "Only verified copies can be saved to new files. Originals remain unchanged.")));
		}
	}
}
