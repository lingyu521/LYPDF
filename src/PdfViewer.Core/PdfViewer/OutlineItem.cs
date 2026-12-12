using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace PdfViewer;

public class OutlineItem
{
	[JsonIgnore]
	public string Id { get; set; } = Guid.NewGuid().ToString("N");

	public string Title { get; set; } = "";

	public int Page { get; set; } = -1;

	public bool IsOpen { get; set; } = true;

	public int StyleFlags { get; set; }

	public float[]? Color { get; set; }

	public string ActionType { get; set; } = "";

	public BookmarkDestination? Destination { get; set; }

	public BookmarkObjectPayload? Payload { get; set; }

	[JsonIgnore]
	public BookmarkRootPayload? RootPayload { get; set; }

	public List<OutlineItem> Children { get; set; } = new List<OutlineItem>();

	public OutlineItem Clone()
	{
		return new OutlineItem
		{
			Id = Id,
			Title = Title,
			Page = Page,
			IsOpen = IsOpen,
			StyleFlags = StyleFlags,
			Color = ((Color == null) ? null : ((float[])Color.Clone())),
			ActionType = ActionType,
			Destination = Destination?.Clone(),
			Payload = Payload?.Clone(),
			RootPayload = RootPayload,
			Children = Children.ConvertAll((OutlineItem x) => x.Clone())
		};
	}
}
