using System;
using System.Collections.Generic;

namespace PdfViewer.UndoRedo;

public sealed class LambdaCommand : CommandBase
{
	private readonly Action<IEntityResolver> _apply;

	private readonly Action<IEntityResolver> _undo;

	private readonly string _desc;

	private readonly bool _isView;

	private readonly string? _mergeKey;

	private readonly object? _mergeState;

	private readonly Action<object?>? _onMerge;

	private readonly List<EntityId> _entityIds;

	private readonly long _timestamp = Environment.TickCount64;

	public override string Description => _desc;

	public override bool IsViewCommand => _isView;

	public override IEnumerable<EntityId> EntityIds => _entityIds;

	public string? MergeKey => _mergeKey;

	public static int MergeWindowMs { get; set; } = 600;

	public LambdaCommand(string description, Action<IEntityResolver> apply, Action<IEntityResolver> undo, bool isView = false, IEnumerable<EntityId>? entityIds = null, string? mergeKey = null, object? mergeState = null, Action<object?>? onMerge = null)
	{
		_desc = description;
		_apply = apply;
		_undo = undo;
		_isView = isView;
		_mergeKey = mergeKey;
		_mergeState = mergeState;
		_onMerge = onMerge;
		_entityIds = ((entityIds == null) ? new List<EntityId>() : new List<EntityId>(entityIds));
	}

	protected override void DoApply(IEntityResolver r)
	{
		_apply(r);
	}

	protected override void DoUndo(IEntityResolver r)
	{
		_undo(r);
	}

	public override bool TryMerge(IDocumentCommand other)
	{
		if (_mergeKey == null || !(other is LambdaCommand lambdaCommand) || lambdaCommand._mergeKey != _mergeKey)
		{
			return false;
		}
		if (Math.Abs(Environment.TickCount64 - lambdaCommand._timestamp) > MergeWindowMs)
		{
			return false;
		}
		_onMerge?.Invoke(lambdaCommand._mergeState);
		return true;
	}
}
