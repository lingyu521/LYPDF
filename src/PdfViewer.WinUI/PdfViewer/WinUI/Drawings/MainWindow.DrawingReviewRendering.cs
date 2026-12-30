// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using PdfViewer.Annotations;
using PdfViewer.Services.Annotations;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed partial class DrawingReview
	{
		internal sealed record Sheet(Source Source, PdfDocument Document, Paper[] Pages, List<PdfLayer> Layers,
			IReadOnlyDictionary<int,bool> SourceVisibility);
		internal readonly record struct Paper(double W, double H, double Unit);
		internal sealed record FrameKey(PdfDocument Document, int Page, int Generation, double Density,
			double Left, double Top, int Width, int Height, bool Editing, double Angle, bool ShowAnnotations);
		internal sealed record Raster(FrameKey Key, byte[] Pixels);
		internal sealed record Frame(ReviewView View, ReviewView SecondView, double Width, double Height, bool Split, bool Overlay, bool Reverse,
			Raster First, Raster Second, byte[]? Blend);
		internal Frame? Last;
		internal bool Busy;
		private CancellationTokenSource? _request;
		private bool _fitPending;
		internal ReviewView _view = new(0,0,1);

		private void Stop()
		{
			if (_closed) return;
			EndAlignment();
			_closed = true;
			_lifetime.Cancel();
			_request?.Cancel();
			EndDrag();
			HideLens();
		}

		internal async Task ReleaseAsync()
		{
			Stop();
			using (await PdfiumGate.EnterAsync())
			{
				A.Current?.Document.Dispose();
				B.Current?.Document.Dispose();
				A.Current = B.Current = null;
			}
			_lifetime.Dispose();
		}

		private async Task SelectAsync(Side side, Source source)
		{
			if (_closed) return;
			if (Aligning) CancelAlignment();
			int ticket = ++side.Generation;
			var token = _lifetime.Token;
			var old = side.Current;
			side.Current = null;
			side.PendingLayers.Clear();
			side.Changing = true;
			side.Error = null;
			side.Page.IsEnabled = false;
			side.Count.Text = "/ —";
			ResetPageLayers(side);
			ResetFrames();
			PositionEditor();
			ShowHint();
			using (await PdfiumGate.EnterAsync())
			{
				old?.Document.Dispose();
				if (_closed || ticket != side.Generation) return;
				var session = source.Session;
				var opened = session.Doc;
				int version = opened?.ContentVersion ?? -1;
				long revision = session.AnnotationPreviewRevision;
				Sheet? sheet = null;
				try
				{
					if (opened == null || opened.IsDisposed || !_owner._book.Sessions.Contains(session))
						throw new IOException(DraftText("图纸已关闭，请重新选择。", "Sheet closed. Select it again."));
					var snapshot = CaptureSnapshot(opened,session);
					sheet = await Task.Run(() =>
					{
						token.ThrowIfCancellationRequested();
						var pdf = snapshot();
						try
						{
							token.ThrowIfCancellationRequested();
							pdf.PreparePhysicalGeometry();
							var pages = new Paper[pdf.PageCount];
							for (int i = 0; i < pages.Length; i++)
							{
								var (w,h) = pdf.GetPageSize(i);
								pages[i] = new Paper(w,h,pdf.GetCachedUserUnit(i));
							}
							var layers = PdfLayers.Read(pdf);
							return new Sheet(source, pdf, pages, layers, layers.ToDictionary(l => l.Index, l => l.Visible));
						}
						catch { pdf.Dispose(); throw; }
					});
					if (_closed || ticket != side.Generation) return;
					if (session.Doc != opened || opened.IsDisposed || opened.ContentVersion != version ||
						session.AnnotationPreviewRevision != revision)
						throw new IOException(DraftText("原图已变更，请重新选择。", "The source changed. Select it again."));
					int n = sheet.Pages.Length;
					int index = Math.Clamp(session.CurrentPage, 0, n-1);
					if (side.Second && A.Files.SelectedIndex == B.Files.SelectedIndex && n > 1)
						index = ((A.Current == null ? index : A.Index) + 1) % n;
					index = RevisionPage(side, source, index);
					side.Index = index;
					side.Page.Maximum = n;
					side.Page.Value = index + 1;
					side.Page.IsEnabled = n > 1;
					side.Count.Text = "/ " + n;
					ToolTipService.SetToolTip(side.Files, source.Path);
					side.Original = opened;
					side.Version = version;
					side.Revision = revision;
					side.SnapshotPage = index;
					side.Fingerprint = Fingerprint(session,index);
					side.Overrides.Clear();
					Remember(session);
					side.Current = sheet;
					sheet = null;
				}
				catch (Exception ex)
				{
					if (!_closed && ticket == side.Generation) side.Error = side.Id + " · " + ex.Message;
				}
				finally
				{
					sheet?.Document.Dispose();
					if (ticket == side.Generation && !_closed) { side.Changing = false; NewPair(); }
				}
			}
		}

		internal async Task LayerAsync(Side side, int index, bool visible)
		{
			if (_closed || side.Current == null || side.Changing) return;
			// Keep the latest intent per row while PDFium is busy with the preceding click.
			side.PendingLayers[index] = visible;
			if (side.EditingLayers) return;
			side.EditingLayers = true;
			_request?.Cancel();
			try
			{
				while (!_closed && side.PendingLayers.Count != 0)
				{
					using var gate = await PdfiumGate.EnterAsync(_lifetime.Token);
					if (_closed || side.Current is not { } sheet || side.PendingLayers.Count == 0) break;
					var (key, show) = side.PendingLayers.First();
					side.PendingLayers.Remove(key);
					try
					{
						var layers = await Task.Run(() =>
						{
							PdfLayers.Edit(sheet.Document, key, PdfLayerEdit.Visibility, show);
							return PdfLayers.Read(sheet.Document);
						});
						if (_closed || side.Current != sheet) continue;
						// Returning to the source state releases the temporary override.
						if (sheet.SourceVisibility.GetValueOrDefault(key) == show) side.Overrides.Remove(key);
						else side.Overrides[key] = show;
						side.Generation++;
						side.Current = sheet with { Layers = layers };
						if (side.LayerPage==side.Index && side.LayerDocument==sheet.Document) ShowLayers(side, layers);
					}
					catch (Exception e)
					{
						if (!_closed && side.Current == sheet)
						{
							if (side.LayerPage==side.Index && side.LayerDocument==sheet.Document) ShowLayers(side, sheet.Layers);
							Message(e.Message);
						}
					}
				}
			}
			catch (OperationCanceledException) when (_closed) { }
			finally
			{
				side.EditingLayers = false;
				if (!_closed) Request();
			}
		}

		// Document commands (also undo and redo) take precedence on the affected
		// layers only. Both sides can point to different pages in this same session.
		internal void DocumentVisibilityChanged(TabSession session, IReadOnlyCollection<int> indices)
		{
			if (_closed || indices.Count == 0) return;
			bool refresh = false;
			foreach (var side in new[] { A, B })
			{
				if (side.Current?.Source.Session != session) continue;
				bool changed = false;
				foreach (int index in indices)
				{
					changed |= side.PendingLayers.Remove(index);
					changed |= side.Overrides.Remove(index);
				}
				if (!changed) continue;
				side.Version = -1;
				refresh = true;
			}
			if (refresh) Request();
		}

		private string? Problem()
		{
			if (A.Error != null || B.Error != null) return A.Error ?? B.Error;
			if (A.Changing || B.Changing) return DraftText("正在载入图纸…", "Loading sheets…");
			if (A.Current is not { } a || B.Current is not { } b)
				return DraftText("请选择 A、B 两张图纸。可选择同一个 PDF 的不同页。", "Select two PDFs or two pages of the same PDF.");
			if (a.Source == b.Source && A.Index == B.Index) return DraftText("同一图纸集请选择两个不同的页码。", "Choose two different page numbers.");
			foreach (var side in new[] { A,B })
			{
				var p = side.Current!.Pages[side.Index];
				if (!(p.W > 0 && p.H > 0 && p.Unit > 0 && double.IsFinite((p.W + p.H) * p.Unit)))
					return side.Id + DraftText(" 的页面尺寸无效。", " has invalid page dimensions.");
			}
			return null;
		}

		internal void AnnotationVisibilityChanged()
		{
			ResetFrames();
			Request();
		}

		private void ResetFrames()
		{
			_owner.HideCrosshair();
			A.GuideGrid.Hide();
			B.GuideGrid.Hide();
			_request?.Cancel();
			HideLens();
			Last = null;
			A.Image.Source = B.Image.Source = null;
			_lensBrush.ImageSource = null;
			Busy = false;
		}

		private void NewPair()
		{
			ResetFrames();
			EndAlignment();
			_angle = 0;
			_view = new(0,0,1);
			SetSheetScale(1);
			_fitPending = true;
			LayoutMode();
		}

		internal void Fit()
		{
			if (Problem() != null || A.Host.ActualWidth < 2 || A.Host.ActualHeight < 2) { _fitPending = true; return; }
			var a = A.Current!.Pages[A.Index];
			var b = B.Current!.Pages[B.Index];
			double unitB = b.Unit * _sheetScale;
			double sin = Math.Abs(Math.Sin(_angle)), cos = Math.Abs(Math.Cos(_angle));
			if (_picks is { } picks)
			{
				if (picks.Confirmation!=null) return;
				var target = picks.Target;
				double pw = target.Second ? (b.W*cos+b.H*sin)*unitB : a.W*a.Unit;
				double ph = target.Second ? (b.H*cos+b.W*sin)*unitB : a.H*a.Unit;
				var fitPane = ReviewView.Fit(A.Host.ActualWidth,A.Host.ActualHeight,pw,ph);
				// The registration offset remains part of the sheet transform.
				// Centring B also moves its temporary camera to the same offset.
				picks.For(target).View=fitPane with { X=target.Second?_view.OffsetX:0,Y=target.Second?_view.OffsetY:0,
					OffsetX=_view.OffsetX, OffsetY=_view.OffsetY };
				_fitPending=false;
				Request();
				return;
			}
			double w = Math.Max(a.W * a.Unit, (b.W*cos + b.H*sin) * unitB + 2 * Math.Abs(_view.OffsetX));
			double h = Math.Max(a.H * a.Unit, (b.H*cos + b.W*sin) * unitB + 2 * Math.Abs(_view.OffsetY));
			var fit = ReviewView.Fit(A.Host.ActualWidth, A.Host.ActualHeight, w, h);
			_view = fit with { OffsetX = _view.OffsetX, OffsetY = _view.OffsetY };
			_fitPending = false;
			Request();
		}

		private void UpdateReviewZoom()
		{
			var target=NavigationTarget;
			if (target.Current is not { } sheet) return;
			double unit=sheet.Pages[target.Index].Unit * (target.Second ? _sheetScale : 1);
			string percent=$"{ViewFor(target).Scale*unit*75:0.#}%";
			_zoom.Text=Aligning ? target.Id+" "+percent : percent;
			if (Editing) _owner.TxtZoom.Text=percent;
		}

		internal void Request()
		{
			if (_closed || _binding || Opening) return;
			_request?.Cancel();
			PositionEditor();
			if (_closed) return;
			if (Aligning) RefreshAlignment();
			if (_owner._gridVisible) _owner.QueueCadGridRefresh();
			if (Problem() != null || A.Host.ActualWidth < 2 || A.Host.ActualHeight < 2) { ShowHint(); return; }
			if (_fitPending) { Fit(); return; }
			UpdateReviewZoom();
			ProjectPrevious();
			Busy = true;
			var next = _request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
			_ = DrawAsync(next);
		}

		// Copy the UI collections before the worker enters PDFium. Applying the delta to
		// the private document keeps unsaved annotations visible on the reference pane.
		private Func<PdfDocument> CaptureSnapshot(PdfDocument doc, TabSession session)
		{
			if (doc.HasSignatures) return () => _owner.ReadOnlySnapshot(doc, session);
			var marks = session.AnnotsByPage.ToDictionary(p => p.Key, p => p.Value.ToList());
			var saved = session.SavedAnnotationsFor(doc);
			return () =>
			{
				var copy = _owner.SnapshotDocument(doc);
				try
				{
					var baseline = saved ?? AnnotationSaveState.Capture(AnnotPdfReader.Read(copy));
					baseline.Apply(copy, AnnotationSaveState.Capture(marks), marks,
						AnnotationStorageMode.PackEditedAssets, PrepareCalloutWrite);
					return copy;
				}
				catch { copy.Dispose(); throw; }
			};
		}

		private static string Fingerprint(TabSession session,int page) =>
			session.AnnotsByPage.TryGetValue(page,out var marks) && marks.Count!=0
				? AnnotationSaveState.PageFingerprint(marks) : string.Empty;

		private async Task RefreshSheetAsync(Side side, CancellationToken token)
		{
			token.ThrowIfCancellationRequested();
			var old = side.Current!;
			var session = old.Source.Session;
			var doc = session.Doc;
			if (doc == null || doc.IsDisposed || doc.PageCount != old.Pages.Length)
			{
				Close(true);
				token.ThrowIfCancellationRequested();
				return;
			}
			if (doc == side.Original && doc.ContentVersion == side.Version)
			{
				if (side == Active || (side.SnapshotPage == side.Index && session.AnnotationPreviewRevision == side.Revision)) return;
				// A change on a different page of this document need not rebuild this sheet.
				if (side.SnapshotPage == side.Index && Fingerprint(session,side.Index) == side.Fingerprint)
				{
					side.Revision=session.AnnotationPreviewRevision;
					return;
				}
			}
			using var gate = await PdfiumGate.EnterAsync(token);
			token.ThrowIfCancellationRequested();
			int version = doc.ContentVersion;
			long revision = session.AnnotationPreviewRevision;
			var snapshot = CaptureSnapshot(doc,session);
			var overrides = side.Overrides.ToArray();
			var fresh = await Task.Run(() =>
			{
				var copy = snapshot();
				try
				{
					copy.PreparePhysicalGeometry();
					var layers = PdfLayers.Read(copy);
					var baseline = layers.ToDictionary(l => l.Index, l => l.Visible);
					foreach (var (index,visible) in overrides)
						if (baseline.TryGetValue(index, out bool original) && original != visible &&
							layers.Any(l => l.Index == index && !l.Locked && !l.ViewReadOnly))
							PdfLayers.Edit(copy,index,PdfLayerEdit.Visibility,visible);
					return old with { Document = copy, SourceVisibility = baseline,
						Layers = overrides.Length == 0 ? layers : PdfLayers.Read(copy) };
				}
				catch { copy.Dispose(); throw; }
			},token);
			if (token.IsCancellationRequested || side.Current != old || session.Doc != doc ||
				doc.ContentVersion != version || session.AnnotationPreviewRevision != revision)
			{
				fresh.Document.Dispose();
				token.ThrowIfCancellationRequested();
				Request();
				return;
			}
			side.Original=doc;
			side.Version=version;
			side.Revision=revision;
			side.SnapshotPage=side.Index;
			side.Fingerprint=Fingerprint(session,side.Index);
			side.Current=fresh;
			side.Generation++;
			old.Document.Dispose();
		}

		private void ResetPageLayers(Side side)
		{
			side.LayerPage=-1;
			side.LayerDocument=null;
			side.PageLayers=null;
			if (side==Active) _owner.MarkReviewPageLayers();
			side.Checks.Clear();
			side.Filter.Text="";
			side.Filter.Visibility=side.Empty.Visibility=Visibility.Collapsed;
			side.Layers.Children.Clear();
			side.Layers.Children.Add(ReviewLabel(DraftText("正在读取本页图层…","Reading page layers…")));
			side.LayerList.ChangeView(null,0,null,true);
		}

		private async Task EnsurePageLayersAsync(Side side,CancellationToken token)
		{
			var sheet=side.Current!;
			int page=side.Index;
			if (side.LayerPage==page && side.LayerDocument==sheet.Document) return;
			IReadOnlySet<int>? used=null;
			if (sheet.Layers.Count!=0)
			{
				using var gate=await PdfiumGate.EnterAsync(token);
				token.ThrowIfCancellationRequested();
				try
				{
					used=await Task.Run(()=>PdfLayers.UsedOnPage(sheet.Document,page,sheet.Layers,token),token);
				}
				catch (Exception e) when (e is not OperationCanceledException)
				{
					// The frame can still be used with the unfiltered document layer list.
					Logger.Warn("[REVIEW LAYERS] "+e);
				}
				token.ThrowIfCancellationRequested();
			}
			if (_closed || side.Current!=sheet || side.Index!=page) return;
			side.LayerPage=page;
			side.LayerDocument=sheet.Document;
			side.PageLayers=used;
			ShowLayers(side,sheet.Layers);
			if (side==Active) _owner.MarkReviewPageLayers();
		}

		private async Task DrawAsync(CancellationTokenSource request)
		{
			var token = request.Token;
			try
			{
				await Task.Delay(Last == null ? 8 : 65, token);
				await RefreshSheetAsync(A,token);
				await RefreshSheetAsync(B,token);
				token.ThrowIfCancellationRequested();
				double w = A.Host.ActualWidth, h = A.Host.ActualHeight;
				if (w<2 || h<2 || A.Host.XamlRoot==null) return;
				double dpi = Math.Min(A.Host.XamlRoot.RasterizationScale, Math.Min(4096 / Math.Max(w,h), Math.Sqrt(7500000 / (w*h))));
				int width = (int)Math.Ceiling(w*dpi), height = (int)Math.Ceiling(h*dpi);
				var firstView=ViewFor(A);
				var secondView=ViewFor(B);
				bool split = Split, overlay = Overlay, reverse = Lens && Active == B;
				var styleA = A.Paint;
				var styleB = B.Paint;
				var keyA = Key(A,firstView);
				var keyB = Key(B,secondView);
				var a = await RenderAsync(keyA, Last?.First, token);
				var b = await RenderAsync(keyB, Last?.Second, token);
				byte[]? blend = overlay ? await Task.Run(() => ReviewInk.Blend(a.Pixels, b.Pixels, styleA, styleB, token), token) : null;
				token.ThrowIfCancellationRequested();
				if (_closed || request != _request) return;
				var previous=Last;
				Last = new Frame(firstView,secondView,w,h,split,overlay,reverse,a,b,blend);
				// Panning a single sheet must not replace the other sheet's bitmap.
				if (!split || previous is not { Split:true } || previous.First!=a)
					A.Image.Source = SpreadBitmap(blend ?? (reverse ? b : a).Pixels, width, height);
				if (!split) B.Image.Source=null;
				else if (previous is not { Split:true } || previous.Second!=b)
					B.Image.Source=SpreadBitmap(b.Pixels,width,height);
				_lensBrush.ImageSource = Lens ? SpreadBitmap((reverse ? a : b).Pixels, width, height) : null;
				ProjectPrevious();
				if (Aligning)
				{
					var hover = _hover;
					RefreshAlignment(rendered:true);
					if (hover!=null) PreviewAlignment(hover,_hoverPosition);
				}
				ShowHint();
				// Present both drawings before inspecting the marked content. A quick
				// page switch cancels the old inspection along with its frame.
				await EnsurePageLayersAsync(A,token);
				token.ThrowIfCancellationRequested();
				await EnsurePageLayersAsync(B,token);

				FrameKey Key(Side side,ReviewView view)
				{
					var sheet = side.Current!;
					var p = sheet.Pages[side.Index];
					double unit = p.Unit * (side.Second ? _sheetScale : 1);
					var placement = Placement(side,view,w,h);
					return new(sheet.Document, side.Index, side.Generation, view.Scale * unit * dpi,
						placement.X*dpi, placement.Y*dpi, width, height, side == Active && !Aligning, placement.Angle, _owner._annotationsVisible);
				}
			}
			catch (OperationCanceledException) when (token.IsCancellationRequested) { }
			catch (Exception e)
			{
				if (!_closed && request == _request) { if (Aligning) CancelAlignment(); ResetFrames(); Message(DraftText("绘制失败 · ", "Rendering failed · ") + e.Message); }
			}
			finally
			{
				if (request == _request) { _request = null; Busy = false; }
				request.Dispose();
			}
		}

		private static async Task<Raster> RenderAsync(FrameKey key, Raster? cached, CancellationToken token)
		{
			token.ThrowIfCancellationRequested();
			if (cached?.Key == key) return cached;
			using var gate = await PdfiumGate.EnterAsync(token).ConfigureAwait(false);
			return await Task.Run(() =>
			{
				token.ThrowIfCancellationRequested();
				var image = key.Document.RenderReviewRegion(key.Page, key.Density, key.Left, key.Top, key.Width, key.Height, key.Editing, key.Angle, key.ShowAnnotations);
				token.ThrowIfCancellationRequested();
				if (image.Pixels == null || image.Width != key.Width || image.Height != key.Height)
					throw new IOException(DraftText("无法渲染所选页面。", "Unable to render the selected page."));
				return new Raster(key, image.Pixels);
			}, token).ConfigureAwait(false);
		}

		private void ProjectPrevious()
		{
			if (Last is not { } frame) return;
			Position(A.Image, frame.Reverse);
			if (Split) Position(B.Image, true);
			MoveLens();
			void Position(Image image, bool second)
			{
				var current=ViewFor(second?B:A);
				var previous=second?frame.SecondView:frame.View;
				var (left,top,ratio) = current.Project(previous,A.Host.ActualWidth,A.Host.ActualHeight,frame.Width,frame.Height,second);
				Canvas.SetLeft(image,left);
				Canvas.SetTop(image,top);
				image.Width = frame.Width * ratio;
				image.Height = frame.Height * ratio;
			}
		}
	}
}
