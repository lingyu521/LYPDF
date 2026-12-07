using System;
using System.Collections.Generic;
using System.IO;

namespace PdfViewer;

public static class StartupArgs
{
	public const string PdfExtension = ".pdf";

	public const string NewWindowSwitch = "--new-window";

	private static readonly string[] CliOnlySwitchPrefixes = new string[3] { "--render", "--assoc-", "--bookmarks-json" };

	public static bool IsCliMode(string[]? args)
	{
		if (args == null || args.Length == 0)
		{
			return false;
		}
		foreach (string text in args)
		{
			if (string.IsNullOrEmpty(text) || !IsSwitch(text))
			{
				continue;
			}
			string[] cliOnlySwitchPrefixes = CliOnlySwitchPrefixes;
			foreach (string value in cliOnlySwitchPrefixes)
			{
				if (text.StartsWith(value, StringComparison.Ordinal))
				{
					return true;
				}
			}
		}
		return false;
	}

	public static List<string> CollectPdfFiles(string[]? args)
	{
		List<string> list = new List<string>();
		if (args == null || args.Length == 0)
		{
			return list;
		}
		if (IsCliMode(args))
		{
			return list;
		}
		HashSet<string> hashSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		for (int i = 0; i < args.Length; i++)
		{
			string text = args[i];
			if (text == "--automation-config")
			{
				i++;
			}
			else if (!string.IsNullOrWhiteSpace(text) && !IsSwitch(text) && text.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
			{
				string item = Normalize(text);
				if (hashSet.Add(item))
				{
					list.Add(item);
				}
			}
		}
		return list;
	}

	public static bool IsSwitch(string? arg)
	{
		if (!string.IsNullOrEmpty(arg))
		{
			return arg.StartsWith("--", StringComparison.Ordinal);
		}
		return false;
	}

	public static bool LooksLikePath(string? arg)
	{
		if (string.IsNullOrWhiteSpace(arg))
		{
			return false;
		}
		if (IsSwitch(arg))
		{
			return false;
		}
		if (arg.IndexOf('\\') < 0 && arg.IndexOf('/') < 0 && arg.IndexOf(':') < 0)
		{
			return arg.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
		}
		return true;
	}

	public static string Normalize(string raw)
	{
		try
		{
			return Path.GetFullPath(raw);
		}
		catch
		{
			return raw;
		}
	}
}
