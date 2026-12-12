using System;
using System.Collections.Generic;

namespace PdfViewer.UndoRedo;

public sealed class BookmarkTreeCommand : CommandBase
{
	private readonly Action<List<OutlineItem>> _restore;

	private readonly List<OutlineItem> _before;

	private readonly List<OutlineItem> _after;

	public override string Description { get; }

	public BookmarkTreeCommand(Action<List<OutlineItem>> restore, List<OutlineItem> before, List<OutlineItem> after, string description = "从区域生成书签")
	{
		Description = description;
		_restore = restore;
		_before = RegionBookmarkText.CloneTree(before);
		_after = RegionBookmarkText.CloneTree(after);
	}

	protected override void DoApply(IEntityResolver resolver)
	{
		_restore(RegionBookmarkText.CloneTree(_after));
	}

	protected override void DoUndo(IEntityResolver resolver)
	{
		_restore(RegionBookmarkText.CloneTree(_before));
	}
}
