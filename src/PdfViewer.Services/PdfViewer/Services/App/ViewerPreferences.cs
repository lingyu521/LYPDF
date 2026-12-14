using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using PdfViewer.Annotations;
using PdfViewer.Drawings;

namespace PdfViewer.Services.App;

public sealed class ViewerPreferences
{
	public const int DefaultThemeIndex = 2;

	public const double DefaultThumbnailSize = 140.0;
	public const int AnnotationAuthorMaximumLength = 4095;

	public const string DefaultMeasurementLengthUnit = "mm";
	public const string DefaultMeasurementAreaUnit = "m";
	public const double DefaultMeasurementRatio = 100.0;

	public double PanelWidth { get; set; } = 340.0;

	public bool AnnotationListDockBottom { get; set; } = true;

	public double AnnotationListBottomHeight { get; set; } = 310.0;

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? AnnotationAuthor { get; set; }

	[JsonIgnore]
	public string EffectiveAnnotationAuthor => AnnotationAuthorOverride(AnnotationAuthor) ?? Environment.UserName;

	[JsonIgnore]
	public double ThumbnailSize { get; set; } = 140.0;

	public int PanelLayoutVersion { get; set; } = 2;

	public string StampFolder { get; set; } = "";

	public ToolbarLayout? Toolbars { get; set; }

	public System.Collections.Generic.Dictionary<string, string>? Shortcuts { get; set; }

	public int ThemeIndex { get; set; } = 2;

	public int BackdropIndex { get; set; }

	public string UiLanguage { get; set; } = "zh-CN";

	public string ProductIconScheme { get; set; } = ProductIconSchemes.Default;

	public bool OrthoEnabled { get; set; }

	public bool GridVisible { get; set; }

	public bool GridSnapEnabled { get; set; }

	public double GridSpacingMillimetres { get; set; } = 10.0;

	public string MeasurementLengthUnit { get; set; } = DefaultMeasurementLengthUnit;

	public string MeasurementAreaUnit { get; set; } = DefaultMeasurementAreaUnit;

	public int MeasurementLengthPrecision { get; set; }

	public int MeasurementLengthRoundingMm { get; set; } = MeasurementSpec.DefaultLengthRoundingMm;

	public int MeasurementAreaPrecision { get; set; }

	public bool MeasurementScalePerPage { get; set; } = true;

	public double MeasurementGlobalRatio { get; set; } = DefaultMeasurementRatio;

	public bool AnnotationControlSnapEnabled { get; set; } = true;

	public int DrawingOcrWorkers { get; set; } = DrawingFolderOcrConcurrency.DefaultWorkers;

	private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LYPDF", "viewer-preferences.json");

	public static string? AnnotationAuthorOverride(string? value)
	{
		string? author = value?.Replace("\0", "").Trim();
		return string.IsNullOrEmpty(author) || author == Environment.UserName ? null : author;
	}

	public static ViewerPreferences Load(string? path = null)
	{
		try
		{
			string text = File.ReadAllText(path ?? FilePath);
			using var settings = JsonDocument.Parse(text);
			ViewerPreferences viewerPreferences = settings.RootElement.Deserialize<ViewerPreferences>() ?? new ViewerPreferences();
			if (!settings.RootElement.TryGetProperty(nameof(MeasurementAreaUnit), out _) && viewerPreferences.MeasurementLengthUnit == "m")
				viewerPreferences.MeasurementLengthUnit = DefaultMeasurementLengthUnit;
			if (!double.IsFinite(viewerPreferences.MeasurementGlobalRatio) || viewerPreferences.MeasurementGlobalRatio < 1E-6)
				viewerPreferences.MeasurementGlobalRatio = DefaultMeasurementRatio;
			viewerPreferences.MeasurementLengthPrecision = Math.Clamp(viewerPreferences.MeasurementLengthPrecision, 0, 3);
			viewerPreferences.MeasurementLengthRoundingMm = MeasurementSpec.NormalizeLengthRoundingMm(viewerPreferences.MeasurementLengthRoundingMm);
			viewerPreferences.MeasurementAreaPrecision = Math.Clamp(viewerPreferences.MeasurementAreaPrecision, 0, 3);
			int themeIndex = viewerPreferences.ThemeIndex;
			if ((themeIndex < 0 || themeIndex > 3))
			{
				viewerPreferences.ThemeIndex = 2;
			}
			if (!text.Contains("PanelLayoutVersion") || viewerPreferences.PanelLayoutVersion < 2)
			{
				viewerPreferences.PanelWidth = Math.Max(340.0, viewerPreferences.PanelWidth);
				viewerPreferences.PanelLayoutVersion = 2;
			}
			viewerPreferences.DrawingOcrWorkers = DrawingFolderOcrConcurrency.Normalize(viewerPreferences.DrawingOcrWorkers);
			viewerPreferences.ProductIconScheme = ProductIconSchemes.Normalize(viewerPreferences.ProductIconScheme);
			return viewerPreferences;
		}
		catch
		{
			return new ViewerPreferences();
		}
	}

	public void Save(string? path = null)
	{
		if (path == null)
		{
			path = FilePath;
		}
		Directory.CreateDirectory(Path.GetDirectoryName(path));
		AtomicFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(this));
	}
}
