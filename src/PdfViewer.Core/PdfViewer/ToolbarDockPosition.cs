namespace PdfViewer;

public sealed record ToolbarDockPosition(ToolbarDock Dock, int Row, int Order, string? PreviousId = null, string? NextId = null, string? PreviousBandId = null, string? NextBandId = null);
