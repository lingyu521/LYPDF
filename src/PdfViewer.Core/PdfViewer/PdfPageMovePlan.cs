using System.Linq;

namespace PdfViewer;

public sealed record PdfPageMovePlan(int[] SelectedPages, int DestinationIndex, int[] NewOrder, int[] OldToNew)
{
	public bool HasChanges => NewOrder.Where((int old, int index) => old != index).Any();
}
