using System;
using System.Collections.Generic;
using System.IO;

namespace PdfViewer.Automation;

public static class AutomationLaunchOptions
{
	public const string ConfigurationSwitch = "--automation-config";

	public static string? ConfigurationPath(IReadOnlyList<string> arguments)
	{
		string text = null;
		for (int i = 0; i < arguments.Count; i++)
		{
			if (!(arguments[i] != "--automation-config"))
			{
				if (text != null || i + 1 >= arguments.Count || string.IsNullOrWhiteSpace(arguments[i + 1]) || arguments[i + 1].StartsWith("--", StringComparison.Ordinal))
				{
					throw new ArgumentException("--automation-config 只允许指定一次，且必须提供本地配置文件路径。");
				}
				text = Path.GetFullPath(arguments[++i]);
			}
		}
		return text;
	}
}
