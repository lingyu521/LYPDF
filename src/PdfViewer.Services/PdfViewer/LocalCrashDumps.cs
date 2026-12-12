using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace PdfViewer;

public static class LocalCrashDumps
{
	public sealed record Candidate(string FilePath, DateTimeOffset Modified);

	private const long MaxBytes = 32L * 1024 * 1024;
	private const ulong LargeMemoryFlags = 0x00000002 | 0x00000200 | 0x00008000 | 0x00010000;
	private static readonly string[] ExecutableNames = { "LYPDF.Cad.Worker.exe.", "LYPDF.WinUI.exe." };

	public static Candidate? Latest()
	{
		string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CrashDumps");
		if (!Directory.Exists(folder)) return null;
		FileInfo[] files;
		try { files = new DirectoryInfo(folder).GetFiles("*.dmp"); }
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
		foreach (FileInfo file in files.Where(file => KnownName(file.Name))
			.OrderByDescending(file => file.LastWriteTimeUtc).Take(15))
		{
			try
			{
				using FileStream input = File.Open(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
				CheckHeader(input);
				return new Candidate(file.FullName, file.LastWriteTimeUtc);
			}
			catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
		}
		return null;
	}

	public static void CopyNew(string source, string target)
	{
		target = Path.GetFullPath(target);
		if (!KnownName(Path.GetFileName(source)) || !Path.GetExtension(target).Equals(".dmp", StringComparison.OrdinalIgnoreCase)
			|| target[Path.GetPathRoot(target)!.Length..].Contains(':'))
			throw new ArgumentException("Invalid LYPDF crash dump path.");
		using FileStream input = File.Open(source, FileMode.Open, FileAccess.Read, FileShare.Read);
		CheckHeader(input);
		input.Position = 0;
		AtomicFile.WriteNew(target, output => input.CopyTo(output));
	}

	private static bool KnownName(string name)
	{
		if (!name.EndsWith(".dmp", StringComparison.OrdinalIgnoreCase)) return false;
		foreach (string executable in ExecutableNames)
		{
			if (name.Length > executable.Length + 4 && name.StartsWith(executable, StringComparison.OrdinalIgnoreCase)
				&& int.TryParse(name.AsSpan(executable.Length, name.Length - executable.Length - 4), out int pid)
				&& pid > 0) return true;
		}
		return false;
	}

	private static void CheckHeader(FileStream input)
	{
		if (input.Length < 32 || input.Length > MaxBytes) throw new InvalidDataException("Crash dump size is invalid.");
		Span<byte> header = stackalloc byte[32];
		input.ReadExactly(header);
		uint streams = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
		uint directory = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
		ulong flags = BinaryPrimitives.ReadUInt64LittleEndian(header[24..]);
		if (!header[..4].SequenceEqual("MDMP"u8) || streams is 0 or > 512 || directory < 32
			|| directory + 12L * streams > input.Length || (flags & LargeMemoryFlags) != 0)
			throw new InvalidDataException("Only a small Windows minidump is supported.");

		input.Position = directory;
		Span<byte> entry = stackalloc byte[12];
		for (int i = 0; i < streams; i++)
		{
			input.ReadExactly(entry);
			uint type = BinaryPrimitives.ReadUInt32LittleEndian(entry);
			uint bytes = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
			uint location = BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]);
			if (type == 9 || location + (long)bytes > input.Length)
				throw new InvalidDataException("Large or invalid memory stream.");
		}
	}
}
