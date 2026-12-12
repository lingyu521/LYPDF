using System;
using System.Collections.Generic;
using System.IO;

namespace PdfViewer;

public static class OverlayVectorExport
{
	public sealed class LayerStats
	{
		public int Paths;

		public int Texts;

		public int Images;

		public int Shadings;

		public int Forms;

		public int Other;

		public int FormsRewritten;

		public string DiagTree = "";

		public int FormsFailed;

		public int Untintable => 0;

		public override string ToString()
		{
			return $"path={Paths} text={Texts} image={Images} shading={Shadings} form={Forms} other={Other}" + ((FormsRewritten + FormsFailed > 0) ? $" form流回写={FormsRewritten}/失败={FormsFailed}" : "");
		}
	}

	public struct Result
	{
		public bool Ok;

		public string Message;

		public int CountA;

		public int CountB;

		public int Tinted;

		public string BoundsA;

		public string BoundsB;

		public LayerStats StatsA;

		public LayerStats StatsB;

		public List<string> Notes;
	}

	public static Result Export(string outPath, nint docA, int pageA, (double W, double H) sizeA, nint docB, int pageB, (double W, double H) sizeB, byte[] tintA, byte[] tintB, double pageW, double pageH, int rotation = 0, OverlayCompositor.AlignMode align = OverlayCompositor.AlignMode.Center, OverlayCompositor.DisplayMode mode = OverlayCompositor.DisplayMode.Blend, double toleranceMm = 0.0)
	{
		Result result = new Result
		{
			Message = "",
			StatsA = new LayerStats(),
			StatsB = new LayerStats(),
			Notes = new List<string>()
		};
		if (docA == IntPtr.Zero || docB == IntPtr.Zero)
		{
			result.Message = "文档句柄为空";
			return result;
		}
		if (PdfSignatureProtection.CountSignedSignatures(docA) > 0 || PdfSignatureProtection.CountSignedSignatures(docB) > 0)
		{
			result.Message = "Certificate-signed inputs require raster comparison export so signature appearances are retained.";
			return result;
		}
		if (tintA == null || tintA.Length < 3 || tintB == null || tintB.Length < 3)
		{
			result.Message = "套色参数无效";
			return result;
		}
		if (pageW <= 0.0 || pageH <= 0.0)
		{
			result.Message = "输出页面尺寸无效";
			return result;
		}
		if (!Enum.IsDefined(mode))
		{
			result.Message = "不支持的比较显示模式。";
			return result;
		}
		double num = ((align == OverlayCompositor.AlignMode.Fit && sizeB.W > 0.0 && sizeB.H > 0.0) ? Math.Min(sizeA.W / sizeB.W, sizeA.H / sizeB.H) : 1.0);
		(double W, double H) tuple = RotSize(sizeA.W, sizeA.H, rotation);
		double item = tuple.W;
		double item2 = tuple.H;
		(double W, double H) tuple2 = RotSize(sizeB.W * num, sizeB.H * num, rotation);
		double item3 = tuple2.W;
		double item4 = tuple2.H;
		double offXPt = AlignOffsetPt(pageW, item, align);
		double offYPt = AlignOffsetPt(pageH, item2, align);
		double offXPt2 = AlignOffsetPt(pageW, item3, align);
		double offYPt2 = AlignOffsetPt(pageH, item4, align);
		string blendMode = "Normal";
		string text = ((mode == OverlayCompositor.DisplayMode.Screen) ? "Screen" : "Multiply");
		nint num2 = PdfiumNative.FPDF_CreateNewDocument();
		if (num2 == IntPtr.Zero)
		{
			result.Message = "创建文档失败";
			return result;
		}
		nint num3 = PdfiumNative.FPDF_CreateNewDocument();
		nint num4 = IntPtr.Zero;
		nint num5 = IntPtr.Zero;
		try
		{
			num5 = PdfiumNative.FPDFPage_New(num2, 0, pageW, pageH);
			if (num5 == IntPtr.Zero)
			{
				result.Message = "创建页面失败";
				return result;
			}
			if (num3 == IntPtr.Zero)
			{
				throw new IOException("创建透明合成文档失败。");
			}
			num4 = PdfiumNative.FPDFPage_New(num3, 0, pageW, pageH);
			if (num4 == IntPtr.Zero)
			{
				throw new IOException("创建透明合成页面失败。");
			}
			nint num7 = PdfiumNative.FPDFPageObj_CreateNewRect(0f, 0f, (float)pageW, (float)pageH);
			if (num7 != IntPtr.Zero)
			{
				PdfiumNative.FPDFPageObj_SetFillColor(num7, 255u, 255u, 255u, 255u);
				PdfiumNative.FPDFPath_SetDrawMode(num7, 1, stroke: false);
				PdfiumNative.FPDFPage_InsertObject(num5, num7);
			}
			(bool, int, int, string) tuple3 = AddLayer(num3, num4, docA, pageA, tintA[0], tintA[1], tintA[2], blendMode, pageW, pageH, sizeA.W, sizeA.H, rotation, offXPt, offYPt, 1.0, result.StatsA);
			result.CountA = tuple3.Item2;
			result.Tinted += tuple3.Item3;
			result.BoundsA = tuple3.Item4;
			if (!tuple3.Item1)
			{
				result.Message = "A 层构建失败（源页码无效或克隆为 Form 失败）";
				return result;
			}
			(bool, int, int, string) tuple4 = AddLayer(num3, num4, docB, pageB, tintB[0], tintB[1], tintB[2], text, pageW, pageH, sizeB.W, sizeB.H, rotation, offXPt2, offYPt2, num, result.StatsB);
			result.CountB = tuple4.Item2;
			result.Tinted += tuple4.Item3;
			result.BoundsB = tuple4.Item4;
			if (!tuple4.Item1)
			{
				result.Message = "B 层构建失败（源页码无效或克隆为 Form 失败）";
				return result;
			}
			if (toleranceMm > 0.0)
			{
				result.Notes.Add($"差异阈值 {toleranceMm:0.0}mm 是像素级形态学膨胀，矢量导出无法表达，已按原尺寸输出");
			}
			if (PdfiumNative.FPDFPage_GenerateContent(num4) == 0)
			{
				throw new IOException("合成内容生成失败。");
			}
			nint num8 = PdfiumNative.FPDF_NewXObjectFromPage(num2, num3, 0);
			if (num8 == IntPtr.Zero)
			{
				throw new IOException("合成组导入失败。");
			}
			try
			{
				if (PdfiumNative.FPDFXObject_SetTransparencyGroup(num8) == 0)
				{
					throw new IOException("隔离透明组创建失败。");
				}
				nint num10 = PdfiumNative.FPDF_NewFormObjectFromXObject(num8);
				if (num10 == IntPtr.Zero)
				{
					throw new IOException("合成组对象创建失败。");
				}
				PdfiumNative.FPDFPage_InsertObject(num5, num10);
			}
			finally
			{
				PdfiumNative.FPDF_CloseXObject(num8);
			}
			if (PdfiumNative.FPDFPage_GenerateContent(num5) == 0)
			{
				throw new IOException("输出内容生成失败。");
			}
			using FileStream fs = File.Create(outPath);
			result.Message = ((result.Ok = PdfiumSave.SaveTo(num2, fs).ok) ? "已导出矢量叠加 PDF" : "保存失败");
		}
		catch (Exception ex)
		{
			result.Message = "异常：" + ex.Message;
		}
		finally
		{
			if (num5 != IntPtr.Zero)
			{
				PdfiumNative.FPDF_ClosePage(num5);
			}
			if (num4 != IntPtr.Zero)
			{
				PdfiumNative.FPDF_ClosePage(num4);
			}
			if (num3 != IntPtr.Zero)
			{
				PdfiumNative.FPDF_CloseDocument(num3);
			}
			PdfiumNative.FPDF_CloseDocument(num2);
		}
		return result;
	}

	private static (bool ok, int count, int tinted, string bounds) AddLayer(nint newDoc, nint page, nint srcDoc, int srcPage, byte tr, byte tg, byte tb, string blendMode, double pageW, double pageH, double srcW, double srcH, int rotation, double offXPt, double offYPt, double scale, LayerStats stats)
	{
		string item = "(n/a)";
		nint num = PdfiumNative.FPDF_NewXObjectFromPage(newDoc, srcDoc, srcPage);
		if (num == IntPtr.Zero)
		{
			return (ok: false, count: 0, tinted: 0, bounds: item);
		}
		nint num2;
		try
		{
			if (PdfiumNative.FPDFXObject_ApplyInkTint(num, tr, tg, tb) == 0)
				throw new IOException("矢量墨迹层构建失败，请检查配套 PDF 引擎。");
			num2 = PdfiumNative.FPDF_NewFormObjectFromXObject(num);
		}
		finally
		{
			PdfiumNative.FPDF_CloseXObject(num);
		}
		if (num2 == IntPtr.Zero)
		{
			return (ok: false, count: 0, tinted: 0, bounds: item);
		}
		int count = 0;
		HashSet<nint> visited = new HashSet<nint>();
		CollectInkStats(num2, 0, stats, visited, ref count);
		int item2 = stats.Paths + stats.Texts + stats.Images + stats.Shadings;
		if (PdfiumNative.FPDFPageObj_GetBounds(num2, out var left, out var bottom, out var right, out var top) != 0)
		{
			item = $"[{left:0.0},{bottom:0.0},{right:0.0},{top:0.0}]";
		}
		PdfiumNative.FS_MATRIX matrix = PlacementMatrix(pageW, pageH, srcW, srcH, rotation, scale, offXPt, offYPt);
		PdfiumNative.FPDFPageObj_SetMatrix(num2, ref matrix);
		if (!string.IsNullOrEmpty(blendMode))
		{
			PdfiumNative.FPDFPageObj_SetBlendMode(num2, blendMode);
		}
		PdfiumNative.FPDFPage_InsertObject(page, num2);
		return (ok: true, count: count, tinted: item2, bounds: item);
	}

	private static void CollectInkStats(nint obj, int depth, LayerStats stats, HashSet<nint> visited, ref int count)
	{
		if (obj == IntPtr.Zero || depth > 64 || !visited.Add(obj))
		{
			return;
		}
		count++;
		switch (PdfiumNative.FPDFPageObj_GetType(obj))
		{
		case 2:
			stats.Paths++;
			break;
		case 1:
			stats.Texts++;
			break;
		case 3:
			stats.Images++;
			break;
		case 4:
			stats.Shadings++;
			break;
		case 5:
		{
			stats.Forms++;
			int i = 0;
			for (int num = PdfiumNative.FPDFFormObj_CountObjects(obj); i < num; i++)
			{
				CollectInkStats(PdfiumNative.FPDFFormObj_GetObject(obj, (ulong)i), depth + 1, stats, visited, ref count);
			}
			break;
		}
		default:
			stats.Other++;
			break;
		}
	}

	private static PdfiumNative.FS_MATRIX PlacementMatrix(double pageW, double pageH, double srcW, double srcH, int rotation, double scale, double offXPt, double offYPt)
	{
		int num = (rotation % 4 + 4) % 4;
		double num2 = ((scale > 0.0) ? scale : 1.0);
		PdfiumNative.FS_MATRIX result = num switch
		{
			1 => Mat(0.0, 0.0 - num2, num2, 0.0, 0.0, pageH), 
			2 => Mat(0.0 - num2, 0.0, 0.0, 0.0 - num2, srcW * num2, pageH), 
			3 => Mat(0.0, num2, 0.0 - num2, 0.0, srcH * num2, pageH - srcW * num2), 
			_ => Mat(num2, 0.0, 0.0, num2, 0.0, pageH - srcH * num2), 
		};
		result.e += (float)offXPt;
		result.f -= (float)offYPt;
		return result;
	}

	private static (double W, double H) RotSize(double srcW, double srcH, int rotation)
	{
		if ((rotation % 4 + 4) % 4 % 2 != 1)
		{
			return (W: srcW, H: srcH);
		}
		return (W: srcH, H: srcW);
	}

	private static double AlignOffsetPt(double total, double size, OverlayCompositor.AlignMode align)
	{
		if (align != OverlayCompositor.AlignMode.TopLeft)
		{
			return Math.Max(0.0, (total - size) / 2.0);
		}
		return 0.0;
	}

	private static PdfiumNative.FS_MATRIX Mat(double a, double b, double c, double d, double e, double f)
	{
		return new PdfiumNative.FS_MATRIX
		{
			a = (float)a,
			b = (float)b,
			c = (float)c,
			d = (float)d,
			e = (float)e,
			f = (float)f
		};
	}

	public static int CountNestedForms(nint doc, int pageIndex)
	{
		if (doc == IntPtr.Zero)
		{
			return 0;
		}
		nint num = PdfiumNative.FPDF_LoadPage(doc, pageIndex);
		if (num == IntPtr.Zero)
		{
			return 0;
		}
		try
		{
			int num2 = PdfiumNative.FPDFPage_CountObjects(num);
			int num3 = 0;
			for (int i = 0; i < num2; i++)
			{
				nint num4 = PdfiumNative.FPDFPage_GetObject(num, i);
				if (num4 != IntPtr.Zero && PdfiumNative.FPDFPageObj_GetType(num4) == 5)
				{
					num3 += CountNestedInForm(num4, 0);
				}
			}
			return num3;
		}
		finally
		{
			PdfiumNative.FPDF_ClosePage(num);
		}
	}

	private static int CountNestedInForm(nint form, int depth)
	{
		if (form == IntPtr.Zero || depth > 8)
		{
			return 0;
		}
		int num = PdfiumNative.FPDFFormObj_CountObjects(form);
		int num2 = 0;
		for (int i = 0; i < num; i++)
		{
			nint num3 = PdfiumNative.FPDFFormObj_GetObject(form, (ulong)i);
			if (num3 != IntPtr.Zero && PdfiumNative.FPDFPageObj_GetType(num3) == 5)
			{
				num2++;
				num2 += CountNestedInForm(num3, depth + 1);
			}
		}
		return num2;
	}
}
