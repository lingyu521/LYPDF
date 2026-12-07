using System;
using System.Runtime.CompilerServices;

namespace PdfViewer;

public struct OverlayTileRequest
{
	public int PageA;

	public int PageB;

	public double ZoomA;

	public double ZoomB;

	public double PageAW;

	public double PageAH;

	public double PageBW;

	public double PageBH;

	public int Rotation;

	public OverlayCompositor.AlignMode Align;

	public int RadiusPx;

	public byte TrA;

	public byte TgA;

	public byte TbA;

	public byte TrB;

	public byte TgB;

	public byte TbB;

	public string InkSignature()
	{
		return string.Join("|", (ReadOnlySpan<object?>)[
			PageA, PageB, ZoomA.ToString("R"), ZoomB.ToString("R"),
			PageAW.ToString("R"), PageAH.ToString("R"), PageBW.ToString("R"), PageBH.ToString("R"),
			Rotation, (int)Align, RadiusPx
		]);
	}

	public long TintKey()
	{
		return (long)(((ulong)TrA << 40) | ((ulong)TgA << 32) | ((ulong)TbA << 24) | ((ulong)TrB << 16) | ((ulong)TgB << 8) | TbB);
	}
}
