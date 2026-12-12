using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Win32;
using PdfViewer.Services.App;
using WinRT.Interop;

namespace PdfViewer.WinUI;

public sealed partial class MainWindow
{
	private async Task VerifyProductIconSchemesAsync(string directory)
	{
		string settings = Path.Combine(directory, "icon-scheme-preferences.json");
		string font = Path.Combine(directory, "icon-scheme-font.json");
		string automation = Path.Combine(directory, "icon-scheme-automation.json");
		var initial = CurrentGeneralSettings();
		_viewerPreferences.Save(settings);
		UiFonts.SavePreference(initial.SystemFont, font);
		byte[] original = File.ReadAllBytes(settings);
		nint window = WindowNative.GetWindowHandle(this);
		nint initialIcon = SendMessageW(window, 127u, new IntPtr(1), IntPtr.Zero);

		Task pending = ShowGeneralSettingsAsync(settings, font, automation, "appearance");
		await RegionWaitAsync(() => _settingsDialog?.IsLoaded == true, "icon settings open");
		var dialog = _settingsDialog!;
		var chooser = (ComboBox)dialog.FindName("SettingsIconScheme");
		var appPreview = (Image)dialog.FindName("SettingsApplicationIcon");
		var pdfPreview = (Image)dialog.FindName("SettingsPdfIcon");
		RegionCheck(chooser.Items.Count == 4 && chooser.SelectedValue as string == initial.IconScheme,
			"four schemes and the saved choice are visible");
		foreach (string scheme in ProductIconSchemes.Ids)
		{
			chooser.SelectedValue = scheme;
			await RegionWaitAsync(() => Ready(appPreview, scheme, "app") && Ready(pdfPreview, scheme, "pdf"),
				$"decoded app and PDF previews for {scheme}");
			RegionCheck(dialog.TryGetValues(out var staged) && staged.IconScheme == scheme, "settings stage the selected pair");
		}
		dialog.Hide();
		await pending;
		RegionCheck(initial.IconScheme == ProductIconScheme && File.ReadAllBytes(settings).SequenceEqual(original) &&
			SendMessageW(window, 127u, new IntPtr(1), IntPtr.Zero) == initialIcon,
			"cancel keeps saved preferences and live window icon");

		string target = initial.IconScheme == "ice-blue" ? "green" : "ice-blue";
		pending = ShowGeneralSettingsAsync(settings, font, automation, "appearance");
		await RegionWaitAsync(() => _settingsDialog?.IsLoaded == true, "reopen icon settings to save");
		dialog = _settingsDialog!;
		chooser = (ComboBox)dialog.FindName("SettingsIconScheme");
		chooser.SelectedValue = target;
		InvokeRegionButton(TypographyVisuals(dialog).OfType<Button>().Single(b => b.Name == "PrimaryButton"));
		await pending;
		nint selectedIcon = SendMessageW(window, 127u, new IntPtr(1), IntPtr.Zero);
		RegionCheck(ViewerPreferences.Load(settings).ProductIconScheme == target && ProductIconScheme == target &&
			selectedIcon != IntPtr.Zero && selectedIcon != initialIcon, "saving persists the choice and refreshes the native icon");

		pending = ShowGeneralSettingsAsync(settings, font, automation, "appearance");
		await RegionWaitAsync(() => _settingsDialog?.IsLoaded == true, "reopen the saved choice");
		RegionCheck(_settingsDialog!.TryGetValues(out var saved) && saved.IconScheme == target, "saved choice is selected on reopening");
		_settingsDialog.Hide();
		await pending;
		SaveGeneralSettings(initial, settings, font);

		VerifyIconAssociationScopes();
		File.WriteAllText(Path.Combine(directory, "product-icon-schemes.json"), JsonSerializer.Serialize(new
		{
			Passed = true, Schemes = ProductIconSchemes.Ids, BothPreviewsDecoded = true, CancelPreservesChoice = true,
			ChoiceReloaded = true, NativeWindowIconChanged = true, PerUserAssociation = true,
			MachineAssociationMirrored = true, OtherInstallationUntouched = true
		}));

		static bool Ready(Image image, string scheme, string kind) => image.Source is BitmapImage asset &&
			asset.UriSource?.AbsolutePath == $"/Resources/ProductIcons/{scheme}/{kind}-preview.png" &&
			asset.PixelWidth == 128 && asset.PixelHeight == 128;
	}

	private static void VerifyIconAssociationScopes()
	{
		const string document = "Software\\Classes\\LYPDF.Document";
		const string capabilities = "Software\\LYPDF\\Capabilities";
		string key = "Software\\LYPDF.IconSchemeProbe." + Guid.NewGuid().ToString("N");
		try
		{
			using var scope = Registry.CurrentUser.CreateSubKey(key);
			using var perUser = scope.CreateSubKey("User");
			using var machine = scope.CreateSubKey("Machine");
			var command = FileAssociation.Register(machine);
			RegionCheck(!FileAssociation.RefreshOwnedIcons("violet", perUser, machine) && perUser.OpenSubKey(document) == null,
				"default scheme keeps the existing machine-only registration");
			RegionCheck(FileAssociation.RefreshOwnedIcons("coral", perUser, machine) &&
				Value(perUser, document + "\\DefaultIcon") == Spec("coral", true) &&
				Value(perUser, document + "\\shell\\open\\command") == command &&
				Value(machine, document + "\\DefaultIcon") == Spec("violet", true),
				"user color override retains the machine installation's open command");
			RegionCheck(FileAssociation.RefreshOwnedIcons("violet", perUser, machine) &&
				Value(perUser, document + "\\DefaultIcon") == Spec("violet", true),
				"returning to violet updates the user file icon");

			_ = FileAssociation.Register(perUser);
			RegionCheck(FileAssociation.RefreshOwnedIcons("green", perUser, machine) &&
				Value(perUser, document + "\\DefaultIcon") == Spec("green", true) &&
				Value(perUser, capabilities, "ApplicationIcon") == Spec("green", false) &&
				!FileAssociation.RefreshOwnedIcons("green", perUser, machine),
				"owned per-user registration refreshes both icons only when changed");

			using var other = scope.CreateSubKey("Other");
			using (var open = other.CreateSubKey(document + "\\shell\\open\\command"))
				open.SetValue(null, "\"C:\\Other\\LYPDF.WinUI.exe\" \"%1\"");
			using (var icon = other.CreateSubKey(document + "\\DefaultIcon"))
				icon.SetValue(null, "other-icon");
			RegionCheck(!FileAssociation.RefreshOwnedIcons("ice-blue", other, machine) &&
				Value(other, document + "\\DefaultIcon") == "other-icon",
				"new icon selection never rewrites another installation's association");
		}
		finally
		{
			Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
		}

		static string Spec(string scheme, bool document) =>
			"\"" + ProductIconSchemes.ResolveIcon(AppContext.BaseDirectory, scheme, document) + "\",0";
		static string? Value(RegistryKey root, string path, string? name = null)
		{
			using var info = root.OpenSubKey(path);
			return info?.GetValue(name) as string;
		}
	}
}
