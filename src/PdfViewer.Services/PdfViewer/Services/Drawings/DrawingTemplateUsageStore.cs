using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using PdfViewer.Drawings;

namespace PdfViewer.Services.Drawings;

public sealed class DrawingTemplateUsageStore(string templateDirectory)
{
	public sealed record Entry(string PaperId, string Orientation, string TemplateId, DateTimeOffset LastUsedAt);

	public string FilePath { get; } = Path.Combine(Path.GetFullPath(templateDirectory), "RecentUsage", "recent.json");

	public IReadOnlyList<Entry> Read()
	{
		if (!File.Exists(FilePath))
		{
			return Array.Empty<Entry>();
		}
		try
		{
			if (new FileInfo(FilePath).Length > 262144)
			{
				return Array.Empty<Entry>();
			}
			return (from e in (JsonSerializer.Deserialize<Entry[]>(File.ReadAllBytes(FilePath), DrawingTemplateStore.JsonOptions) ?? Array.Empty<Entry>()).Where(entry =>
				entry is { PaperId.Length: > 0 and <= 120, Orientation: "Landscape" or "Portrait" } &&
				Guid.TryParseExact(entry.TemplateId, "N", out _))
				orderby e.LastUsedAt descending
				select e).Take(512).ToArray();
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is NotSupportedException))
		{
			return Array.Empty<Entry>();
		}
	}

	public void Remember(IEnumerable<DrawingFolderRow> rows)
	{
		DrawingFolderRow[] array = rows.Where((DrawingFolderRow r) => r.PageCount == 1 && r.Template != null).ToArray();
		if (array.Length == 0)
		{
			return;
		}
		string? directoryName = Path.GetDirectoryName(FilePath);
		Directory.CreateDirectory(directoryName);
		using (new FileStream(Path.Combine(directoryName, ".write.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
		{
			List<Entry> list = Read().ToList();
			DrawingFolderRow[] array2 = array;
			foreach (DrawingFolderRow row in array2)
			{
				list.RemoveAll((Entry e) => e.PaperId.Equals(row.PaperId, StringComparison.OrdinalIgnoreCase) && e.Orientation == row.Orientation);
				list.Insert(0, new Entry(row.PaperId, row.Orientation, row.Template.Id, DateTimeOffset.UtcNow));
			}
			AtomicFile.Write(FilePath, JsonSerializer.SerializeToUtf8Bytes(list.Take(512).ToArray(), DrawingTemplateStore.JsonOptions));
		}
	}
}
