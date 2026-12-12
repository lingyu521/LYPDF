using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PdfViewer.Annotations;

public static class AnnotationPageApplyPlan
{
	public const int MaxCopies = 10000;

	public const long MaxSerializedBytes = 134217728L;

	public static IReadOnlyList<AnnotationPageCopy> Create(string source, int sourcePage, int pageCount, IEnumerable<int> targets, DateTime created, IReadOnlyDictionary<int, AnnotationPageFrame>? frames = null)
	{
		if (pageCount < 1 || sourcePage < 0 || sourcePage >= pageCount)
		{
			throw new ArgumentOutOfRangeException("sourcePage");
		}
		int[] source2 = targets.Distinct().Order().ToArray();
		if (source2.Any((int page) => page < 0 || page >= pageCount))
		{
			throw new ArgumentOutOfRangeException("targets");
		}
		source2 = source2.Where((int page) => page != sourcePage).ToArray();
		if (frames != null)
		{
			foreach (int item in source2.Append(sourcePage))
			{
				if (!frames.TryGetValue(item, out AnnotationPageFrame value) || !value.IsValid)
				{
					throw new InvalidDataException("Invalid annotation page geometry.");
				}
			}
		}
		if ((long)AnnotationClipboard.Decode(source).Items.Count * (long)source2.Length > 10000 || (long)source.Length * 2L * source2.Length > 134217728)
		{
			throw new AnnotationPageApplyLimitException();
		}
		List<AnnotationPageCopy> list = new List<AnnotationPageCopy>(source2.Length);
		long num = 0L;
		int[] array = source2;
		foreach (int num3 in array)
		{
			List<AnnotSpec> list2 = AnnotationClipboard.CreateCopies(source, 0.0, 0.0, created);
			if (frames != null)
			{
				foreach (AnnotSpec item2 in list2)
				{
					AnnotationPagePlacement.Apply(item2, frames[sourcePage], frames[num3]);
				}
			}
			string text = AnnotationClipboard.Encode(list2);
			num += (long)text.Length * 2L;
			if (num > 134217728)
			{
				throw new AnnotationPageApplyLimitException();
			}
			list.Add(new AnnotationPageCopy(num3, text, list2.Select((AnnotSpec copy) => copy.Id).ToHashSet(StringComparer.Ordinal)));
		}
		return list;
	}
}
