using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfViewer.Localization;
using PdfViewer.WinUI.Sessions;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private sealed class AssemblyPreview : IAsyncDisposable
	{
		private sealed class PreviewDocument(Func<PdfDocument> open)
		{
			private readonly CancellationTokenSource _loading = new();
			// The PDFium gate owns access to this snapshot, including disposal.
			private PdfDocument? _snapshot;

			internal Task<int> ReadPageCountAsync() => ReadAsync(doc => doc.PageCount, _loading.Token);

			internal Task<RenderedBitmap> RenderAsync(int page, CancellationToken token, int edge) => ReadAsync(doc =>
			{
				var (width, height) = doc.GetPageSize(page);
				if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
					return default;
				// Extremely narrow pages need at least one pixel without expanding the other side unboundedly.
				int pixels = (int)Math.Floor(edge * width / Math.Max(width, height));
				return pixels > 0 ? doc.RenderThumbnail(page, pixels) : default;
			}, token);

			private async Task<T> ReadAsync<T>(Func<PdfDocument, T> read, CancellationToken token)
			{
				using var gate = await PdfiumGate.EnterAsync(token).ConfigureAwait(false);
				return await Task.Run(() =>
				{
					token.ThrowIfCancellationRequested();
					_snapshot ??= open();
					token.ThrowIfCancellationRequested();
					return read(_snapshot);
				}, token).ConfigureAwait(false);
			}

			internal async Task ReleaseAsync()
			{
				_loading.Cancel();
				using var gate = await PdfiumGate.EnterAsync().ConfigureAwait(false);
				_snapshot?.Dispose();
				_snapshot = null;
				_loading.Dispose();
			}
		}

		private readonly DrawingPagePreview _viewport;
		private readonly Func<string, Func<PdfDocument>> _open;
		private readonly Button _previous = DrawingPagePreview.PreviewButton("‹", UiText.L("上一页"), "assemblyPreviewPrevious");
		private readonly Button _next = DrawingPagePreview.PreviewButton("›", UiText.L("下一页"), "assemblyPreviewNext");
		private readonly TextBlock _position = new() { VerticalAlignment = VerticalAlignment.Center, Tag = "assemblyPreviewPosition" };
		private readonly CheckBox _rotateFile = new()
		{
			Content = UiText.L("旋转整份文件"), MinWidth = 0, MinHeight = 28,
			FontSize = UiTypography.Caption, Tag = "assemblyPreviewRotateFile"
		};
		private AssemblyRow? _row;
		private PreviewDocument? _document;
		private Task _release = Task.CompletedTask;
		private int _pageCount;
		private int _index;
		private bool _enabled = true;

		internal AssemblyPreview(Border surface, Func<string, Func<PdfDocument>> open)
		{
			_open = open;
			var navigation = new StackPanel
			{
				Orientation = Orientation.Horizontal, Spacing = 4,
				Children = { _previous, _position, _next }
			};
			var footer = new StackPanel { Children = { navigation, _rotateFile } };
			_viewport = new DrawingPagePreview(surface, footer);
			_viewport.RotationRequested += (_, delta) => Rotate(delta);
			_previous.Click += (_, _) => Move(-1);
			_next.Click += (_, _) => Move(1);
			UpdateNavigation();
		}

		internal void Select(AssemblyRow? row)
		{
			if (ReferenceEquals(row, _row))
				return;
			_viewport.ShowSource(null, row == null ? null : UiText.L("正在加载预览…"));
			if (_document != null)
				_release = Task.WhenAll(_release, _document.ReleaseAsync());
			_document = null;
			_row = row;
			_pageCount = 0;
			_index = 0;
			UpdateNavigation();
			if (row == null)
				return;
			var document = new PreviewDocument(_open(row.Path));
			_document = document;
			_ = LoadPagesAsync(document);
		}

		private async Task LoadPagesAsync(PreviewDocument document)
		{
			try
			{
				int pageCount = await document.ReadPageCountAsync();
				if (_document != document)
					return;
				_pageCount = pageCount;
				ShowPage();
				UpdateNavigation();
			}
			catch (OperationCanceledException) when (_document != document)
			{
			}
			catch (Exception ex)
			{
				if (_document == document)
				{
					_viewport.ShowSource(null, UiText.L("预览不可用"));
					Logger.Warn("[ASSEMBLY-PREVIEW] " + ex.Message);
				}
			}
		}

		private void Move(int delta)
		{
			int next = _index + delta;
			if (!_enabled || next < 0 || next >= _pageCount)
				return;
			_index = next;
			ShowPage();
			UpdateNavigation();
		}

		private void Rotate(int delta)
		{
			if (!_enabled || _row == null || _pageCount == 0)
				return;
			if (_rotateFile.IsChecked == true)
				_row.Rotation = (_row.Rotation + delta + 4) % 4;
			else
				_row.RotatePreviewPage(_index, delta);
			ShowPage();
		}

		private void ShowPage()
		{
			if (!_enabled || _document is not { } document || _row is not { } row || _pageCount == 0)
				return;
			int page = _index;
			_viewport.ShowSource(new DrawingPagePreview.Source((document, page), row.Path, row.FileName,
				row.PreviewRotation(page), (token, edge) => document.RenderAsync(page, token, edge)));
		}

		private void UpdateNavigation()
		{
			_previous.IsEnabled = _enabled && _index > 0;
			_next.IsEnabled = _enabled && _index + 1 < _pageCount;
			_rotateFile.IsEnabled = _enabled && _pageCount > 0;
			_position.Text = _pageCount == 0 ? "–" : $"{_index + 1} / {_pageCount}";
		}

		internal void SetEnabled(bool enabled)
		{
			_enabled = enabled;
			_viewport.SetRotationEnabled(enabled);
			if (enabled)
				ShowPage();
			else
				_viewport.CancelPending();
			UpdateNavigation();
		}

		public async ValueTask DisposeAsync()
		{
			Select(null);
			_viewport.Dispose();
			await _release;
		}
	}

	private Func<PdfDocument> CaptureAssemblyPreviewSource(string path)
	{
		TabSession? session = _book.FindByPath(path);
		return () => session?.Doc is { IsDisposed: false } opened
			? ReadOnlySnapshot(opened, session)
			: new PdfDocument(path);
	}
}
