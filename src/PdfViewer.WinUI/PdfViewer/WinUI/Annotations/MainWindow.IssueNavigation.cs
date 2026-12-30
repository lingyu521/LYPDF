// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using PdfViewer.Annotations;
using PdfViewer.WinUI.Dialogs;
using IssueKey = PdfViewer.Annotations.AnnotationIssueKey;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed partial class IssueTracker
	{
		internal void FollowSelection()
		{
			if (_disposed || _locating || _jump.IsEnabled) return;
			_follow = true;
			QueueRefresh();
		}

		private void FollowCurrentMark()
		{
			if (_owner._selSpec is not { } selected || _version == null || _locating || _jump.IsEnabled ||
				!_version.Session.AnnotsByPage.TryGetValue(_page, out var marks) || !marks.Contains(selected)) return;
			bool Match(AnnotationIssueRow row) => row.Page == _page &&
				(row.Members.Any(m => m.Id == selected.Id) || row.Replies.Any(m => m.Id == selected.Id));
			int candidate = Array.FindIndex(_candidates, Match);
			if (candidate >= 0) _choose.SelectedIndex = candidate;
			var target = _all.FirstOrDefault(Match);
			_outside = null;
			if (target == null) return;
			if (!_visible.Contains(target)) _outside = IssueKey.Of(target);
			else if (!HasDraft && !DialogHost.IsOpen && _state.Selected != IssueKey.Of(target))
				SelectRow(target, false);
		}

		private string EndOfRange() => _visible.Any(r => r.Unresolved)
			? FlatText("当前筛选内没有其他未解决问题。", "No other unresolved issues in this filter.")
			: FlatText("当前筛选内已无未解决问题。", "No unresolved issues in this filter.");

		internal void Step(int direction)
		{
			if (!ReadyToLeave()) return;
			var next = IssueKey.Next(_visible, _state.Selected, direction);
			if (next == null) { _feedback.Text = EndOfRange(); Resize(); return; }
			Request(_visible.First(r => IssueKey.Of(r) == next), false);
		}

		private void Request(AnnotationIssueRow? row, bool review)
		{
			if (row == null || !Idle || DialogHost.IsOpen || !_visible.Any(r => ReferenceEquals(r, row))) return;
			if (HasDraft && IssueKey.Of(row) != IssueKey.Of(_state.Draft!.Row))
			{
				_rows.SelectedItem = _visible.FirstOrDefault(r => IssueKey.Of(r) == _state.Selected);
				ReadyToLeave();
				return;
			}
			SelectRow(row, review);
			_jump.Stop();
			_jump.Start();
		}

		private void SelectRow(AnnotationIssueRow row, bool review)
		{
			_state.Details |= review;
			_state.Selected = IssueKey.Of(row);
			_rows.SelectedItem = row;
			_rows.ScrollIntoView(row);
			_outside = null;
			LoadEditor();
			UpdateActions();
		}

		private void OnJump(object sender, object args)
		{
			_jump.Stop();
			if (!Idle || _owner.EditingReview != null || DialogHost.IsOpen || _owner.CaptureIssueVersion() == null ||
				Selected is not { } row || IssueKey.Of(row) != _state.Selected || (uint)row.Page >= _version!.Document.PageCount ||
				!_version.Session.AnnotsByPage.TryGetValue(row.Page, out var marks) ||
				marks.FirstOrDefault(a => a.Id == row.Anchor) is not { } selected || selected.TrackingIssue != row.Issue) return;
			bool moving = _owner._continuousMoving;
			_locating = _owner._continuousMoving = true;
			try
			{
				_owner.CancelTabViewRestore();
				_owner.ResetContinuousWheelTarget();
				_owner._autoFit = false;
				if (_owner._page != row.Page) _owner.GoToPage(row.Page);
				if (!Current || _owner._page != row.Page) return;
				_owner.SelectAnnot(selected);
				var ids = row.Members.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
				var boxes = marks.Where(a => ids.Contains(a.Id)).Select(AnnotBoundsPt)
					.Where(b => b.X1 >= b.X0 && b.Y1 >= b.Y0).ToArray();
				if (boxes.Length == 0) return;
				double x = boxes.Min(b => b.X0), y = boxes.Min(b => b.Y0);
				var area = new PdfRect(x, y, boxes.Max(b => b.X1) - x, boxes.Max(b => b.Y1) - y);
				if (!double.IsFinite(area.X + area.Y + area.Width + area.Height)) return;
				if (_fit.IsChecked == true) _owner.FitAnnotationArea(area);
				else
				{
					_owner._anchorPending = false;
					_owner._continuousAnchorPage = -1;
					_owner.RootGrid.UpdateLayout();
					var center = _owner.ToDip(new PdfPoint(area.X + area.Width / 2, area.Y + area.Height / 2));
					if (double.IsFinite(center.X) && double.IsFinite(center.Y))
					{
						_owner.CenterContentPoint(center);
						_owner.ScheduleTileFill();
					}
				}
				Flash(area);
			}
			finally { _owner._continuousMoving = moving; _locating = false; }
		}

		private void Flash(PdfRect area)
		{
			// SelectionLayer owns the rotation and zoom transform. Never flatten
			// the highlight into a bitmap or persist it as a PDF annotation.
			const double scale = 96d / 72;
			double pad = 5 / Math.Max(.05, _owner._zoom);
			var outline = new Rectangle { Width = area.Width * scale + pad * 2, Height = area.Height * scale + pad * 2,
				StrokeThickness = pad * .45, Stroke = BrushFromArgb(0xffeb8b12), Fill = BrushFromArgb(0x35ffbd2e),
				IsHitTestVisible = false };
			Canvas.SetLeft(outline, area.X * scale - pad);
			Canvas.SetTop(outline, area.Y * scale - pad);
			_owner.SelectionLayer.Children.Add(outline);
			_owner.RunWindowCommand(async () =>
			{
				await Task.Delay(780);
				if (!_disposed && !_owner._shutdownRequested && outline.Parent == _owner.SelectionLayer)
					_owner.SelectionLayer.Children.Remove(outline);
			});
		}
	}
}
