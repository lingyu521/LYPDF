namespace PdfViewer;

public sealed class ToolbarPlacement
{
	public string Id { get; set; } = "";

	public bool Visible { get; set; } = true;

	public ToolbarDock Dock { get; set; }

	public ToolbarDock LastDock { get; set; }

	public int Order { get; set; }

	public int Row { get; set; }

	public double X { get; set; } = 80.0;

	public double Y { get; set; } = 80.0;

	public bool FloatVertical { get; set; }

	public ToolbarDockPosition? LastPosition { get; set; }
}
