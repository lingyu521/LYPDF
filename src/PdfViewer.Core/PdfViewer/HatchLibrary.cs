using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using PdfViewer.Annotations;

namespace PdfViewer;

public static class HatchLibrary
{
	private static List<HatchPattern>? _cache;
	private static readonly Lazy<Dictionary<FillStyles, HatchPattern>> CalibratedPresets = new(BuildCalibratedPresets);

	private const string EARTH_PAT = "*EARTH,地面\n0, 0, 0, 6.35, 6.35, 6.35, -6.35\n0, 0, 2.38125, 6.35, 6.35, 6.35, -6.35\n0, 0, 4.7625, 6.35, 6.35, 6.35, -6.35\n90, 0.79375, 5.55625, 6.35, 6.35, 6.35, -6.35\n90, 3.175, 5.55625, 6.35, 6.35, 6.35, -6.35\n90, 5.55625, 5.55625, 6.35, 6.35, 6.35, -6.35";

	public const double DotBaseTilePt = 6.0;

	private const double kA0AreaPt2 = 16068160.0;

	private const double kFlattenExpandBudget = 4000000.0;

	private const double kMinTilePt = 4.0;

	public static string UserHatchPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LYPDF", "hatch.json");

	public static List<HatchPattern> GetPatterns()
	{
		if (_cache != null)
		{
			return _cache;
		}
		List<HatchPattern> list = BuiltinPatterns();
		try
		{
			if (File.Exists(UserHatchPath))
			{
				List<HatchPattern> list2 = JsonSerializer.Deserialize<List<HatchPattern>>(File.ReadAllText(UserHatchPath));
				if (list2 != null)
				{
					foreach (HatchPattern up in list2)
					{
						int num = list.FindIndex((HatchPattern p) => p.Id == up.Id);
						if (num >= 0)
						{
							list[num] = up;
						}
						else
						{
							list.Add(up);
						}
					}
				}
			}
		}
		catch
		{
		}
		_cache = list;
		return list;
	}

	public static void SaveUserPatterns(List<HatchPattern> patterns)
	{
		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(UserHatchPath));
			JsonSerializerOptions options = new JsonSerializerOptions
			{
				WriteIndented = true
			};
			AtomicFile.Write(UserHatchPath, JsonSerializer.SerializeToUtf8Bytes(patterns, options));
			_cache = patterns;
		}
		catch
		{
		}
	}

	public static void ResetUserPatterns()
	{
		try
		{
			if (File.Exists(UserHatchPath))
			{
				File.Delete(UserHatchPath);
			}
		}
		catch
		{
		}
		_cache = BuiltinPatterns();
	}

	public static HatchPattern? Find(string id)
	{
		return GetPatterns().FirstOrDefault((HatchPattern p) => p.Id == id);
	}

	public static HatchPattern? FindCalibratedPreset(FillStyles style) => CalibratedPresets.Value.GetValueOrDefault(style);

	private static Dictionary<FillStyles, HatchPattern> BuildCalibratedPresets()
	{
		FillStyles[] styles = [
			FillStyles.StandardBrick, FillStyles.DiagonalBrick, FillStyles.Horizontal, FillStyles.Vertical,
			FillStyles.Diag135, FillStyles.Hatch, FillStyles.Grid, FillStyles.Weave,
			FillStyles.StandardDots10, FillStyles.StandardDots20, FillStyles.StandardDots30
		];
		var patterns = BuiltinPatterns();
		return styles.ToDictionary(style => style, style =>
		{
			var builtIn = patterns.First(pattern => pattern.Id == style.ToString());
			// A staggered square lattice keeps the nearest neighbours on the diagonals.
			float dotPeriod = style switch
			{
				FillStyles.StandardDots10 => 4.5f,
				FillStyles.StandardDots20 => 3.0f,
				FillStyles.StandardDots30 => 2.57f,
				_ => 0
			};
			return new HatchPattern
			{
				Id = builtIn.Id,
				Name = builtIn.Name,
				TileW = dotPeriod > 0 ? dotPeriod : builtIn.TileW,
				TileH = dotPeriod > 0 ? dotPeriod : builtIn.TileH,
			DefaultLineWidth = style == FillStyles.Weave ? 0.98f : 1,
				Elements = dotPeriod > 0
				? [new HatchCircle { Cx = dotPeriod * 0.25f, Cy = dotPeriod * 0.25f, R = 0.5f },
					new HatchCircle { Cx = dotPeriod * 0.75f, Cy = dotPeriod * 0.75f, R = 0.5f }]
					: style == FillStyles.Weave ? BuildCalibratedWeave() : builtIn.Elements
			};
		});
	}

	// Keep the existing weave phase, clipping the stroke centerlines to the cell
	// so neighbouring strokes meet at T joints without extending past them.
	private static List<HatchElement> BuildCalibratedWeave() =>
	[
		new HatchLine { X1 = 0, Y1 = 18, X2 = 4.5f, Y2 = 13.5f },
		new HatchLine { X1 = 0, Y1 = 9, X2 = 9, Y2 = 18 },
		new HatchLine { X1 = 9, Y1 = 18, X2 = 18, Y2 = 9 },
		new HatchLine { X1 = 0, Y1 = 0, X2 = 13.5f, Y2 = 13.5f },
		new HatchLine { X1 = 4.5f, Y1 = 4.5f, X2 = 9, Y2 = 0 },
		new HatchLine { X1 = 9, Y1 = 9, X2 = 18, Y2 = 0 },
		new HatchLine { X1 = 18, Y1 = 9, X2 = 13.5f, Y2 = 4.5f }
	];

	private static HatchPattern? FromPat(string id, string name, string patText)
	{
		HatchPattern hatchPattern = PatParser.ParseText(patText).FirstOrDefault();
		if (hatchPattern == null)
		{
			return null;
		}
		hatchPattern.Id = id;
		hatchPattern.Name = name;
		return hatchPattern;
	}

	public static List<HatchPattern> BuiltinPatterns()
	{
		List<HatchPattern> list = new List<HatchPattern>
		{
			new HatchPattern
			{
				Id = "Hatch",
				Name = "45° 斜线",
				TileW = 18f,
				TileH = 18f,
				Elements = { (HatchElement)new HatchLine
				{
					X1 = 0f,
					Y1 = 0f,
					X2 = 18f,
					Y2 = 18f
				} }
			},
			new HatchPattern
			{
				Id = "Diag135",
				Name = "135° 斜线",
				TileW = 18f,
				TileH = 18f,
				Elements = { (HatchElement)new HatchLine
				{
					X1 = 0f,
					Y1 = 18f,
					X2 = 18f,
					Y2 = 0f
				} }
			},
			new HatchPattern
			{
				Id = "Cross",
				Name = "十字斜线",
				TileW = 9f,
				TileH = 9f,
				Elements = 
				{
					(HatchElement)new HatchLine
					{
						X1 = 0f,
						Y1 = 0f,
						X2 = 9f,
						Y2 = 9f
					},
					(HatchElement)new HatchLine
					{
						X1 = 0f,
						Y1 = 9f,
						X2 = 9f,
						Y2 = 0f
					}
				}
			},
			new HatchPattern
			{
				Id = "Dots",
				Name = "点阵",
				TileW = 6f,
				TileH = 6f,
				DefaultDotSize = 1f,
				Elements = { (HatchElement)new HatchCircle
				{
					Cx = 3f,
					Cy = 3f,
					R = 0.45f
				} }
			},
			new HatchPattern
			{
				Id = "Sand",
				Name = "砂土",
				TileW = 4f,
				TileH = 4f,
				DefaultDotSize = 0.6f,
				Elements = { (HatchElement)new HatchCircle
				{
					Cx = 2f,
					Cy = 2f,
					R = 0.6f
				} }
			},
			new HatchPattern
			{
				Id = "Brick",
				Name = "砖墙",
				TileW = 192f,
				TileH = 288f,
				DefaultScale = 0.005f,
				Elements = 
				{
					(HatchElement)new HatchLine
					{
						X1 = 0f,
						Y1 = 288f,
						X2 = 192f,
						Y2 = 288f
					},
					(HatchElement)new HatchLine
					{
						X1 = 0f,
						Y1 = 144f,
						X2 = 192f,
						Y2 = 144f
					},
					(HatchElement)new HatchLine
					{
						X1 = 0f,
						Y1 = 0f,
						X2 = 192f,
						Y2 = 0f
					},
					(HatchElement)new HatchLine
					{
						X1 = 24f,
						Y1 = 144f,
						X2 = 24f,
						Y2 = 288f
					},
					(HatchElement)new HatchLine
					{
						X1 = 120f,
						Y1 = 144f,
						X2 = 120f,
						Y2 = 288f
					},
					(HatchElement)new HatchLine
					{
						X1 = 72f,
						Y1 = 0f,
						X2 = 72f,
						Y2 = 144f
					},
					(HatchElement)new HatchLine
					{
						X1 = 168f,
						Y1 = 0f,
						X2 = 168f,
						Y2 = 144f
					}
				}
			}
		};
		list.Add(new HatchPattern
		{
			Id = "Horizontal",
			Name = "水平线",
			TileW = 18f,
			TileH = 18f,
			Elements = 
			{
				(HatchElement)new HatchLine
				{
					X1 = 0f,
					Y1 = 13.5f,
					X2 = 18f,
					Y2 = 13.5f
				},
				(HatchElement)new HatchLine
				{
					X1 = 0f,
					Y1 = 4.5f,
					X2 = 18f,
					Y2 = 4.5f
				}
			}
		});
		list.Add(new HatchPattern
		{
			Id = "Vertical",
			Name = "竖直线",
			TileW = 18f,
			TileH = 18f,
			Elements = 
			{
				(HatchElement)new HatchLine
				{
					X1 = 4.5f,
					Y1 = 0f,
					X2 = 4.5f,
					Y2 = 18f
				},
				(HatchElement)new HatchLine
				{
					X1 = 13.5f,
					Y1 = 0f,
					X2 = 13.5f,
					Y2 = 18f
				}
			}
		});
		list.Add(new HatchPattern
		{
			Id = "Grid",
			Name = "方格",
			TileW = 18f,
			TileH = 18f,
			Elements = 
			{
				(HatchElement)new HatchLine
				{
					X1 = 4.5f,
					Y1 = 0f,
					X2 = 4.5f,
					Y2 = 18f
				},
				(HatchElement)new HatchLine
				{
					X1 = 13.5f,
					Y1 = 0f,
					X2 = 13.5f,
					Y2 = 18f
				},
				(HatchElement)new HatchLine
				{
					X1 = 0f,
					Y1 = 13.5f,
					X2 = 18f,
					Y2 = 13.5f
				},
				(HatchElement)new HatchLine
				{
					X1 = 0f,
					Y1 = 4.5f,
					X2 = 18f,
					Y2 = 4.5f
				}
			}
		});
		list.Add(new HatchPattern
		{
			Id = "DiagonalBrick",
			Name = "斜砖缝",
			TileW = 18f,
			TileH = 18f,
			Elements = 
			{
				(HatchElement)new HatchLine
				{
					X1 = 0f,
					Y1 = 0f,
					X2 = 18f,
					Y2 = 18f
				},
				(HatchElement)new HatchLine
				{
					X1 = 9f,
					Y1 = 9f,
					X2 = 0f,
					Y2 = 18f
				}
			}
		});
		list.Add(new HatchPattern
		{
			Id = "Weave",
			Name = "编织",
			TileW = 18f,
			TileH = 18f,
			Elements = 
			{
				(HatchElement)new HatchLine
				{
					X1 = -1f,
					Y1 = 19f,
					X2 = 4.5f,
					Y2 = 13.5f
				},
				(HatchElement)new HatchLine
				{
					X1 = -1f,
					Y1 = 8f,
					X2 = 10f,
					Y2 = 19f
				},
				(HatchElement)new HatchLine
				{
					X1 = 8f,
					Y1 = 19f,
					X2 = 19f,
					Y2 = 8f
				},
				(HatchElement)new HatchLine
				{
					X1 = 17f,
					Y1 = 19f,
					X2 = 19f,
					Y2 = 17f
				},
				(HatchElement)new HatchLine
				{
					X1 = -1f,
					Y1 = -1f,
					X2 = 13.5f,
					Y2 = 13.5f
				},
				(HatchElement)new HatchLine
				{
					X1 = 4.5f,
					Y1 = 4.5f,
					X2 = 10f,
					Y2 = -1f
				},
				(HatchElement)new HatchLine
				{
					X1 = 9f,
					Y1 = 9f,
					X2 = 19f,
					Y2 = -1f
				},
				(HatchElement)new HatchLine
				{
					X1 = 18f,
					Y1 = 9f,
					X2 = 13.5f,
					Y2 = 4.5f
				}
			}
		});
		list.Add(new HatchPattern
		{
			Id = "Dots20",
			Name = "20% 点阵",
			TileW = 2f,
			TileH = 2f,
			DefaultDotSize = 1f,
			Elements = { (HatchElement)new HatchCircle
			{
				Cx = 1f,
				Cy = 1f,
				R = 1f
			} }
		});
		list.Add(new HatchPattern
		{
			Id = "Dots30",
			Name = "30% 点阵",
			TileW = 18f,
			TileH = 18f,
			DefaultDotSize = 0.6f,
			Elements = DotGrid(18f, 18, 0.6f)
		});
		list.Add(StandardDots(FillStyles.StandardDots10, 10));
		list.Add(StandardDots(FillStyles.StandardDots20, 20));
		list.Add(StandardDots(FillStyles.StandardDots30, 30));
		list.Add(new HatchPattern
		{
			Id = nameof(FillStyles.StandardBrick),
			Name = "砖墙（标准）",
			TileW = 18f,
			TileH = 18f,
			DefaultScale = 1f,
			Elements =
			{
				new HatchLine { X1 = 0f, Y1 = 4.5f, X2 = 18f, Y2 = 4.5f },
				new HatchLine { X1 = 0f, Y1 = 13.5f, X2 = 18f, Y2 = 13.5f },
				new HatchLine { X1 = 4.5f, Y1 = 4.5f, X2 = 4.5f, Y2 = 13.5f },
				new HatchLine { X1 = 13.5f, Y1 = 0f, X2 = 13.5f, Y2 = 4.5f },
				new HatchLine { X1 = 13.5f, Y1 = 13.5f, X2 = 13.5f, Y2 = 18f }
			}
		});
		HatchPattern hatchPattern = FromPat("Earth", "素土 / 夯实土", "*EARTH,地面\n0, 0, 0, 6.35, 6.35, 6.35, -6.35\n0, 0, 2.38125, 6.35, 6.35, 6.35, -6.35\n0, 0, 4.7625, 6.35, 6.35, 6.35, -6.35\n90, 0.79375, 5.55625, 6.35, 6.35, 6.35, -6.35\n90, 3.175, 5.55625, 6.35, 6.35, 6.35, -6.35\n90, 5.55625, 5.55625, 6.35, 6.35, 6.35, -6.35");
		if (hatchPattern != null)
		{
			list.Add(hatchPattern);
		}
		list.Add(ConcretePattern());
		list.Add(ReinforcedPattern());
		return list;
	}

	private static HatchPattern StandardDots(FillStyles style, int percentage)
	{
		const float radius = 0.5f;
		float step = (float)Math.Sqrt(Math.PI * radius * radius * 100 / percentage);
		return new HatchPattern
		{
			Id = style.ToString(), Name = percentage.ToString(CultureInfo.InvariantCulture) + "% 点阵",
			TileW = step, TileH = step, DefaultScale = 1, DefaultDotSize = 1,
			Elements = { new HatchCircle { Cx = step / 2, Cy = step / 2, R = radius } }
		};
	}

	private static HatchPattern ConcretePattern()
	{
		List<HatchElement> list = new List<HatchElement>();
		ScatterConcrete(list, 20, 400, 42);
		return new HatchPattern
		{
			Id = "Concrete",
			Name = "混凝土",
			TileW = 600f,
			TileH = 600f,
			Elements = list
		};
	}

	private static void ScatterConcrete(List<HatchElement> els, int triCount, int dotCount, int seed)
	{
		Random random = new Random(seed);
		for (int i = 0; i < triCount; i++)
		{
			float num = 5f + (float)random.NextDouble() * 5f;
			float cx = num + (float)random.NextDouble() * (600f - 2f * num);
			float cy = num + (float)random.NextDouble() * (600f - 2f * num);
			els.AddRange(TriRandom(cx, cy, num, seed * 1000 + i));
		}
		for (int j = 0; j < dotCount; j++)
		{
			float cx2 = 1f + (float)random.NextDouble() * 598f;
			float cy2 = 1f + (float)random.NextDouble() * 598f;
			els.Add(new HatchCircle
			{
				Cx = cx2,
				Cy = cy2,
				R = 1f
			});
		}
	}

	private static HatchPattern ReinforcedPattern()
	{
		List<HatchElement> list = new List<HatchElement>();
		ScatterConcrete(list, 20, 400, 42);
		list.AddRange(Diag45(600f, 90f));
		return new HatchPattern
		{
			Id = "Reinforced",
			Name = "钢筋混凝土",
			TileW = 600f,
			TileH = 600f,
			Elements = list
		};
	}

	private static List<HatchLine> TriRandom(float cx, float cy, float baseR, int seed)
	{
		Random random = new Random(seed);
		float[] array = new float[6];
		for (int i = 0; i < 3; i++)
		{
			double num = ((double)i * 120.0 + (random.NextDouble() * 60.0 - 30.0)) * Math.PI / 180.0;
			float num2 = baseR * (float)(0.6 + random.NextDouble() * 0.8);
			array[i * 2] = cx + num2 * (float)Math.Cos(num);
			array[i * 2 + 1] = cy + num2 * (float)Math.Sin(num);
		}
		return new List<HatchLine>
		{
			new HatchLine
			{
				X1 = array[0],
				Y1 = array[1],
				X2 = array[2],
				Y2 = array[3]
			},
			new HatchLine
			{
				X1 = array[2],
				Y1 = array[3],
				X2 = array[4],
				Y2 = array[5]
			},
			new HatchLine
			{
				X1 = array[4],
				Y1 = array[5],
				X2 = array[0],
				Y2 = array[1]
			}
		};
	}

	private static List<HatchLine> Diag45(float tile, float spacing)
	{
		List<HatchLine> list = new List<HatchLine>();
		float num = spacing * 1.4142135f;
		int num2 = Math.Max(1, (int)Math.Round(tile / num));
		float num3 = tile / (float)num2;
		for (float num4 = 0f - tile; num4 < tile - 0.01f; num4 += num3)
		{
			float num5 = Math.Max(0f, 0f - num4);
			float num6 = Math.Max(0f, num4);
			float num7 = Math.Min(tile, tile - num4);
			float num8 = Math.Min(tile, tile + num4);
			if (num7 > num5 + 0.01f && num8 > num6 + 0.01f)
			{
				list.Add(new HatchLine
				{
					X1 = num5,
					Y1 = num6,
					X2 = num7,
					Y2 = num8
				});
			}
		}
		return list;
	}

	private static List<HatchElement> DotGrid(float tile, int n, float r)
	{
		List<HatchElement> list = new List<HatchElement>();
		float num = tile / (float)n;
		for (int i = 0; i < n; i++)
		{
			for (int j = 0; j < n; j++)
			{
				list.Add(new HatchCircle
				{
					Cx = num * ((float)j + 0.5f),
					Cy = num * ((float)i + 0.5f),
					R = r
				});
			}
		}
		return list;
	}

	public static bool IsSimplePattern(string fillStyleId)
	{
		switch (fillStyleId)
		{
		case "Hatch":
		case "Weave":
		case "Brick":
		case "Cross":
		case "Dots":
		case "Grid":
		case "Sand":
		case "Dots20":
		case "Dots30":
		case nameof(FillStyles.StandardDots10):
		case nameof(FillStyles.StandardDots20):
		case nameof(FillStyles.StandardDots30):
		case nameof(FillStyles.StandardBrick):
		case "Diag135":
		case "Horizontal":
		case "Vertical":
		case "DiagonalBrick":
			return true;
		default:
			return false;
		}
	}

	public static string? BluebeamPatternName(string fillStyleId)
	{
		return fillStyleId switch
		{
			"Dots20" => "20% Dots",
			"Dots30" => "30% Dots",
			_ => Enum.TryParse<FillStyles>(fillStyleId, out var style) ? BluebeamHatchInterop.Name(style) : null
		};
	}

	public static bool IsDiscreteOnly(HatchPattern p)
	{
		foreach (HatchElement element in p.Elements)
		{
			if (element is HatchLine hatchLine)
			{
				bool num = (double)Math.Abs(hatchLine.Y2 - hatchLine.Y1) < 0.0001 && (double)Math.Abs(hatchLine.X2 - hatchLine.X1) >= (double)p.TileW - 0.0001;
				bool flag = (double)Math.Abs(hatchLine.X2 - hatchLine.X1) < 0.0001 && (double)Math.Abs(hatchLine.Y2 - hatchLine.Y1) >= (double)p.TileH - 0.0001;
				bool flag2 = (double)Math.Abs(hatchLine.X2 - hatchLine.X1) >= (double)p.TileW - 0.0001 && (double)Math.Abs(hatchLine.Y2 - hatchLine.Y1) >= (double)p.TileH - 0.0001;
				if (num | flag | flag2)
				{
					return false;
				}
			}
		}
		return true;
	}

	// IDs stored in legacy annotation data. Keep the old public enum names obsolete
	// so new tools cannot accidentally use retired presets for new documents.
	internal const int LegacyDenseId = 2;
	internal const int LegacyDots20Id = 16;
	internal const int LegacyDots30Id = 17;

	public static int LegacyDotPercent(FillStyles style) => (int)style switch
	{
		LegacyDots20Id => 20,
		LegacyDots30Id => 30,
		_ => 0
	};

	public static double LegacyDenseScale => QuantizeScale(2.0 / DotBaseTilePt);

	public static double DotDensityScale(DotDensity d)
	{
		return d switch
		{
			(DotDensity)LegacyDenseId => LegacyDenseScale,
			DotDensity.Medium => QuantizeScale(3.2 / DotBaseTilePt),
			_ => 1.0
		};
	}

	public static DotDensity NearestDotDensity(double scale)
	{
		DotDensity result = DotDensity.Sparse;
		double num = double.MaxValue;
		DotDensity[] array = new DotDensity[2]
		{
			DotDensity.Sparse,
			DotDensity.Medium
		};
		foreach (DotDensity dotDensity in array)
		{
			double num2 = Math.Abs(DotDensityScale(dotDensity) - scale);
			if (num2 < num)
			{
				num = num2;
				result = dotDensity;
			}
		}
		return result;
	}

	public static bool IsDotDensityScale(double scale)
	{
		string text = ScaleTag(scale);
		if (!(text == ScaleTag(DotDensityScale(DotDensity.Sparse))))
		{
			return text == ScaleTag(DotDensityScale(DotDensity.Medium));
		}
		return true;
	}

	public static (FillStyles Style, double? Scale) NormalizeLegacyFillStyle(FillStyles style, double? scale)
	{
		return LegacyDotPercent(style) > 0
			? (FillStyles.Dots, DotDensityScale(DotDensity.Medium))
			: (style, scale);
	}

	public static (double dense, double sparse) RecommendedScales(HatchPattern p)
	{
		int num = Math.Max(1, p.Elements.Count);
		double val = Math.Max(4.0, 2.2 * Math.Sqrt(num));
		double num2 = p.TileW * p.DefaultScale;
		double num3 = Math.Max(val, num2 / 6.0);
		double num4 = Math.Max(num2 / 2.0, num3 * 3.0);
		return (dense: QuantizeScale(num3 / (double)p.TileW), sparse: QuantizeScale(num4 / (double)p.TileW));
	}

	public static string ScaleTag(double scale)
	{
		return scale.ToString("0.####", CultureInfo.InvariantCulture);
	}

	public static double QuantizeScale(double scale)
	{
		return Math.Round(scale, 4);
	}

	public static bool IsRecommendedScale(string fillStyleId, double scale)
	{
		HatchPattern hatchPattern = Find(fillStyleId);
		if (hatchPattern == null)
		{
			return false;
		}
		string text = ScaleTag(scale);
		if (HasStandardScalePresets(fillStyleId))
			return text is "0.5" or "1" or "1.5" or "2";
		if (IsDotPattern(fillStyleId))
		{
			if (!(text == ScaleTag(DotDensityScale(DotDensity.Sparse))))
			{
				return text == ScaleTag(DotDensityScale(DotDensity.Medium));
			}
			return true;
		}
		var (scale2, scale3) = RecommendedScales(hatchPattern);
		if (!(text == ScaleTag(scale2)))
		{
			return text == ScaleTag(scale3);
		}
		return true;
	}

	public static bool IsDotPattern(string fillStyleId)
	{
		switch (fillStyleId)
		{
		case "Dots":
		case "Dots20":
		case "Dots30":
			return true;
		default:
			return false;
		}
	}

	public static bool IsStandardDotPattern(string fillStyleId) => fillStyleId is
		nameof(FillStyles.StandardDots10) or nameof(FillStyles.StandardDots20) or nameof(FillStyles.StandardDots30);

	public static bool HasStandardScalePresets(string fillStyleId) =>
		fillStyleId == nameof(FillStyles.StandardBrick) || IsStandardDotPattern(fillStyleId);

	public static double? SharedScaleAt100Percent(FillStyles style)
	{
		// Preserve hatch spacing when displaying and editing PDFs at 100% pattern scale.
		// Keep local vectors and the default used by earlier LYPDF annotations.
		double spacing = style switch
		{
			FillStyles.Horizontal or FillStyles.Vertical or FillStyles.Diag135 or FillStyles.Hatch or
				FillStyles.Grid or FillStyles.DiagonalBrick or FillStyles.Weave => 18,
			FillStyles.StandardDots10 => 3.2,
			FillStyles.StandardDots20 => 2.1,
			FillStyles.StandardDots30 => 1.8,
			_ => 0
		};
		return spacing > 0 && Find(style.ToString()) is { } pattern ? spacing / pattern.TileW : null;
	}

	public static double DefaultScaleFor(string fillStyleId)
	{
		if (HasStandardScalePresets(fillStyleId))
			return 1.0;
		if (IsDotPattern(fillStyleId))
		{
			return DotDensityScale(DotDensity.Sparse);
		}
		HatchPattern hatchPattern = Find(fillStyleId);
		if (hatchPattern == null)
		{
			return 1.0;
		}
		return RecommendedScales(hatchPattern).sparse;
	}

	public static double InkCoverage(HatchPattern p, double scale, double lineWidth, double dotSize)
	{
		double num = (double)p.TileW * scale;
		double num2 = (double)p.TileH * scale;
		if (num <= 0.0 || num2 <= 0.0)
		{
			return 0.0;
		}
		double num3 = 0.0;
		double num4 = lineWidth * scale;
		foreach (HatchElement element in p.Elements)
		{
			if (element is HatchLine hatchLine)
			{
				double num5 = (double)(hatchLine.X2 - hatchLine.X1) * scale;
				double num6 = (double)(hatchLine.Y2 - hatchLine.Y1) * scale;
				num3 += Math.Sqrt(num5 * num5 + num6 * num6) * num4;
			}
			else if (element is HatchCircle hatchCircle)
			{
				double num7 = (double)hatchCircle.R * dotSize;
				num3 += Math.PI * num7 * num7;
			}
		}
		return Math.Min(1.0, num3 / (num * num2));
	}

	public static double ExpandCost(HatchPattern p, double scale, double w, double h)
	{
		double num = (double)p.TileW * scale;
		double num2 = (double)p.TileH * scale;
		if (num <= 0.0 || num2 <= 0.0)
		{
			return double.MaxValue;
		}
		double num3 = Math.Ceiling(w / num) + 2.0;
		double num4 = Math.Ceiling(h / num2) + 2.0;
		int num5 = 0;
		int num6 = 0;
		foreach (HatchElement element in p.Elements)
		{
			if (element is HatchLine hatchLine)
			{
				bool num7 = (double)Math.Abs(hatchLine.Y2 - hatchLine.Y1) < 0.0001 && (double)Math.Abs(hatchLine.X2 - hatchLine.X1) >= (double)p.TileW - 0.0001;
				bool flag = (double)Math.Abs(hatchLine.X2 - hatchLine.X1) < 0.0001 && (double)Math.Abs(hatchLine.Y2 - hatchLine.Y1) >= (double)p.TileH - 0.0001;
				bool flag2 = (double)Math.Abs(hatchLine.X2 - hatchLine.X1) >= (double)p.TileW - 0.0001 && (double)Math.Abs(hatchLine.Y2 - hatchLine.Y1) >= (double)p.TileH - 0.0001;
				if (num7 | flag | flag2)
				{
					num5++;
				}
				else
				{
					num6++;
				}
			}
			else
			{
				num6++;
			}
		}
		return (double)num5 * Math.Max(num3, num4) + (double)num6 * num3 * num4;
	}
}
