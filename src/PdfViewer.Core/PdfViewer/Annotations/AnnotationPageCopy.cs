using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace PdfViewer.Annotations;

public sealed record AnnotationPageCopy(int Page, string Payload, IReadOnlySet<string> Ids)
{
	// Compact plans materialize a v1 clipboard payload only for legacy callers.
	private readonly AppliedPage? _applied;
	public string Payload
	{
		get => _applied == null ? field : AnnotationClipboard.Encode(_applied.Restore());
		init;
	} = Payload;

	internal AnnotationPageCopy(int page, AnnotationPageApplySource source, byte[] template, List<AnnotSpec> prepared,
		int[]? indices = null, bool mediaReady = false)
		: this(page, string.Empty, prepared.Select(item => item.Id).ToFrozenSet(System.StringComparer.Ordinal))
	{
		_applied = new(source, template, prepared, indices, mediaReady);
	}

	public List<AnnotSpec> CreateItems() =>
		_applied == null ? AnnotationClipboard.Decode(Payload).Items : _applied.Take();

	// The first insertion consumes the validated objects produced by the planner.
	// Redo is based on the frozen template and the same IDs, never on edited objects.
	private sealed class AppliedPage(AnnotationPageApplySource source, byte[] template, List<AnnotSpec> prepared,
		int[]? indices, bool mediaReady)
	{
		private List<AnnotSpec>? _ready = prepared;
		private readonly (string Id, string? Parent, string? Group, AnnotationIssue? Issue)[] _identity =
			prepared.Select(item => (item.Id, item.ParentId, item.GroupId, item.TrackingIssue)).ToArray();

		internal List<AnnotSpec> Take()
		{
			var items = Interlocked.Exchange(ref _ready, null);
			if (items == null) return Restore();
			if (!mediaReady) source.AttachMedia(items, indices);
			return items;
		}

		internal List<AnnotSpec> Restore()
		{
			var items = AnnotationPageApplySource.ReadTemplate(template);
			for (int i = 0; i < items.Count; ++i)
				(items[i].Id, items[i].ParentId, items[i].GroupId, items[i].TrackingIssue) = _identity[i];
			source.AttachMedia(items, indices);
			return items;
		}
	}
}
