using System;
using System.IO;
using System.Text.Json;
using PdfViewer.Annotations;

namespace PdfViewer;

public sealed class OverlayCompareStore
{
	public const double MaxToleranceMm = 1.5;

	private static readonly JsonSerializerOptions Opt = new JsonSerializerOptions
	{
		WriteIndented = true
	};

	private readonly string _filePath;

	public static string DefaultPath { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LYPDF", "overlaycompare.json");

	public static uint DefaultColorA => PdfContentOps.Pack(183, 28, 28);

	public static uint DefaultColorB => PdfContentOps.Pack(27, 94, 32);

	public OverlayCompareConfig Config { get; private set; } = new OverlayCompareConfig();

	public string FilePath => _filePath;

	public OverlayCompareStore(string? filePath = null)
	{
		_filePath = filePath ?? DefaultPath;
	}

	public static OverlayCompareStore Load(string? filePath = null)
	{
		OverlayCompareStore overlayCompareStore = new OverlayCompareStore(filePath);
		try
		{
			if (File.Exists(overlayCompareStore._filePath))
			{
				OverlayCompareConfig overlayCompareConfig = JsonSerializer.Deserialize<OverlayCompareConfig>(File.ReadAllText(overlayCompareStore._filePath), Opt);
				if (overlayCompareConfig != null)
				{
					overlayCompareStore.Config = Sanitize(overlayCompareConfig);
				}
			}
		}
		catch
		{
		}
		return overlayCompareStore;
	}

	public void Update(OverlayCompareConfig cfg)
	{
		Config = Sanitize(cfg);
		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(_filePath));
			AtomicFile.Write(_filePath, JsonSerializer.SerializeToUtf8Bytes(Config, Opt));
		}
		catch
		{
		}
	}

	private static OverlayCompareConfig Sanitize(OverlayCompareConfig c)
	{
		OverlayCompareConfig overlayCompareConfig = new OverlayCompareConfig();
		overlayCompareConfig.ComparePath = (string.IsNullOrWhiteSpace(c.ComparePath) ? null : c.ComparePath.Trim());
		overlayCompareConfig.PageB1 = ((c.PageB1 < 1) ? 1 : c.PageB1);
		OverlayCompareConfig overlayCompareConfig2 = overlayCompareConfig;
		int align = c.Align;
		bool flag = (uint)(align - 1) <= 1u;
		overlayCompareConfig2.Align = (flag ? c.Align : 0);
		overlayCompareConfig.ToleranceMm = (double.IsFinite(c.ToleranceMm) ? Math.Clamp(c.ToleranceMm, 0.0, 1.5) : 0.0);
		overlayCompareConfig.ColorA = c.ColorA;
		overlayCompareConfig.ColorB = c.ColorB;
		overlayCompareConfig.DisplayMode = Enum.IsDefined((OverlayCompositor.DisplayMode)c.DisplayMode)
			? c.DisplayMode : (int)OverlayCompositor.DisplayMode.Blend;
		return overlayCompareConfig;
	}

	public static int Pack(uint argb)
	{
		return (int)argb;
	}

	public static uint Unpack(int v, uint fallbackArgb)
	{
		if (v != 0)
		{
			return (uint)v;
		}
		return fallbackArgb;
	}
}
