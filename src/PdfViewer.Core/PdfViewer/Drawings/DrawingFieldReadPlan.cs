using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfViewer.Drawings;

public sealed record DrawingFieldReadPlan(DrawingInfoField[] Fields, DrawingRevisionHistoryTemplate? RevisionHistory)
{
	public static DrawingFieldReadPlan Create(DrawingInfoTemplate template, IReadOnlyCollection<string>? fieldKeys = null)
	{
		DrawingTemplateRules.Validate(template);
		HashSet<string> known = template.Fields.Select((DrawingInfoField field) => field.Key).ToHashSet(StringComparer.Ordinal);
		if (fieldKeys != null && (fieldKeys.Count > 32 || fieldKeys.Any((string key) => key == null || !known.Contains(key))))
		{
			throw new ArgumentException("Select only fields defined in the drawing template.", "fieldKeys");
		}
		HashSet<string> requested = fieldKeys?.ToHashSet(StringComparer.Ordinal);
		DrawingInfoField[] array = template.Fields.Where((DrawingInfoField field) => requested == null || requested.Contains(field.Key)).ToArray();
		DrawingRevisionHistoryTemplate revision = template.RevisionHistory;
		DrawingRevisionHistoryTemplate revisionHistory = (((object)revision != null && array.Any((DrawingInfoField field) => field.Key == revision.RevisionFieldKey)) ? revision : null);
		return new DrawingFieldReadPlan(array, revisionHistory);
	}
}
