using System.Collections.Generic;

namespace PdfViewer.Services.Theme;

public static class ThemeContract
{
	public static readonly string[] BackgroundKeys = new string[10] { "AppBg", "PanelBg", "HeaderBg", "StatusBg", "SubtleBg", "MenuBg", "PageAreaBg", "CardBg", "ControlBg", "InputBg" };

	public static readonly string[] ForegroundKeys = new string[8] { "PanelFg", "HeaderFg", "MenuFg", "ListFg", "InputFg", "MutedFg", "HintFg", "OnAccentFg" };

	public static readonly string[] StrokeKeys = new string[5] { "BorderKey", "CardBorder", "DividerColor", "ControlHoverBg", "ControlPressedBg" };

	public static readonly string[] StatusKeys = new string[4] { "DangerFg", "DangerBg", "WarnFg", "WarnBg" };

	public static readonly string[] AccentKeys = new string[2] { "Accent", "CompareFrame" };

	public static readonly string[] DerivedKeys = new string[3] { "AccentHover", "DangerHoverBg", "WarnBorder" };

	public static readonly string[] All = Concat();

	public const int Count = 32;

	private static string[] Concat()
	{
		List<string> list = new List<string>(32);
		list.AddRange(BackgroundKeys);
		list.AddRange(ForegroundKeys);
		list.AddRange(StrokeKeys);
		list.AddRange(StatusKeys);
		list.AddRange(AccentKeys);
		list.AddRange(DerivedKeys);
		return list.ToArray();
	}
}
