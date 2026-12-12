using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using PdfViewer.Drawings;

namespace PdfViewer.Services.Drawings;

public sealed partial class DrawingTemplateStore
{
	public sealed record Catalog(IReadOnlyList<DrawingInfoTemplate> Templates, IReadOnlyList<string> UnreadableFiles)
	{
		public IReadOnlyList<Scheme> Schemes { get; init; } = [];
	}

	public enum LayoutState { Ready, Undefined, StampOnly, Unsupported }

	public sealed record Layout(string Id, string Name, DrawingTemplatePaper? Paper, string Orientation,
		LayoutState State, DrawingInfoTemplate? Template, double ToleranceMm = 2)
	{
		public bool SupportsRecognitionEditing { get; init; }
	}

	public sealed record Scheme(string Id, string Name, int Revision, bool Shared, IReadOnlyList<Layout> Layouts);

	public const int MaximumTemplates = 100;

	public static JsonSerializerOptions JsonOptions { get; } = new JsonSerializerOptions(JsonSerializerDefaults.Web)
	{
		WriteIndented = true,
		IncludeFields = true,
		UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
		MaxDepth = 24
	};

	public string DirectoryPath { get; }

	public DrawingTemplateStore(string? directory = null)
	{
		DirectoryPath = Path.GetFullPath(directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LYPDF", "DrawingTemplates"));
	}

	private string FileName(string id)
	{
		if (!Guid.TryParseExact(id, "N", out var _))
		{
			throw new InvalidDataException("Invalid drawing template ID.");
		}
		return Path.Combine(DirectoryPath, id + ".json");
	}

	public Catalog ReadCatalog()
	{
		if (!Directory.Exists(DirectoryPath))
		{
			return new Catalog(Array.Empty<DrawingInfoTemplate>(), Array.Empty<string>());
		}
		string[] array = Directory.EnumerateFiles(DirectoryPath, "*.json").Take(101).ToArray();
		if (array.Length > 100)
		{
			throw new InvalidDataException("Drawing template store exceeds its limit.");
		}
		List<DrawingInfoTemplate> list = new List<DrawingInfoTemplate>();
		List<string> list2 = new List<string>();
		string[] array2 = array;
		foreach (string text in array2)
		{
			try
			{
				DrawingInfoTemplate drawingInfoTemplate = ReadFile(text);
				if (Path.GetFileNameWithoutExtension(text) != drawingInfoTemplate.Id)
				{
					throw new InvalidDataException("Drawing template filename and ID do not match.");
				}
				list.Add(drawingInfoTemplate);
			}
			catch (Exception ex) when ((ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is JsonException || ex is ArgumentException || ex is NotSupportedException))
			{
				list2.Add(Path.GetFileName(text));
			}
		}
		var schemes = list.Select(template => new Scheme(template.Id, template.Name, template.Revision, false,
			[new Layout(template.Id, template.DefinitionPaper?.PaperId ?? "", template.DefinitionPaper,
				template.DefinitionPaper?.Orientation.ToLowerInvariant() ?? "any", LayoutState.Ready, template)])).ToList();
		foreach (var (_, asset) in SharedAssets(list2))
		{
			schemes.AddRange(asset.Entries.Select(entry => entry.Scheme));
			list.AddRange(asset.Projections);
		}
		return new Catalog(list.OrderBy(template => template.Name, StringComparer.CurrentCultureIgnoreCase).ToArray(), list2)
		{
			Schemes = schemes.OrderBy(scheme => scheme.Name, StringComparer.CurrentCultureIgnoreCase).ToArray()
		};
	}

	public IReadOnlyList<DrawingInfoTemplate> List()
	{
		return ReadCatalog().Templates;
	}

	public DrawingInfoTemplate Get(string id, int revision)
	{
		string path = FileName(id);
		DrawingInfoTemplate drawingInfoTemplate = File.Exists(path) ? ReadFile(path) : FindShared(id).Template
			?? throw new FileNotFoundException("Drawing template no longer exists.", path);
		if (drawingInfoTemplate.Id != id || drawingInfoTemplate.Revision != revision)
		{
			throw new InvalidDataException("Drawing template revision changed. Select the template again.");
		}
		return drawingInfoTemplate;
	}

	public static DrawingInfoTemplate ReadFile(string file) => Parse(ReadBytes(file));

	private static byte[] ReadBytes(string file)
	{
		using FileStream fileStream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
		long length = fileStream.Length;
		if ((length < 1 || length > MaximumFileBytes))
		{
			throw new InvalidDataException("Template file exceeds 1 MiB.");
		}
		byte[] array = new byte[(int)fileStream.Length];
		fileStream.ReadExactly(array);
		return array;
	}

	public static DrawingInfoTemplate Parse(byte[] bytes)
	{
		if (bytes.Length > MaximumFileBytes)
		{
			throw new InvalidDataException("Template file exceeds 1 MiB.");
		}
		using (JsonDocument jsonDocument = JsonDocument.Parse(bytes))
		{
			if (jsonDocument.RootElement.ValueKind != JsonValueKind.Object || !jsonDocument.RootElement.TryGetProperty("schemaVersion", out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var value2) || value2 != 4)
			{
				throw new InvalidDataException("Unsupported drawing template. Redefine the template using schema 4.");
			}
		}
		DrawingInfoTemplate? drawingInfoTemplate = JsonSerializer.Deserialize<DrawingInfoTemplate>(bytes, JsonOptions) ?? throw new InvalidDataException("Empty drawing template.");
		DrawingTemplateRules.Validate(drawingInfoTemplate);
		return drawingInfoTemplate;
	}

	public DrawingInfoTemplate Save(DrawingInfoTemplate value, int? expectedRevision = null)
	{
		value = value with
		{
			Name = (value.Name?.Trim() ?? "")
		};
		DrawingTemplateRules.Validate(value);
		Directory.CreateDirectory(DirectoryPath);
		using (OpenWriteLock())
		{
			if (value.SharedLayout != null)
				return SaveShared(value, expectedRevision);
			string text = FileName(value.Id);
			if (File.Exists(text))
			{
				DrawingInfoTemplate drawingInfoTemplate = ReadFile(text);
				if (expectedRevision != drawingInfoTemplate.Revision)
				{
					throw new IOException("Drawing template was changed by another window; reload it.");
				}
				if (!string.Equals(value.Name, drawingInfoTemplate.Name, StringComparison.Ordinal))
				{
					EnsureCapacity();
					value = value with
					{
						Id = Guid.NewGuid().ToString("N"),
						Revision = 1
					};
					text = FileName(value.Id);
				}
				else
				{
					value = value with
					{
						Revision = checked(drawingInfoTemplate.Revision + 1)
					};
				}
			}
			else
			{
				if (expectedRevision.HasValue)
				{
					throw new IOException("Drawing template no longer exists.");
				}
				EnsureCapacity();
				value = value with
				{
					Revision = 1
				};
			}
			value = value with
			{
				UpdatedAt = DateTimeOffset.UtcNow
			};
			WriteStoredValue(text, value);
			return value;
		}
	}

	private static void WriteStoredValue(string path, DrawingInfoTemplate value)
	{
		AtomicFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions));
	}

	private void EnsureCapacity()
	{
		if (Directory.EnumerateFiles(DirectoryPath, "*.json").Take(100).Count() >= 100)
		{
			throw new IOException("At most 100 drawing templates can be saved.");
		}
	}

	public DrawingInfoTemplate Rename(DrawingInfoTemplate expected, string name)
	{
		DrawingTemplateRules.Validate(expected);
		if (!Directory.Exists(DirectoryPath))
		{
			throw new IOException("Drawing template no longer exists.");
		}
		using (OpenWriteLock())
		{
			DrawingInfoTemplate drawingInfoTemplate = Get(expected.Id, expected.Revision);
			if (DrawingTemplateRules.Fingerprint(drawingInfoTemplate) != DrawingTemplateRules.Fingerprint(expected))
			{
				throw new IOException("Drawing template was changed by another window; reload it.");
			}
			if (drawingInfoTemplate.SharedLayout != null)
				return SaveShared(expected, expected.Revision, name.Trim());
			DrawingInfoTemplate drawingInfoTemplate2 = drawingInfoTemplate with
			{
				Name = (name?.Trim() ?? ""),
				UpdatedAt = DateTimeOffset.UtcNow
			};
			DrawingTemplateRules.Validate(drawingInfoTemplate2);
			if (drawingInfoTemplate2.Name == drawingInfoTemplate.Name)
			{
				return drawingInfoTemplate;
			}
			WriteStoredValue(FileName(drawingInfoTemplate2.Id), drawingInfoTemplate2);
			return drawingInfoTemplate2;
		}
	}

	public DrawingInfoTemplate ImportCopy(byte[] bytes)
	{
		return Save(Parse(bytes) with
		{
			Id = Guid.NewGuid().ToString("N"),
			Revision = 1
		});
	}

	public void Delete(string id, int expectedRevision)
	{
		if (!Directory.Exists(DirectoryPath))
		{
			return;
		}
		using (OpenWriteLock())
		{
			if (Get(id, expectedRevision).SharedLayout != null)
				throw new InvalidDataException("Shared layouts belong to a complete exchange file and cannot be deleted individually.");
			File.Delete(FileName(id));
		}
	}
}
