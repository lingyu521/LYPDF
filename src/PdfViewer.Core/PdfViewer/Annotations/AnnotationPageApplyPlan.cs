// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PdfViewer.Annotations;

public static class AnnotationPageApplyPlan
{
	// Keep the tighter member count for cross-document migration.
	public const int MaxCopies = 10000;
	public const long MaxSerializedBytes = 128L * 1024 * 1024;

	// Applying one selection shares the immutable source and one template per
	// distinct geometry. Bound live objects, metadata and writable media separately.
	public const int MaxAppliedCopies = 20000;
	internal const long MaxLiveBytes = 384L * 1024 * 1024;
	internal const int PerItemOverhead = 1024;

	public static AnnotationPageApplySource Capture(IReadOnlyList<AnnotSpec> source) => new(source);

	public static IReadOnlyList<AnnotationPageCopy> Create(string source, int sourcePage, int pageCount,
		IEnumerable<int> targets, DateTime created, IReadOnlyDictionary<int, AnnotationPageFrame>? frames = null) =>
		Create(Capture(AnnotationClipboard.Decode(source).Items), sourcePage, pageCount, targets, created, frames);

	public static IReadOnlyList<AnnotationPageCopy> Create(AnnotationPageApplySource source, int sourcePage,
		int pageCount, IEnumerable<int> targets, DateTime created, IReadOnlyDictionary<int, AnnotationPageFrame>? frames = null)
	{
		ArgumentNullException.ThrowIfNull(source);
		if ((uint)sourcePage >= (uint)pageCount || pageCount < 1)
			throw new ArgumentOutOfRangeException(nameof(sourcePage));
		int[] pages = targets.Where(p => p != sourcePage).Distinct().Order().ToArray();
		if (pages.Any(page => (uint)page >= (uint)pageCount)) throw new ArgumentOutOfRangeException(nameof(targets));
		if (frames != null)
			foreach (int page in pages.Append(sourcePage))
				if (!frames.TryGetValue(page, out var frame) || frame?.Frame == null || !frame.IsValid)
					throw new InvalidDataException("Invalid annotation page geometry.");
		if (pages.Length == 0) return [];

		// Reject oversized requests before allocating target members. Account again
		// for expansion from remapped IDs, rotation, scaling and extra coordinates.
		CheckBudget(source.MetadataLength);
		var templates = new Dictionary<AnnotationPageFrame, byte[]>();
		byte[]? plain = null;
		var result = new List<AnnotationPageCopy>(pages.Length);
		foreach (int page in pages)
		{
			byte[] template;
			if (frames == null)
				template = plain ??= source.Place(null, null, created);
			else if (!templates.TryGetValue(frames[page], out template))
			{
				template = source.Place(frames[sourcePage], frames[page], created);
				templates.Add(frames[page], template);
			}
			CheckBudget(template.Length);
			var items = AnnotationClipboard.AssignCopyIdentifiers(AnnotationPageApplySource.ReadTemplate(template), created);
			result.Add(new AnnotationPageCopy(page, source, template, items));
		}
		return result;

		void CheckBudget(int metadataBytes)
		{
			// Estimate UTF-16 fields plus a full UTF-8 template even for unlike pages.
			long pageBytes = 3L * metadataBytes + PerItemOverhead * source.Count;
			long metadataLimit = (MaxSerializedBytes - source.FrozenBytes) / pageBytes;
			long liveLimit = (MaxLiveBytes - source.FrozenBytes) / (pageBytes + source.WritableBytesPerPage);
			int memoryLimit = (int)Math.Max(0, Math.Min(metadataLimit, liveLimit));
			int countLimit = MaxAppliedCopies / source.Count;
			int limit = Math.Min(countLimit, memoryLimit);
			if (pages.Length > limit)
				throw new AnnotationPageApplyLimitException(countLimit <= memoryLimit ? "Copies" : "Memory", limit);
		}
	}
}
