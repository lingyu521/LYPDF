using System.Collections.Generic;
using System.Linq;

namespace PdfViewer.Annotations;

// A group type opts in after validating its own membership. GroupId alone does not
// identify a symbol: manual groups and imported groups can contain the same shapes.
public sealed record AnnotationGroupAppearance(GroupColorField Graphics, GroupColorField Text, bool Locked)
{
	public static AnnotationGroupAppearance From(IReadOnlyList<AnnotSpec> members) =>
		new(GroupColorField.Read(members, false), GroupColorField.Read(members, true), members.Any(a => a.Locked));
}

public readonly record struct GroupColorField(bool Available, uint? Color)
{
	internal static GroupColorField Read(IEnumerable<AnnotSpec> members, bool text)
	{
		uint? common = null;
		foreach (var item in members)
		{
			if ((item.Type == "text") != text) continue;
			uint rgb = item.Color | 0xff000000u;
			if (common.HasValue && common != rgb) return new(true, null);
			if (!text && PdfContentOps.A(item.FillColor) != 0 && (item.FillColor | 0xff000000u) != rgb)
				return new(true, null);
			common = rgb;
		}
		return new(common.HasValue, common);
	}

	// Preserve alpha, including the transparent fill on hollow markers.
	public static uint ReplaceRgb(uint original, uint color) =>
		PdfContentOps.A(original) == 0 ? original : (original & 0xff000000u) | (color & 0xffffffu);
}
