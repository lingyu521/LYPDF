// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Drawings;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed partial class RevisionWorkflow
	{
		private int _confirmed;
		private void Reset()
		{
			_running?.Cancel();
			_book = null;
			_old = null;
			Refresh(null);
			_status.Text = FlatText("来源或图号已变更，请重新配对。", "Source or numbering changed. Match again.");
		}

		private void Refresh(DrawingRevisionRow? previous)
		{
			_confirmed = 0;
			var all = _book?.Rows.ToArray() ?? [];
			int[] counts = new int[_states.Length];
			foreach (var row in all)
			{
				counts[(int)row.Match]++;
				if (row.Confirmed) _confirmed++;
			}
			_summary.Text = _book == null ? "" : string.Join("  ·  ", _states.Select((label, i) => $"{label} {counts[i]}")) +
				FlatText($"  ·  已确认 {_confirmed}", $"  ·  {_confirmed} confirmed");
			if (_new.Document.HasSignatures) _summary.Text += FlatText("  ·  新版已签名，仅可核对", "  ·  Signed destination, review only");
			var visible = _filter.SelectedIndex <= 0 ? all : all.Where(r => (int)r.Match == _filter.SelectedIndex - 1).ToArray();
			int index = previous == null ? 0 : Array.FindIndex(visible, row => previous.Old is int page
				? row.Old == page : row.Old == null && row.New == previous.New);
			_rows.ItemsSource = visible;
			if (visible.Length > 0)
			{
				_rows.SelectedIndex = Math.Max(index, 0);
				if (index > 0) _rows.ScrollIntoView(_rows.SelectedItem);
			}
			else _target.Text = "";
			Enable();
		}

		private void Enable()
		{
			bool idle = _running == null;
			bool ready = idle && _book != null && Current;
			bool paired = ready && Selected?.Match == RevisionMatch.Paired;
			_source.IsEnabled = _scheme.IsEnabled = _pair.IsEnabled = idle && _new.Current;
			_pair.Content = _book == null ? FlatText("自动配对", "Match") : FlatText("重新配对", "Rematch");
			_filter.IsEnabled = _rows.IsEnabled = _range.IsEnabled = _check.IsEnabled = ready;
			_target.IsEnabled = _remap.IsEnabled = ready && Selected?.Old != null;
			_skip.IsEnabled = ready && Selected != null;
			_skip.Content = Selected?.Match == RevisionMatch.Skipped ? FlatText("恢复", "Restore") : FlatText("跳过", "Skip");
			_confirm.Content = Selected?.Confirmed == true ? FlatText("取消确认", "Unconfirm") : FlatText("确认页对", "Confirm pair");
			_overlay.IsEnabled = paired;
			_confirm.IsEnabled = _correct.IsEnabled = paired && !_new.Document.HasSignatures;
			_dialog.IsPrimaryButtonEnabled = ready && _confirmed > 0 && !_new.Document.HasSignatures;
			_dialog.IsSecondaryButtonEnabled = !idle;
			_progress.Visibility = idle ? Visibility.Collapsed : Visibility.Visible;
		}

		private bool Valid()
		{
			if (_running != null || _book == null) return false;
			if (Current) return true;
			Reset();
			_status.Text = FlattenSourceChanged().Message;
			return false;
		}

		private void Continue(Next action)
		{
			if (!Valid() || Selected?.Match != RevisionMatch.Paired) return;
			_next = action;
			_dialog.Hide();
		}

		private void Edit(Button command)
		{
			if (!Valid() || Selected is not { } row) return;
			var book = _book!;
			if (command == _remap && row.Old != null)
			{
				if (!int.TryParse(_target.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int page) ||
					page <= 0 || page > book.NewCount)
				{
					_status.Text = FlatText($"请输入新版页码 1–{book.NewCount}。", $"Enter a page number from 1 to {book.NewCount}.");
					return;
				}
				if (book.NewSkipped(page - 1))
				{
					_status.Text = FlatText($"新版第 {page} 页已跳过。请先在「已跳过」中恢复该页。",
						$"New page {page} is skipped. Restore it in the Skipped list first.");
					return;
				}
				if (book.AssignedTo(page - 1) is int used && used != row.Old)
				{
					_status.Text = FlatText($"新版第 {page} 页已分配。请先跳过或改配旧版第 {used + 1} 页。",
						$"New page {page} is in use. Skip or reassign old page {used + 1} first.");
					return;
				}
				if (row.New == page - 1) return;
				book.Remap(row, page - 1);
				if (_filter.SelectedIndex > 1) _filter.SelectedIndex = 1;
				_status.Text = FlatText("已改配。原有校正和确认已清除，请重新预检。", "Reassigned. Alignment and approval cleared. Preview again.");
			}
			else if (command == _skip)
			{
				book.Skip(row);
				_status.Text = FlatText("可在旧版行输入新版页码重新配对。", "Enter the new page on an old row to reassign it.");
			}
			else if (command == _confirm && row.New.HasValue && row.Old.HasValue)
			{
				book.Confirm(row, !row.Confirmed);
				_status.Text = FlatText("预检仅包括已确认的页对。复制前可逐页检查落点。", "Preview includes only confirmed pairs. Review placements before copying.");
			}
			Refresh(row);
		}

		private void Progress(CancellationToken token, string caption, int done, int total)
		{
			if (_running?.Token != token || token.IsCancellationRequested) return;
			_progress.Text = $"{caption}  ·  {done}/{total}";
		}

		private async Task RunAsync(bool pairing)
		{
			if (_running != null || _owner.CannotStartFlatten || !pairing && !Valid()) return;
			if (pairing)
			{
				if ((_source.SelectedItem as ComboBoxItem)?.Tag is not TabSession { Doc.IsDisposed: false } source) return;
				if (!Current) _book = null;
				_old = MigrationVersion.Capture(source);
				Refresh(null);
			}
			using var operation = new CancellationTokenSource();
			_running = operation;
			_owner._annotationApplyBusy = true;
			try
			{
				_status.Text = "";
				_progress.Text = FlatText("正在准备…", "Preparing…");
				Enable();
				await Task.Yield();
				Check(operation.Token);
				if (pairing) await MatchAsync(operation.Token);
				else await CompareAsync(operation.Token);
			}
			catch (OperationCanceledException)
			{
				if (pairing || _status.Text.Length == 0) _status.Text = FlatText("已取消。", "Canceled.");
			}
			catch (Exception ex) { _status.Text = ex.Message; }
			finally
			{
				_owner._annotationApplyBusy = false;
				_running = null;
				if (!Current) Reset();
				Enable();
			}
		}
	}
}
