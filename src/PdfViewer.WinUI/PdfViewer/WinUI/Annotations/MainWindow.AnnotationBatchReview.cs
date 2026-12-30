// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PdfViewer.Annotations;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed partial class AnnotationBatchDialog
	{
		private enum Step { Load, Review, Commit }
		private CancellationTokenSource? _running;
		private AnnotationBatchPlan? _plan;
		private int _revision;
		private int _reviewed;

		private void Invalidate()
		{
			_revision++;
			_plan = null;
			Dialog.IsPrimaryButtonEnabled = false;
			_rows.ItemsSource = null;
			_placement.Children.Clear();
			_details.Text = FlatText("选择预检行查看落点", "Select a row to view placement");
			_status.Text = FlatText("请预检。保留目标页已有批注，批注组和回复一同复制。", "Preview first. Keep existing annotations and copy groups with replies.");
		}

		internal void Stop()
		{
			if (_running == null) return;
			_running.Cancel();
			_stop.IsEnabled = false;
			_status.Text = FlatText("正在停止…", "Stopping…");
		}

		private void Check(CancellationToken token)
		{
			token.ThrowIfCancellationRequested();
			if (_owner._shutdownRequested || _owner._annotationApplyDialog != Dialog ||
				_owner._s != _destination.Session || _owner._book.Active != _destination.Session ||
				!_destination.Current || !_origin.Current ||
				(_confirmedSource != null && _origin != _confirmedSource) ||
				(Migrating ? !_owner._book.Sessions.Contains(_origin.Session) ||
					(_source.SelectedItem as ComboBoxItem)?.Tag != _origin.Session : _owner._page != _sourcePage))
				throw FlattenSourceChanged();
		}

		private void CheckOutline()
		{
			if (_outline == null) return;
			if (_pending != _origin.Session.PendingBookmarks || _pending != null &&
				!_outline.SequenceEqual(PdfExtractionSelection.Bookmarks(_pending, _origin.Document.PageCount, ExtractEnglish)))
				throw FlattenSourceChanged();
		}

		private void Busy(bool active)
		{
			_owner._annotationApplyBusy = active;
			_filters.IsHitTestVisible = !active;
			foreach (var control in new Control[] { _source, _mode, _scheme, _kind, _author, _custom,
				_scope, _search, _choices, _parity, _exclude, _skip }) control.IsEnabled = !active;
			if (_confirmedPairs != null) _source.IsEnabled = _mode.IsEnabled = false;
			_range.IsEnabled = !active && _scope.SelectedIndex == 1;
			_stop.IsEnabled = active;
			_progressArea.Visibility = Show(active);
			_progress.Value = 0;
			_progress.IsIndeterminate = active;
			Dialog.IsSecondaryButtonEnabled = !active;
			Dialog.IsPrimaryButtonEnabled = !active && _plan?.CanCommit == true && _reviewed == _revision;
		}

		private async Task RunAsync(Step step)
		{
			if (_running != null || _owner.CannotStartFlatten || _owner.SignedDocumentEditingBlocked()) return;
			using var operation = new CancellationTokenSource();
			var token = operation.Token;
			_running = operation;
			bool committed = false;
			try
			{
				if (step != Step.Commit) Invalidate();
				Busy(true);
				await Task.Yield();
				Check(token);
				if (step == Step.Load || _scope.SelectedIndex >= 2 && !_hasChoices)
				{
					_status.Text = FlatText("正在读取选页信息…", "Loading page choices…");
					await LoadChoicesAsync(token);
					return;
				}
				CheckOutline();
				if (step == Step.Review)
				{
					await ReviewAsync(token);
					return;
				}
				var plan = _plan;
				if (plan?.CanCommit != true || _reviewed != _revision) throw FlattenSourceChanged();
				string caption = FlatText("正在准备批注", "Preparing annotations");
				_status.Text = caption;
				var progress = new Progress<int>(n => UpdateProgress(token, caption, n, plan.PageCount));
				var copies = await Task.Run(() => plan.Prepare(token, progress), token);
				Check(token);
				CheckOutline();
				// No await, document mutation or native work between the last version
				// check and the single existing insertion/undo transaction.
				_owner._annotationApplyBusy = false;
				if (plan != _plan || _reviewed != _revision || _owner.CannotStartFlatten || _owner.SignedDocumentEditingBlocked())
					throw FlattenSourceChanged();
				_owner.CommitAnnotationsToPages(_destination.Session, copies);
				committed = Committed = true;
				_owner.TxtStatus.Text = FlatText($"已向 {copies.Length} 页复制 {plan.Rows.Sum(r => r.Count)} 项批注，跳过重复 {plan.Rows.Sum(r => r.SkippedDuplicates)} 项。可整批撤销，Ctrl+S 保存。",
					$"Copied {plan.Rows.Sum(r => r.Count)} annotations to {copies.Length} pages. Skipped {plan.Rows.Sum(r => r.SkippedDuplicates)} duplicates. Undo as one action. Ctrl+S to save.");
			}
			catch (OperationCanceledException) { Fail(FlatText("已停止，未修改文档。", "Stopped. No changes made.")); }
			catch (AnnotationIssueConflictException ex)
			{
				Fail(FlatText($"目标第 {ex.Page + 1} 页的问题 {ex.IssueId:D} 已有不同记录或位置。请复核或排除此页，原记录已保留。",
					$"Issue {ex.IssueId:D} on target page {ex.Page + 1} has a different revision or placement. Review or exclude this page. The existing record was kept."));
			}
			catch (AnnotationPageApplyLimitException ex) { Fail(ApplyLimitMessage(ex)); }
			catch (FormatException ex) when (Migrating && _mode.SelectedIndex == 2)
			{
				Fail(FlatText("请检查来源范围及对应页码，两侧等长且目标页不重复。示例  1-3=5-7, 4=2",
					"Check source filters, range lengths and duplicate destinations. Example  1-3=5-7, 4=2") +
					(ex.Message.Contains('·') ? "  " + ex.Message : ""));
			}
			catch (Exception ex) { Fail(ex.Message); }
			finally
			{
				_running = null;
				Busy(false);
				if (committed) Dialog.Hide();
			}

			void Fail(string message) { Invalidate(); _status.Text = message; }
		}

		private async Task ReviewAsync(CancellationToken token)
		{
			int revision = _revision;
			var options = new AnnotationBatchOptions(_skip.IsChecked == true, _selection,
				(_kind.SelectedItem as ComboBoxItem)?.Tag as string, (_author.SelectedItem as ComboBoxItem)?.Tag as string);
			int[] pages = SelectedPages();
			var pairs = await MapAsync(pages, token);
			Check(token);
			if (pairs.Length == 0)
			{
				_status.Text = FlatText("筛选后没有可用页面，请检查选择、原页、奇偶和排除页。", "No pages remain. Check your selection, source page, parity and exclusions.");
				return;
			}
			var source = await Reader.ReadAsync(_origin, pairs.Select(p => p.Source), FlatText("核对来源页", "Checking source"), token);
			var target = await Reader.ReadAsync(_destination, pairs.Where(p => p.Target.HasValue).Select(p => p.Target!.Value),
				FlatText("核对目标页", "Checking destination"), token);
			string caption = FlatText("核对落点和重复批注", "Checking placement and duplicates");
			_status.Text = caption;
			var progress = new Progress<int>(n => UpdateProgress(token, caption, n, pairs.Length));
			var (plan, lines) = await Task.Run(() =>
			{
				var review = AnnotationBatchPlan.Review(pairs, source, target, options, token, progress);
				return (review, review.Rows.Select(row => { token.ThrowIfCancellationRequested(); return Line(row); }).ToArray());
			}, token);
			Check(token);
			CheckOutline();
			if (revision != _revision) throw FlattenSourceChanged();
			_plan = plan;
			_reviewed = revision;
			_rows.ItemsSource = lines;
			var rows = plan.Rows;
			int first = 0;
			for (int i = 0; i < rows.Count; ++i)
				if (rows[i].Outside) { first = i; break; }
			_rows.SelectedIndex = first;
			if (first > 0) _rows.ScrollIntoView(_rows.SelectedItem);
			int total = rows.Sum(r => r.Count), replies = rows.Sum(r => r.Replies), existing = rows.Sum(r => r.Existing);
			int duplicates = rows.Sum(r => r.Duplicates), skipped = rows.Sum(r => r.SkippedDuplicates);
			int excluded = rows.Sum(r => r.Excluded), different = rows.Sum(r => r.Different);
			int outside = rows.Count(r => r.Outside), unmatched = rows.Count(r => r.Pair.Target == null);
			int resized = rows.Count(r => r.Resized), rotated = rows.Count(r => r.Rotated);
			_status.Text = FlatText(
				$"本批 {plan.PageCount}/{rows.Count} 页 · 新增 {total} 项、回复 {replies} 条 · 已有 {existing} · 重复 {duplicates}，跳过重复 {skipped} · 同位差异 {different} · 筛除或不支持 {excluded} · 未匹配 {unmatched} 页 · 尺寸变化 {resized} 页 · 旋转变化 {rotated} 页",
				$"{plan.PageCount}/{rows.Count} pages · {total} new, {replies} replies · {existing} existing · {duplicates} duplicates, {skipped} skipped · {different} different at same position · {excluded} filtered or unsupported · {unmatched} unmatched, {resized} resized, {rotated} rotated") +
				(outside > 0 ? FlatText($"。{outside} 页越界，请调整范围或排除这些页，再重新预检。", $". {outside} out of bounds. Adjust the range or exclude these pages and preview again.") : "");
			_status.StartBringIntoView();
		}

		private void UpdateProgress(CancellationToken token, string caption, int done, int total)
		{
			if (_running?.Token != token || token.IsCancellationRequested) return;
			_progress.IsIndeterminate = total <= 0;
			_progress.Value = Math.Clamp((double)done / Math.Max(1, total), 0, 1);
			_status.Text = $"{caption}  ·  {done}/{total}";
		}

		private static string Line(AnnotationBatchRow row)
		{
			string message = row.Pair.Match switch
			{
				MigrationMatch.DuplicateSource => FlatText("来源图号重复", "Duplicate in source"),
				MigrationMatch.DuplicateTarget => FlatText("目标图号重复", "Duplicate in destination"),
				MigrationMatch.MissingNumber => FlatText("图号缺失或待复核", "Missing or uncertain number"),
				MigrationMatch.NoTarget => FlatText("无对应目标页", "No matching page"),
				_ when row.Outside => FlatText("越界", "Out of bounds"),
				_ when row.Count == 0 => FlatText("不新增", "No additions"),
				_ => FlatText($"新增 {row.Count} 项，回复 {row.Replies} 条", $"{row.Count} new, {row.Replies} replies")
			};
			if (row.Resized) message += FlatText(" · 尺寸变化", " · Size changed");
			if (row.Rotated) message += FlatText(" · 旋转变化", " · Rotation changed");
			if (!row.Pair.Offset.Equals(default) && row.TargetFrame is { } frame)
				message += " · " + RevisionShift(row.Pair.Offset, frame);
			string detail = FlatText($"已有 {row.Existing} · 重复 {row.Duplicates} · 跳过重复 {row.SkippedDuplicates} · 同位差异 {row.Different} · 筛除 {row.Excluded}",
				$"{row.Existing} existing · {row.Duplicates} duplicates · {row.SkippedDuplicates} skipped · {row.Different} different at same position · {row.Excluded} filtered");
			return $"{row.Pair.Source + 1} → {(row.Pair.Target + 1)?.ToString() ?? "—"}  {row.Pair.Number}  {message}\n{detail}";
		}

		private void DisplayPlacement()
		{
			_placement.Children.Clear();
			int index = _rows.SelectedIndex;
			if (_plan == null || (uint)index >= _plan.Rows.Count) return;
			var row = _plan.Rows[index];
			_details.Text = FlatText("此页无新增落点。", "No additions to this page.");
			if (row.TargetFrame is not { } target || row.Pair.Target is not int page) return;
			var size = target.Frame.CropPage;
			double scale = Math.Min(158 / size.DisplayWidth, 98 / size.DisplayHeight);
			double width = size.DisplayWidth * scale, height = size.DisplayHeight * scale;
			double x = (_placement.Width - width) / 2, y = (_placement.Height - height) / 2;
			ImageSource? thumbnail = _owner._thumbSourceDoc == _destination.Document && _owner._thumbs is { } list &&
				(uint)page < list.Count && list[page].Page == page ? list[page].DisplayImage : null;
			Add(new Border { BorderBrush = _owner.ContractBrush("MutedFg"), BorderThickness = new Thickness(1),
				Child = thumbnail == null ? null : new Image { Source = thumbnail, Stretch = Stretch.Uniform },
				Width = width, Height = height }, x, y);
			if (row.DisplayBounds is not { } box) return;
			// A single overlay for the selected row, regardless of the member count.
			var outlines = new GeometryGroup();
			foreach (var rect in row.Placements)
			{
				double left = Math.Clamp(rect.X * scale, -3, width + 1), top = Math.Clamp(rect.Y * scale, -3, height + 1);
				double right = Math.Clamp((rect.X + rect.Width) * scale, -3, width + 3);
				double bottom = Math.Clamp((rect.Y + rect.Height) * scale, -3, height + 3);
				outlines.Children.Add(new RectangleGeometry { Rect = new Windows.Foundation.Rect(x + left, y + top,
					Math.Max(3, right - left), Math.Max(3, bottom - top)) });
			}
			Add(new Microsoft.UI.Xaml.Shapes.Path { Data = outlines, StrokeThickness = 1.5,
				Stroke = _owner.ContractBrush(row.Outside ? "DangerFg" : "Accent") }, 0, 0);
			string label = thumbnail == null ? FlatText("落点示意", "Placement") : FlatText("落点范围", "Placement area");
			_details.Text = $"{label} · {page + 1} · {size.Turns * 90}°\n" +
				$"X {box.X * target.UserUnit:0.#}  Y {box.Y * target.UserUnit:0.#} pt\n" +
				$"{box.Width * target.UserUnit:0.#} × {box.Height * target.UserUnit:0.#} pt";

			void Add(FrameworkElement element, double left, double top)
			{
				Canvas.SetLeft(element, left);
				Canvas.SetTop(element, top);
				_placement.Children.Add(element);
			}
		}
	}
}
