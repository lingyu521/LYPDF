using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Text.Json;

namespace PdfViewer.Services.App;

public sealed class RegionColorHistory
{
	private sealed class HistoryDocument
	{
		public int Version { get; set; } = 1;

		public uint[]? Colors { get; set; }
	}

	public const int Capacity = 10;

	public const int MaxFileBytes = 4096;

	private static readonly object Sync = new object();

	private List<uint> _colors;

	private bool _unsaved;

	public static string DefaultFilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LYPDF", "region-color-history.json");

	public string FilePath { get; }

	public IReadOnlyList<uint> Colors
	{
		get
		{
			lock (Sync)
			{
				return Array.AsReadOnly(_colors.ToArray());
			}
		}
	}

	public RegionColorHistory(string? path = null)
	{
		FilePath = Path.GetFullPath(path ?? DefaultFilePath);
		lock (Sync)
		{
			_colors = (TryRead(out List<uint> colors) ? colors : new List<uint>());
		}
	}

	public void Remember(uint color)
	{
		lock (Sync)
		{
			if (!_unsaved && TryRead(out List<uint> colors))
			{
				_colors = colors;
			}
			color = Opaque(color);
			_colors.Remove(color);
			_colors.Insert(0, color);
			if (_colors.Count > 10)
			{
				_colors.RemoveRange(10, _colors.Count - 10);
			}
			_unsaved = true;
			Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
			AtomicFile.Write(FilePath, JsonSerializer.SerializeToUtf8Bytes(new HistoryDocument
			{
				Colors = _colors.ToArray()
			}));
			_unsaved = false;
		}
	}

	private bool TryRead(out List<uint> colors)
	{
		colors = new List<uint>();
		bool flag;
		try
		{
			using FileStream fileStream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
			long length = fileStream.Length;
			flag = ((length <= 0 || length > 4096));
			if (flag)
			{
				flag = false;
			}
			else
			{
				byte[] array = new byte[(int)fileStream.Length];
				fileStream.ReadExactly(array);
				if (fileStream.ReadByte() != -1)
				{
					flag = false;
				}
				else
				{
					HistoryDocument historyDocument = JsonSerializer.Deserialize<HistoryDocument>(array);
					if (historyDocument == null || historyDocument.Version != 1 || historyDocument.Colors == null)
					{
						flag = false;
					}
					else
					{
						colors = historyDocument.Colors.Select(Opaque).Distinct().Take(10)
							.ToList();
						flag = true;
					}
				}
			}
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is NotSupportedException || ex is SecurityException))
		{
			flag = false;
		}
		return flag;
	}

	private static uint Opaque(uint color)
	{
		return 0xFF000000u | (color & 0xFFFFFF);
	}
}
