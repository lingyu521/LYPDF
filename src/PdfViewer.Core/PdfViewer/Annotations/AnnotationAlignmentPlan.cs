using System.Collections.Generic;

namespace PdfViewer.Annotations;

public sealed record AnnotationAlignmentPlan(IReadOnlyList<AnnotationAlignmentMove> Moves, int UnitCount, AnnotationAlignmentFailure Failure)
{
	public bool CanApply => Failure == AnnotationAlignmentFailure.None;
}
