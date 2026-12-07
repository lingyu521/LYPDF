using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace PdfViewer.Services.App;

public sealed class TextLinkIgnoreStore
{
	private readonly string _path;
	private readonly string _mutexName;

	public TextLinkIgnoreStore(string pdfPath, string? directory = null)
	{
		string id = Hash(Path.GetFullPath(pdfPath).ToUpperInvariant());
		directory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
			"LYPDF", "IgnoredTextLinks");
		_path = Path.Combine(directory, id + ".json");
		_mutexName = @"Local\LYPDF.TextLinks." + Hash(Path.GetFullPath(_path).ToUpperInvariant());
	}

	public static string Key(PdfLinkAnnotation link) =>
		Hash(FormattableString.Invariant($"{link.Page}:{link.Area.X:F3}:{link.Area.Y:F3}:{link.Area.Width:F3}:{link.Area.Height:F3}:{link.Target.Address}"));

	public HashSet<string> Load()
	{
		try
		{
			using var input = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
			return JsonSerializer.Deserialize<HashSet<string>>(input) ?? new();
		}
		catch (FileNotFoundException)
		{
			return new();
		}
		catch (DirectoryNotFoundException)
		{
			return new();
		}
	}

	public HashSet<string> Update(IReadOnlyCollection<string> keys, bool ignore)
	{
		using var mutex = new Mutex(false, _mutexName);
		bool ownsLock = false;
		try
		{
			try { ownsLock = mutex.WaitOne(TimeSpan.FromSeconds(5)); }
			catch (AbandonedMutexException) { ownsLock = true; }
			if (!ownsLock)
			{
				throw new IOException("The text link preferences are in use.");
			}
			var ignored = Load();
			if (ignore)
			{
				ignored.UnionWith(keys);
			}
			else
			{
				ignored.ExceptWith(keys);
			}
			Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
			AtomicFile.Write(_path, JsonSerializer.SerializeToUtf8Bytes(ignored.Order(StringComparer.Ordinal)));
			return ignored;
		}
		finally
		{
			if (ownsLock)
			{
				mutex.ReleaseMutex();
			}
		}
	}

	private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
