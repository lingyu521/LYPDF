using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PdfViewer.Automation;

public static class AutomationConfigurationStore
{
	public static string DefaultPath
	{
		get
		{
			return Path.Combine((ReadOnlySpan<string>)[
				Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LYPDF", "Automation", InstallationId(),
				"settings.json"
			]);
		}
	}

	public static string DefaultTokenPath => Path.Combine(Path.GetDirectoryName(DefaultPath), "access-token.dpapi");

	public static string InstallationId(string? installationDirectory = null)
	{
		string text = Path.GetFullPath(installationDirectory ?? Path.GetDirectoryName(Assembly.GetEntryAssembly()?.Location) ?? AppContext.BaseDirectory);
		if (OperatingSystem.IsWindows())
		{
			text = text.ToUpperInvariant();
		}
		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).Substring(0, 20).ToLowerInvariant();
	}

	public static AutomationConfiguration Load(string? path = null)
	{
		if (path == null)
		{
			path = DefaultPath;
		}
		if (!File.Exists(path))
		{
			return new AutomationConfiguration();
		}
		if (new FileInfo(path).Length > 65536)
		{
			throw new AutomationException("INVALID_CONFIG", "智能体配置文件过大。");
		}
		try
		{
			AutomationConfiguration? automationConfiguration = JsonSerializer.Deserialize<AutomationConfiguration>(File.ReadAllText(path), AutomationJson.Options) ?? throw new AutomationException("INVALID_CONFIG", "智能体配置文件为空。");
			automationConfiguration.ToGrant();
			return automationConfiguration;
		}
		catch (JsonException inner)
		{
			throw new AutomationException("INVALID_CONFIG", "智能体配置 JSON 无效。", inner);
		}
	}

	public static void Save(AutomationConfiguration configuration, string? path = null)
	{
		configuration.ToGrant();
		path = Path.GetFullPath(path ?? DefaultPath);
		Directory.CreateDirectory(Path.GetDirectoryName(path));
		string text = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
		try
		{
			File.WriteAllText(text, JsonSerializer.Serialize(configuration, new JsonSerializerOptions(AutomationJson.Options)
			{
				WriteIndented = true
			}));
			File.Move(text, path, overwrite: true);
		}
		finally
		{
			if (File.Exists(text))
			{
				File.Delete(text);
			}
		}
	}

	public static AutomationGrant CreateGrant(AutomationConfiguration configuration)
	{
		return configuration.ToGrant();
	}
}
