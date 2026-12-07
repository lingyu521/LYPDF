using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using ACadSharp;
using ACadSharp.Blocks;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Objects;
using ACadSharp.Tables;
using ACadSharp.Types.Units;
using CSMath;
using PdfViewer.Cad;

namespace PdfViewer.Services.Cad;

public static class CadExportService
{
	private sealed class SceneWriter
	{
		internal sealed record LayerColorSelection(string SourceId, string CadName, string? PrimaryRgb, int? AciColor, int WinningVotes, int TotalVotes, int DistinctColors);

		private sealed record Contour(XYZ First, XYZ Last, List<Hatch.BoundaryPath.Edge> Edges, List<XYZ> Points);

		private readonly CadScene _scene;

		private readonly CadExportOptions _options;

		private readonly string _stage;

		private readonly string _assetName;

		private readonly CancellationToken _cancel;

		private readonly CadDocument _doc;

		private readonly Layer _pageBorderLayer;

		private readonly CadFontResolver _fonts;

		private readonly Dictionary<string, Layer> _layers = new Dictionary<string, Layer>(StringComparer.Ordinal);

		private readonly Dictionary<string, LineType> _lineTypes = new Dictionary<string, LineType>(StringComparer.Ordinal);

		private readonly Dictionary<string, ImageDefinition> _imageDefinitions = new Dictionary<string, ImageDefinition>(StringComparer.Ordinal);

		private readonly List<CadLayerMapping> _layerMappings = new List<CadLayerMapping>();

		private readonly List<LayerColorSelection> _layerColors = new List<LayerColorSelection>();

		private readonly List<CadWarning> _warnings;

		private int _images;

		private long _imageBytes;

		internal int EntityCount { get; private set; }

		internal string PageBorderLayerName => _pageBorderLayer.Name;

		internal IReadOnlyList<CadLayerMapping> LayerMappings => _layerMappings;

		internal IReadOnlyList<CadFontMapping> FontMappings => _fonts.Mappings;

		internal IReadOnlyList<LayerColorSelection> LayerColors => _layerColors;

		internal IReadOnlyList<CadWarning> Warnings => _warnings;

		internal SceneWriter(CadScene scene, CadExportOptions options, string stage, string assetName, CancellationToken cancel)
		{
			_scene = scene;
			_options = options;
			_stage = stage;
			_assetName = assetName;
			_cancel = cancel;
			_doc = new CadDocument((options.Version == CadDrawingVersion.R2013) ? ACadVersion.AC1027 : ACadVersion.AC1032);
			_doc.TableStyles.Clear();
			_doc.DictionaryVariables.Remove("CTABLESTYLE");
			_doc.Header.InsUnits = UnitsType.Millimeters;
			_doc.Header.ShowModelSpace = true;
			_doc.Header.DisplayLineWeight = !options.IgnoreLineWeights;
			_doc.Header.CurrentEntityLineWeight = ((!options.IgnoreLineWeights) ? LineWeightType.ByLayer : LineWeightType.W0);
			_doc.Header.CurrentEntityColor = ACadSharp.Color.ByLayer;
			_doc.Layers["0"].LineWeight = LineWeightType.W0;
			_fonts = new CadFontResolver(_doc);
			_warnings = scene.Warnings.ToList();
			_pageBorderLayer = AddLayers();
		}

		private Layer AddLayers()
		{
			Dictionary<string, Dictionary<int, int>> dictionary = CountLayerColors();
			HashSet<string> hashSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "0", "Defpoints" };
			foreach (CadLayer item in _scene.Layers.Prepend(new CadLayer("unlayered", "PDF_Unlayered")))
			{
				if (_layers.ContainsKey(item.Id))
				{
					continue;
				}
				string text = SafeName(item.Name);
				string text2 = text;
				int num = 2;
				while (!hashSet.Add(text2))
				{
					text2 = text + "_" + num++;
				}
				Dictionary<int, int> valueOrDefault = dictionary.GetValueOrDefault(item.Id);
				KeyValuePair<int, int>? keyValuePair = ((valueOrDefault != null) ? new KeyValuePair<int, int>?(valueOrDefault.OrderByDescending((KeyValuePair<int, int> c) => c.Value).FirstOrDefault()) : ((KeyValuePair<int, int>?)null));
				int? rgb = keyValuePair is { Value: > 0 } dominantColor ? dominantColor.Key : null;
				short num3 = CadAciColor.NearestIndex(rgb);
				Layer layer = new Layer(text2)
				{
					IsOn = item.Visible,
					LineWeight = LineWeightType.W0,
					Color = new ACadSharp.Color(num3)
				};
				if (item.Locked)
				{
					layer.Flags |= LayerFlags.Locked;
				}
				_doc.Layers.Add(layer);
				_layers.Add(item.Id, layer);
				_layerMappings.Add(new CadLayerMapping(item.Id, item.Name, text2, item.Visible));
				_layerColors.Add(new LayerColorSelection(item.Id, text2, (!rgb.HasValue) ? null : ("#" + rgb.GetValueOrDefault().ToString("X6", CultureInfo.InvariantCulture)), num3, keyValuePair?.Value ?? 0, valueOrDefault?.Values.Sum() ?? 0, valueOrDefault?.Count ?? 0));
				if (valueOrDefault != null && valueOrDefault.Count > 1)
				{
					Warn("LAYER_MULTICOLOR_UNIFIED", null, text2 + ": " + valueOrDefault.Count.ToString(CultureInfo.InvariantCulture) + " source RGB colors unified to ACI " + num3.ToString(CultureInfo.InvariantCulture) + " by source-object votes; original layer structure is retained.");
				}
			}
			const string preferredName = "LY-Page-Border";
			string borderName = preferredName;
			for (int suffix = 2; !hashSet.Add(borderName); suffix++)
				borderName = preferredName + "_" + suffix.ToString(CultureInfo.InvariantCulture);
			var border = new Layer(borderName)
			{
				IsOn = true,
				LineWeight = LineWeightType.W0,
				Color = new ACadSharp.Color((short)7)
			};
			_doc.Layers.Add(border);
			return border;
		}

		private Dictionary<string, Dictionary<int, int>> CountLayerColors()
		{
			HashSet<string> known = _scene.Layers.Select((CadLayer l) => l.Id).Append("unlayered").ToHashSet(StringComparer.Ordinal);
			Dictionary<string, Dictionary<int, int>> votes = new Dictionary<string, Dictionary<int, int>>(StringComparer.Ordinal);
			foreach (CadPage page in _scene.Pages)
			{
				foreach (CadEntity item in page.Entities.OrderBy((CadEntity e) => e.DrawOrder))
				{
					_cancel.ThrowIfCancellationRequested();
					if (item is CadPathEntity { Segments: var segments } cadPathEntity && segments.Any((CadPathSegment s) => s.Kind != CadSegmentKind.Move))
					{
						if (cadPathEntity.Stroke)
						{
							Vote(cadPathEntity.Style, cadPathEntity.Style.Stroke);
						}
						if (cadPathEntity.FillRule != 0)
						{
							Vote(cadPathEntity.Style, cadPathEntity.Style.Fill);
						}
					}
					else if (item is CadTextEntity cadTextEntity && !string.IsNullOrEmpty(cadTextEntity.Text) && double.IsFinite(cadTextEntity.HeightMm) && cadTextEntity.HeightMm > 0.0)
					{
						Vote(cadTextEntity.Style, cadTextEntity.Style.Fill);
					}
				}
			}
			return votes;
			void Vote(CadStyle style, CadColor color)
			{
				if (color.A != 0)
				{
					string key = (known.Contains(style.LayerId) ? style.LayerId : "unlayered");
					if (!votes.TryGetValue(key, out Dictionary<int, int> value))
					{
						votes.Add(key, value = new Dictionary<int, int>());
					}
					int key2 = (color.R << 16) | (color.G << 8) | color.B;
					value[key2] = value.GetValueOrDefault(key2) + 1;
				}
			}
		}

		internal CadDocument Build(IReadOnlyList<CadPagePlacement> layout, IProgress<CadProgress>? progress)
		{
			for (int i = 0; i < _scene.Pages.Count; i++)
			{
				_cancel.ThrowIfCancellationRequested();
				CadPage cadPage = _scene.Pages[i];
				CadPagePlacement cadPagePlacement = layout[i];
				BlockRecord blockRecord = _doc.ModelSpace;
				double dx = cadPagePlacement.X;
				double dy = cadPagePlacement.Y;
				if (_options.PageBlocks)
				{
					blockRecord = new BlockRecord("PDF_Page_" + (cadPage.SourcePage + 1).ToString(CultureInfo.InvariantCulture))
					{
						Units = UnitsType.Millimeters,
						IsExplodable = true
					};
					_doc.BlockRecords.Add(blockRecord);
					dx = (dy = 0.0);
				}
				foreach (CadEntity item in cadPage.Entities.OrderBy((CadEntity e) => e.DrawOrder))
				{
					_cancel.ThrowIfCancellationRequested();
					foreach (Entity item2 in Convert(item, dx, dy, cadPage.SourcePage))
					{
						AddEntity(blockRecord, item2);
					}
				}
				AddPageBorder(blockRecord, cadPagePlacement, dx, dy);
				if (_options.PageBlocks)
				{
					_doc.Entities.Add(new Insert(blockRecord)
					{
						InsertPoint = new XYZ(cadPagePlacement.X, cadPagePlacement.Y, 0.0),
						XScale = 1.0,
						YScale = 1.0,
						ZScale = 1.0,
						LineWeight = LineWeightType.W0,
						Color = ACadSharp.Color.ByLayer
					});
				}
				progress?.Report(new CadProgress("convert", i + 1, _scene.Pages.Count, EntityCount));
			}
			double x = layout.Max((CadPagePlacement p) => p.X + p.Width);
			double y = layout.Max((CadPagePlacement p) => p.Y + p.Height);
			_doc.Header.ModelSpaceExtMin = XYZ.Zero;
			_doc.Header.ModelSpaceExtMax = new XYZ(x, y, 0.0);
			_doc.Header.ModelSpaceLimitsMin = CSMath.XY.Zero;
			_doc.Header.ModelSpaceLimitsMax = new XY(x, y);
			if (_options.IgnoreLineWeights)
			{
				foreach (Layer layer in _doc.Layers)
				{
					layer.LineWeight = LineWeightType.W0;
				}
			}
			foreach (BlockRecord blockRecord2 in _doc.BlockRecords)
			{
				Block blockEntity = blockRecord2.BlockEntity;
				ACadSharp.Color color = (blockRecord2.BlockEnd.Color = ACadSharp.Color.ByLayer);
				blockEntity.Color = color;
				foreach (Entity entity in blockRecord2.Entities)
				{
					entity.Color = ACadSharp.Color.ByLayer;
				}
			}
			foreach (CadFontMapping item3 in _fonts.Mappings.Where((CadFontMapping f) => f.Fallback))
			{
				Warn("FONT_SUBSTITUTED", null, item3.SourceFont + " -> " + item3.FontFile);
			}
			return _doc;
		}

		private void AddEntity(BlockRecord block, Entity entity)
		{
			if (EntityCount >= _options.MaxEntities)
				throw new InvalidOperationException("CAD_ENTITY_BUDGET_EXCEEDED");
			block.Entities.Add(entity);
			EntityCount++;
		}

		private void AddPageBorder(BlockRecord block, CadPagePlacement boundary, double x, double y)
		{
			// Use exactly the same scaled page rectangle that the model-space layout assigned.
			var polyline = new LwPolyline
			{
				IsClosed = true, Layer = _pageBorderLayer, Color = ACadSharp.Color.ByLayer,
				LineWeight = LineWeightType.W0
			};
			polyline.Vertices.Add(new LwPolyline.Vertex(new XY(x, y)));
			polyline.Vertices.Add(new LwPolyline.Vertex(new XY(x + boundary.Width, y)));
			polyline.Vertices.Add(new LwPolyline.Vertex(new XY(x + boundary.Width, y + boundary.Height)));
			polyline.Vertices.Add(new LwPolyline.Vertex(new XY(x, y + boundary.Height)));
			AddEntity(block, polyline);
		}

		private XYZ Point(CadPoint p, double dx, double dy)
		{
			return new XYZ(p.X * _options.Scale + dx, p.Y * _options.Scale + dy, 0.0);
		}

		private IEnumerable<Entity> Convert(CadEntity source, double dx, double dy, int page)
		{
			if (source is CadPathEntity path)
			{
				List<Contour> contours = Contours(path, dx, dy);
				if (path.FillRule != 0 && path.Style.Fill.A > 0)
				{
					Hatch hatch = new Hatch
					{
						IsSolid = true,
						Pattern = ACadSharp.Entities.HatchPattern.Solid,
						Style = HatchStyleType.Normal,
						IsAssociative = false
					};
					foreach (Contour item in contours.Where((Contour c) => c.Points.Count >= 3))
					{
						if (path.FillRule == 2 && !WindingBoundary(item, contours))
						{
							continue;
						}
						Hatch.BoundaryPath boundaryPath = new Hatch.BoundaryPath
						{
							Flags = BoundaryPathFlags.Default
						};
						foreach (Hatch.BoundaryPath.Edge edge in item.Edges)
						{
							boundaryPath.Edges.Add(edge);
						}
						if (!Same(item.First, item.Last))
						{
							boundaryPath.Edges.Add(new Hatch.BoundaryPath.Line
							{
								Start = XY(item.Last),
								End = XY(item.First)
							});
						}
						hatch.Paths.Add(boundaryPath);
					}
					if (hatch.Paths.Count > 0)
					{
						Style(hatch, path.Style, fill: true);
						yield return hatch;
					}
				}
				if (!path.Stroke || path.Style.Stroke.A <= 0)
				{
					yield break;
				}
				foreach (Contour item2 in contours)
				{
					if (item2.Edges.All((Hatch.BoundaryPath.Edge e) => e is Hatch.BoundaryPath.Line))
					{
						LwPolyline lwPolyline = new LwPolyline();
						lwPolyline.Vertices.Add(new LwPolyline.Vertex(XY(item2.First)));
						foreach (Hatch.BoundaryPath.Line item3 in item2.Edges.Cast<Hatch.BoundaryPath.Line>())
						{
							lwPolyline.Vertices.Add(new LwPolyline.Vertex(item3.End));
						}
						if (Same(item2.First, item2.Last) && lwPolyline.Vertices.Count > 2)
						{
							lwPolyline.Vertices.RemoveAt(lwPolyline.Vertices.Count - 1);
							lwPolyline.IsClosed = true;
						}
						lwPolyline.Flags |= LwPolylineFlags.Plinegen;
						Style(lwPolyline, path.Style, fill: false);
						yield return lwPolyline;
						continue;
					}
					foreach (Hatch.BoundaryPath.Edge edge2 in item2.Edges)
					{
						Entity entity = ((edge2 is Hatch.BoundaryPath.Line { Start: { X: var x }, Start: var start2 } line) ? ((Entity)new Line(new XYZ(x, start2.Y, 0.0), new XYZ(line.End.X, line.End.Y, 0.0))) : ((Entity)SplineFrom((Hatch.BoundaryPath.Spline)edge2)));
						Style(entity, path.Style, fill: false);
						yield return entity;
					}
				}
				if (path.Style.DashPatternMm.Length != 0 && contours.Any((Contour c) => c.Edges.Any((Hatch.BoundaryPath.Edge e) => e is Hatch.BoundaryPath.Spline)))
				{
					Warn("CURVE_DASH_SEGMENTS", page, "Curved dashed paths retain geometry; CAD linetype phase may restart at spline boundaries.");
				}
			}
			else if (source is CadTextEntity cadTextEntity && !string.IsNullOrEmpty(cadTextEntity.Text))
			{
				if (!double.IsFinite(cadTextEntity.HeightMm) || cadTextEntity.HeightMm <= 0.0)
				{
					Warn("INVALID_TEXT_HEIGHT", page, cadTextEntity.Text);
					yield break;
				}
				TextStyle style = _fonts.Resolve(cadTextEntity);
				TextEntity textEntity = new TextEntity(cadTextEntity.Text)
				{
					InsertPoint = Point(cadTextEntity.Position, dx, dy),
					Height = cadTextEntity.HeightMm * _options.Scale * _fonts.HeightFactor(style),
					Rotation = cadTextEntity.RotationDegrees * Math.PI / 180.0,
					WidthFactor = Math.Clamp(Math.Abs(cadTextEntity.WidthFactor), 0.01, 100.0),
					Style = style
				};
				Style(textEntity, cadTextEntity.Style, fill: true);
				yield return textEntity;
			}
			else
			{
				if (!(source is CadImageEntity cadImageEntity))
				{
					yield break;
				}
				if (cadImageEntity.PixelWidth <= 0 || cadImageEntity.PixelHeight <= 0 || cadImageEntity.BgraPixels.LongLength != (long)cadImageEntity.PixelWidth * (long)cadImageEntity.PixelHeight * 4)
				{
					throw new InvalidDataException("CAD_INVALID_IMAGE");
				}
				checked
				{
					_imageBytes += cadImageEntity.BgraPixels.LongLength;
					if (_imageBytes > _options.MaxImageBytes)
					{
						throw new InvalidOperationException("CAD_IMAGE_BUDGET_EXCEEDED");
					}
				}
				string path2 = "image_" + (++_images).ToString("D6", CultureInfo.InvariantCulture) + ".png";
				if (_images == 1)
				{
					if (!_doc.RootDictionary.TryGetEntry<RasterVariables>("ACAD_IMAGE_VARS", out var value))
					{
						value = new RasterVariables
						{
							Name = "ACAD_IMAGE_VARS"
						};
						_doc.RootDictionary.Add(value);
					}
					value.IsDisplayFrameShown = false;
					value.DisplayQuality = ImageDisplayQuality.High;
				}
				string key = cadImageEntity.PixelWidth.ToString(CultureInfo.InvariantCulture) + "x" + cadImageEntity.PixelHeight.ToString(CultureInfo.InvariantCulture) + ":" + System.Convert.ToHexString(SHA256.HashData(cadImageEntity.BgraPixels));
				if (!_imageDefinitions.TryGetValue(key, out ImageDefinition value2))
				{
					string text = Path.Combine(_stage, _assetName);
					Directory.CreateDirectory(text);
					WritePng(Path.Combine(text, path2), cadImageEntity);
					value2 = new ImageDefinition("LYPDF_IMAGE_" + _images)
					{
						FileName = Path.Combine(_assetName, path2),
						Size = new XY(cadImageEntity.PixelWidth, cadImageEntity.PixelHeight),
						IsLoaded = true
					};
					_doc.ImageDefinitions.Add(value2);
					_imageDefinitions.Add(key, value2);
				}
				RasterImage rasterImage = new RasterImage(value2)
				{
					InsertPoint = Point(cadImageEntity.Position, dx, dy),
					UVector = new XYZ(cadImageEntity.U.X * _options.Scale / (double)cadImageEntity.PixelWidth, cadImageEntity.U.Y * _options.Scale / (double)cadImageEntity.PixelWidth, 0.0),
					VVector = new XYZ(cadImageEntity.V.X * _options.Scale / (double)cadImageEntity.PixelHeight, cadImageEntity.V.Y * _options.Scale / (double)cadImageEntity.PixelHeight, 0.0),
					Size = new XY(cadImageEntity.PixelWidth, cadImageEntity.PixelHeight),
					Flags = (ImageDisplayFlags.ShowImage | ImageDisplayFlags.ShowNotAlignedImage | ImageDisplayFlags.TransparencyIsOn)
				};
				rasterImage.ClipBoundaryVertices.Add(new XY(-0.5, -0.5));
				rasterImage.ClipBoundaryVertices.Add(new XY((double)cadImageEntity.PixelWidth - 0.5, (double)cadImageEntity.PixelHeight - 0.5));
				Style(rasterImage, cadImageEntity.Style, fill: true);
				rasterImage.Transparency = Transparency.Opaque;
				yield return rasterImage;
			}
		}

		private void Style(Entity entity, CadStyle source, bool fill)
		{
			CadColor cadColor = (fill ? source.Fill : source.Stroke);
			entity.Color = ACadSharp.Color.ByLayer;
			entity.Layer = (_layers.TryGetValue(source.LayerId, out Layer value) ? value : _layers["unlayered"]);
			entity.LineWeight = ((!_options.IgnoreLineWeights) ? NearestWeight(source.LineWeightMm * _options.Scale) : LineWeightType.W0);
			entity.Transparency = new Transparency((short)Math.Clamp((255 - cadColor.A) * 100 / 255, 0, 90));
			if (!fill && source.DashPatternMm.Length != 0)
			{
				entity.LineType = DashType(source);
			}
		}

		private LineType DashType(CadStyle source)
		{
			double[] array = source.DashPatternMm.Select((double x) => Math.Abs(x) * _options.Scale).ToArray();
			if (array.Length % 2 != 0)
			{
				double[] array2 = array;
				double[] array3 = array;
				int num = 0;
				double[] array4 = new double[array2.Length + array3.Length];
				ReadOnlySpan<double> readOnlySpan = new ReadOnlySpan<double>(array2);
				readOnlySpan.CopyTo(new Span<double>(array4).Slice(num, readOnlySpan.Length));
				num += readOnlySpan.Length;
				ReadOnlySpan<double> readOnlySpan2 = new ReadOnlySpan<double>(array3);
				readOnlySpan2.CopyTo(new Span<double>(array4).Slice(num, readOnlySpan2.Length));
				num += readOnlySpan2.Length;
				array = array4;
			}
			if (array.Sum() < 1E-10)
			{
				return _doc.LineTypes["Continuous"];
			}
			double num2 = source.DashPhaseMm * _options.Scale;
			string key = string.Join(",", array.Select((double x) => x.ToString("R", CultureInfo.InvariantCulture))) + ":" + num2.ToString("R", CultureInfo.InvariantCulture);
			if (_lineTypes.TryGetValue(key, out LineType value))
			{
				return value;
			}
			LineType lineType = new LineType("PDF_Dash_" + (_lineTypes.Count + 1));
			double num3 = (num2 % array.Sum() + array.Sum()) % array.Sum();
			int num4;
			for (num4 = 0; num3 >= array[num4] && num4 < array.Length - 1; num4++)
			{
				num3 -= array[num4];
			}
			for (int num5 = 0; num5 < array.Length; num5++)
			{
				int num6 = (num4 + num5) % array.Length;
				double num7 = array[num6] - ((num5 == 0) ? num3 : 0.0);
				if (num7 > 1E-10 || array[num6] == 0.0)
				{
					lineType.AddSegment(new LineType.Segment
					{
						Length = (double)((num6 % 2 == 0) ? 1 : (-1)) * num7
					});
				}
			}
			if (num3 > 1E-10)
			{
				lineType.AddSegment(new LineType.Segment
				{
					Length = (double)((num4 % 2 == 0) ? 1 : (-1)) * num3
				});
			}
			_doc.LineTypes.Add(lineType);
			_lineTypes.Add(key, lineType);
			return lineType;
		}

		private static LineWeightType NearestWeight(double mm)
		{
			return (from x in Enum.GetValues<LineWeightType>()
				where x >= LineWeightType.W0
				orderby Math.Abs((double)x / 100.0 - mm)
				select x).First();
		}

		private static XY XY(XYZ p)
		{
			return new XY(p.X, p.Y);
		}

		private static bool Same(XYZ a, XYZ b)
		{
			if (Math.Abs(a.X - b.X) < 1E-08)
			{
				return Math.Abs(a.Y - b.Y) < 1E-08;
			}
			return false;
		}

		private List<Contour> Contours(CadPathEntity path, double dx, double dy)
		{
			List<Contour> result = new List<Contour>();
			XYZ first = default;
			XYZ last = default;
			List<Hatch.BoundaryPath.Edge> edges = null;
			List<XYZ> points = null;
			foreach (CadPathSegment segment in path.Segments)
			{
				XYZ xYZ = Point(segment.End, dx, dy);
				if (segment.Kind == CadSegmentKind.Move)
				{
					Finish();
					first = (last = xYZ);
					edges = new List<Hatch.BoundaryPath.Edge>();
					List<XYZ> list = [xYZ];
					points = list;
				}
				else
				{
					if (edges == null)
					{
						throw new InvalidDataException("CAD_PATH_WITHOUT_MOVE");
					}
					if (segment.Kind == CadSegmentKind.Line)
					{
						edges.Add(new Hatch.BoundaryPath.Line
						{
							Start = XY(last),
							End = XY(xYZ)
						});
					}
					else
					{
						XYZ xYZ2 = Point(segment.Control1, dx, dy);
						XYZ xYZ3 = Point(segment.Control2, dx, dy);
						Hatch.BoundaryPath.Spline spline = new Hatch.BoundaryPath.Spline
						{
							Degree = 3
						};
						spline.ControlPoints.AddRange([last,xYZ2,xYZ3,xYZ ]);
						spline.Knots.AddRange([0.0,0.0,0.0,0.0,1.0,1.0,1.0,1.0 ]);
						edges.Add(spline);
						for (int i = 1; i < 16; i++)
						{
							double num2 = (double)i / 16.0;
							double num3 = 1.0 - num2;
							points.Add(last * (num3 * num3 * num3) + xYZ2 * (3.0 * num3 * num3 * num2) + xYZ3 * (3.0 * num3 * num2 * num2) + xYZ * (num2 * num2 * num2));
						}
					}
					points.Add(xYZ);
					last = xYZ;
				}
				if (segment.Close && edges != null && !Same(first, last))
				{
					edges.Add(new Hatch.BoundaryPath.Line
					{
						Start = XY(last),
						End = XY(first)
					});
					last = first;
					points.Add(first);
				}
			}
			Finish();
			return result;
			void Finish()
			{
				if (edges != null && edges.Count > 0)
				{
					result.Add(new Contour(first, last, edges, points));
				}
			}
		}

		private static Spline SplineFrom(Hatch.BoundaryPath.Spline edge)
		{
			Spline spline = new Spline();
			spline.Degree = 3;
			spline.Flags = SplineFlags.Planar;
			spline.ControlPoints.AddRange(edge.ControlPoints);
			spline.Knots.AddRange(edge.Knots);
			return spline;
		}

		private static bool WindingBoundary(Contour contour, List<Contour> all)
		{
			int num = 0;
			foreach (Contour item in all)
			{
				if ((object)item != contour && Inside(contour.First, item.Points))
				{
					num += ((Area(item.Points) >= 0.0) ? 1 : (-1));
				}
			}
			int num2 = num + ((Area(contour.Points) >= 0.0) ? 1 : (-1));
			return num == 0 != (num2 == 0);
		}

		private static double Area(List<XYZ> points)
		{
			double num = 0.0;
			int num2 = 0;
			int index = points.Count - 1;
			while (num2 < points.Count)
			{
				num += points[index].X * points[num2].Y - points[num2].X * points[index].Y;
				index = num2++;
			}
			return num;
		}

		private static bool Inside(XYZ point, List<XYZ> polygon)
		{
			bool flag = false;
			int num = 0;
			int index = polygon.Count - 1;
			while (num < polygon.Count)
			{
				if (polygon[num].Y > point.Y != polygon[index].Y > point.Y && point.X < (polygon[index].X - polygon[num].X) * (point.Y - polygon[num].Y) / (polygon[index].Y - polygon[num].Y) + polygon[num].X)
				{
					flag = !flag;
				}
				index = num++;
			}
			return flag;
		}

		private static void WritePng(string path, CadImageEntity image)
		{
			using Bitmap bitmap = new Bitmap(image.PixelWidth, image.PixelHeight, PixelFormat.Format32bppArgb);
			BitmapData bitmapData = bitmap.LockBits(new Rectangle(0, 0, image.PixelWidth, image.PixelHeight), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
			try
			{
				for (int i = 0; i < image.PixelHeight; i++)
				{
					Marshal.Copy(image.BgraPixels, i * image.PixelWidth * 4, bitmapData.Scan0 + i * bitmapData.Stride, image.PixelWidth * 4);
				}
			}
			finally
			{
				bitmap.UnlockBits(bitmapData);
			}
			using FileStream stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
			bitmap.Save(stream, ImageFormat.Png);
		}

		internal void Notify(string message)
		{
			if (message.Contains("Invalid entity", StringComparison.OrdinalIgnoreCase) || message.Contains("not supported", StringComparison.OrdinalIgnoreCase))
			{
				throw new InvalidDataException("CAD_WRITER_REJECTED_ENTITY: " + message);
			}
			Warn("CAD_WRITER_NOTICE", null, message);
		}

		private void Warn(string code, int? page, string detail)
		{
			int num = _warnings.FindIndex((CadWarning w) => w.Code == code && w.Page == page && w.Detail == detail);
			if (num >= 0)
			{
				_warnings[num] = _warnings[num] with
				{
					Count = _warnings[num].Count + 1
				};
			}
			else
			{
				_warnings.Add(new CadWarning(code, page, detail));
			}
		}
	}

	private static readonly JsonSerializerOptions ReportJson = new JsonSerializerOptions
	{
		WriteIndented = true
	};

	public static CadExportResult Export(string inputPdfPath, string outputPath, CadExportOptions options, IProgress<CadProgress>? progress = null, CancellationToken cancellationToken = default(CancellationToken))
	{
		string fullPath = Path.GetFullPath(inputPdfPath);
		string fullPath2 = Path.GetFullPath(outputPath);
		if (fullPath.Equals(fullPath2, StringComparison.OrdinalIgnoreCase))
		{
			throw new ArgumentException("CAD_OUTPUT_EQUALS_SOURCE");
		}
		cancellationToken.ThrowIfCancellationRequested();
		PdfiumGate.Instance.Wait(cancellationToken);
		CadScene cadScene;
		try
		{
			cancellationToken.ThrowIfCancellationRequested();
			using PdfDocument pdfDocument = new PdfDocument(fullPath);
			int[] array = CadLayout.Validate(options, pdfDocument.PageCount);
			List<CadWarning> list = new List<CadWarning>();
			if (pdfDocument.HasSignatures)
			{
				list.Add(new CadWarning("PDF_SIGNATURE_NOT_TRANSFERRED", null, "Source PDF contains signatures. This derived CAD drawing does not carry or validate those signatures."));
			}
			int[] array2 = array;
			foreach (int num in array2)
			{
				cancellationToken.ThrowIfCancellationRequested();
				nint num2 = pdfDocument.OpenPage(num);
				if (num2 == IntPtr.Zero)
				{
					throw new IOException("CAD_PAGE_LOAD_FAILED");
				}
				try
				{
					int num3 = PdfiumNative.FPDFPage_GetAnnotCount(num2);
					if (num3 > 0)
					{
						if (PdfiumNative.FPDFPage_Flatten(num2, 0) != 1)
						{
							throw new NotSupportedException("CAD_ANNOTATION_APPEARANCE_FLATTEN_FAILED:" + (num + 1));
						}
						if (PdfiumNative.FPDFPage_GenerateContent(num2) == 0)
						{
							throw new IOException("CAD_ANNOTATION_CONTENT_FAILED:" + (num + 1));
						}
						list.Add(new CadWarning("ANNOTATIONS_AS_APPEARANCE", num, "Annotation appearances were incorporated into the isolated CAD derivation; annotation semantics are not transferred.", num3));
					}
				}
				finally
				{
					pdfDocument.ClosePage(num2);
				}
			}
			pdfDocument.InvalidatePageHandle();
			cadScene = CadSceneExtractor.Extract(pdfDocument, options, progress, cancellationToken);
			if (list.Count > 0)
			{
				CadScene cadScene2 = cadScene with { };
				CadScene cadScene3 = cadScene2;
				IReadOnlyList<CadWarning> warnings = cadScene.Warnings;
				List<CadWarning> list2 = list;
				int i = 0;
				CadWarning[] array3 = new CadWarning[warnings.Count + list2.Count];
				foreach (CadWarning item in warnings)
				{
					array3[i] = item;
					i++;
				}
				foreach (CadWarning item in list2)
				{
					array3[i++] = item;
				}
				cadScene3 = cadScene3 with { Warnings = System.Array.AsReadOnly(array3) };
				cadScene = cadScene2;
			}
		}
		finally
		{
			PdfiumGate.Instance.Release();
		}
		return ExportScene(cadScene, fullPath2, options, progress, cancellationToken);
	}

	public static CadExportResult ExportScene(CadScene scene, string outputPath, CadExportOptions options, IProgress<CadProgress>? progress = null, CancellationToken cancellationToken = default(CancellationToken))
	{
		ArgumentNullException.ThrowIfNull(scene, "scene");
		ArgumentNullException.ThrowIfNull(options, "options");
		if (scene.Pages.Count == 0)
		{
			throw new ArgumentException("CAD_NO_PAGES");
		}
		string[] incompleteCodes = new string[8] { "UnmappedText", "UnmappedGlyph", "UnsupportedClip", "UnreadableImage", "UnsupportedObject", "ClippedText", "UnconvertedAnnotations", "TextClip" };
		CadWarning[] array = scene.Warnings.Where((CadWarning w) => incompleteCodes.Contains(w.Code, StringComparer.Ordinal)).ToArray();
		if (array.Length != 0)
		{
			throw new NotSupportedException("CAD_INCOMPLETE_CONTENT: " + string.Join("; ", array.Select((CadWarning w) =>
			{
				string code = w.Code;
				int? page = w.Page;
				string text6;
				if (page.HasValue)
				{
					int valueOrDefault = page.GetValueOrDefault();
					text6 = " (page " + (valueOrDefault + 1) + ")";
				}
				else
				{
					text6 = "";
				}
				return code + text6;
			}).Distinct()));
		}
		CadLayout.Validate(options with
		{
			Pages = null
		}, scene.Pages.Count);
		if (options.TextAsOutlines)
		{
			throw new NotSupportedException("CAD_TEXT_OUTLINES_NOT_AVAILABLE");
		}
		string fullPath = Path.GetFullPath(outputPath);
		string value = ((options.Format == CadExportFormat.Dwg) ? ".dwg" : ".dxf");
		if (!Path.GetExtension(fullPath).Equals(value, StringComparison.OrdinalIgnoreCase))
		{
			throw new ArgumentException("CAD_OUTPUT_EXTENSION_MISMATCH");
		}
		string directoryName = Path.GetDirectoryName(fullPath);
		if (!Directory.Exists(directoryName))
		{
			throw new DirectoryNotFoundException(directoryName);
		}
		string fileNameWithoutExtension = Path.GetFileNameWithoutExtension(fullPath);
		string fileName = Path.GetFileName(fullPath);
		string text = Path.ChangeExtension(fullPath, ".cad-report.json");
		string assets = Path.Combine(directoryName, fileNameWithoutExtension + "_assets");
		if (File.Exists(fullPath) || Directory.Exists(fullPath) || File.Exists(text) || Directory.Exists(text) || Directory.Exists(assets) || File.Exists(assets))
		{
			throw new IOException("CAD_OUTPUT_EXISTS");
		}
		string text2 = Path.Combine(directoryName, ".lypdf-cad-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(text2);
		List<string> list = new List<string>();
		bool flag = false;
		try
		{
			cancellationToken.ThrowIfCancellationRequested();
			IReadOnlyList<CadPagePlacement> readOnlyList = CadLayout.Arrange(scene, options);
			SceneWriter writer = new SceneWriter(scene, options, text2, Path.GetFileName(assets), cancellationToken);
			CadDocument document = writer.Build(readOnlyList, progress);
			string text3 = Path.Combine(text2, fileName);
			progress?.Report(new CadProgress("write", scene.Pages.Count, scene.Pages.Count, writer.EntityCount));
			if (options.Format == CadExportFormat.Dwg)
			{
				using DwgWriter dwgWriter = new DwgWriter(text3, document);
				dwgWriter.OnNotification += (object _, NotificationEventArgs e) =>
				{
					writer.Notify(e.Message);
				};
				dwgWriter.Write();
			}
			else
			{
				using DxfWriter dxfWriter = new DxfWriter(text3, document);
				dxfWriter.OnNotification += (object _, NotificationEventArgs e) =>
				{
					writer.Notify(e.Message);
				};
				dxfWriter.Write();
			}
			cancellationToken.ThrowIfCancellationRequested();
			if (new FileInfo(text3).Length < 128)
			{
				throw new IOException("CAD_OUTPUT_INVALID");
			}
			string text4 = Path.Combine(text2, Path.GetFileName(assets));
			string[] array2 = (Directory.Exists(text4) ? Directory.GetFiles(text4).Select(Path.GetFileName).Cast<string>()
				.ToArray() : Array.Empty<string>());
			CadExportResult cadExportResult = new CadExportResult
			{
				OutputPath = fullPath,
				ReportPath = text,
				AssetDirectory = ((array2.Length == 0) ? null : assets)
			};
			List<string> list2 = new List<string>();
			list2.AddRange(array2.Select((string x) => Path.Combine(assets, x)));
			list2.Add(text);
			list2.Add(fullPath);
			cadExportResult = cadExportResult with { Files = list2.ToArray() };
			cadExportResult = cadExportResult with { EntityCount = writer.EntityCount };
			cadExportResult = cadExportResult with { Pages = readOnlyList };
			cadExportResult = cadExportResult with { Layers = writer.LayerMappings };
			cadExportResult = cadExportResult with { Fonts = writer.FontMappings };
			cadExportResult = cadExportResult with { Warnings = writer.Warnings };
			CadExportResult cadExportResult2 = cadExportResult with
			{
				OutputPath = fileName,
				ReportPath = Path.GetFileName(text),
				AssetDirectory = ((array2.Length == 0) ? null : Path.GetFileName(assets))
			};
			List<string> list3 = new List<string>();
			list3.AddRange(array2.Select((string x) => Path.Combine(Path.GetFileName(assets), x)));
			list3.Add(Path.GetFileName(text));
			list3.Add(fileName);
			cadExportResult2 = cadExportResult2 with { Files = list3.ToArray() };
			string text5 = Path.Combine(text2, Path.GetFileName(text));
			JsonObject jsonObject = JsonSerializer.SerializeToNode(cadExportResult2, ReportJson).AsObject();
			jsonObject["EntityColorPolicy"] = "ByLayer";
			jsonObject["LayerColorSelection"] = "Original source entities: one vote per visible-alpha path stroke/fill or text fill; no image votes. Highest vote wins; ties use first page/draw order, stroke before fill. Selected RGB is then mapped to ACI; voting is not merged by ACI.";
			jsonObject["LayerColorPolicy"] = "ACI";
			jsonObject["PageBorderLayer"] = writer.PageBorderLayerName;
			jsonObject["LayerAciMapping"] = "Pure black, pure white and layers without color votes use ACI 7. Other RGB colors use the nearest AutoCAD ACI 1-255 by squared RGB distance; ties choose the lowest index. PrimaryRgb retains the source RGB; AciColor is the actual indexed output. No layer truecolor overrides.";
			jsonObject["LayerColors"] = JsonSerializer.SerializeToNode(writer.LayerColors, ReportJson);
			jsonObject["ImagePixelColorPolicy"] = "IMAGE entity color is ByLayer. Referenced PNG pixels retain their original colors and are not tinted by layer color.";
			File.WriteAllText(text5, jsonObject.ToJsonString(ReportJson), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
			cancellationToken.ThrowIfCancellationRequested();
			if (array2.Length != 0)
			{
				Directory.Move(text4, assets);
				flag = true;
			}
			File.Move(text5, text, overwrite: false);
			list.Add(text);
			cancellationToken.ThrowIfCancellationRequested();
			File.Move(text3, fullPath, overwrite: false);
			list.Add(fullPath);
			progress?.Report(new CadProgress("complete", scene.Pages.Count, scene.Pages.Count, writer.EntityCount));
			return cadExportResult;
		}
		catch
		{
			foreach (string item in list)
			{
				if (File.Exists(item))
				{
					File.Delete(item);
				}
			}
			if (flag && Directory.Exists(assets))
			{
				Directory.Delete(assets, recursive: true);
			}
			throw;
		}
		finally
		{
			if (Directory.Exists(text2))
			{
				Directory.Delete(text2, recursive: true);
			}
		}
	}

	internal static string SafeName(string value, int max = 180)
	{
		string text = new string(value.Select((char c) => (c >= ' ' && !"<>/\\\":;?*|,=`".Contains(c)) ? c : '_').ToArray());
		text = text.Trim();
		if (text.Length == 0)
		{
			text = "Unnamed";
		}
		if (text.Length <= max)
		{
			return text;
		}
		return text.Substring(0, max);
	}
}
