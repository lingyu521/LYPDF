// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PdfViewer.Annotations;
using PdfViewer.Ocr;
using PdfViewer.Services.Drawings;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	// Both entry points share verified title block fields, page geometry and external annotation reads.
	private sealed class MigrationReader(MainWindow owner, Action<CancellationToken> check,
		Action<CancellationToken, string, int, int> updateProgress)
	{
		internal async Task<string[]> NumbersAsync(MigrationVersion doc, string? schemeId, string caption, CancellationToken token)
		{
			check(token);
			if (schemeId == null) return await LabelsAsync(doc, caption, token);
			int[] all = Enumerable.Range(0, doc.Document.PageCount).ToArray();
			var service = new DrawingSetDirectoryService(owner.DrawingTemplates, owner.DrawingInfo);
			var progress = new Progress<(int Done,int Total)>(p => updateProgress(token, caption, p.Done, p.Total));
			bool Live() => !token.IsCancellationRequested && doc.Current;
			var assignments = await Task.Run(() => service.RecommendAsync(doc.Document, doc.Content, Live, all, token, progress, schemeId), token);
			check(token);
			var values = await Task.Run(() => service.ReadAsync(doc.Document, doc.Content, Live, assignments,
				OcrStrategy.PreferNative, token, progress, new HashSet<string> { "drawingNumber" }), token);
			check(token);
			string[] numbers = Enumerable.Repeat("", all.Length).ToArray();
			foreach (var result in values)
			{
				var field = result.Information?.Fields.FirstOrDefault(f => f.Key == "drawingNumber");
				if (field is { NeedsReview: false } && string.IsNullOrEmpty(result.Error))
					numbers[result.Match.Page - 1] = field.Value ?? "";
			}
			return numbers;
		}

		internal async Task<AnnotationBatchDocument> ReadAsync(MigrationVersion doc, IEnumerable<int> indices,
			string caption, CancellationToken token)
		{
			int[] pages = indices.Distinct().ToArray();
			var frames = new Dictionary<int, AnnotationPageFrame>();
			var external = new Dictionary<int, IReadOnlyList<ExternalPdfAnnotation>>();
			var data = new Dictionary<int, List<AnnotSpec>>();
			await ReadBatchesAsync(doc, pages, caption, token, page =>
			{
				frames.Add(page, AnnotationPageFrame.Read(doc.Document, page));
				var native = doc.Document.ReadExternalAnnotationsOnPage(page);
				if (native.Count > 0) external.Add(page, native);
			});
			check(token);
			foreach (int page in pages)
				if (doc.Session.AnnotsByPage.TryGetValue(page, out var list)) data.Add(page, list.ToList());
			return new(doc.Document.PageCount, data, frames, external);
		}

		internal async Task<string[]> LabelsAsync(MigrationVersion doc, string caption, CancellationToken token)
		{
			var labels = new string[doc.Document.PageCount];
			await ReadBatchesAsync(doc, Enumerable.Range(0, labels.Length).ToArray(), caption, token,
				page => labels[page] = doc.Document.GetPageLabel(page), 512);
			return labels;
		}

		private async Task ReadBatchesAsync(MigrationVersion doc, int[] pages, string caption, CancellationToken token,
			Action<int> read, int size = 16)
		{
			for (int i = 0; i < pages.Length; i += size)
			{
				check(token);
				int end = Math.Min(i + size, pages.Length);
				using (await PdfiumGate.EnterAsync(token))
				{
					check(token);
					await Task.Run(() =>
					{
						for (int j = i; j < end; j++)
						{
							token.ThrowIfCancellationRequested();
							if (!doc.Current) throw FlattenSourceChanged();
							read(pages[j]);
						}
					}, token);
				}
				check(token);
				updateProgress(token, caption, end, pages.Length);
			}
		}
	}
}
