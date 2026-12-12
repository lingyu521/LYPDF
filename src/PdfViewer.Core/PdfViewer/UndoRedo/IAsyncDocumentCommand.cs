using System.Threading.Tasks;

namespace PdfViewer.UndoRedo;

public interface IAsyncDocumentCommand : IDocumentCommand
{
	Task ApplyAsync(IEntityResolver resolver);

	Task UndoAsync(IEntityResolver resolver);
}
