using System;
using System.Linq;

namespace PdfViewer.Automation;

public sealed record AutomationConfiguration
{
	public int Version { get; init; } = 1;

	public bool Enabled { get; init; }

	public string[] WorkspaceRoots { get; init; } = Array.Empty<string>();

	public string[] OutputRoots { get; init; } = Array.Empty<string>();

	public bool AllowCreateOutputs { get; init; }

	public AutomationGrant ToGrant()
	{
		if (Version != 1)
		{
			throw new AutomationException("CONFIG_VERSION_UNSUPPORTED", "智能体配置版本不受支持。");
		}
		string[] array = WorkspaceRoots ?? throw new AutomationException("INVALID_CONFIG", "workspaceRoots 不能为空。");
		string[] array2 = OutputRoots ?? throw new AutomationException("INVALID_CONFIG", "outputRoots 不能为空。");
		if (array.Length > 32 || array2.Length > 32)
		{
			throw new AutomationException("INVALID_CONFIG", "每类授权目录最多允许 32 个。");
		}
		foreach (string item in array.Concat(array2))
		{
			AutomationPathPolicy.ValidateRoot(item);
		}
		return new AutomationGrant
		{
			Enabled = Enabled,
			WorkspaceRoots = array.ToArray(),
			OutputRoots = array2.ToArray(),
			AllowCreateOutputs = AllowCreateOutputs
		};
	}
}
