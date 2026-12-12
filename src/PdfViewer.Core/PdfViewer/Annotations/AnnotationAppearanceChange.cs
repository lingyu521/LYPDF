using System;
using System.Collections.ObjectModel;
using System.Linq;

namespace PdfViewer.Annotations;

public sealed class AnnotationAppearanceChange
{
	private readonly AnnotationAppearance.Property _changed;

	public string TargetId { get; }

	public AnnotationAppearance Before { get; }

	public AnnotationAppearance After { get; }

	public ReadOnlyCollection<string> ChangedProperties { get; }

	public bool ChangesTextAppearance => (_changed & (AnnotationAppearance.Property.FontFamily | AnnotationAppearance.Property.FontSize | AnnotationAppearance.Property.TextRuns | AnnotationAppearance.Property.TextFrame | AnnotationAppearance.Property.TextAlignment | AnnotationAppearance.Property.TextVerticalAlignment)) != 0;

	internal AnnotationAppearanceChange(string targetId, AnnotationAppearance before, AnnotationAppearance after, AnnotationAppearance.Property changed)
	{
		TargetId = targetId;
		Before = before;
		After = after;
		_changed = changed;
		ChangedProperties = Array.AsReadOnly((from p in Enum.GetValues<AnnotationAppearance.Property>()
			where p != AnnotationAppearance.Property.None && changed.HasFlag(p)
			select p.ToString()).ToArray());
	}

	public bool Apply(AnnotSpec target)
	{
		VerifyTarget(target);
		if (target.Locked)
		{
			return false;
		}
		After.Restore(target, _changed);
		return true;
	}

	public void Undo(AnnotSpec target)
	{
		VerifyTarget(target);
		Before.Restore(target, _changed);
	}

	private void VerifyTarget(AnnotSpec target)
	{
		ArgumentNullException.ThrowIfNull(target, "target");
		if (!string.Equals(target.Id, TargetId, StringComparison.Ordinal))
		{
			throw new ArgumentException("The appearance edit belongs to a different annotation.", "target");
		}
	}
}
