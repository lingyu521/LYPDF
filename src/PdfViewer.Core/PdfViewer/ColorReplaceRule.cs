namespace PdfViewer;

public sealed class ColorReplaceRule
{
	public byte SourceR;

	public byte SourceG;

	public byte SourceB;

	public byte TargetR;

	public byte TargetG;

	public byte TargetB;

	public bool NoColor;

	public byte TargetAlpha = byte.MaxValue;

	public double Tolerance = 8.0;

	public ColorTargetKind Target = ColorTargetKind.Both;

	public string SourceHex => $"#{SourceR:X2}{SourceG:X2}{SourceB:X2}";

	public string TargetHex
	{
		get
		{
			if (!NoColor)
			{
				return $"#{TargetR:X2}{TargetG:X2}{TargetB:X2}";
			}
			return "透明";
		}
	}

	public ColorReplaceRule Clone()
	{
		return (ColorReplaceRule)MemberwiseClone();
	}
}
