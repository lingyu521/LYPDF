using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Markup;
using PdfViewer.Localization;

namespace PdfViewer.WinUI;

internal static class UiFonts
{
	internal sealed record FontState(bool Bundled, string Reason, double Milliseconds, string FontId = "system");

	private sealed record Package(string File, string Family, string Sha256);

	private sealed record Preference(bool UseSystemFont = false, string FamilyId = "sarasa");

	internal const string FamilyName = "Sarasa Fixed SC";

	internal const string AssetName = "SarasaFixedSC.ttc";

	internal const string BundledSource = "ms-appx:///Resources/Fonts/SarasaFixedSC.ttc#Sarasa Fixed SC, XamlAutoFontFamily";

	internal static FontState State { get; private set; } = new FontState(Bundled: false, UiText.L("尚未初始化"), 0.0);

	internal static bool PreferSystem { get; private set; }

	internal static string SelectedFontId { get; private set; } = "sarasa";

	internal static string PreferencePath { get; private set; } = "";

	private static string DefaultPreferencePath =>
		Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LYPDF", "ui-font.json");
	private static string DefaultAssetFolder => Path.Combine(AppContext.BaseDirectory, "Resources", "Fonts");

	// The worker touches no XAML or PDFium objects. Keep the font locked for
	// reading until the UI has checked the manifest and applied its own choice.
	internal sealed class StartupHash : IDisposable
	{
		private readonly Task<(FileStream? File, string? Digest)> _check = Task.Run(Check);

		private static (FileStream?, string?) Check()
		{
			if (ReadPreference(DefaultPreferencePath)) return default;
			FileStream? file = null;
			try
			{
				file = File.OpenRead(Path.Combine(DefaultAssetFolder, AssetName));
				string digest = Convert.ToHexString(SHA256.HashData(file));
				ReadingSpeedProbe.Mark("fontHash");
				var result = (file, digest);
				file = null; // Transfer the lease to Dispose.
				return result;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				// Normal synchronous validation handles a missing or inaccessible asset.
				return default;
			}
			finally { file?.Dispose(); }
		}

		internal string? Digest => _check.GetAwaiter().GetResult().Digest;
		public void Dispose() => _check.GetAwaiter().GetResult().File?.Dispose();
	}

	internal static bool ReadPreference(string path)
	{
		return ReadChoice(path) == "system";
	}

	internal static string ReadChoice(string path)
	{
		try
		{
			Preference? preference = JsonSerializer.Deserialize<Preference>(File.ReadAllText(path));
			// Legacy Maple and other bundled-font selections now use Sarasa.
			return preference?.UseSystemFont == true ? "system" : "sarasa";
		}
		catch
		{
			return "sarasa";
		}
	}

	internal static void SavePreference(bool system, string? preferencePath = null)
	{
		SaveChoice(system ? "system" : "sarasa", preferencePath);
	}

	internal static void SaveChoice(string choice, string? preferencePath = null)
	{
		if (choice is not ("system" or "sarasa"))
		{
			throw new ArgumentException("Unknown UI font choice.");
		}
		string? path = preferencePath ?? PreferencePath;
		Directory.CreateDirectory(Path.GetDirectoryName(path));
		AtomicFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(new Preference(choice == "system", choice)));
		if (preferencePath == null)
		{
			SelectedFontId = choice;
			PreferSystem = choice == "system";
		}
	}

	internal static void Initialize(ResourceDictionary resources, string? preferencePath = null, string? assetFolder = null, bool? forceSystem = null, Func<string, bool>? supportsFont = null, string? typographySource = null, StartupHash? startupHash = null)
	{
		Stopwatch stopwatch = Stopwatch.StartNew();
		PreferencePath = preferencePath ?? DefaultPreferencePath;
		SelectedFontId = forceSystem switch
		{
			true => "system",
			false => "sarasa",
			_ => ReadChoice(PreferencePath)
		};
		PreferSystem = SelectedFontId == "system";
		bool flag3 = false;
		string text2 = UiText.L("使用系统界面字体");
		if (!PreferSystem)
		{
			try
			{
				string folder = assetFolder ?? DefaultAssetFolder;
				Package package = JsonSerializer.Deserialize<Package>(File.ReadAllText(Path.Combine(folder, "font-package.json")))
					?? throw new IOException(UiText.L("字体清单无效"));
				if (package.File != AssetName || package.Family != FamilyName || package.Sha256 is not { Length: 64 })
				{
					throw new IOException(UiText.L("字体清单不匹配"));
				}

				string assetPath = Path.Combine(folder, package.File);
				string digest;
				if (assetFolder == null && startupHash?.Digest is string prepared)
					digest = prepared;
				else
				{
					using FileStream font = File.OpenRead(assetPath);
					digest = Convert.ToHexString(SHA256.HashData(font));
				}
				if (!digest.Equals(package.Sha256, StringComparison.OrdinalIgnoreCase))
					throw new IOException(UiText.L("字体校验失败"));
				if (!(supportsFont ?? DirectWriteUiFont.Supports)(assetPath))
				{
					throw new IOException(UiText.L("系统不支持随包字体格式"));
				}
				flag3 = true;
				text2 = UiText.L("更纱等宽 SC（随包）");
			}
			catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is COMException || ex is DllNotFoundException || ex is EntryPointNotFoundException || ex is ArgumentException))
			{
				text2 = UiText.L("已回退系统界面字体：") + ex.Message;
				Logger.Warn("[UI-FONT] " + text2);
			}
		}
		try
		{
			XDocument xDocument = XDocument.Load(typographySource ?? Path.Combine(AppContext.BaseDirectory, "Resources", "UiTypography.source.xml"));
			XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
			xDocument.Descendants().Single((XElement e) => e.Name.LocalName == "FontFamily" && (string?)e.Attribute(xaml + "Key") == "UiFontFamily").Value = flag3 ? BundledSource : "XamlAutoFontFamily";
			ResourceDictionary resourceDictionary = (ResourceDictionary)XamlReader.Load(xDocument.ToString());
			int num = -1;
			for (int num2 = 0; num2 < resources.MergedDictionaries.Count; num2++)
			{
				Uri source = resources.MergedDictionaries[num2].Source;
				if ((object)source != null && source.OriginalString.EndsWith("/UiTypography.xaml", StringComparison.OrdinalIgnoreCase))
				{
					num = num2;
					break;
				}
			}
			if (num < 0)
			{
				throw new IOException(UiText.L("界面字号资源缺失"));
			}
			resources.MergedDictionaries[num] = resourceDictionary;
			resources["UiFontFamily"] = resourceDictionary["UiFontFamily"];
		}
		catch (Exception ex2)
		{
			flag3 = false;
			text2 = UiText.L("已回退系统界面字体：界面字体资源加载失败");
			Logger.Exception("UI font styles", ex2);
		}
		State = new FontState(flag3, text2, stopwatch.Elapsed.TotalMilliseconds, flag3 ? SelectedFontId : "system");
		Logger.Info($"[UI-FONT] bundled={flag3} initMs={State.Milliseconds:F1} reason={text2}");
	}
}
