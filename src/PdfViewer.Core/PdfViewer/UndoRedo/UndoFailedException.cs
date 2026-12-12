using System;

namespace PdfViewer.UndoRedo;

public sealed class UndoFailedException : Exception
{
	public IDocumentCommand? Command { get; }

	public UndoFailedException(IDocumentCommand cmd, Exception inner)
		: base("命令执行失败：" + cmd.Description, inner)
	{
		Command = cmd;
	}
}
