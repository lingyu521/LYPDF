using System;

namespace PdfViewer.Annotations;

public enum DotDensity
{
	Sparse,
	Medium,
	[Obsolete("已取消（2026-10-09）：UI 不再提供；仅为读旧文档保留，新代码禁止赋值。")]
	Dense = HatchLibrary.LegacyDenseId
}
