using System;

namespace PdfViewer.Automation;

public sealed record AutomationGrant
{
	public bool Enabled { get; init; }

	public string[] WorkspaceRoots { get; init; } = Array.Empty<string>();

	public string[] OutputRoots { get; init; } = Array.Empty<string>();

	public bool AllowCreateOutputs { get; init; }

	public void RequireEnabled()
	{
		if (!Enabled)
		{
			throw new AutomationException("ACCESS_DISABLED", "本地智能体接入尚未授权。");
		}
	}
}
