using System;
using System.IO;
using System.Threading;

namespace PdfViewer;

public static class AtomicFile
{
	public static void Write(string path, byte[] bytes)
	{
		Write(path, (Stream stream) =>
		{
			stream.Write(bytes);
		});
	}

	public static void Write(string path, Action<Stream> write) => Write(path, write, overwrite: true);

	public static void WriteNew(string path, byte[] bytes) => WriteNew(path, stream => stream.Write(bytes));

	public static void WriteNew(string path, Action<Stream> write) => Write(path, write, overwrite: false);

	private static void Write(string path, Action<Stream> write, bool overwrite)
	{
		string fullPath = Path.GetFullPath(path);
		string text = fullPath + "." + Guid.NewGuid().ToString("N") + ".lypdf-tmp";
		try
		{
			using (FileStream fileStream = new FileStream(text, FileMode.CreateNew, FileAccess.Write, FileShare.None))
			{
				write(fileStream);
				fileStream.Flush(flushToDisk: true);
			}
			int num = 0;
			while (true)
			{
				try
				{
					File.Move(text, fullPath, overwrite);
					break;
				}
				catch (IOException) when (num < 3 && (overwrite || !File.Exists(fullPath)))
				{
					Thread.Sleep(50 * (num + 1));
				}
				catch (UnauthorizedAccessException) when (num < 3)
				{
					Thread.Sleep(50 * (num + 1));
				}
				num++;
			}
		}
		finally
		{
			if (File.Exists(text))
			{
				File.Delete(text);
			}
		}
	}
}
