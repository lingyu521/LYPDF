using System.Collections.Generic;

namespace PdfViewer;

public sealed class ColorProcessingResult
{
	public int PagesProcessed;

	public int PagesRewritten;

	public long ObjectsScanned;

	public long ObjectsChanged;

	public long TextChanged;

	public long PathChanged;

	public long ImageChanged;

	public long FormRecursed;

	public long ShadingSkipped;

	public long ImageFailed;

	public long ImagesSkipped;

	public long LockedObjectsSkipped;

	public int AmbiguousLayerPages;

	public long FormStreamsRewritten;

	public long SetColorFailed;

	public long FormSkipped;

	public long DrawKindSkipped;

	internal bool PageChangedFlag;

	public long BytesBefore;

	public long BytesAfter;

	public List<string> Notes = new List<string>();

	public string Summary => $"扫描 {ObjectsScanned} 个对象，改写 {ObjectsChanged} 个（矢量 {TextChanged + PathChanged} / 图像 {ImageChanged}），重写 {PagesRewritten}/{PagesProcessed} 页";

	public void Note(string s)
	{
		if (!Notes.Contains(s))
		{
			Notes.Add(s);
		}
	}
}
