using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using PdfViewer.Services.App;

namespace PdfViewer;

public static class FileAssociation
{
	public enum OpenWithResult
	{
		Succeeded,
		Cancelled,
		Failed
	}

	[Flags]
	private enum OpenAsInfoFlags : uint
	{
		AllowRegistration = 1u,
		RegisterExt = 2u,
		Exec = 4u,
		ForceRegistration = 8u
	}

	[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
	private struct OpenAsInfo
	{
		[MarshalAs(UnmanagedType.LPWStr)]
		public string? pcszFile;

		[MarshalAs(UnmanagedType.LPWStr)]
		public string? pcszClass;

		public OpenAsInfoFlags oaifInFlags;
	}

	public const string ProgId = "LYPDF.Document";

	public const string AppKeyName = "LYPDF.WinUI.exe";

	public const string TypeDisplayName = "PDF 文档";

	public const string AppDisplayName = "LYPDF";

	private const string AppDescription = "轻量 PDF 阅读器（标注 / 对比 / 染色）";

	private const string RegisteredAppName = "LYPDF";

	private const string CapabilitiesKey = "LYPDF\\Capabilities";
	private const string DocumentClassKey = "Software\\Classes\\LYPDF.Document";
	private const string IconOverrideValue = "LYPDFIconOverride";

	private const int SHCNE_ASSOCCHANGED = 134217728;

	private const uint SHCNF_IDLIST = 0u;

	public static bool IsRegistered(RegistryKey? root = null)
	{
		if (root != null)
		{
			return IsRegisteredIn(root);
		}
		using RegistryKey registryKey = Registry.CurrentUser.OpenSubKey("Software\\Classes\\LYPDF.Document");
		return (registryKey != null) ? IsRegisteredIn(Registry.CurrentUser) : IsRegisteredIn(Registry.LocalMachine);
	}

	private static bool IsRegisteredIn(RegistryKey root, bool allowLegacyCommand = false)
	{
		try
		{
			using RegistryKey registryKey = root.OpenSubKey("Software\\Classes\\LYPDF.Document\\shell\\open\\command");
			if (!(registryKey?.GetValue(null) is string { Length: not 0 } text))
			{
				return false;
			}
			string text2 = ResolveExePath();
			if (text2.Length == 0)
			{
				return true;
			}
			string legacyCommand = $"\"{Path.GetFullPath(text2)}\" {StartupArgs.NewWindowSwitch} \"%1\"";
			return string.Equals(text, BuildOpenCommand(text2), StringComparison.OrdinalIgnoreCase)
				|| (allowLegacyCommand && string.Equals(text, legacyCommand, StringComparison.OrdinalIgnoreCase));
		}
		catch (Exception ex)
		{
			Logger.Warn("读取文件关联状态失败：" + ex.Message);
			return false;
		}
	}

	public static string Register(RegistryKey? root = null)
	{
		RegistryKey registryKey = Root(root);
		string text = ResolveExePath();
		if (text.Length == 0)
		{
			throw new InvalidOperationException("无法确定本程序的可执行文件路径，无法注册文件关联。");
		}
		string text2 = BuildOpenCommand(text);
		string scheme = root == null ? ViewerPreferences.Load().ProductIconScheme : ProductIconSchemes.Default;
		string value = ResolveIconSpec(text, document: true, scheme: scheme);
		string value2 = ResolveIconSpec(text, scheme: scheme);
		using (RegistryKey registryKey2 = registryKey.CreateSubKey("Software\\Classes\\LYPDF.Document"))
		{
			registryKey2.SetValue(null, "PDF 文档");
			registryKey2.SetValue("FriendlyTypeName", "PDF 文档");
			using (RegistryKey registryKey3 = registryKey2.CreateSubKey("DefaultIcon"))
			{
				registryKey3.SetValue(null, value);
			}
			using RegistryKey registryKey4 = registryKey2.CreateSubKey("shell\\open\\command");
			registryKey4.SetValue(null, text2);
		}
		using (RegistryKey registryKey5 = registryKey.CreateSubKey("Software\\Classes\\.pdf\\OpenWithProgids"))
		{
			registryKey5.SetValue("LYPDF.Document", Array.Empty<byte>(), RegistryValueKind.None);
		}
		using (RegistryKey registryKey6 = registryKey.CreateSubKey("Software\\Classes\\Applications\\LYPDF.WinUI.exe"))
		{
			registryKey6.SetValue("FriendlyAppName", "LYPDF");
			using (RegistryKey registryKey7 = registryKey6.CreateSubKey("shell\\open\\command"))
			{
				registryKey7.SetValue(null, text2);
			}
			using RegistryKey registryKey8 = registryKey6.CreateSubKey("SupportedTypes");
			registryKey8.SetValue(".pdf", "");
		}
		using (RegistryKey registryKey9 = registryKey.CreateSubKey("Software\\LYPDF\\Capabilities"))
		{
			registryKey9.SetValue("ApplicationName", "LYPDF");
			registryKey9.SetValue("ApplicationDescription", "轻量 PDF 阅读器（标注 / 对比 / 染色）");
			registryKey9.SetValue("ApplicationIcon", value2);
			using RegistryKey registryKey10 = registryKey9.CreateSubKey("FileAssociations");
			registryKey10.SetValue(".pdf", "LYPDF.Document");
		}
		using (RegistryKey registryKey11 = registryKey.CreateSubKey("Software\\RegisteredApplications"))
		{
			registryKey11.SetValue("LYPDF", "Software\\LYPDF\\Capabilities");
		}
		if (root == null)
		{
			NotifyShellChanged();
		}
		Logger.Info("文件关联已注册：" + text2);
		return text2;
	}

	public static bool RefreshOwnedIcons(string? scheme, RegistryKey? root = null, RegistryKey? machine = null)
	{
		string exe = ResolveExePath();
		if (string.IsNullOrEmpty(exe))
			return false;

		RegistryKey user = Root(root);
		using var userClass = user.OpenSubKey(DocumentClassKey);
		bool ownsUserClass = userClass != null && IsRegisteredIn(user, allowLegacyCommand: true);
		machine ??= root == null ? Registry.LocalMachine : null;
		bool mirrorMachineClass = userClass == null && ProductIconSchemes.Normalize(scheme) != ProductIconSchemes.Default &&
			machine != null && IsRegisteredIn(machine, allowLegacyCommand: true);
		if (!ownsUserClass && !mirrorMachineClass)
			return false;

		string? mirrorCommand = null;
		string displayName = TypeDisplayName;
		string friendlyName = TypeDisplayName;
		if (mirrorMachineClass)
		{
			using var source = machine!.OpenSubKey(DocumentClassKey);
			using var sourceCommand = source?.OpenSubKey("shell\\open\\command");
			if (sourceCommand?.GetValue(null) is not string command ||
				(!command.Equals(BuildOpenCommand(exe), StringComparison.OrdinalIgnoreCase) &&
				 !command.Equals($"\"{Path.GetFullPath(exe)}\" {StartupArgs.NewWindowSwitch} \"%1\"", StringComparison.OrdinalIgnoreCase)))
				return false;
			mirrorCommand = command;
			displayName = source?.GetValue(null) as string ?? TypeDisplayName;
			friendlyName = source?.GetValue("FriendlyTypeName") as string ?? TypeDisplayName;
		}

		using RegistryKey document = user.CreateSubKey(DocumentClassKey);
		if (mirrorCommand != null)
		{
			// HKCU shadows the machine class. Include the original command with the user icon.
			using (var open = document.CreateSubKey("shell\\open\\command"))
				open.SetValue(null, mirrorCommand);
			document.SetValue(null, displayName);
			document.SetValue("FriendlyTypeName", friendlyName);
			document.SetValue(IconOverrideValue, BuildOpenCommand(exe));
		}
		bool changed;
		using (var icon = document.CreateSubKey("DefaultIcon"))
		{
			string spec = ResolveIconSpec(exe, document: true, scheme: scheme);
			changed = !string.Equals(icon.GetValue(null) as string, spec, StringComparison.OrdinalIgnoreCase);
			if (changed)
				icon.SetValue(null, spec);
		}
		using var capabilities = user.OpenSubKey("Software\\" + CapabilitiesKey, writable: true);
		using var associations = capabilities?.OpenSubKey("FileAssociations");
		if (associations?.GetValue(".pdf") is string progId && progId.Equals(ProgId, StringComparison.OrdinalIgnoreCase))
		{
			string spec = ResolveIconSpec(exe, scheme: scheme);
			if (!string.Equals(capabilities!.GetValue("ApplicationIcon") as string, spec, StringComparison.OrdinalIgnoreCase))
			{
				capabilities.SetValue("ApplicationIcon", spec);
				changed = true;
			}
		}
		if (changed && root == null)
			NotifyShellChanged();
		return changed;
	}

	public static void Unregister(RegistryKey? root = null, bool onlyIfOwned = false)
	{
		RegistryKey root2 = Root(root);
		if (!onlyIfOwned || IsRegisteredIn(root2, allowLegacyCommand: true))
		{
			SafeDeleteTree(root2, "Software\\Classes\\LYPDF.Document");
			SafeDeleteTree(root2, "Software\\Classes\\Applications\\LYPDF.WinUI.exe");
			SafeDeleteTree(root2, "Software\\LYPDF\\Capabilities");
			DeleteValueOnly(root2, "Software\\Classes\\.pdf\\OpenWithProgids", "LYPDF.Document");
			DeleteValueOnly(root2, "Software\\RegisteredApplications", "LYPDF");
			if (root == null)
			{
				NotifyShellChanged();
			}
			Logger.Info("文件关联已卸载");
		}
	}

	public static string BuildOpenCommand(string exe)
	{
		return $"\"{Path.GetFullPath(exe)}\" \"%1\"";
	}

	public static OpenWithResult LaunchOpenWithDialog(nint ownerHwnd, string? samplePdf = null)
	{
		string text = null;
		try
		{
			string text2 = ((!string.IsNullOrEmpty(samplePdf) && File.Exists(samplePdf)) ? samplePdf : FindExistingPdf());
			if (text2 == null)
			{
				text = Path.Combine(Path.GetTempPath(), "LYPDF_assoc_probe_" + Environment.ProcessId + ".pdf");
				File.WriteAllBytes(text, BuildMinimalBlankPdf());
				text2 = text;
			}
			OpenAsInfo poainfo = new OpenAsInfo
			{
				pcszFile = text2,
				pcszClass = null,
				oaifInFlags = OpenAsInfoFlags.AllowRegistration
			};
			int num = SHOpenWithDialog(ownerHwnd, ref poainfo);
			switch (num)
			{
			case 0:
				return OpenWithResult.Succeeded;
			case -2147023673:
				return OpenWithResult.Cancelled;
			default:
				Logger.Warn($"SHOpenWithDialog 返回 0x{(uint)num:X8}");
				return OpenWithResult.Failed;
			}
		}
		catch (Exception ex)
		{
			Logger.Warn("打开「打开方式」对话框失败：" + ex.Message);
			return OpenWithResult.Failed;
		}
		finally
		{
			if (text != null)
			{
				try
				{
					File.Delete(text);
				}
				catch
				{
				}
			}
		}
	}

	private static RegistryKey Root(RegistryKey? injected)
	{
		return injected ?? Registry.CurrentUser;
	}

	private static void SafeDeleteTree(RegistryKey root, string subPath)
	{
		try
		{
			root.DeleteSubKeyTree(subPath, throwOnMissingSubKey: false);
		}
		catch (Exception ex)
		{
			Logger.Warn("注册表删除失败（" + subPath + "）：" + ex.Message);
		}
	}

	private static void DeleteValueOnly(RegistryKey root, string subPath, string valueName)
	{
		try
		{
			using RegistryKey registryKey = root.OpenSubKey(subPath, writable: true);
			registryKey?.DeleteValue(valueName, throwOnMissingValue: false);
		}
		catch (Exception ex)
		{
			Logger.Warn($"注册表删值失败（{subPath}\\{valueName}）：{ex.Message}");
		}
	}

	public static string ResolveExePath()
	{
		try
		{
			string processPath = Environment.ProcessPath;
			if (processPath != null && processPath.Length > 0)
			{
				return processPath;
			}
		}
		catch
		{
		}
		try
		{
			return Process.GetCurrentProcess().MainModule?.FileName ?? "";
		}
		catch
		{
			return "";
		}
	}

	private static string ResolveIconSpec(string exe, bool document = false, string? scheme = null)
	{
		try
		{
			string directoryName = Path.GetDirectoryName(exe);
			if (!string.IsNullOrEmpty(directoryName))
			{
				string text = ProductIconSchemes.ResolveIcon(directoryName, scheme, document: true);
				if (document && File.Exists(text))
				{
					return "\"" + text + "\",0";
				}
				string text2 = ProductIconSchemes.ResolveIcon(directoryName, scheme);
				if (File.Exists(text2))
				{
					return "\"" + text2 + "\",0";
				}
			}
		}
		catch
		{
		}
		return "\"" + exe + "\",0";
	}

	private static string? FindExistingPdf()
	{
		try
		{
			foreach (RecentFileEntry item in RecentFilesStore.Load().Existing())
			{
				if (!string.IsNullOrEmpty(item.Path))
				{
					return item.Path;
				}
			}
		}
		catch
		{
		}
		return null;
	}

	internal static byte[] BuildMinimalBlankPdf()
	{
		string[] array = new string[3] { "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>", "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] >>" };
		StringBuilder stringBuilder = new StringBuilder();
		stringBuilder.Append("%PDF-1.4\n");
		List<int> list = new List<int>(array.Length);
		for (int i = 0; i < array.Length; i++)
		{
			list.Add(Encoding.ASCII.GetByteCount(stringBuilder.ToString()));
			stringBuilder.Append(i + 1).Append(" 0 obj\n").Append(array[i])
				.Append("\nendobj\n");
		}
		int byteCount = Encoding.ASCII.GetByteCount(stringBuilder.ToString());
		stringBuilder.Append("xref\n0 ").Append(array.Length + 1).Append('\n');
		stringBuilder.Append("0000000000 65535 f \n");
		foreach (int item in list)
		{
			stringBuilder.Append(item.ToString("D10")).Append(" 00000 n \n");
		}
		stringBuilder.Append("trailer\n<< /Size ").Append(array.Length + 1).Append(" /Root 1 0 R >>\n");
		stringBuilder.Append("startxref\n").Append(byteCount).Append("\n%%EOF\n");
		return Encoding.ASCII.GetBytes(stringBuilder.ToString());
	}

	public static void NotifyShellChanged()
	{
		try
		{
			SHChangeNotify(134217728, 0u, IntPtr.Zero, IntPtr.Zero);
		}
		catch (Exception ex)
		{
			Logger.Warn("SHChangeNotify 失败：" + ex.Message);
		}
	}

	[DllImport("shell32.dll", CharSet = CharSet.Unicode)]
	private static extern void SHChangeNotify(int wEventId, uint uFlags, nint dwItem1, nint dwItem2);

	[DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
	private static extern int SHOpenWithDialog(nint hwndParent, ref OpenAsInfo poainfo);
}
