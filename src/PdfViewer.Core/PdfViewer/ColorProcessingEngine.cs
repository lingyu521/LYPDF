using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;

namespace PdfViewer;

public sealed class ColorProcessingEngine
{
	private readonly record struct RegionBoundsMatch(bool Intersects, bool Contained, bool StrictlyContained);

	private static readonly bool s_trace = Environment.GetEnvironmentVariable("LY_COLOR_TRACE") == "1";

	private readonly PdfDocument _doc;

	private CancellationToken _cancellation;

	private int[] _lockedLayerIndices = Array.Empty<int>();

	private PdfRect? _selectionInPdf;

	private bool RequiresResourceIsolation(ColorProcessingOptions opt)
	{
		if (opt.LayerIndices == null && !opt.Region.HasValue)
		{
			return _lockedLayerIndices.Length != 0;
		}
		return true;
	}

	public ColorProcessingEngine(PdfDocument doc)
	{
		_doc = doc ?? throw new ArgumentNullException("doc");
	}

	public List<ColorUsage> CollectPageColors(int pageIndex, int maxReturn = 24)
	{
		Dictionary<int, ColorUsage> dictionary = new Dictionary<int, ColorUsage>();
		nint num = _doc.OpenPage(pageIndex);
		if (num == IntPtr.Zero)
		{
			return new List<ColorUsage>();
		}
		try
		{
			int num2 = PdfiumNative.FPDFPage_CountObjects(num);
			for (int i = 0; i < num2; i++)
			{
				nint num3 = PdfiumNative.FPDFPage_GetObject(num, i);
				if (num3 != IntPtr.Zero)
				{
					CollectColors(num3, dictionary);
				}
			}
		}
		finally
		{
			_doc.ClosePage(num);
		}
		return dictionary.Values.OrderByDescending((ColorUsage v) => v.Count).Take(maxReturn).ToList();
	}

	private static void CollectColors(nint obj, Dictionary<int, ColorUsage> dict)
	{
		if (PdfiumNative.FPDFPageObj_GetType(obj) == 5)
		{
			int num = PdfiumNative.FPDFFormObj_CountObjects(obj);
			for (int i = 0; i < num; i++)
			{
				nint num2 = PdfiumNative.FPDFFormObj_GetObject(obj, (ulong)i);
				if (num2 != IntPtr.Zero)
				{
					CollectColors(num2, dict);
				}
			}
		}
		else
		{
			AddColor(dict, obj, fill: true);
			AddColor(dict, obj, fill: false);
		}
	}

	private static int Key(byte r, byte g, byte b)
	{
		return (r << 16) | (g << 8) | b;
	}

	private static void AddColor(Dictionary<int, ColorUsage> dict, nint obj, bool fill)
	{
		uint r = 0u;
		uint g = 0u;
		uint b = 0u;
		if (((!fill) ? PdfiumNative.FPDFPageObj_GetStrokeColor(obj, out r, out g, out b, out var a) : PdfiumNative.FPDFPageObj_GetFillColor(obj, out r, out g, out b, out a)) != 0)
		{
			byte r2 = (byte)r;
			byte g2 = (byte)g;
			byte b2 = (byte)b;
			int key = Key(r2, g2, b2);
			if (dict.TryGetValue(key, out ColorUsage value))
			{
				value.Count++;
				return;
			}
			dict[key] = new ColorUsage
			{
				R = r2,
				G = g2,
				B = b2,
				Count = 1L
			};
		}
	}

	public ColorProcessingResult Process(IReadOnlyList<int> pages, ColorProcessingOptions opt, CancellationToken cancellation = default(CancellationToken), Action<int, int>? progress = null)
	{
		_cancellation = cancellation;
		ColorProcessingResult colorProcessingResult = new ColorProcessingResult();
		if (!Enum.IsDefined(opt.RegionMode))
		{
			throw new ArgumentException("区域颜色选择模式无效。");
		}
		PdfRect? region = opt.Region;
		if (region.HasValue)
		{
			PdfRect valueOrDefault = region.GetValueOrDefault();
			if (!double.IsFinite(valueOrDefault.X + valueOrDefault.Y + valueOrDefault.Width + valueOrDefault.Height) || valueOrDefault.Width <= 0.0 || valueOrDefault.Height <= 0.0)
			{
				throw new ArgumentException("染色区域无效。");
			}
		}
		if (pages == null || pages.Count == 0)
		{
			return colorProcessingResult;
		}
		List<PdfLayer> source = PdfLayers.Read(_doc);
		_lockedLayerIndices = (from layer in source
			where layer.Locked
			select layer.Index).ToArray();
		int[] layerIndices = opt.LayerIndices;
		if (layerIndices != null)
		{
			HashSet<int> available = source.Select((PdfLayer l) => l.Index).ToHashSet();
			if (layerIndices.Length == 0 || layerIndices.Length > 10000 || layerIndices.Any((int i) => !available.Contains(i)))
			{
				throw new ArgumentException("请选择当前文件的有效图层（最多 10000 个）。");
			}
		}
		var scope = opt.LayerSourcePage.HasValue && layerIndices != null ? new LayerTintScope(source, layerIndices) : null;
		foreach (int page in pages)
		{
			cancellation.ThrowIfCancellationRequested();
			if (_doc.IsDisposed)
			{
				throw new ObjectDisposedException("PdfDocument");
			}
			ProcessPage(page, opt, colorProcessingResult, scope);
			colorProcessingResult.PagesProcessed++;
			progress?.Invoke(colorProcessingResult.PagesProcessed, pages.Count);
		}
		if (colorProcessingResult.PagesRewritten > 0)
		{
			_doc.InvalidatePageHandle();
		}
		return colorProcessingResult;
	}

	private void ProcessPage(int pageIndex, ColorProcessingOptions opt, ColorProcessingResult res, LayerTintScope? scope)
	{
		nint page = _doc.OpenPage(pageIndex);
		if (page == IntPtr.Zero)
		{
			throw new InvalidOperationException($"第 {pageIndex + 1} 页无法打开。");
		}
		try
		{
			if (scope != null && pageIndex != opt.LayerSourcePage && scope.Candidates.Length > 0)
			{
				var used = PdfLayers.CollectUsage(_doc, page, scope.Candidates, _cancellation);
				opt = opt.Clone();
				opt.LayerIndices = scope.Resolve(used, out bool ambiguous);
				if (ambiguous) res.AmbiguousLayerPages++;
			}
			int count = PdfiumNative.FPDFPage_CountObjects(page);
			_selectionInPdf = null;
			if (opt.Region is PdfRect region)
			{
				// Use the effective page bounds from the same page we edit. The leaf
				// dictionary may inherit MediaBox and CropBox from different ancestors.
				if (!PdfPageBox.TryReadVisible(page, out var bounds) ||
					!RegionColorSelection.TryMapToPdf(region, bounds, out var selection))
				{
					throw new IOException("无法读取区域染色页面尺寸。");
				}
				_selectionInPdf = selection;
			}
			ProcessList((int i) => PdfiumNative.FPDFPage_GetObject(page, i), count, opt, res, 0, inheritedLayer: false, Matrix3x2.Identity);
			if (res.PageChangedFlag)
			{
				PdfPathSerialization.PreservePathGeometry(page, count, isForm: false, _cancellation);
				if (PdfiumNative.FPDFPage_GenerateContent(page) == 0)
				{
					throw new InvalidOperationException($"第 {pageIndex + 1} 页内容生成失败。");
				}
				res.PagesRewritten++;
				res.PageChangedFlag = false;
			}
		}
		finally
		{
			_doc.ClosePage(page);
		}
	}

	private void ProcessList(Func<int, nint> getObj, int count, ColorProcessingOptions opt, ColorProcessingResult res, int depth, bool inheritedLayer, Matrix3x2 parent)
	{
		for (int i = 0; i < count; i++)
		{
			_cancellation.ThrowIfCancellationRequested();
			nint num = getObj(i);
			if (num == IntPtr.Zero)
			{
				continue;
			}
			if (_lockedLayerIndices.Length != 0 && PdfLayers.Matches(_doc, num, _lockedLayerIndices))
			{
				res.LockedObjectsSkipped++;
				continue;
			}
			int num2 = PdfiumNative.FPDFPageObj_GetType(num);
			RegionBoundsMatch regionBoundsMatch = default;
			PdfRect? selectionInPdf = _selectionInPdf;
			if (selectionInPdf.HasValue)
			{
				PdfRect valueOrDefault = selectionInPdf.GetValueOrDefault();
				regionBoundsMatch = MatchRegionObjectBounds(num, parent, valueOrDefault);
				if (!regionBoundsMatch.Intersects)
				{
					continue;
				}
			}
			if (_selectionInPdf.HasValue && opt.RegionMode == RegionColorMode.WithinRegion && num2 != 5 && !regionBoundsMatch.Contained)
			{
				continue;
			}
			selectionInPdf = _selectionInPdf;
			if (selectionInPdf.HasValue)
			{
				PdfRect valueOrDefault2 = selectionInPdf.GetValueOrDefault();
				if (num2 == 2 && !RegionPathIntersects(num, parent, valueOrDefault2, regionBoundsMatch.StrictlyContained))
				{
					continue;
				}
			}
			bool flag = ((opt.LayerIndices == null) | inheritedLayer) || PdfLayers.Matches(_doc, num, opt.LayerIndices);
			if (num2 == 5)
			{
				Matrix3x2 parent2 = parent;
				if (_selectionInPdf.HasValue)
				{
					if (PdfiumNative.FPDFPageObj_GetMatrix(num, out var matrix) == 0)
					{
						throw new IOException("无法读取区域对象变换。");
					}
					parent2 = new Matrix3x2(matrix.a, matrix.b, matrix.c, matrix.d, matrix.e, matrix.f) * parent;
				}
				ProcessForm(num, opt, res, depth, flag, parent2);
			}
			else
			{
				if (!flag)
				{
					continue;
				}
				res.ObjectsScanned++;
				bool flag2 = depth == 0;
				switch (num2)
				{
				case 1:
					if (opt.ProcessText)
					{
						ApplyVectorColor(num, opt, res, isText: true, flag2);
					}
					break;
				case 2:
					if (opt.ProcessPaths)
					{
						ApplyVectorColor(num, opt, res, isText: false, flag2);
					}
					break;
				case 3:
					if (opt.ProcessImages)
					{
						if (RequiresResourceIsolation(opt) && PdfLayers.FPDFLayer_IsolateImage(_doc.DocPtr, num) == 0)
						{
							throw new IOException("无法隔离选中图像资源。");
						}
						if (ApplyImageColor(num, opt, out var imageChanged))
						{
							if (imageChanged)
							{
								res.ImageChanged++;
								res.ObjectsChanged++;
								if (flag2)
								{
									res.PageChangedFlag = true;
								}
							}
						}
						else
						{
							res.ImageFailed++;
						}
					}
					else
					{
						res.ImagesSkipped++;
					}
					break;
				case 4:
					res.ShadingSkipped++;
					break;
				}
			}
		}
	}

	private void ProcessForm(nint form, ColorProcessingOptions opt, ColorProcessingResult res, int depth, bool inheritedLayer, Matrix3x2 parent)
	{
		res.FormRecursed++;
		if (depth >= 8)
		{
			if (opt.Region.HasValue)
			{
				throw new IOException("对象嵌套超过区域处理支持的 8 层，已取消整批操作。");
			}
			res.Note("存在嵌套超过 8 层的 Form，已跳过更深层级");
			return;
		}
		long objectsChanged = res.ObjectsChanged;
		int count = PdfiumNative.FPDFFormObj_CountObjects(form);
		ProcessList((int j) => PdfiumNative.FPDFFormObj_GetObject(form, (ulong)j), count, opt, res, depth + 1, inheritedLayer, parent);
		if (res.ObjectsChanged <= objectsChanged)
		{
			return;
		}
		PdfPathSerialization.PreservePathGeometry(form, count, isForm: true, _cancellation);
		bool flag2;
		try
		{
			bool flag = RequiresResourceIsolation(opt);
			flag2 = (flag ? PdfLayers.FPDFLayer_RewriteFormIsolated(form) : PdfiumNative.FPDFFormObj_GenerateContent(form)) != 0;
			if (flag2 & flag)
			{
				res.PageChangedFlag = true;
			}
		}
		catch (EntryPointNotFoundException)
		{
			flag2 = false;
		}
		if (flag2)
		{
			res.FormStreamsRewritten++;
			return;
		}
		res.FormSkipped++;
		res.Note("当前 pdfium.dll 不支持 FPDFFormObj_GenerateContent：Form XObject 内部的颜色未被改写");
	}

	private static void GetDrawKinds(nint obj, bool isText, out bool drawsFill, out bool drawsStroke)
	{
		drawsFill = true;
		drawsStroke = true;
		int fillmode;
		int stroke;
		if (isText)
		{
			switch (PdfiumNative.FPDFTextObj_GetTextRenderMode(obj))
			{
			case 0:
			case 4:
				drawsFill = true;
				drawsStroke = false;
				break;
			case 1:
			case 5:
				drawsFill = false;
				drawsStroke = true;
				break;
			case 2:
			case 6:
				drawsFill = true;
				drawsStroke = true;
				break;
			case 3:
			case 7:
				drawsFill = false;
				drawsStroke = false;
				break;
			default:
				drawsFill = true;
				drawsStroke = true;
				break;
			}
		}
		else if (PdfiumNative.FPDFPath_GetDrawMode(obj, out fillmode, out stroke) != 0)
		{
			drawsFill = fillmode != 0;
			drawsStroke = stroke != 0;
		}
	}

	private void ApplyVectorColor(nint obj, ColorProcessingOptions o, ColorProcessingResult res, bool isText, bool topLevel)
	{
		GetDrawKinds(obj, isText, out var drawsFill, out var drawsStroke);
		if (o.Target != ColorTargetKind.Stroke && PdfiumNative.FPDFPageObj_GetFillColor(obj, out var r, out var g, out var b, out var a) != 0 && ColorMath.TryMapColor((byte)r, (byte)g, (byte)b, (byte)a, o, out var or, out var og, out var ob, out var oa))
		{
			if (!drawsFill)
			{
				res.DrawKindSkipped++;
			}
			else
			{
				int num = PdfiumNative.FPDFPageObj_SetFillColor(obj, or, og, ob, oa);
				if (num != 0)
				{
					CountChange(res, isText, topLevel);
				}
				else
				{
					res.SetColorFailed++;
				}
				if (s_trace)
				{
					PdfiumNative.FPDFPageObj_GetFillColor(obj, out var r2, out var g2, out var b2, out var a2);
					Console.WriteLine($"[ct] fill obj=0x{((IntPtr)obj).ToInt64():X} ({r},{g},{b},{a}) -> ({r2},{g2},{b2},{a2}) rc={num}");
				}
			}
		}
		if (o.Target == ColorTargetKind.Fill || PdfiumNative.FPDFPageObj_GetStrokeColor(obj, out var r3, out var g3, out var b3, out var a3) == 0 || !ColorMath.TryMapColor((byte)r3, (byte)g3, (byte)b3, (byte)a3, o, out var or2, out var og2, out var ob2, out var oa2))
		{
			return;
		}
		if (!drawsStroke)
		{
			res.DrawKindSkipped++;
			return;
		}
		int num2 = PdfiumNative.FPDFPageObj_SetStrokeColor(obj, or2, og2, ob2, oa2);
		if (num2 != 0)
		{
			CountChange(res, isText, topLevel);
		}
		else
		{
			res.SetColorFailed++;
		}
		if (s_trace)
		{
			PdfiumNative.FPDFPageObj_GetStrokeColor(obj, out var r4, out var g4, out var b4, out var a4);
			Console.WriteLine($"[ct] stroke obj=0x{((IntPtr)obj).ToInt64():X} ({r3},{g3},{b3},{a3}) -> ({r4},{g4},{b4},{a4}) rc={num2}");
		}
	}

	private static void CountChange(ColorProcessingResult res, bool isText, bool topLevel)
	{
		res.ObjectsChanged++;
		if (isText)
		{
			res.TextChanged++;
		}
		else
		{
			res.PathChanged++;
		}
		if (topLevel)
		{
			res.PageChangedFlag = true;
		}
	}

	private bool ApplyImageColor(nint obj, ColorProcessingOptions o, out bool imageChanged)
	{
		imageChanged = false;
		nint num = PdfiumNative.FPDFImageObj_GetBitmap(obj);
		if (num == IntPtr.Zero)
		{
			return false;
		}
		try
		{
			int num2 = PdfiumNative.FPDFBitmap_GetWidth(num);
			int num3 = PdfiumNative.FPDFBitmap_GetHeight(num);
			if (num2 <= 0 || num3 <= 0)
			{
				return false;
			}
			int num4 = PdfiumNative.FPDFBitmap_GetFormat(num);
			int num5 = num4 switch
			{
				2 => 3, 
				1 => 1, 
				_ => 4, 
			};
			int num6 = PdfiumNative.FPDFBitmap_GetStride(num);
			nint num7 = PdfiumNative.FPDFBitmap_GetBuffer(num);
			if (num7 == IntPtr.Zero)
			{
				return false;
			}
			if ((long)num2 * (long)num3 > 4194304 || num6 < num2 * num5)
			{
				return false;
			}
			int num8 = checked(num6 * num3);
			byte[] array = new byte[num8];
			Marshal.Copy(num7, array, 0, num8);
			byte[] array2 = new byte[num2 * num3 * 4];
			bool flag = false;
			for (int i = 0; i < num3; i++)
			{
				_cancellation.ThrowIfCancellationRequested();
				int num9 = i * num6;
				int num10 = i * num2 * 4;
				for (int j = 0; j < num2; j++)
				{
					int num11 = num9 + j * num5;
					byte a = byte.MaxValue;
					byte b;
					byte g;
					byte r;
					if (num5 == 1)
					{
						b = (g = (r = array[num11]));
					}
					else
					{
						b = array[num11];
						g = array[num11 + 1];
						r = array[num11 + 2];
						if (num5 == 4 && num4 == 4)
						{
							a = array[num11 + 3];
						}
					}
					bool flag2 = ColorMath.TryMapColor(r, g, b, a, o, out var or, out var og, out var ob, out var oa);
					int num12 = num10 + j * 4;
					array2[num12] = ob;
					array2[num12 + 1] = og;
					array2[num12 + 2] = or;
					array2[num12 + 3] = oa;
					flag |= flag2;
				}
			}
			if (!flag)
			{
				return true;
			}
			GCHandle gCHandle = GCHandle.Alloc(array2, GCHandleType.Pinned);
			try
			{
				nint num13 = PdfiumNative.FPDFBitmap_CreateEx(num2, num3, 4, gCHandle.AddrOfPinnedObject(), num2 * 4);
				if (num13 == IntPtr.Zero)
				{
					return false;
				}
				try
				{
					imageChanged = PdfiumNative.FPDFImageObj_SetBitmap(IntPtr.Zero, 0, obj, num13) != 0;
					return imageChanged;
				}
				finally
				{
					PdfiumNative.FPDFBitmap_Destroy(num13);
				}
			}
			finally
			{
				gCHandle.Free();
			}
		}
		finally
		{
			PdfiumNative.FPDFBitmap_Destroy(num);
		}
	}

	public static List<int> ParsePageRange(string? text, int pageCount)
	{
		SortedSet<int> sortedSet = new SortedSet<int>();
		if (string.IsNullOrWhiteSpace(text))
		{
			return sortedSet.ToList();
		}
		string[] array = text.Split(',', '，', ';', '；');
		for (int i = 0; i < array.Length; i++)
		{
			string text2 = array[i].Trim();
			if (text2.Length == 0)
			{
				continue;
			}
			int num = text2.IndexOf('-');
			int result3;
			if (num > 0)
			{
				if (int.TryParse(text2.Substring(0, num).Trim(), out var result) && int.TryParse(text2.Substring(num + 1).Trim(), out var result2))
				{
					if (result > result2)
					{
						int num2 = result;
						result = result2;
						result2 = num2;
					}
					for (int j = Math.Max(1, result); j <= Math.Min(pageCount, result2); j++)
					{
						sortedSet.Add(j - 1);
					}
				}
			}
			else if (int.TryParse(text2, out result3) && result3 >= 1 && result3 <= pageCount)
			{
				sortedSet.Add(result3 - 1);
			}
		}
		return sortedSet.ToList();
	}

	// Layer picking and regional recolouring must agree on the actual path, including holes.
	internal bool TouchesRegion(nint obj, Matrix3x2 parent, PdfRect region)
	{
		var bounds = MatchRegionObjectBounds(obj, parent, region);
		return bounds.Intersects && (PdfiumNative.FPDFPageObj_GetType(obj) != 2 ||
			RegionPathIntersects(obj, parent, region, bounds.StrictlyContained));
	}

	private static RegionBoundsMatch MatchRegionObjectBounds(nint obj, Matrix3x2 parent, PdfRect selection)
	{
		if (PdfiumNative.FPDFPageObj_GetBounds(obj, out var left, out var bottom, out var right, out var top) == 0 || !float.IsFinite(left + bottom + right + top))
		{
			throw new IOException("无法读取选区对象边界，已取消区域染色。");
		}
		PdfRect bounds = new PdfRect(left, bottom, right - left, top - bottom);
		if (!RegionColorSelection.Matches(bounds, parent, selection, RegionColorMode.TouchingObjects))
		{
			return default;
		}
		if (!RegionColorSelection.Matches(bounds, parent, selection, RegionColorMode.WithinRegion))
		{
			return new RegionBoundsMatch(Intersects: true, Contained: false, StrictlyContained: false);
		}
		double num = double.PositiveInfinity;
		double num2 = double.NegativeInfinity;
		double num3 = double.PositiveInfinity;
		double num4 = double.NegativeInfinity;
		Span<PdfPoint> span = stackalloc PdfPoint[4]
		{
			new PdfPoint(left, bottom),
			new PdfPoint(left, top),
			new PdfPoint(right, bottom),
			new PdfPoint(right, top)
		};
		for (int i = 0; i < span.Length; i++)
		{
			PdfPoint pdfPoint = span[i];
			double val = pdfPoint.X * (double)parent.M11 + pdfPoint.Y * (double)parent.M21 + (double)parent.M31;
			double val2 = pdfPoint.X * (double)parent.M12 + pdfPoint.Y * (double)parent.M22 + (double)parent.M32;
			num = Math.Min(num, val);
			num2 = Math.Max(num2, val);
			num3 = Math.Min(num3, val2);
			num4 = Math.Max(num4, val2);
		}
		double num5 = Math.Max(1.0, Math.Max(Math.Max(Math.Abs(selection.X), Math.Abs(selection.X + selection.Width)), Math.Max(Math.Abs(selection.Y), Math.Abs(selection.Y + selection.Height))));
		double num6 = 8.0 / 1048576.0 * num5;
		return new RegionBoundsMatch(Intersects: true, Contained: true, num >= selection.X + num6 && num2 <= selection.X + selection.Width - num6 && num3 >= selection.Y + num6 && num4 <= selection.Y + selection.Height - num6);
	}

	private bool RegionPathIntersects(nint obj, Matrix3x2 parent, PdfRect selection, bool boundsContained)
	{
		if (PdfiumNative.FPDFPath_GetDrawMode(obj, out var fillmode, out var stroke) == 0 || PdfiumNative.FPDFPageObj_GetMatrix(obj, out var matrix) == 0)
		{
			throw new IOException("无法读取区域路径几何。");
		}
		if (fillmode == 0 && stroke == 0)
		{
			return false;
		}
		int num = PdfiumNative.FPDFPath_CountSegments(obj);
		double num2 = Math.Max(1.0, Math.Max(Math.Max(Math.Abs(selection.X), Math.Abs(selection.X + selection.Width)), Math.Max(Math.Abs(selection.Y), Math.Abs(selection.Y + selection.Height))));
		bool flag = parent == Matrix3x2.Identity && matrix.b == 0f && matrix.c == 0f && (double)Math.Abs(matrix.e) <= 4.0 * num2 && (double)Math.Abs(matrix.f) <= 4.0 * num2;
		if (boundsContained & flag)
		{
			bool flag2 = false;
			bool flag3 = true;
			for (int i = 0; i < num; i++)
			{
				_cancellation.ThrowIfCancellationRequested();
				int num3 = PdfiumNative.FPDFPathSegment_GetType(PdfiumNative.FPDFPath_GetPathSegment(obj, i));
				if (num3 == 2)
				{
					flag2 = true;
					continue;
				}
				if (flag2 && num3 == 0)
				{
					return true;
				}
				if (flag2 && num3 == 1 && i + 2 < num && PdfiumNative.FPDFPathSegment_GetType(PdfiumNative.FPDFPath_GetPathSegment(obj, i + 1)) == 1 && PdfiumNative.FPDFPathSegment_GetType(PdfiumNative.FPDFPath_GetPathSegment(obj, i + 2)) == 1)
				{
					return true;
				}
				flag3 = false;
				break;
			}
			if (flag3)
			{
				return false;
			}
		}
		Matrix3x2 matrix2 = new Matrix3x2(matrix.a, matrix.b, matrix.c, matrix.d, matrix.e, matrix.f) * parent;
		List<(List<Vector2>, bool)> list = new List<(List<Vector2>, bool)>();
		List<Vector2> points = null;
		int expanded = 0;
		for (int j = 0; j < num; j++)
		{
			_cancellation.ThrowIfCancellationRequested();
			nint segment = PdfiumNative.FPDFPath_GetPathSegment(obj, j);
			if (PdfiumNative.FPDFPathSegment_GetPoint(segment, out var x, out var y) == 0)
			{
				throw new IOException("无法读取路径端点。");
			}
			Vector2 vector = Map(x, y);
			int num4 = PdfiumNative.FPDFPathSegment_GetType(segment);
			if (num4 == 2)
			{
				points = new List<Vector2>();
				list.Add((points, false));
				Add(vector);
			}
			else if (points != null && points.Count > 0)
			{
				if (num4 == 1 && j + 2 < num)
				{
					PdfiumNative.FPDFPathSegment_GetPoint(PdfiumNative.FPDFPath_GetPathSegment(obj, ++j), out x, out y);
					Vector2 c = Map(x, y);
					segment = PdfiumNative.FPDFPath_GetPathSegment(obj, ++j);
					PdfiumNative.FPDFPathSegment_GetPoint(segment, out x, out y);
					List<Vector2> list2 = points;
					Curve(list2[list2.Count - 1], vector, c, Map(x, y), 0);
				}
				else
				{
					Add(vector);
				}
			}
			if (PdfiumNative.FPDFPathSegment_GetClose(segment) != 0 && list.Count > 0)
			{
				list[list.Count - 1] = (list[list.Count - 1].Item1, true);
			}
		}
		double num5 = 0.0;
		if (stroke != 0 && PdfiumNative.FPDFPageObj_GetStrokeWidth(obj, out var width) != 0)
		{
			num5 = (double)width * Math.Sqrt(matrix2.M11 * matrix2.M11 + matrix2.M12 * matrix2.M12 + matrix2.M21 * matrix2.M21 + matrix2.M22 * matrix2.M22) / 2.0;
		}
		PdfRect pdfRect = new PdfRect(selection.X - num5, selection.Y - num5, selection.Width + 2.0 * num5, selection.Height + 2.0 * num5);
		foreach (var item4 in list)
		{
			List<Vector2> item = item4.Item1;
			bool item2 = item4.Item2;
			for (int k = 1; k <= item.Count && (k != item.Count || item2 || fillmode != 0); k++)
			{
				if (item.Count > 1 && SegmentHits(item[k - 1], item[k % item.Count], (stroke != 0) ? pdfRect : selection))
				{
					return true;
				}
			}
		}
		if (fillmode == 0)
		{
			return false;
		}
		Vector2[] array = new Vector2[4]
		{
			new Vector2((float)selection.X, (float)selection.Y),
			new Vector2((float)(selection.X + selection.Width), (float)selection.Y),
			new Vector2((float)selection.X, (float)(selection.Y + selection.Height)),
			new Vector2((float)(selection.X + selection.Width), (float)(selection.Y + selection.Height))
		};
		for (int l = 0; l < array.Length; l++)
		{
			Vector2 vector2 = array[l];
			int num6 = 0;
			foreach (var item5 in list)
			{
				List<Vector2> item3 = item5.Item1;
				for (int m = 0; m < item3.Count; m++)
				{
					Vector2 vector3 = item3[m];
					Vector2 vector4 = item3[(m + 1) % item3.Count];
					double num7 = (vector4.X - vector3.X) * (vector2.Y - vector3.Y) - (vector2.X - vector3.X) * (vector4.Y - vector3.Y);
					if (vector3.Y <= vector2.Y && vector4.Y > vector2.Y && num7 > 0.0)
					{
						num6++;
					}
					if (vector3.Y > vector2.Y && vector4.Y <= vector2.Y && num7 < 0.0)
					{
						num6--;
					}
				}
			}
			if ((fillmode == 1) ? ((num6 & 1) != 0) : (num6 != 0))
			{
				return true;
			}
		}
		return false;
		void Add(Vector2 p)
		{
			if (!float.IsFinite(p.X + p.Y))
			{
				throw new IOException("区域路径坐标无效。");
			}
			if (++expanded > 500000)
			{
				throw new IOException("区域路径过于复杂，请缩小处理范围。");
			}
			points.Add(p);
		}
		void Curve(Vector2 a, Vector2 b, Vector2 vector5, Vector2 d, int depth)
		{
			if (depth >= 12 || (Distance(b, a, d) <= 0.01 && Distance(vector5, a, d) <= 0.01))
			{
				Add(d);
			}
			else
			{
				Vector2 vector6 = (a + b) / 2f;
				Vector2 vector7 = (b + vector5) / 2f;
				Vector2 vector8 = (vector5 + d) / 2f;
				Vector2 vector9 = (vector6 + vector7) / 2f;
				Vector2 vector10 = (vector7 + vector8) / 2f;
				Vector2 vector11 = (vector9 + vector10) / 2f;
				Curve(a, vector6, vector9, vector11, depth + 1);
				Curve(vector11, vector10, vector8, d, depth + 1);
			}
		}
		static double Distance(Vector2 p, Vector2 a, Vector2 d)
		{
			Vector2 vector5 = d - a;
			double num8 = vector5.LengthSquared();
			if (num8 < 1E-16)
			{
				return Vector2.DistanceSquared(p, a);
			}
			double num9 = vector5.X * (p.Y - a.Y) - vector5.Y * (p.X - a.X);
			return num9 * num9 / num8;
		}
		Vector2 Map(float x2, float y2)
		{
			return Vector2.Transform(new Vector2(x2, y2), matrix2);
		}
		static bool SegmentHits(Vector2 a, Vector2 b, PdfRect r)
		{
			double lo = 0.0;
			double hi = 1.0;
			double num8 = b.X - a.X;
			double num9 = b.Y - a.Y;
			if (Clip(0.0 - num8, (double)a.X - r.X) && Clip(num8, r.X + r.Width - (double)a.X) && Clip(0.0 - num9, (double)a.Y - r.Y))
			{
				return Clip(num9, r.Y + r.Height - (double)a.Y);
			}
			return false;
			bool Clip(double p, double q)
			{
				if (Math.Abs(p) < 1E-12)
				{
					return q >= 0.0;
				}
				double num10 = q / p;
				if (p < 0.0)
				{
					if (num10 > hi)
					{
						return false;
					}
					lo = Math.Max(lo, num10);
				}
				else
				{
					if (num10 < lo)
					{
						return false;
					}
					hi = Math.Min(hi, num10);
				}
				return true;
			}
		}
	}
}
