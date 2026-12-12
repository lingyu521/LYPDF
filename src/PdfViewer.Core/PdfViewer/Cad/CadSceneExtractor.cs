using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace PdfViewer.Cad;

public static class CadSceneExtractor
{
	private sealed class RasterFallbackRequired(string code, string detail, bool wholePage = false) : Exception(detail)
	{
		public string Code { get; } = code;

		public bool WholePage { get; } = wholePage;
	}

	private readonly record struct NativeChar(int Index, uint Unicode);

	private readonly record struct Matrix(double A, double B, double C, double D, double E, double F)
	{
		public static Matrix Identity => new Matrix(1.0, 0.0, 0.0, 1.0, 0.0, 0.0);

		public static Matrix From(PdfiumNative.FS_MATRIX m)
		{
			return new Matrix(m.a, m.b, m.c, m.d, m.e, m.f);
		}

		public PdfiumNative.FS_MATRIX ToNative()
		{
			return new PdfiumNative.FS_MATRIX
			{
				a = (float)A,
				b = (float)B,
				c = (float)C,
				d = (float)D,
				e = (float)E,
				f = (float)F
			};
		}

		public CadPoint Map(CadPoint p)
		{
			return new CadPoint(A * p.X + C * p.Y + E, B * p.X + D * p.Y + F);
		}

		public Matrix Compose(Matrix child)
		{
			return new Matrix(A * child.A + C * child.B, B * child.A + D * child.B, A * child.C + C * child.D, B * child.C + D * child.D, A * child.E + C * child.F + E, B * child.E + D * child.F + F);
		}
	}

	private static class Native
	{
		[DllImport("pdfium.dll", EntryPoint = "FPDFPageObj_GetClipPath")]
		internal static extern nint GetClipPath(nint obj);

		[DllImport("pdfium.dll", EntryPoint = "FPDFClipPath_CountPaths")]
		internal static extern int CountClipPaths(nint clip);

		[DllImport("pdfium.dll", EntryPoint = "FPDFClipPath_CountPathSegments")]
		internal static extern int CountClipSegments(nint clip, int path);

		[DllImport("pdfium.dll", EntryPoint = "FPDFClipPath_GetPathSegment")]
		internal static extern nint GetClipSegment(nint clip, int path, int segment);

		[DllImport("pdfium.dll", EntryPoint = "FPDFPageObj_GetIsActive")]
		internal static extern int GetIsActive(nint obj, out int active);

		[DllImport("pdfium.dll", EntryPoint = "FPDFPageObj_SetIsActive")]
		internal static extern int SetIsActive(nint obj, int active);

		[DllImport("pdfium.dll", EntryPoint = "FPDFPageObj_HasTransparency")]
		internal static extern int HasTransparency(nint obj);

		[DllImport("pdfium.dll", EntryPoint = "FPDFPage_InsertClipPath")]
		internal static extern void InsertClipPath(nint page, nint clip);

		[DllImport("pdfium.dll", EntryPoint = "FPDFFont_GetFlags")]
		internal static extern int GetFontFlags(nint font);
	}

	private const double Mm = 0.35277777777777775;

	private const int MaxDepth = 64;

	private static readonly HashSet<string> RasterRequired = new HashSet<string> { "UnsupportedClip", "UnmappedText", "UnmappedGlyph", "ClippedText", "UnreadableImage", "UnsupportedObject", "ShearedText" };

	public static (double Width, double Height) PageSizeMm(PdfDocument document, int pageIndex)
	{
		ObjectDisposedException.ThrowIf(document.IsDisposed, document);
		if (pageIndex < 0 || pageIndex >= document.PageCount)
		{
			throw new ArgumentOutOfRangeException("pageIndex");
		}
		nint num = PdfiumNative.FPDF_LoadPageMetadata(document.DocPtr, pageIndex);
		if (num == IntPtr.Zero)
		{
			throw new IOException("Unable to load PDF page dimensions.");
		}
		try
		{
			CadPageTransform transform = GetTransform(num, CadPdfPageUnits.Read(document)[pageIndex]);
			return (Width: transform.WidthMm, Height: transform.HeightMm);
		}
		finally
		{
			document.ClosePage(num);
		}
	}

	public static CadScene Extract(PdfDocument document, CadExportOptions options, IProgress<CadProgress>? progress = null, CancellationToken cancellationToken = default(CancellationToken))
	{
		ObjectDisposedException.ThrowIf(document.IsDisposed, document);
		int[] array = CadLayout.Validate(options, document.PageCount);
		if (options.TextAsOutlines)
		{
			throw new NotSupportedException("Text outlines are not available in this CAD export version; export editable text instead.");
		}
		double[] units = CadPdfPageUnits.ReadForExport(document, array);
		List<PdfLayer> layers = PdfLayers.Read(document);
		if (layers.Count > 10000)
		{
			throw new IOException("PDF layer count exceeds the CAD safety budget.");
		}
		int[] layerLookup = layers.Select((PdfLayer l) => l.Index).ToArray();
		int[] array2 = (from l in layers
			where !l.Visible
			select l.Index).ToArray();
		List<CadLayer> list = layers.Select((PdfLayer l) => new CadLayer("ocg:" + l.Index, l.Name, l.Visible, l.Locked)).ToList();
		list.Insert(0, new CadLayer("unlayered", "PDF_Unlayered"));
		Dictionary<(string Code, int Page, string Detail), int> warnings = new Dictionary<(string, int, string), int>();
		Dictionary<(string Code, int Page, string Detail), int> pendingWarnings = null;
		List<CadPage> list2 = new List<CadPage>();
		int entityCount = 0;
		int workCount = 0;
		long imageBytes = 0L;
		int[] array3 = array;
		foreach (int sourcePage in array3)
		{
			cancellationToken.ThrowIfCancellationRequested();
			progress?.Report(new CadProgress("extract", list2.Count, array.Length, entityCount));
			nint page = document.OpenPage(sourcePage);
			if (page == IntPtr.Zero)
			{
				throw new IOException("Unable to load PDF page " + (sourcePage + 1));
			}
			nint textPage = IntPtr.Zero;
			try
			{
				CadPageTransform frame = GetTransform(page, units[sourcePage]);
				CadPoint[] item = new CadPoint[4]
				{
					new CadPoint(0.0, 0.0),
					new CadPoint(frame.WidthMm, 0.0),
					new CadPoint(frame.WidthMm, frame.HeightMm),
					new CadPoint(0.0, frame.HeightMm)
				};
				List<CadEntity> entities = new List<CadEntity>();
				Dictionary<nint, List<NativeChar>> chars = new Dictionary<nint, List<NativeChar>>();
				textPage = PdfiumNative.FPDFText_LoadPage(page);
				if (textPage != IntPtr.Zero)
				{
					int num2 = PdfiumNative.FPDFText_CountChars(textPage);
					Budget(num2);
					for (int num3 = 0; num3 < num2; num3++)
					{
						if ((num3 & 0xFF) == 0)
						{
							cancellationToken.ThrowIfCancellationRequested();
						}
						nint num4 = PdfiumNative.FPDFText_GetTextObject(textPage, num3);
						if (num4 != IntPtr.Zero && PdfiumNative.FPDFText_IsGenerated(textPage, num3) == 0)
						{
							if (!chars.TryGetValue(num4, out List<NativeChar> value))
							{
								chars.Add(num4, value = new List<NativeChar>());
							}
							value.Add(new NativeChar(num3, PdfiumNative.FPDFText_GetUnicode(textPage, num3)));
						}
					}
				}
				HashSet<nint> unreliableFonts = FindUnicodeCollisions(textPage, chars, cancellationToken);
				int drawOrder = 0;
				int num5 = entityCount;
				long num6 = imageBytes;
				nint[] array4 = (from i in Enumerable.Range(0, PdfiumNative.FPDFPage_CountObjects(page))
					select PdfiumNative.FPDFPage_GetObject(page, i)).ToArray();
				for (int num7 = 0; num7 < array4.Length; num7++)
				{
					int count = entities.Count;
					int num8 = drawOrder;
					long num9 = imageBytes;
					pendingWarnings = new Dictionary<(string, int, string), int>();
					try
					{
						nint obj = array4[num7];
						Matrix identity = Matrix.Identity;
						List<CadClipRegion> list3 = [new CadClipRegion([item])];
						Visit(obj, identity, list3, "unlayered", 0);
						foreach (KeyValuePair<(string, int, string), int> item2 in pendingWarnings)
						{
							warnings[item2.Key] = warnings.GetValueOrDefault(item2.Key) + item2.Value;
						}
					}
					catch (RasterFallbackRequired rasterFallbackRequired)
					{
						pendingWarnings = null;
						int num11 = entities.Count - count;
						if (num11 > 0)
						{
							entities.RemoveRange(count, num11);
						}
						entityCount -= num11;
						drawOrder = num8;
						imageBytes = num9;
						nint target = array4[num7];
						if (rasterFallbackRequired.WholePage)
						{
							entities.Clear();
							entityCount = num5;
							drawOrder = 0;
							imageBytes = num6;
							target = IntPtr.Zero;
							(string, int, string)[] array5 = warnings.Keys.Where(((string Code, int Page, string Detail) k) => k.Page == sourcePage).ToArray();
							foreach ((string, int, string) key in array5)
							{
								warnings.Remove(key);
							}
						}
						if (!options.VisibleOnly && array2.Length != 0 && (target == IntPtr.Zero || ContainsHiddenLayer(document, target, array2, cancellationToken, 0)))
						{
							throw new IOException("CAD raster fallback cannot preserve hidden PDF layer content with the current visibility configuration. Enable the required layers before export, or choose visible layers only; no incomplete drawing was created.");
						}
						(CadImageEntity, double) tuple = RenderFallback(page, array4, target, frame, options, imageBytes, cancellationToken);
						if ((object)tuple.Item1 != null)
						{
							imageBytes += tuple.Item1.BgraPixels.Length;
							PdfLayer pdfLayer = layers.FirstOrDefault((PdfLayer l) => target != IntPtr.Zero && PdfLayers.Matches(document, target, new int[1] { l.Index }));
							CadStyle style = new CadStyle
							{
								LayerId = (((object)pdfLayer == null) ? "unlayered" : ("ocg:" + pdfLayer.Index))
							};
							Add(tuple.Item1 with
							{
								Style = style
							});
							Warn("RasterFallback", sourcePage, $"{(rasterFallbackRequired.WholePage ? "Entire page" : ("Top-level object " + (num7 + 1)))}: {rasterFallbackRequired.Code}. Native PDF appearance retained as transparent image, {tuple.Item1.PixelWidth}×{tuple.Item1.PixelHeight} pixels, {tuple.Item2:0.##} DPI at paper size (requested 600 DPI), {tuple.Item1.U.X:0.###}×{tuple.Item1.V.Y:0.###} mm. {rasterFallbackRequired.Message}");
							if (tuple.Item2 < 599.0)
							{
								Warn("RasterFallbackResolution", sourcePage, "Raster fallback DPI was reduced to fit the per-object 16-megapixel budget; CAD scaling does not add vector detail.");
							}
							if (layers.Count > 0 && (rasterFallbackRequired.WholePage || (target != IntPtr.Zero && PdfiumNative.FPDFPageObj_GetType(target) == 5)))
							{
								Warn("RasterFallbackLayerFlattened", sourcePage, "A rasterized Form may contain child-layer content; its child layers cannot remain independently editable inside the image. The original CAD layer definitions are still created.");
							}
						}
						if (rasterFallbackRequired.WholePage)
						{
							break;
						}
					}
					finally
					{
						pendingWarnings = null;
					}
				}
				int num12 = PdfiumNative.FPDFPage_GetAnnotCount(page);
				if (num12 > 0)
				{
					Warn("UnconvertedAnnotations", sourcePage, num12 + " PDF annotations are not part of page content. Flatten an independent PDF copy before converting if their appearance is required.");
				}
				list2.Add(new CadPage(sourcePage, document.GetPageLabel(sourcePage), frame.WidthMm, frame.HeightMm, entities));
				progress?.Report(new CadProgress("extract", list2.Count, array.Length, entityCount));
				void Add(CadEntity entity)
				{
					int num13 = entityCount + 1;
					entityCount = num13;
					if (num13 > options.MaxEntities)
					{
						throw new IOException("CAD entity count exceeds the configured limit.");
					}
					entities.Add(entity with
					{
						DrawOrder = drawOrder++
					});
				}
				void Visit(nint num13, Matrix parent, List<CadClipRegion> inheritedClips, string inheritedLayer, int depth)
				{
					Budget();
					Matrix matrix2;
					List<PdfLayer> memberships;
					if (num13 != IntPtr.Zero)
					{
						if (depth > 64)
						{
							throw new IOException("PDF form nesting exceeds the CAD conversion limit.");
						}
						if (Native.GetIsActive(num13, out var active) == 0 || active != 0)
						{
							int num14 = PdfiumNative.FPDFPageObj_GetType(num13);
							Matrix matrix = GetMatrix(num13);
							matrix2 = parent.Compose(matrix);
							List<CadClipRegion> clips = new List<CadClipRegion>(inheritedClips);
							if (!AppendClips(num13, parent, frame, clips))
							{
								Warn("UnsupportedClip", sourcePage, "An object with a non-convex, multiple-contour or invalid clip was omitted to prevent drawing outside its PDF boundary.");
							}
							else
							{
								string text = inheritedLayer;
								memberships = new List<PdfLayer>();
								FindLayers(0, layers.Count);
								if (memberships.Count > 0)
								{
									text = "ocg:" + memberships[0].Index;
									if (memberships.Count > 1)
									{
										Warn("ComplexLayerMembership", sourcePage, "An object belongs to multiple PDF optional-content groups; the first matching CAD layer is used.");
									}
									if (options.VisibleOnly && !memberships[0].Visible)
									{
										return;
									}
								}
								if (num14 == 5)
								{
									if (Native.HasTransparency(num13) != 0)
									{
										throw new RasterFallbackRequired("TransparentForm", "Form-level transparency, soft masks or blending are preserved by native appearance rendering rather than discarded while recursing into children.");
									}
									int num15 = PdfiumNative.FPDFFormObj_CountObjects(num13);
									if (num15 < 0)
									{
										throw new IOException("Invalid PDF Form object.");
									}
									Budget(num15);
									for (int i = 0; i < num15; i++)
									{
										Visit(PdfiumNative.FPDFFormObj_GetObject(num13, (ulong)i), matrix2, clips, text, depth + 1);
									}
								}
								else
								{
									CadStyle cadStyle = ReadStyle(num13, matrix2, units[sourcePage], options.IgnoreLineWeights, text, out var fillKnown, out var strokeKnown);
									if (num14 != 3 && Native.HasTransparency(num13) != 0 && cadStyle.Stroke.A == byte.MaxValue && cadStyle.Fill.A == byte.MaxValue)
									{
										throw new RasterFallbackRequired("ComplexTransparency", "PDF blending or soft-mask transparency cannot be represented by an ordinary CAD entity.");
									}
									if (cadStyle.Stroke.A != byte.MaxValue || cadStyle.Fill.A != byte.MaxValue)
									{
										Warn("Transparency", sourcePage, "PDF alpha is mapped to CAD entity transparency; blend modes and plotting may differ between CAD applications.");
									}
									switch (num14)
									{
									case 2:
									{
										int num29 = PdfiumNative.FPDFPath_CountSegments(num13);
										Budget(Math.Max(0, num29));
										if (num29 < 0 || num29 > 2000000)
										{
											throw new IOException("Invalid or oversized PDF path.");
										}
										List<CadPathSegment> list4 = ReadSegments(num29, (int index) => PdfiumNative.FPDFPath_GetPathSegment(num13, index), Map);
										if (PdfiumNative.FPDFPath_GetDrawMode(num13, out var fillmode, out var stroke) == 0)
										{
											throw new IOException("Unable to read PDF path paint mode.");
										}
										if ((fillmode != 0 && !fillKnown) || (stroke != 0 && !strokeKnown))
										{
											throw new RasterFallbackRequired("UnsupportedPaintColor", "The painted PDF path color cannot be represented as reliable flat RGB; native appearance is retained instead of an invented black fill or stroke.");
										}
										CadPathEntity cadPathEntity = new CadPathEntity
										{
											Style = cadStyle,
											Segments = list4,
											FillRule = fillmode,
											Stroke = (stroke != 0)
										};
										foreach (CadClipRegion item3 in clips)
										{
											if (!AllInside(cadPathEntity.Segments, item3))
											{
												if (cadPathEntity.Segments.Any((CadPathSegment s) => s.Kind == CadSegmentKind.Cubic))
												{
													Warn("ClippedCurveApproximation", sourcePage, "Only curves intersecting a clip boundary are adaptively approximated with 0.01 mm paper tolerance; unclipped cubic controls are preserved.");
												}
												IReadOnlyList<CadPathEntity> readOnlyList = CadClipping.Clip(cadPathEntity, item3, 0.01);
												if (readOnlyList.Count == 0)
												{
													return;
												}
												List<CadPathEntity> list5 = readOnlyList.ToList();
												int num30 = clips.IndexOf(item3);
												foreach (CadClipRegion remaining in clips.Skip(num30 + 1))
												{
													list5 = list5.SelectMany((CadPathEntity p) => (!AllInside(p.Segments, remaining)) ? CadClipping.Clip(p, remaining, 0.01) : [p]).ToList();
												}
												{
													foreach (CadPathEntity item4 in list5)
													{
														Add(item4);
													}
													return;
												}
											}
										}
										if (list4.Count > 0 && (fillmode != 0 || stroke != 0))
										{
											Add(cadPathEntity);
										}
										break;
									}
									case 1:
									{
										int num23 = PdfiumNative.FPDFTextObj_GetTextRenderMode(num13);
										if (num23 >= 4)
										{
											throw new RasterFallbackRequired("TextClip", "PDF text clipping requires native appearance rendering.", depth == 0);
										}
										if (num23 == 3)
											return;
										if (((num23 is 0 or 2) && !fillKnown) || ((num23 is 1 or 2) && !strokeKnown))
										{
											throw new RasterFallbackRequired("UnsupportedPaintColor", "The painted PDF text color cannot be represented as reliable flat RGB; native appearance is retained instead of an invented black fill or stroke.");
										}
										bool hasOutline = num23 == 2 && cadStyle.Stroke.A != 0;
										bool syntheticBold = hasOutline && cadStyle.Fill == cadStyle.Stroke && cadStyle.Fill.A == byte.MaxValue;
										if (num23 == 1 || (hasOutline && !syntheticBold))
										{
											throw new RasterFallbackRequired("TextPaintMode", "Stroke-only text or a separately painted text outline requires native appearance rendering.");
										}
										if (chars.TryGetValue(num13, out List<NativeChar> value2) && value2.Count != 0)
										{
											PdfiumNative.FPDFTextObj_GetFontSize(num13, out var size);
											nint num24 = PdfiumNative.FPDFTextObj_GetFont(num13);
											string text2 = ReadFont(num24);
											if (string.IsNullOrWhiteSpace(text2) || text2.Contains('\ufffd') || unreliableFonts.Contains(num24))
											{
												throw new RasterFallbackRequired("TextFontMappingUnverified", (string.IsNullOrWhiteSpace(text2) || text2.Contains('\ufffd')) ? "The PDF base-font name has an invalid Unicode encoding; font identity and character mapping cannot be verified, so native glyph appearance is retained." : "The same font and Unicode value resolve to inconsistent native glyph metrics, indicating an ambiguous ToUnicode mapping; native glyph appearance is retained.");
											}
											int num25 = ((num24 != IntPtr.Zero) ? Native.GetFontFlags(num24) : 0);
											if (num25 < 0)
											{
												num25 = 0;
											}
											{
												foreach (NativeChar item5 in value2)
												{
													Budget();
													if (item5.Unicode != 0 && item5.Unicode <= 1114111)
													{
														uint unicode = item5.Unicode;
														if ((unicode < 55296 || unicode > 57343) && PdfiumNative.FPDFText_HasUnicodeMapError(textPage, item5.Index) == 0)
														{
															string text3 = char.ConvertFromUtf32((int)item5.Unicode);
															if (!text3.Any(char.IsControl))
															{
																if (PdfiumNative.FPDFText_GetCharOrigin(textPage, item5.Index, out var x, out var y) == 0)
																{
																	throw new IOException("Unable to read a PDF text baseline.");
																}
																CadPoint position = frame.Map(new CadPoint(x, y));
																Matrix matrix5 = ReadCharMatrix(textPage, item5.Index, matrix2);
																CadPoint a = frame.Map(new CadPoint(0.0, 0.0));
																CadPoint b = frame.Map(new CadPoint(matrix5.A, matrix5.B));
																CadPoint b2 = frame.Map(new CadPoint(matrix5.C, matrix5.D));
																double num26 = Distance(a, b);
																double num27 = Distance(a, b2);
																if (!(num26 <= 1E-12) && !(num27 <= 1E-12) && !(size <= 0f))
																{
																	double num28 = num26 / num27;
														if (num28 < 0.01 || num28 > 100.0 || matrix5.A * matrix5.D - matrix5.B * matrix5.C < 0.0)
																	{
																		throw new RasterFallbackRequired("UnsupportedTextTransform", "A mirrored or extreme-width PDF text transform is preserved as native appearance rather than silently clamped to CAD TEXT limits.");
																	}
																	CadTextEntity entity = new CadTextEntity
																	{
																		Style = cadStyle,
																		Text = text3,
																		FontName = text2,
																		Position = position,
																		HeightMm = (double)size * num27,
																		RotationDegrees = Math.Atan2(b.Y - a.Y, b.X - a.X) * 180.0 / Math.PI,
																		WidthFactor = num26 / num27,
															Bold = syntheticBold || (num25 & 0x40000) != 0 || text2.Contains("Bold", StringComparison.OrdinalIgnoreCase),
																		Italic = ((num25 & 0x40) != 0 || text2.Contains("Italic", StringComparison.OrdinalIgnoreCase) || text2.Contains("Oblique", StringComparison.OrdinalIgnoreCase))
																	};
																	CadPoint[] glyphBounds = CharCorners(textPage, item5.Index, frame);
																	if (!string.IsNullOrWhiteSpace(text3))
																	{
																		if (glyphBounds.Length == 0)
																		{
																			Warn("UnmappedGlyph", sourcePage, "A glyph has no reliable visible bounds and was omitted.");
																		}
																		else if (!clips.Any((CadClipRegion c) => !CadClipping.IntersectsRect(c, glyphBounds)))
																		{
																			if (glyphBounds.Any((CadPoint p) => clips.Any((CadClipRegion c) => !CadClipping.Inside(p, c))))
																			{
																				Warn("ClippedText", sourcePage, "A partially clipped glyph was omitted rather than placing editable text outside the PDF clip.");
																			}
																			else
																			{
																				if (Math.Abs((b.X - a.X) * (b2.X - a.X) + (b.Y - a.Y) * (b2.Y - a.Y)) > num26 * num27 * 0.001)
																				{
																					Warn("ShearedText", sourcePage, "A sheared PDF glyph is exported with rotation and width; oblique appearance may differ.");
																				}
																				Add(entity);
																			}
																		}
																	}
																}
															}
															continue;
														}
													}
													Warn("UnmappedGlyph", sourcePage, "A glyph with an invalid Unicode mapping was omitted.");
												}
												break;
											}
										}
										Warn("UnmappedText", sourcePage, "A PDF text object has no usable Unicode character mapping and was omitted; use a PDF with text outlines for visual preservation.");
										break;
									}
									case 3:
									{
										nint num16 = PdfiumNative.FPDFImageObj_GetBitmap(num13);
										int num17;
										int num18;
										try
										{
											num17 = ((num16 != IntPtr.Zero) ? PdfiumNative.FPDFBitmap_GetWidth(num16) : 0);
											num18 = ((num16 != IntPtr.Zero) ? PdfiumNative.FPDFBitmap_GetHeight(num16) : 0);
										}
										finally
										{
											if (num16 != IntPtr.Zero)
											{
												PdfiumNative.FPDFBitmap_Destroy(num16);
											}
										}
										if (num17 <= 0 || num18 <= 0 || num17 > 100000 || num18 > 100000)
										{
											Warn("UnreadableImage", sourcePage, "An image could not be decoded and was omitted.");
										}
										else
										{
											if (checked(unchecked((long)num17) * unchecked((long)num18) * 4) > options.MaxImageBytes - imageBytes)
											{
												throw new IOException("CAD raster image memory exceeds the configured limit.");
											}
											PdfiumNative.FS_MATRIX matrix3 = matrix.ToNative();
											PdfiumNative.FS_MATRIX matrix4 = new PdfiumNative.FS_MATRIX
											{
												a = num17,
												d = num18
											};
											num16 = IntPtr.Zero;
											try
											{
												if (PdfiumNative.FPDFPageObj_SetMatrix(num13, ref matrix4) == 0)
												{
													throw new IOException("Unable to normalize image extraction.");
												}
												num16 = PdfiumNative.FPDFImageObj_GetRenderedBitmap(document.DocPtr, page, num13);
											}
											finally
											{
												PdfiumNative.FPDFPageObj_SetMatrix(num13, ref matrix3);
											}
											if (num16 == IntPtr.Zero)
											{
												Warn("UnreadableImage", sourcePage, "An image soft mask could not be rendered and the image was omitted.");
											}
											else
											{
												byte[] array6;
												try
												{
													array6 = ReadBitmap(num16, num17, num18);
												}
												finally
												{
													PdfiumNative.FPDFBitmap_Destroy(num16);
												}
												CadPoint cadPoint = Map(new CadPoint(0.0, 0.0));
												CadPoint cadPoint2 = Map(new CadPoint(1.0, 0.0));
												CadPoint cadPoint3 = Map(new CadPoint(0.0, 1.0));
												CadPoint u = new CadPoint(cadPoint2.X - cadPoint.X, cadPoint2.Y - cadPoint.Y);
												CadPoint v = new CadPoint(cadPoint3.X - cadPoint.X, cadPoint3.Y - cadPoint.Y);
												CadPoint[] corners = new CadPoint[4]
												{
													cadPoint,
													cadPoint2,
													cadPoint3,
													new CadPoint(cadPoint.X + u.X + v.X, cadPoint.Y + u.Y + v.Y)
												};
												bool flag = clips.All((CadClipRegion c) => c.IsConvex && corners.All((CadPoint point) => CadClipping.Inside(point, c)));
												int num19 = 0;
												while (!flag && num19 < num18)
												{
													if ((num19 & 0x1F) == 0)
													{
														cancellationToken.ThrowIfCancellationRequested();
													}
													for (int num20 = 0; num20 < num17; num20++)
													{
														double num21 = ((double)num20 + 0.5) / (double)num17;
														double num22 = 1.0 - ((double)num19 + 0.5) / (double)num18;
														CadPoint q = new CadPoint(cadPoint.X + num21 * u.X + num22 * v.X, cadPoint.Y + num21 * u.Y + num22 * v.Y);
														if (clips.Any((CadClipRegion c) => !CadClipping.Inside(q, c)))
														{
															array6[(num19 * num17 + num20) * 4 + 3] = 0;
														}
													}
													num19++;
												}
												imageBytes += array6.Length;
												Add(new CadImageEntity
												{
													Style = cadStyle,
													Position = cadPoint,
													U = u,
													V = v,
													PixelWidth = num17,
													PixelHeight = num18,
													BgraPixels = array6
												});
											}
										}
										break;
									}
									default:
										Warn("UnsupportedObject", sourcePage, "PDF object type " + num14 + " (for example a gradient/shading) is not representable by this CAD converter and was omitted.");
										break;
									}
								}
							}
						}
					}
					void FindLayers(int offset, int num31)
					{
						if (num31 != 0 && PdfLayers.Matches(document, num13, layerLookup.AsSpan(offset, num31).ToArray()))
						{
							if (num31 == 1)
							{
								memberships.Add(layers[offset]);
							}
							else
							{
								int num32 = num31 / 2;
								FindLayers(offset, num32);
								FindLayers(offset + num32, num31 - num32);
							}
						}
					}
					CadPoint Map(CadPoint point)
					{
						return frame.Map(matrix2.Map(point));
					}
				}
			}
			finally
			{
				if (textPage != IntPtr.Zero)
				{
					PdfiumNative.FPDFText_ClosePage(textPage);
				}
				document.ClosePage(page);
			}
		}
		return new CadScene(list2, list, warnings.Select((KeyValuePair<(string Code, int Page, string Detail), int> w) => new CadWarning(w.Key.Code, w.Key.Page, w.Key.Detail, w.Value)).ToArray());
		void Budget(int cost = 1)
		{
			cancellationToken.ThrowIfCancellationRequested();
			checked
			{
				workCount += cost;
			}
			if (workCount > (long)options.MaxEntities * 16L)
			{
				throw new IOException("PDF geometry exceeds the CAD conversion budget.");
			}
		}
		void Warn(string code, int item2, string detail)
		{
			if (RasterRequired.Contains(code))
			{
				throw new RasterFallbackRequired(code, detail);
			}
			Dictionary<(string, int, string), int> dictionary = pendingWarnings ?? warnings;
			(string, int, string) key2 = (code, item2, detail);
			dictionary[key2] = dictionary.GetValueOrDefault(key2) + 1;
		}
	}

	private static CadPageTransform GetTransform(nint page, double unit)
	{
		if (!PdfiumNative.FPDFPage_GetMediaBox(page, out var left, out var bottom, out var right, out var top))
		{
			throw new IOException("Invalid PDF MediaBox.");
		}
		double num = Math.Min(left, right);
		double num2 = Math.Max(left, right);
		double num3 = Math.Min(bottom, top);
		double num4 = Math.Max(bottom, top);
		if (PdfiumNative.FPDFPage_GetCropBox(page, out var left2, out var bottom2, out var right2, out var top2))
		{
			num = Math.Max(num, Math.Min(left2, right2));
			num2 = Math.Min(num2, Math.Max(left2, right2));
			num3 = Math.Max(num3, Math.Min(bottom2, top2));
			num4 = Math.Min(num4, Math.Max(bottom2, top2));
		}
		if (num2 <= num || num4 <= num3 || !double.IsFinite(num2 - num) || !double.IsFinite(num4 - num3))
		{
			throw new IOException("Invalid visible PDF page dimensions.");
		}
		return new CadPageTransform(new CadRect(num, num3, num2, num4), PdfiumNative.FPDFPage_GetRotation(page), unit);
	}

	private static bool ContainsHiddenLayer(PdfDocument document, nint obj, int[] hiddenLayers, CancellationToken cancellation, int depth)
	{
		cancellation.ThrowIfCancellationRequested();
		if (depth > 64)
		{
			throw new IOException("PDF Form nesting exceeds hidden-layer inspection limits.");
		}
		if (PdfLayers.Matches(document, obj, hiddenLayers))
		{
			return true;
		}
		if (PdfiumNative.FPDFPageObj_GetType(obj) != 5)
		{
			return false;
		}
		int i = 0;
		for (int num = PdfiumNative.FPDFFormObj_CountObjects(obj); i < num; i++)
		{
			if (ContainsHiddenLayer(document, PdfiumNative.FPDFFormObj_GetObject(obj, (ulong)i), hiddenLayers, cancellation, depth + 1))
			{
				return true;
			}
		}
		return false;
	}

	private static (CadImageEntity? Image, double Dpi) RenderFallback(nint page, nint[] objects, nint target, CadPageTransform frame, CadExportOptions options, long usedBytes, CancellationToken cancellation)
	{
		cancellation.ThrowIfCancellationRequested();
		double num = 0.0;
		double num2 = 0.0;
		double num3 = frame.WidthMm;
		double num4 = frame.HeightMm;
		if (target != IntPtr.Zero)
		{
			if (PdfiumNative.FPDFPageObj_GetBounds(target, out var left, out var bottom, out var right, out var top) == 0)
			{
				throw new IOException("Unable to determine the native PDF object's raster fallback boundary.");
			}
			CadPoint[] source = new CadPoint[4]
			{
				frame.Map(new CadPoint(left, bottom)),
				frame.Map(new CadPoint(right, bottom)),
				frame.Map(new CadPoint(right, top)),
				frame.Map(new CadPoint(left, top))
			};
			num = Math.Max(0.0, source.Min((CadPoint p) => p.X) - 0.1);
			num3 = Math.Min(frame.WidthMm, source.Max((CadPoint p) => p.X) + 0.1);
			num2 = Math.Max(0.0, source.Min((CadPoint p) => p.Y) - 0.1);
			num4 = Math.Min(frame.HeightMm, source.Max((CadPoint p) => p.Y) + 0.1);
		}
		if (num3 <= num || num4 <= num2)
		{
			return (Image: null, Dpi: 600.0);
		}
		long num5 = options.MaxImageBytes - usedBytes;
		if (num5 < 4)
		{
			throw new IOException("CAD raster fallback exceeds the image-memory budget; export fewer pages.");
		}
		double num6 = Math.Ceiling((num3 - num) / 25.4 * 600.0);
		double num7 = Math.Ceiling((num4 - num2) / 25.4 * 600.0);
		double num8 = Math.Min(Math.Min(1.0, Math.Sqrt(16000000.0 / (num6 * num7))), Math.Min(100000.0 / num6, 100000.0 / num7));
		int num9;
		int num10;
		checked
		{
			num9 = Math.Max(1, (int)Math.Floor(num6 * num8));
			num10 = Math.Max(1, (int)Math.Floor(num7 * num8));
		}
		if ((long)num9 * (long)num10 > 16000000 || num9 > 100000 || num10 > 100000)
		{
			throw new IOException("CAD raster fallback dimensions exceed the safety budget.");
		}
		double num11 = (double)num9 / (num3 - num);
		double num12 = (double)num10 / (num4 - num2);
		double item = Math.Min(num11, num12) * 25.4;
		List<(nint, int)> list = new List<(nint, int)>(objects.Length);
		List<(nint Obj, float Width)> widths = new List<(nint, float)>();
		nint num13 = IntPtr.Zero;
		try
		{
			nint[] array = objects;
			foreach (nint num15 in array)
			{
				if (Native.GetIsActive(num15, out var active) == 0)
				{
					throw new IOException("Unable to capture native PDF object activity before raster fallback.");
				}
				list.Add((num15, active));
				if (target != IntPtr.Zero && num15 != target && active != 0 && Native.SetIsActive(num15, 0) == 0)
				{
					throw new IOException("Unable to isolate a native PDF object for raster fallback.");
				}
			}
			if (options.IgnoreLineWeights)
			{
				if (target != IntPtr.Zero)
				{
					Thin(target, 0);
				}
				else
				{
					array = objects;
					for (int num14 = 0; num14 < array.Length; num14++)
					{
						Thin(array[num14], 0);
					}
				}
			}
			num13 = PdfiumNative.FPDFBitmap_CreateEx(num9, num10, 4, IntPtr.Zero, 0);
			if (num13 == IntPtr.Zero)
			{
				throw new IOException("Unable to allocate the CAD raster fallback bitmap.");
			}
			PdfiumNative.FPDFBitmap_FillRect(num13, 0, 0, num9, num10, 0u);
			PdfiumNative.FS_MATRIX matrix = new PdfiumNative.FS_MATRIX
			{
				a = (float)(frame.UserUnit * 0.35277777777777775 * num11),
				d = (float)(frame.UserUnit * 0.35277777777777775 * num12),
				e = (float)((0.0 - num) * num11),
				f = (float)((0.0 - (frame.HeightMm - num4)) * num12)
			};
			PdfiumNative.FS_RECTF clipping = new PdfiumNative.FS_RECTF
			{
				left = 0f,
				top = 0f,
				right = num9,
				bottom = num10
			};
			PdfiumNative.FPDF_RenderPageBitmapWithMatrix(num13, page, ref matrix, ref clipping, 0);
			cancellation.ThrowIfCancellationRequested();
			byte[] array2 = ReadBitmap(num13, num9, num10);
			int num16 = num9;
			int num17 = num10;
			int num18 = -1;
			int num19 = -1;
			for (int num20 = 0; num20 < num10; num20++)
			{
				if ((num20 & 0x3F) == 0)
				{
					cancellation.ThrowIfCancellationRequested();
				}
				for (int num21 = 0; num21 < num9; num21++)
				{
					if (array2[(num20 * num9 + num21) * 4 + 3] != 0)
					{
						num16 = Math.Min(num16, num21);
						num18 = Math.Max(num18, num21);
						num17 = Math.Min(num17, num20);
						num19 = Math.Max(num19, num20);
					}
				}
			}
			if (num18 < 0)
			{
				return (Image: null, Dpi: item);
			}
			num16 = Math.Max(0, num16 - 1);
			num17 = Math.Max(0, num17 - 1);
			num18 = Math.Min(num9 - 1, num18 + 1);
			num19 = Math.Min(num10 - 1, num19 + 1);
			int num22 = num18 - num16 + 1;
			int num23 = num19 - num17 + 1;
			checked
			{
				if (unchecked((long)num22) * unchecked((long)num23) * 4 > num5)
				{
					throw new IOException("CAD raster fallback exceeds the retained image-memory budget; export fewer pages.");
				}
			}
			if (num22 != num9 || num23 != num10)
			{
				byte[] array3 = new byte[checked(num22 * num23 * 4)];
				for (int num24 = 0; num24 < num23; num24++)
				{
					Buffer.BlockCopy(array2, ((num17 + num24) * num9 + num16) * 4, array3, num24 * num22 * 4, num22 * 4);
				}
				array2 = array3;
			}
			double x = num + (double)num16 / num11;
			double y = num4 - (double)(num19 + 1) / num12;
			return (Image: new CadImageEntity
			{
				Position = new CadPoint(x, y),
				U = new CadPoint((double)num22 / num11, 0.0),
				V = new CadPoint(0.0, (double)num23 / num12),
				PixelWidth = num22,
				PixelHeight = num23,
				BgraPixels = array2
			}, Dpi: item);
		}
		finally
		{
			if (num13 != IntPtr.Zero)
			{
				PdfiumNative.FPDFBitmap_Destroy(num13);
			}
			bool flag = true;
			foreach (var item2 in widths)
			{
				flag &= PdfiumNative.FPDFPageObj_SetStrokeWidth(item2.Obj, item2.Width) != 0;
			}
			foreach (var item3 in list)
			{
				flag &= Native.SetIsActive(item3.Item1, item3.Item2) != 0;
			}
			if (!flag)
			{
				throw new IOException("Unable to restore the isolated PDF snapshot after CAD raster fallback.");
			}
		}
		void Thin(nint obj, int depth)
		{
			if (depth > 64)
			{
				throw new IOException("PDF Form nesting exceeds raster fallback limits.");
			}
			float width;
			if (PdfiumNative.FPDFPageObj_GetType(obj) == 5)
			{
				int i = 0;
				for (int num25 = PdfiumNative.FPDFFormObj_CountObjects(obj); i < num25; i++)
				{
					Thin(PdfiumNative.FPDFFormObj_GetObject(obj, (ulong)i), depth + 1);
				}
			}
			else if (PdfiumNative.FPDFPageObj_GetStrokeWidth(obj, out width) != 0 && width != 0f)
			{
				widths.Add((obj, width));
				if (PdfiumNative.FPDFPageObj_SetStrokeWidth(obj, 0f) == 0)
				{
					throw new IOException("Unable to apply ignored line weights to a raster fallback.");
				}
			}
		}
	}

	private static CadStyle ReadStyle(nint obj, Matrix matrix, double userUnit, bool ignoreWeight, string layer, out bool fillKnown, out bool strokeKnown)
	{
		fillKnown = PdfiumNative.FPDFPageObj_GetFillColor(obj, out var r, out var g, out var b, out var a) != 0;
		strokeKnown = PdfiumNative.FPDFPageObj_GetStrokeColor(obj, out var r2, out var g2, out var b2, out var a2) != 0;
		if (!fillKnown)
		{
			r = (g = (b = 0u));
			a = 255u;
		}
		if (!strokeKnown)
		{
			r2 = (g2 = (b2 = 0u));
			a2 = 255u;
		}
		PdfiumNative.FPDFPageObj_GetStrokeWidth(obj, out var width);
		double scalar = Math.Sqrt(Math.Abs(matrix.A * matrix.D - matrix.B * matrix.C)) * userUnit * 0.35277777777777775;
		int num = PdfiumNative.FPDFPageObj_GetDashCount(obj);
		if (num > 4096)
		{
			throw new IOException("PDF dash array exceeds CAD limits.");
		}
		float[] array = ((num > 0) ? new float[num] : Array.Empty<float>());
		if (num > 0 && PdfiumNative.FPDFPageObj_GetDashArray(obj, array, (ulong)num) == 0)
		{
			throw new IOException("Unable to read PDF dash pattern.");
		}
		PdfiumNative.FPDFPageObj_GetDashPhase(obj, out var phase);
		return new CadStyle
		{
			LayerId = layer,
			Fill = new CadColor((byte)r, (byte)g, (byte)b, (byte)a),
			Stroke = new CadColor((byte)r2, (byte)g2, (byte)b2, (byte)a2),
			LineWeightMm = (ignoreWeight ? 0.0 : Math.Abs((double)width * scalar)),
			DashPatternMm = array.Select((float d) => Math.Abs((double)d * scalar)).ToArray(),
			DashPhaseMm = (double)phase * scalar,
			LineCap = PdfiumNative.FPDFPageObj_GetLineCap(obj),
			LineJoin = PdfiumNative.FPDFPageObj_GetLineJoin(obj)
		};
	}

	private static List<CadPathSegment> ReadSegments(int count, Func<int, nint> get, Func<CadPoint, CadPoint> map)
	{
		List<CadPathSegment> list = new List<CadPathSegment>();
		for (int i = 0; i < count; i++)
		{
			nint num = get(i);
			CadPoint cadPoint = Point(num);
			int num2 = PdfiumNative.FPDFPathSegment_GetType(num);
			bool flag;
			switch (num2)
			{
			case 1:
			{
				if (i + 2 >= count)
				{
					throw new IOException("Incomplete PDF cubic curve.");
				}
				nint num3 = get(++i);
				CadPoint control = Point(num3);
				num = get(++i);
				if (PdfiumNative.FPDFPathSegment_GetType(num3) != num2 || PdfiumNative.FPDFPathSegment_GetType(num) != num2)
				{
					throw new IOException("Invalid PDF cubic curve.");
				}
				list.Add(new CadPathSegment(CadSegmentKind.Cubic, Point(num), cadPoint, control, PdfiumNative.FPDFPathSegment_GetClose(num) != 0));
				continue;
			}
			case 0:
			case 2:
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (!flag)
			{
				throw new IOException("Unknown PDF path segment type.");
			}
			bool kind = num2 != 2;
			flag = PdfiumNative.FPDFPathSegment_GetClose(num) != 0;
			list.Add(new CadPathSegment(kind ? CadSegmentKind.Line : CadSegmentKind.Move, cadPoint, default, default, flag));
		}
		return list;
		CadPoint Point(nint s)
		{
			if (s == IntPtr.Zero || PdfiumNative.FPDFPathSegment_GetPoint(s, out var x, out var y) == 0 || !float.IsFinite(x) || !float.IsFinite(y))
			{
				throw new IOException("Invalid PDF path point.");
			}
			return map(new CadPoint(x, y));
		}
	}

	private static bool AppendClips(nint obj, Matrix parent, CadPageTransform frame, List<CadClipRegion> clips)
	{
		nint handle = Native.GetClipPath(obj);
		int num = ((handle != IntPtr.Zero) ? Native.CountClipPaths(handle) : 0);
		if (num > 4096)
		{
			throw new IOException("PDF clip-path count exceeds the CAD safety budget.");
		}
		int num2 = 0;
		int[] array = new int[Math.Max(0, num)];
		for (int i = 0; i < num; i++)
		{
			int num3 = Native.CountClipSegments(handle, i);
			if (num3 < 0 || num3 > 200000)
			{
				throw new IOException("Invalid or oversized PDF clip.");
			}
			num2 = checked(num2 + num3);
			if (num2 > 1000000)
			{
				throw new IOException("PDF clip geometry exceeds the cumulative CAD safety budget.");
			}
			array[i] = num3;
		}
		int[] array2 = null;
		int p;
		for (p = 0; p < num; p++)
		{
			int num4 = array[p];
			if (num4 == 0)
			{
				clips.Add(new CadClipRegion(Array.Empty<IReadOnlyList<CadPoint>>()));
				continue;
			}
			List<List<CadPoint>> contours = CadClipping.Flatten(ReadSegments(num4, (int segment) => Native.GetClipSegment(handle, p, segment), (CadPoint q) => frame.Map(parent.Map(q))), 0.005);
			CadClipRegion cadClipRegion = CadClipping.NormalizeClip(contours);
			if ((object)cadClipRegion == null)
			{
				if (array2 == null)
				{
					array2 = ReadNativeClipRules(handle, num);
				}
				cadClipRegion = CadClipping.NormalizeClip(contours, array2[p]);
			}
			clips.Add(cadClipRegion);
		}
		return true;
	}

	private static int[] ReadNativeClipRules(nint clip, int expectedCount)
	{
		nint num = PdfiumNative.FPDF_CreateNewDocument();
		nint num2 = IntPtr.Zero;
		if (num == IntPtr.Zero)
		{
			throw new IOException("Unable to inspect the native PDF clip rule.");
		}
		try
		{
			num2 = PdfiumNative.FPDFPage_New(num, 0, 1024.0, 1024.0);
			if (num2 == IntPtr.Zero)
			{
				throw new IOException("Unable to create a private clip-rule inspection page.");
			}
			nint num3 = PdfiumNative.FPDFPageObj_CreateNewRect(0f, 0f, 1f, 1f);
			if (num3 == IntPtr.Zero)
			{
				throw new IOException("Unable to initialize a private clip-rule stream.");
			}
			PdfiumNative.FPDFPath_SetDrawMode(num3, 0, stroke: true);
			PdfiumNative.FPDFPage_InsertObject(num2, num3);
			if (PdfiumNative.FPDFPage_GenerateContent(num2) == 0)
			{
				throw new IOException("Unable to initialize a private clip-rule stream.");
			}
			Native.InsertClipPath(num2, clip);
			using MemoryStream memoryStream = new MemoryStream();
			if (!PdfiumSave.SaveTo(num, memoryStream).ok || memoryStream.Length > 16777216)
			{
				throw new IOException("Unable to inspect the native PDF clipping operators.");
			}
			byte[] array = memoryStream.ToArray();
			string text = Encoding.Latin1.GetString(array);
			List<int> list = new List<int>();
			int num4 = 0;
			while (true)
			{
				Match match = Regex.Match(text.Substring(num4), "(?<![A-Za-z])stream(?:\\r\\n|\\n|\\r)");
				if (!match.Success)
				{
					break;
				}
				int num5 = num4 + match.Index + match.Length;
				int num6 = text.LastIndexOf("<<", num4 + match.Index, StringComparison.Ordinal);
				if (num6 < 0)
				{
					throw new IOException("Invalid private clip-rule stream dictionary.");
				}
				int num7 = num6;
				string text2 = text.Substring(num7, num4 + match.Index - num7);
				Match match2 = Regex.Match(text2, "/Length\\s+(\\d+)\\b");
				if (!match2.Success || !int.TryParse(match2.Groups[1].Value, out var result) || result < 0 || result > array.Length - num5)
				{
					throw new IOException("Invalid private clip-rule stream length.");
				}
				byte[] array2 = array.AsSpan(num5, result).ToArray();
				if (text2.Contains("/FlateDecode", StringComparison.Ordinal))
				{
					using MemoryStream stream = new MemoryStream(array2);
					using ZLibStream zLibStream = new ZLibStream(stream, CompressionMode.Decompress);
					using MemoryStream memoryStream2 = new MemoryStream();
					byte[] array3 = new byte[81920];
					int num8;
					while ((num8 = zLibStream.Read(array3)) != 0)
					{
						if (memoryStream2.Length + num8 > 16777216)
						{
							throw new IOException("Private clip-rule stream exceeds the read budget.");
						}
						memoryStream2.Write(array3, 0, num8);
					}
					array2 = memoryStream2.ToArray();
				}
				else if (text2.Contains("/Filter", StringComparison.Ordinal))
				{
					throw new IOException("Unexpected private clip-rule stream filter.");
				}
				foreach (Match item in Regex.Matches(Encoding.ASCII.GetString(array2), "(?<![A-Za-z])W(\\*)?\\s+n\\b"))
				{
					list.Add(item.Groups[1].Success ? 1 : 2);
				}
				num4 = num5 + result;
			}
			if (list.Count != expectedCount)
			{
				throw new IOException("Native PDF clip-rule inspection returned an unexpected path count.");
			}
			return list.ToArray();
		}
		finally
		{
			if (num2 != IntPtr.Zero)
			{
				PdfiumNative.FPDF_ClosePage(num2);
			}
			PdfiumNative.FPDF_CloseDocument(num);
		}
	}

	private static bool AllInside(IReadOnlyList<CadPathSegment> path, CadClipRegion polygon)
	{
		if (polygon.IsConvex)
		{
			return path.All((CadPathSegment s) => CadClipping.Inside(s.End, polygon) && (s.Kind != CadSegmentKind.Cubic || (CadClipping.Inside(s.Control1, polygon) && CadClipping.Inside(s.Control2, polygon))));
		}
		return false;
	}

	private static string ReadFont(nint font)
	{
		if (font == IntPtr.Zero)
		{
			return "";
		}
		nuint num = PdfiumNative.FPDFFont_GetBaseFontName(font, null, 0u);
		bool flag = num <= 1;
		if (flag)
		{
			num = PdfiumNative.FPDFFont_GetFamilyName(font, null, 0u);
		}
		if (num is 0 or > 65536)
			return "";
		byte[] array = new byte[(uint)num];
		if (flag)
		{
			PdfiumNative.FPDFFont_GetFamilyName(font, array, num);
		}
		else
		{
			PdfiumNative.FPDFFont_GetBaseFontName(font, array, num);
		}
		return Encoding.UTF8.GetString(array).TrimEnd('\0');
	}

	private static Matrix ReadCharMatrix(nint page, int index, Matrix fallback) =>
		PdfiumNative.FPDFText_GetMatrix(page, index, out var matrix) != 0 ? Matrix.From(matrix) : fallback;

	private static HashSet<nint> FindUnicodeCollisions(nint textPage, Dictionary<nint, List<NativeChar>> characters, CancellationToken cancellation)
	{
		HashSet<nint> hashSet = new HashSet<nint>();
		Dictionary<(nint, uint), (double, double, double, double)> dictionary = new Dictionary<(nint, uint), (double, double, double, double)>();
		foreach (KeyValuePair<nint, List<NativeChar>> character in characters)
		{
			cancellation.ThrowIfCancellationRequested();
			nint num = PdfiumNative.FPDFTextObj_GetFont(character.Key);
			if (num == IntPtr.Zero || hashSet.Contains(num) || PdfiumNative.FPDFTextObj_GetFontSize(character.Key, out var size) == 0 || size <= 0f)
			{
				continue;
			}
			foreach (NativeChar item in character.Value)
			{
				uint unicode = item.Unicode;
				bool flag = ((unicode == 0 || unicode == 32));
				if (flag || item.Unicode > 1114111)
				{
					continue;
				}
				Matrix m = ReadCharMatrix(textPage, item.Index, GetMatrix(character.Key));
				double determinant = m.A * m.D - m.B * m.C;
				if (Math.Abs(determinant) < 1E-12 || ((!(Math.Abs(m.B) < 1E-07) || !(Math.Abs(m.C) < 1E-07)) && (!(Math.Abs(m.A) < 1E-07) || !(Math.Abs(m.D) < 1E-07))) || PdfiumNative.FPDFText_GetCharOrigin(textPage, item.Index, out var ox, out var oy) == 0 || PdfiumNative.FPDFText_GetCharBox(textPage, item.Index, out var left, out var right, out var bottom, out var top) == 0)
				{
					continue;
				}
				CadPoint[] source = new CadPoint[4]
				{
					Inverse(left, bottom),
					Inverse(right, bottom),
					Inverse(right, top),
					Inverse(left, top)
				};
				(double, double, double, double) value = (source.Min((CadPoint p) => p.X), source.Min((CadPoint p) => p.Y), source.Max((CadPoint p) => p.X), source.Max((CadPoint p) => p.Y));
				(nint, uint) key = (num, item.Unicode);
				if (dictionary.TryGetValue(key, out var value2))
				{
					if (Math.Abs(value.Item1 - value2.Item1) > 0.01 || Math.Abs(value.Item2 - value2.Item2) > 0.01 || Math.Abs(value.Item3 - value2.Item3) > 0.01 || Math.Abs(value.Item4 - value2.Item4) > 0.01)
					{
						hashSet.Add(num);
						break;
					}
				}
				else
				{
					dictionary.Add(key, value);
				}
				CadPoint Inverse(double x, double y)
				{
					return new CadPoint((m.D * (x - ox) - m.C * (y - oy)) / determinant / (double)size, ((0.0 - m.B) * (x - ox) + m.A * (y - oy)) / determinant / (double)size);
				}
			}
		}
		return hashSet;
	}

	private static CadPoint[] CharCorners(nint page, int index, CadPageTransform frame)
	{
		if (PdfiumNative.FPDFText_GetCharBox(page, index, out var left, out var right, out var bottom, out var top) == 0)
		{
			return Array.Empty<CadPoint>();
		}
		return new CadPoint[4]
		{
			frame.Map(new CadPoint(left, bottom)),
			frame.Map(new CadPoint(right, bottom)),
			frame.Map(new CadPoint(right, top)),
			frame.Map(new CadPoint(left, top))
		};
	}

	private static byte[] ReadBitmap(nint bitmap, int expectedWidth, int expectedHeight)
	{
		int num = PdfiumNative.FPDFBitmap_GetWidth(bitmap);
		int num2 = PdfiumNative.FPDFBitmap_GetHeight(bitmap);
		int num3 = PdfiumNative.FPDFBitmap_GetStride(bitmap);
		int num4 = PdfiumNative.FPDFBitmap_GetFormat(bitmap);
		if (num != expectedWidth || num2 != expectedHeight || num4 != 4 || num3 < num * 4)
		{
			throw new IOException("Unexpected PDF image bitmap format or dimensions.");
		}
		byte[] array = new byte[checked(num * num2 * 4)];
		nint num5 = PdfiumNative.FPDFBitmap_GetBuffer(bitmap);
		if (num5 == IntPtr.Zero)
		{
			throw new IOException("Unable to read PDF image bitmap.");
		}
		for (int i = 0; i < num2; i++)
		{
			Marshal.Copy(num5 + i * num3, array, i * num * 4, num * 4);
		}
		return array;
	}

	private static double Distance(CadPoint a, CadPoint b)
	{
		return Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
	}

	private static Matrix GetMatrix(nint obj)
	{
		if (PdfiumNative.FPDFPageObj_GetMatrix(obj, out var matrix) == 0)
		{
			return Matrix.Identity;
		}
		return Matrix.From(matrix);
	}
}
