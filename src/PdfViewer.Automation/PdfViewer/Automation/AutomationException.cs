using System;

namespace PdfViewer.Automation;

public sealed class AutomationException : Exception
{
	public string Code { get; }

	public AutomationException(string code, string message)
		: base(message)
	{
		Code = code;
	}

	public AutomationException(string code, string message, Exception inner)
		: base(message, inner)
	{
		Code = code;
	}
}
