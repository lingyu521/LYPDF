using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using PdfViewer.Drawings;

namespace PdfViewer.Services.Drawings;

public sealed class DrawingFolderSchemeStore
{
	public sealed record Catalog(IReadOnlyList<DrawingFolderScheme> Schemes, IReadOnlyList<string> UnreadableFiles);

	public string DirectoryPath { get; }

	public DrawingFolderSchemeStore(string? directory = null)
	{
		DirectoryPath = Path.GetFullPath(directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LYPDF", "DrawingFolderSchemes"));
	}

	public IReadOnlyList<DrawingFolderScheme> List()
	{
		return ReadCatalog().Schemes;
	}

	public Catalog ReadCatalog()
	{
		if (!Directory.Exists(DirectoryPath))
		{
			return new Catalog(Array.Empty<DrawingFolderScheme>(), Array.Empty<string>());
		}
		string[] array = Directory.EnumerateFiles(DirectoryPath, "*.json").Take(101).ToArray();
		if (array.Length > 100)
		{
			throw new InvalidDataException("At most 100 drawing schemes are supported.");
		}
		List<DrawingFolderScheme> list = new List<DrawingFolderScheme>();
		List<string> list2 = new List<string>();
		string[] array2 = array;
		foreach (string path in array2)
		{
			try
			{
				list.Add(Read(path));
			}
			catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is NotSupportedException || ex is ArgumentException))
			{
				list2.Add(Path.GetFileName(path));
			}
		}
		return new Catalog(list.OrderBy((DrawingFolderScheme s) => s.Name, StringComparer.CurrentCultureIgnoreCase).ToArray(), list2);
	}

	public DrawingFolderScheme Get(string id)
	{
		return Read(FileName(id));
	}

	public DrawingFolderScheme Save(DrawingFolderScheme value, int? expectedRevision = null)
	{
		Validate(value);
		Directory.CreateDirectory(DirectoryPath);
		using (new FileStream(Path.Combine(DirectoryPath, ".write.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
		{
			string path = FileName(value.Id);
			if (File.Exists(path))
			{
				DrawingFolderScheme drawingFolderScheme = Read(path);
				if (drawingFolderScheme.Revision != expectedRevision)
				{
					throw new IOException("Drawing scheme changed; reload before saving.");
				}
				value = value with
				{
					Revision = checked(drawingFolderScheme.Revision + 1)
				};
			}
			else
			{
				if (expectedRevision.HasValue)
				{
					throw new IOException("Drawing scheme was deleted.");
				}
				if (Directory.EnumerateFiles(DirectoryPath, "*.json").Take(100).Count() >= 100)
				{
					throw new IOException("At most 100 drawing schemes are supported.");
				}
				value = value with
				{
					Revision = 1
				};
			}
			AtomicFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(value, DrawingTemplateStore.JsonOptions));
			return value;
		}
	}

	public void Delete(string id, int expectedRevision)
	{
		if (!Directory.Exists(DirectoryPath))
		{
			return;
		}
		using (new FileStream(Path.Combine(DirectoryPath, ".write.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
		{
			string path = FileName(id);
			if (Read(path).Revision != expectedRevision)
			{
				throw new IOException("Drawing scheme changed.");
			}
			File.Delete(path);
		}
	}

	private string FileName(string id)
	{
		if (!Guid.TryParseExact(id, "N", out var _))
		{
			throw new InvalidDataException("Invalid drawing scheme ID.");
		}
		return Path.Combine(DirectoryPath, id + ".json");
	}

	private static DrawingFolderScheme Read(string path)
	{
		if (new FileInfo(path).Length > 1048576)
		{
			throw new InvalidDataException("Drawing scheme exceeds 1 MiB.");
		}
		DrawingFolderScheme drawingFolderScheme = JsonSerializer.Deserialize<DrawingFolderScheme>(File.ReadAllBytes(path), DrawingTemplateStore.JsonOptions) ?? throw new InvalidDataException("Empty drawing scheme.");
		Validate(drawingFolderScheme);
		if (Path.GetFileNameWithoutExtension(path) != drawingFolderScheme.Id)
		{
			throw new InvalidDataException("Drawing scheme file identity mismatch.");
		}
		return drawingFolderScheme;
	}

	public static void Validate(DrawingFolderScheme value)
	{
		if (value.SchemaVersion != 1 || !Guid.TryParseExact(value.Id, "N", out var _) || value.Revision < 1 || string.IsNullOrWhiteSpace(value.Name) || value.Name.Length > 120 || value.Rules == null || value.Rules.Count > 200 || !double.IsFinite(value.ToleranceMm) || value.ToleranceMm < 0.0 || value.ToleranceMm > 10.0)
		{
			throw new InvalidDataException("Invalid drawing scheme.");
		}
		DrawingFolderTemplateReference defaultTemplate = value.DefaultTemplate;
		if ((object)defaultTemplate != null && !ValidRef(defaultTemplate))
		{
			throw new InvalidDataException("Invalid default template reference.");
		}
		HashSet<string> hashSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (DrawingFolderSchemeRule rule in value.Rules)
		{
			bool flag = rule == null || string.IsNullOrWhiteSpace(rule.PaperId) || rule.PaperId.Length > 120;
			if (!flag)
			{
				bool flag2;
				switch (rule.Orientation)
				{
				case null:
				case "Portrait":
				case "Landscape":
					flag2 = true;
					break;
				default:
					flag2 = false;
					break;
				}
				flag = !flag2;
			}
			if (flag || !ValidRef(rule.Template) || !hashSet.Add(rule.PaperId + ":" + rule.Orientation + ":" + rule.Family))
			{
				throw new InvalidDataException("Conflicting or invalid drawing scheme rules.");
			}
		}
		static bool ValidRef(DrawingFolderTemplateReference? t)
		{
			if (t != null && Guid.TryParseExact(t.Id, "N", out var _))
			{
				return t.Revision > 0;
			}
			return false;
		}
	}
}
