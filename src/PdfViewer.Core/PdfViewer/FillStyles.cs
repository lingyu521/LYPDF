using System;

namespace PdfViewer;

public enum FillStyles
{
	None,
	Solid,
	Hatch,
	Diag135,
	Cross,
	Concrete,
	Brick,
	Reinforced,
	Earth,
	Sand,
	Dots,
	Horizontal,
	Vertical,
	DiagonalBrick,
	Grid,
	Weave,
	[Obsolete("已合并进 Dots + DotDensity；仅用于读取旧文档，禁止新代码赋值。")]
	Dots20 = HatchLibrary.LegacyDots20Id,
	[Obsolete("已合并进 Dots + DotDensity；仅用于读取旧文档，禁止新代码赋值。")]
	Dots30 = HatchLibrary.LegacyDots30Id,
	StandardDots10,
	StandardDots20,
	StandardDots30,
	StandardBrick
}
