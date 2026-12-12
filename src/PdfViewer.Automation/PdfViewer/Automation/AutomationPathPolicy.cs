using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace PdfViewer.Automation;

public sealed class AutomationPathPolicy
{
	private sealed class PinnedFileStream : FileStream
	{
		private List<SafeFileHandle>? _pins;

		public PinnedFileStream(string path, FileMode mode, FileAccess access, FileShare share, List<SafeFileHandle> pins)
			: base(path, mode, access, share)
		{
			_pins = pins;
		}

		internal PinnedFileStream(SafeFileHandle handle, List<SafeFileHandle> pins) : base(handle, FileAccess.Write)
		{
			_pins = pins;
		}

		protected override void Dispose(bool disposing)
		{
			try
			{
				base.Dispose(disposing);
			}
			finally
			{
				if (disposing)
				{
					List<SafeFileHandle> list = Interlocked.Exchange(ref _pins, null);
					if (list != null)
					{
						foreach (SafeFileHandle item in list)
						{
							item.Dispose();
						}
					}
				}
			}
		}

		public override async ValueTask DisposeAsync()
		{
			try
			{
				await base.DisposeAsync().ConfigureAwait(continueOnCapturedContext: false);
			}
			finally
			{
				List<SafeFileHandle> list = Interlocked.Exchange(ref _pins, null);
				if (list != null)
				{
					foreach (SafeFileHandle item in list)
					{
						item.Dispose();
					}
				}
			}
		}
	}

	private sealed class DirectoryLease(List<SafeFileHandle> pins) : IDisposable
	{
		private List<SafeFileHandle>? _pins = pins;

		public void Dispose()
		{
			List<SafeFileHandle> list = Interlocked.Exchange(ref _pins, null);
			if (list == null)
			{
				return;
			}
			foreach (SafeFileHandle item in list)
			{
				item.Dispose();
			}
		}
	}

	private struct FileInformation
	{
		public uint Attributes;

		public FILETIME CreationTime;

		public FILETIME AccessTime;

		public FILETIME WriteTime;

		public uint VolumeSerialNumber;

		public uint FileSizeHigh;

		public uint FileSizeLow;

		public uint NumberOfLinks;

		public uint FileIndexHigh;

		public uint FileIndexLow;
	}

	private readonly AutomationGrant _grant;

	private readonly string[] _inputRoots;

	private readonly string[] _outputRoots;

	private static StringComparison Comparison
	{
		get
		{
			if (!OperatingSystem.IsWindows())
			{
				return StringComparison.Ordinal;
			}
			return StringComparison.OrdinalIgnoreCase;
		}
	}

	public AutomationPathPolicy(AutomationGrant grant)
	{
		_grant = grant;
		_inputRoots = grant.WorkspaceRoots.Select(ValidateRoot).ToArray();
		_outputRoots = grant.OutputRoots.Select(ValidateRoot).ToArray();
	}

	public string ResolveInputFile(string path)
	{
		_grant.RequireEnabled();
		string text = ValidatePath(path);
		RequireContained(text, _inputRoots);
		RejectReparsePoints(text);
		if (!File.Exists(text))
		{
			throw new AutomationException("FILE_NOT_FOUND", "授权范围内的输入文件不存在。");
		}
		return text;
	}

	public string ResolveInputDirectory(string path)
	{
		_grant.RequireEnabled();
		string text = ValidatePath(path);
		RequireContained(text, _inputRoots);
		RejectReparsePoints(text);
		if (!Directory.Exists(text))
		{
			throw new AutomationException("DIRECTORY_NOT_FOUND", "授权范围内的输入目录不存在。");
		}
		return text;
	}

	public IDisposable PinInputDirectory(string path)
	{
		string directory = ResolveInputDirectory(path);
		return PinCheckedDirectory(directory, _inputRoots, () => ResolveInputDirectory(directory));
	}

	public string ResolveOutputDirectory(string path)
	{
		_grant.RequireEnabled();
		if (!_grant.AllowCreateOutputs)
		{
			throw new AutomationException("OUTPUT_NOT_AUTHORIZED", "尚未授权创建输出文件。");
		}
		string directory = Path.TrimEndingDirectorySeparator(ValidatePath(path));
		RequireContained(directory, _outputRoots);
		RejectReparsePoints(directory);
		if (File.Exists(directory))
		{
			throw new AutomationException("OUTPUT_EXISTS", "输出目录的位置已被文件占用。");
		}
		return directory;
	}

	public IDisposable PinOutputDirectoryTree(string path)
	{
		string directory = ResolveOutputDirectory(path);
		string existing = directory;
		while (!Directory.Exists(existing))
		{
			existing = Path.GetDirectoryName(existing)
				?? throw new AutomationException("DIRECTORY_NOT_FOUND", "输出目录缺少已授权的上级目录。");
		}
		RequireContained(existing, _outputRoots);
		return PinCheckedDirectory(existing, _outputRoots, () => ResolveOutputDirectory(directory));
	}

	private static IDisposable PinCheckedDirectory(string directory, string[] roots, Action validate)
	{
		var pins = PinDirectoryChain(directory);
		var lease = new DirectoryLease(pins);
		try
		{
			validate();
			if (OperatingSystem.IsWindows())
				VerifyFinalPath(pins[0], pins[^1], directory, roots);
			return lease;
		}
		catch
		{
			lease.Dispose();
			throw;
		}
	}

	public FileStream OpenInputFile(string path)
	{
		string text = ResolveInputFile(path);
		List<SafeFileHandle> list = PinParentDirectories(text);
		FileStream fileStream = null;
		try
		{
			ResolveInputFile(text);
			fileStream = new PinnedFileStream(text, FileMode.Open, FileAccess.Read, FileShare.Read, list);
			if (OperatingSystem.IsWindows())
			{
				VerifyFinalPath(fileStream.SafeFileHandle, list[^1], text, _inputRoots);
				RejectHardLinks(fileStream.SafeFileHandle);
			}
			return fileStream;
		}
		catch
		{
			fileStream?.Dispose();
			foreach (SafeFileHandle item in list)
			{
				item.Dispose();
			}
			throw;
		}
	}

	public string ResolveOutputFile(string path)
	{
		_grant.RequireEnabled();
		if (!_grant.AllowCreateOutputs)
		{
			throw new AutomationException("OUTPUT_NOT_AUTHORIZED", "尚未授权创建输出文件。");
		}
		string text = ValidatePath(path);
		RequireContained(text, _outputRoots);
		RejectReparsePoints(text);
		if (!Directory.Exists(Path.GetDirectoryName(text)))
		{
			throw new AutomationException("DIRECTORY_NOT_FOUND", "请先创建并授权输出目录。");
		}
		if (File.Exists(text) || Directory.Exists(text))
		{
			throw new AutomationException("OUTPUT_EXISTS", "输出目标已经存在；智能体不会覆盖现有文件。");
		}
		return text;
	}

	public IDisposable PinOutputDirectory(string destinationPath)
	{
		string text = ResolveOutputFile(destinationPath);
		List<SafeFileHandle> list = PinParentDirectories(text);
		try
		{
			ResolveOutputFile(text);
			if (OperatingSystem.IsWindows())
				VerifyFinalPath(list[0], list[^1], Path.GetDirectoryName(text)!, _outputRoots);
			return new DirectoryLease(list);
		}
		catch
		{
			foreach (SafeFileHandle item in list)
			{
				item.Dispose();
			}
			throw;
		}
	}

	public FileStream CreateOutputFile(string path)
	{
		string text = ResolveOutputFile(path);
		List<SafeFileHandle> list = PinParentDirectories(text);
		FileStream fileStream = null;
		try
		{
			ResolveOutputFile(text);
			if (!OperatingSystem.IsWindows())
				return new PinnedFileStream(text, FileMode.CreateNew, FileAccess.Write, FileShare.None, list);

			// Refuse before creating anything if the pinned parent cannot be verified.
			VerifyFinalPath(list[0], list[^1], Path.GetDirectoryName(text)!, _outputRoots);
			const uint writeAndDelete = 0x40000000 | 0x00010000;
			SafeFileHandle created = CreateFile(text, writeAndDelete, 0, IntPtr.Zero, 1, 0x00200000, IntPtr.Zero);
			if (created.IsInvalid)
			{
				int error = Marshal.GetLastWin32Error();
				created.Dispose();
				if (error is 80 or 183)
					throw new AutomationException("OUTPUT_EXISTS", "输出目标已经存在；智能体不会覆盖现有文件。");
				throw new AutomationException("OUTPUT_CREATE_FAILED", "不能在授权目录新建文件，请检查写入和清理权限。", new Win32Exception(error));
			}
			try
			{
				VerifyFinalPath(created, list[^1], text, _outputRoots);
				RejectHardLinks(created);
				fileStream = new PinnedFileStream(created, list);
			}
			catch (Exception failure)
			{
				// The exclusive CREATE_NEW handle is the only file this operation owns.
				// Never delete a pathname after closing it: a different file could have appeared.
				byte delete = 1;
				if (!SetFileInformationByHandle(created, 4, ref delete, 1))
					failure.Data["CleanupWin32Error"] = Marshal.GetLastWin32Error();
				created.Dispose();
				throw;
			}
			return fileStream;
		}
		catch
		{
			fileStream?.Dispose();
			foreach (SafeFileHandle item in list)
			{
				item.Dispose();
			}
			throw;
		}
	}

	public string CommitNewOutput(string stagedPath, string destinationPath)
	{
		string text = ResolveOutputFile(destinationPath);
		string text2 = ValidatePath(stagedPath);
		RequireContained(text2, _outputRoots);
		RejectReparsePoints(text2);
		if (!File.Exists(text2))
		{
			throw new AutomationException("FILE_NOT_FOUND", "暂存输出不存在。");
		}
		List<SafeFileHandle> list = PinParentDirectories(text);
		try
		{
			if (OperatingSystem.IsWindows())
				VerifyFinalPath(list[0], list[^1], Path.GetDirectoryName(text)!, _outputRoots);
			list.AddRange(PinParentDirectories(text2));
			ResolveOutputFile(text);
			RejectReparsePoints(text2);
			if (OperatingSystem.IsWindows())
			{
				// Keep the source identity locked through the rename. Moving by name after
				// closing the checked handle would allow a different file to be committed.
				const uint readAndDelete = 0x80000000 | 0x00010000;
				using SafeFileHandle handle = CreateFile(text2, readAndDelete, 1, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
				if (handle.IsInvalid)
					throw CommitError(Marshal.GetLastWin32Error());
				VerifyFinalPath(handle, list[^1], text2, _outputRoots);
				RejectHardLinks(handle);
				RenameWithoutOverwrite(handle, text);
			}
			else
			{
				File.Move(text2, text, overwrite: false);
			}
			return text;
		}
		catch (IOException) when (File.Exists(text) || Directory.Exists(text))
		{
			throw new AutomationException("OUTPUT_EXISTS", "提交时输出目标已经存在，已停止而未覆盖。");
		}
		finally
		{
			foreach (SafeFileHandle item in list)
			{
				item.Dispose();
			}
		}
	}

	private static void RenameWithoutOverwrite(SafeFileHandle handle, string destination)
	{
		// FILE_RENAME_INFO with ReplaceIfExists = FALSE and RootDirectory = NULL.
		// The length is in bytes and excludes the trailing UTF-16 null.
		const int fileRenameInfo = 3;
		int lengthOffset = 2 * IntPtr.Size;
		int nameOffset = lengthOffset + sizeof(int);
		int nameLength = Encoding.Unicode.GetByteCount(destination);
		byte[] info = new byte[nameOffset + nameLength + sizeof(char)];
		BinaryPrimitives.WriteInt32LittleEndian(info.AsSpan(lengthOffset), nameLength);
		Encoding.Unicode.GetBytes(destination, info.AsSpan(nameOffset));
		if (!SetFileInformationByHandle(handle, fileRenameInfo, info, (uint)info.Length))
			throw CommitError(Marshal.GetLastWin32Error());
	}

	private static AutomationException CommitError(int error) => error switch
	{
		80 or 183 => new AutomationException("OUTPUT_EXISTS", "提交时输出目标已经存在，已停止而未覆盖。"),
		5 => new AutomationException("OUTPUT_COMMIT_DENIED", "系统拒绝按文件身份提交输出，请检查目录改名权限并确认目标文件状态。", new Win32Exception(error)),
		32 or 33 => new AutomationException("PATH_BUSY", "暂存输出或目标文件正在使用，无法提交。", new Win32Exception(error)),
		_ => new AutomationException("OUTPUT_COMMIT_FAILED", "未能按文件身份提交输出，请检查目标状态。", new Win32Exception(error))
	};

	public static string ValidateRoot(string path)
	{
		string text = ValidatePath(path);
		RejectReparsePoints(text);
		if (!Directory.Exists(text))
		{
			throw new AutomationException("INVALID_ROOT", "授权目录必须是已存在的本地目录。");
		}
		return Path.TrimEndingDirectorySeparator(text);
	}

	public static string ValidatePath(string path)
	{
		if (string.IsNullOrWhiteSpace(path) || path.Length > 32700 || path.IndexOf('\0') >= 0)
		{
			throw new AutomationException("INVALID_PATH", "路径为空或格式无效。");
		}
		if ((path.Length >= 2 && path[0] is '\\' or '/' && path[1] is '\\' or '/') ||
			path.StartsWith("\\??\\", StringComparison.Ordinal) || path.Contains("://", StringComparison.Ordinal))
		{
			throw new AutomationException("PATH_NOT_LOCAL", "仅允许明确授权的本地文件路径。");
		}
		if (!Path.IsPathFullyQualified(path))
		{
			throw new AutomationException("INVALID_PATH", "必须使用本地绝对路径。");
		}
		string[] array = path.Split(new char[2] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
		foreach (string text in array)
		{
			if ((text == "." || text == ".."))
			{
				throw new AutomationException("PATH_TRAVERSAL", "路径不能包含 . 或 ..。");
			}
			if (text.EndsWith(' ') || text.EndsWith('.'))
			{
				throw new AutomationException("INVALID_PATH", "路径段不能以空格或句点结尾。");
			}
			string text2 = text.Split('.')[0];
			if (!text2.Equals("CON", StringComparison.OrdinalIgnoreCase) && !text2.Equals("PRN", StringComparison.OrdinalIgnoreCase) && !text2.Equals("AUX", StringComparison.OrdinalIgnoreCase) && !text2.Equals("NUL", StringComparison.OrdinalIgnoreCase))
			{
				if (text2.Length != 4 || (!text2.StartsWith("COM", StringComparison.OrdinalIgnoreCase) && !text2.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)))
				{
					continue;
				}
				char c = text2[3];
				if (c < '1' || c > '9')
				{
					continue;
				}
			}
			throw new AutomationException("INVALID_PATH", "不允许 Windows 设备文件名。");
		}
		for (int j = 0; j < path.Length; j++)
		{
			if (path[j] == ':' && (j != 1 || !char.IsAsciiLetter(path[0])))
			{
				throw new AutomationException("INVALID_PATH", "不允许备用数据流或非文件路径。");
			}
		}
		try
		{
			return Path.GetFullPath(path);
		}
		catch (Exception ex) when ((ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException))
		{
			throw new AutomationException("INVALID_PATH", "路径格式无效。", ex);
		}
	}

	private static void RequireContained(string full, IEnumerable<string> roots)
	{
		if (!roots.Any((string root) => full.Equals(root, Comparison) || full.StartsWith(Path.EndsInDirectorySeparator(root) ? root : (root + Path.DirectorySeparatorChar), Comparison)))
		{
			throw new AutomationException("PATH_NOT_AUTHORIZED", "路径不在已授权目录内。");
		}
	}

	private static void RejectReparsePoints(string full)
	{
		string text = full;
		while (!string.IsNullOrEmpty(text))
		{
			try
			{
				if ((File.GetAttributes(text) & FileAttributes.ReparsePoint) != 0)
				{
					throw new AutomationException("REPARSE_POINT_DENIED", "授权路径不能经过符号链接或重解析点。");
				}
			}
			catch (FileNotFoundException)
			{
			}
			catch (DirectoryNotFoundException)
			{
			}
			if (!(text == Path.GetPathRoot(text)))
			{
				text = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(text));
				continue;
			}
			break;
		}
	}

	private static List<SafeFileHandle> PinParentDirectories(string filePath) =>
		PinDirectoryChain(Path.GetDirectoryName(filePath));

	private static List<SafeFileHandle> PinDirectoryChain(string? directoryName)
	{
		List<SafeFileHandle> list = new List<SafeFileHandle>();
		if (!OperatingSystem.IsWindows())
		{
			return list;
		}
		try
		{
			while (!string.IsNullOrEmpty(directoryName))
			{
				SafeFileHandle safeFileHandle = CreateFile(directoryName, 128u, 3u, IntPtr.Zero, 3u, 33554432u, IntPtr.Zero);
				if (safeFileHandle.IsInvalid)
				{
					int error = Marshal.GetLastWin32Error();
					safeFileHandle.Dispose();
					if (error == 5)
						throw new AutomationException("PATH_ACCESS_DENIED", "系统拒绝读取目录属性，请检查本地目录权限。", new Win32Exception(error));
					throw new AutomationException("PATH_BUSY", "无法固定文件目录，请稍后重试。", new Win32Exception(error));
				}
				list.Add(safeFileHandle);
				if (directoryName == Path.GetPathRoot(directoryName))
				{
					break;
				}
				directoryName = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(directoryName));
			}
			return list;
		}
		catch
		{
			foreach (SafeFileHandle item in list)
			{
				item.Dispose();
			}
			throw;
		}
	}

	// Both names are FILE_NAME_NORMALIZED. Only the volume prefix differs.
	// Do not substitute FILE_NAME_OPENED or a string-only check for a handle query.
	private static void VerifyFinalPath(SafeFileHandle handle, SafeFileHandle driveRoot, string expected, string[] roots)
	{
		const uint volumeNameDos = 0;
		const uint volumeNameNt = 2;
		string finalPath;
		try
		{
			finalPath = GetFinalPath(handle, volumeNameDos);
		}
		catch (AutomationException ex) when (ex.Code == "PATH_ACCESS_DENIED")
		{
			// On a restricted local drive Windows may deny DOS volume-name conversion
			// even when both normalized handle queries and volume identities are available.
			string drive = Path.GetPathRoot(expected)!;
			if (drive.Length != 3 || !char.IsAsciiLetter(drive[0]) || drive[1] != ':' ||
				new DriveInfo(drive).DriveType is not (DriveType.Fixed or DriveType.Removable) ||
				!GetFileInformationByHandle(driveRoot, out var rootInfo) ||
				!GetFileInformationByHandle(handle, out var fileInfo) ||
				rootInfo.VolumeSerialNumber != fileInfo.VolumeSerialNumber)
				throw;

			string rootName = GetFinalPath(driveRoot, volumeNameNt);
			string targetName = GetFinalPath(handle, volumeNameNt);
			if (!rootName.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase) ||
				!rootName.EndsWith('\\') || !targetName.StartsWith(rootName, StringComparison.OrdinalIgnoreCase))
				throw;
			finalPath = drive + targetName[rootName.Length..];
			if (!finalPath.Equals(Path.TrimEndingDirectorySeparator(expected), Comparison))
				throw new AutomationException("PATH_NOT_AUTHORIZED", "文件的最终位置与已授权路径不一致。");
		}
		RequireContained(finalPath, roots);
	}

	private static string GetFinalPath(SafeFileHandle handle, uint volumeFormat)
	{
		var buffer = new StringBuilder(32768);
		uint length = GetFinalPathNameByHandle(handle, buffer, buffer.Capacity, volumeFormat);
		if (length == 0 || length >= buffer.Capacity)
		{
			int error = Marshal.GetLastWin32Error();
			if (length == 0 && error == 5)
				throw new AutomationException("PATH_ACCESS_DENIED", "系统拒绝核验最终路径，请选择可访问的本地授权目录。", new Win32Exception(error));
			throw new AutomationException("INVALID_PATH", "无法核验文件的最终位置。", new Win32Exception(error));
		}
		string path = buffer.ToString();
		return volumeFormat == 0 && path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
	}

	[DllImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass, ref byte value, uint size);

	[DllImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass, byte[] value, uint size);

	private static void RejectHardLinks(SafeFileHandle handle)
	{
		if (!GetFileInformationByHandle(handle, out var information))
		{
			throw new AutomationException("INVALID_PATH", "无法核验输入文件身份。");
		}
		if ((information.Attributes & (uint)FileAttributes.ReparsePoint) != 0)
			throw new AutomationException("REPARSE_POINT_DENIED", "文件句柄不能指向重解析点。");
		if (information.NumberOfLinks != 1)
		{
			throw new AutomationException("HARD_LINK_DENIED", "授权输入和暂存输出不能使用硬链接。");
		}
	}

	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, int length, uint flags);

	[DllImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);
}
