using System.Collections.Generic;
using System.Linq;

namespace PdfViewer;

public sealed class ColorProcessingOptions
{
	public int[]? LayerIndices;

	// Set only for explicit multi-page layer coloring in the reader. A preview
	// may process one destination page at a time but still needs the source page.
	public int? LayerSourcePage;

	/// <summary>Selection in points from the top left of the unrotated visible page.</summary>
	public PdfRect? Region;

	public RegionColorMode RegionMode;

	public ColorProcessMode Mode;

	public List<ColorReplaceRule> Rules = new List<ColorReplaceRule>();

	public bool ProcessImages;

	public bool ProcessText = true;

	public bool ProcessPaths = true;

	public bool PreserveWhite;

	public bool PreserveAlpha = true;

	public int BlackWhiteThreshold = 128;

	public ColorTargetKind Target = ColorTargetKind.Both;

	public ColorProcessingOptions Clone()
	{
		ColorProcessingOptions colorProcessingOptions = (ColorProcessingOptions)MemberwiseClone();
		colorProcessingOptions.Rules = Rules.Select((ColorReplaceRule r) => r.Clone()).ToList();
		colorProcessingOptions.LayerIndices = LayerIndices?.ToArray();
		return colorProcessingOptions;
	}
}
