// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Annotations;
using PdfViewer.Drawings;
using PdfViewer.WinUI.Dialogs;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed partial class RevisionWorkflow
	{
		private sealed class RevisionAxis
		{
			internal readonly ContentDialog Dialog = Id(new ContentDialog(), "RevisionAxisDialog");
			private readonly RevisionWorkflow _flow;
			private readonly DrawingRevisionRow _row;
			private readonly AxisSheet _left, _right;
			private readonly TextBox _x = Id(new TextBox { Header = FlatText("X 向右为正 (pt)", "X right (+pt)"),
				MaxLength = 24 }, "RevisionOffsetX");
			private readonly TextBox _y = Id(new TextBox { Header = FlatText("Y 向下为正 (pt)", "Y down (+pt)"),
				MaxLength = 24 }, "RevisionOffsetY");
			private readonly TextBlock _guide = Caption();
			private readonly TextBlock _status = Id(Caption(), "RevisionAxisStatus");
			private CancellationTokenSource? _running;
			private bool _setting, _closing;
			private PdfPoint? _reviewed, _precise;

			internal RevisionAxis(RevisionWorkflow flow, DrawingRevisionRow row)
			{
				_flow = flow;
				_row = row;
				var owner = flow._owner;
				var pair = row.Pair;
				double width = Math.Clamp(owner.RootGrid.ActualWidth - 144, 300, 1096);
				double height = Math.Clamp(owner.RootGrid.ActualHeight - 460, 195, 570);
				bool stack = width < 630;
				string title = FlatText("校正批注落点", "Align annotations");
				Dialog.Title = title;
				Dialog.Resources["ContentDialogMaxWidth"] = 1196d;
				Dialog.PrimaryButtonText = FlatText("确认页对", "Confirm pair");
				Dialog.SecondaryButtonText = FlatText("预览落点", "Preview");
				Dialog.CloseButtonText = FlatText("取消", "Cancel");
				Dialog.IsPrimaryButtonEnabled = Dialog.IsSecondaryButtonEnabled = false;
				Dialog.DefaultButton = ContentDialogButton.None;
				Dialog.PrimaryButtonStyle = (Style)Application.Current.Resources["AccentButtonStyle"];
				MovableDialog.Enable(Dialog, title);
				_left = new AxisSheet(owner, "RevisionOldAxis", FlatText($"旧版 · 第 {pair.Source + 1} 页",
					$"Old · page {pair.Source + 1}"), height, Picked);
				_right = new AxisSheet(owner, "RevisionNewAxis", FlatText($"新版 · 第 {pair.Target + 1} 页",
					$"New · page {pair.Target + 1}"), height, Picked);
				var body = new StackPanel { Width = width, Spacing = 7 };
				body.Children.Add(_guide);
				if (stack)
				{
					body.Children.Add(_left.Content);
					body.Children.Add(_right.Content);
				}
				else body.Children.Add(Line([-1, -1], _left.Content, _right.Content));
				body.Children.Add(Line([-1, -1], _x, _y));
				body.Children.Add(_status);
				Dialog.Content = new ScrollViewer { Content = body, MaxHeight = Math.Max(240, owner.RootGrid.ActualHeight - 204),
					VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
				_x.TextChanging += (_, _) => Edited();
				_y.TextChanging += (_, _) => Edited();
				Dialog.Opened += (_, _) =>
				{
					Buttons(Dialog, "RevisionAxisConfirm", "RevisionAxisPreview", "RevisionAxisCancel");
					_ = RunAsync(true);
				};
				Dialog.Closing += (_, e) =>
				{
					if (_running == null) return;
					e.Cancel = _closing = true;
					_running.Cancel();
				};
				Dialog.SecondaryButtonClick += (sender, e) => { e.Cancel = true; _ = RunAsync(false); };
				Dialog.PrimaryButtonClick += (_, e) =>
				{
					if (_running != null || !_flow.Current || _reviewed is not PdfPoint shift ||
						!ReferenceEquals(_flow._book?[pair.Source], row) || !ReadOffset(out var now) || !shift.Equals(now))
					{
						e.Cancel = true;
						Invalidate();
						_status.Text = FlattenSourceChanged().Message;
						return;
					}
					_flow._book!.Confirm(row, true, shift);
					_flow._status.Text = FlatText($"已确认 {pair.Source + 1} → {pair.Target + 1}，",
						$"Confirmed {pair.Source + 1} → {pair.Target + 1}, ") + RevisionShift(shift, _right.Frame!);
				};
			}

			internal void Release()
			{
				_left.Clear();
				_right.Clear();
			}

			private void Invalidate()
			{
				_reviewed = null;
				Dialog.IsPrimaryButtonEnabled = false;
				_right.Draw(null);
				_status.Text = FlatText("请重新预检。校正仅平移批注，原图保持不变。", "Preview again. Only annotations will move.");
			}

			private void Edited()
			{
				if (_setting) return;
				_precise = null;
				_left.ResetPoint();
				_right.ResetPoint();
				Invalidate();
				_guide.Text = FlatText("手动输入纸面位移，或在旧版上重新取点。", "Enter a shift in paper points or select a point in the old drawing.");
				Dialog.IsSecondaryButtonEnabled = _running == null && ReadOffset(out _);
			}

			private void Picked(AxisSheet sheet)
			{
				if (_running != null) return;
				Invalidate();
				if (sheet == _left)
				{
					_right.ResetPoint();
					_guide.Text = FlatText("第 2 步 · 请点选新版的同一轴点。", "Step 2 · Pick the same grid intersection on the new drawing.");
					Dialog.IsSecondaryButtonEnabled = false;
					return;
				}
				if (_left.Point is not PdfPoint from)
				{
					_right.ResetPoint();
					_guide.Text = FlatText("第 1 步 · 请先点选旧版轴点。", "Step 1 · Pick the old grid intersection first.");
					return;
				}
				if (_right.Point is not PdfPoint to) return;
				var offset = AnnotationPagePlacement.AxisOffset(_left.Frame!, from, _right.Frame!, to);
				Fill(offset);
				_guide.Text = FlatText("已取两点。可重选旧版或新版轴点，再预览落点。", "Both points selected. Repick either point or preview.");
				Dialog.IsSecondaryButtonEnabled = true;
			}

			private void Fill(PdfPoint offset)
			{
				_setting = true;
				_precise = offset;
				double scale = _right.Frame!.UserUnit;
				_x.Text = (offset.X * scale).ToString("0.######", CultureInfo.CurrentCulture);
				_y.Text = (offset.Y * scale).ToString("0.######", CultureInfo.CurrentCulture);
				_setting = false;
				_status.Text = RevisionShift(offset, _right.Frame) + FlatText(" · 请预览落点。", " · Preview placement.");
			}

			private bool ReadOffset(out PdfPoint offset)
			{
				offset = default;
				if (_right.Frame == null || _left.Frame == null || _left.Point.HasValue != _right.Point.HasValue) return false;
				if (_precise.HasValue) offset = _precise.Value;
				else
				{
					if (!Parse(_x.Text, out double x) || !Parse(_y.Text, out double y)) return false;
					offset = new(x / _right.Frame.UserUnit, y / _right.Frame.UserUnit);
				}
				return double.IsFinite(offset.X) && double.IsFinite(offset.Y);

				static bool Parse(string value, out double result) =>
					double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out result) ||
					double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result);
			}

			private async Task RunAsync(bool load)
			{
				if (_running != null || _flow._owner.CannotStartFlatten) return;
				using var operation = new CancellationTokenSource();
				_running = operation;
				_flow._owner._annotationApplyBusy = true;
				var token = operation.Token;
				try
				{
					Invalidate();
					_left.Content.IsHitTestVisible = _right.Content.IsHitTestVisible = _x.IsEnabled = _y.IsEnabled = false;
					Dialog.IsSecondaryButtonEnabled = false;
					_flow.Check(token);
					if (load)
					{
						_guide.Text = FlatText("正在读取两页底图…", "Loading both drawings…");
						_status.Text = "";
						_left.Show(await _flow.CaptureAsync(_flow._old!, _row.Pair.Source, true, token));
						_right.Show(await _flow.CaptureAsync(_flow._new, _row.Pair.Target!.Value, true, token));
						_guide.Text = FlatText("第 1 步 · 请点选旧版轴点，再点新版相同位置。可用 Ctrl + 滚轮放大，或输入纸面位移。",
							"Step 1 · Pick the old grid intersection, then its match. Zoom with Ctrl + wheel or enter a shift.");
						Fill(_row.Offset);
					}
					else if (ReadOffset(out var offset)) await PreviewAsync(offset, token);
				}
				catch (OperationCanceledException) { _status.Text = FlatText("已取消。", "Canceled."); }
				catch (AnnotationPageApplyLimitException ex) { _status.Text = ApplyLimitMessage(ex); }
				catch (Exception ex) { _status.Text = ex.Message; }
				finally
				{
					_flow._owner._annotationApplyBusy = false;
					_running = null;
					bool enabled = _flow.Current && _left.Frame != null && _right.Frame != null;
					_left.Content.IsHitTestVisible = _right.Content.IsHitTestVisible = _x.IsEnabled = _y.IsEnabled = enabled;
					Dialog.IsSecondaryButtonEnabled = enabled && ReadOffset(out _);
					if (_closing) Dialog.Hide();
				}
			}

			private async Task PreviewAsync(PdfPoint offset, CancellationToken token)
			{
				_status.Text = FlatText("正在核对校正后的落点…", "Checking corrected positions…");
				var pair = _row.Pair with { Offset = offset };
				var old = await _flow.Reader.ReadAsync(_flow._old!, [pair.Source], "", token);
				var newer = await _flow.Reader.ReadAsync(_flow._new, [pair.Target!.Value], "", token);
				var result = await Task.Run(() => AnnotationBatchPlan.Review([pair], old, newer, new(true), token).Rows[0], token);
				_flow.Check(token);
				if (result.TargetFrame != _right.Frame || old.Frames[pair.Source] != _left.Frame ||
					!ReadOffset(out var current) || !offset.Equals(current)) throw FlattenSourceChanged();
				_right.Draw(result);
				_status.Text = RevisionShift(offset, _right.Frame!) +
					FlatText($" · 新版第 {pair.Target + 1} 页 · 新增 {result.Count}，回复 {result.Replies}，跳过重复 {result.SkippedDuplicates}，同位差异 {result.Different}",
						$" · New page {pair.Target + 1} · {result.Count} new, {result.Replies} replies, {result.SkippedDuplicates} duplicates skipped, {result.Different} different at same position") +
					(result.Outside ? FlatText(" · 越界，禁止迁移。请重新校正。", " · Out of bounds. Adjust alignment before migration.") :
					result.Count == 0 ? FlatText(" · 没有新增落点", " · No new placements") :
					result.Placements.Count > AxisSheet.MaxBoxes ? FlatText(" · 已显示整体范围", " · Showing combined bounds") :
					FlatText(" · 新版框线为落点范围", " · Boxes show placement bounds"));
				if (result.Outside) return;
				_reviewed = offset;
				Dialog.IsPrimaryButtonEnabled = true;
			}
		}
	}
}
