using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace PdfViewer.WinUI.Dialogs;

internal static partial class AssemblyMergeDestination
{
	internal sealed record Approval(string Path, string? Identity, string? Sha256, long? Length = null);

	internal sealed class RecoveryException(string backupPath, Exception inner) : IOException("输出位置发生冲突，未覆盖新文件。原文件已保留在：", inner)
	{
		internal string BackupPath { get; } = backupPath;
	}

	internal enum RenameStep { Backup, Publish, Restore }

	// A remote rename may have reached the server even if the response never reached us.
	// Neither pathname is guaranteed to exist until the user can inspect the directory.
	internal sealed class UnconfirmedSaveException(RenameStep step, string? backup, string staging, Exception cause)
		: IOException("连接中断，无法确认文件是否已写入。请重新连接并核对目标文件。", cause)
	{
		internal RenameStep Step { get; } = step;
		internal string? PossibleBackup { get; } = backup;
		internal string StagingPath { get; } = staging;
	}

	private sealed class FileLease : IDisposable
	{
		internal FileStream Stream { get; }

		internal string Identity { get; }

		private FileLease(SafeFileHandle handle, bool write)
		{
			try
			{
				if (!GetFileInformationByHandle(handle, out var information))
				{
					throw new IOException("无法核验输出文件身份。", new Win32Exception(Marshal.GetLastWin32Error()));
				}
				if (information.NumberOfLinks != 1 || (information.Attributes & 0x400) != 0)
				{
					throw new IOException("合并输出不能替换硬链接或重解析文件，请选择普通文件路径。");
				}
				if (!write && (information.Attributes & 1) != 0)
				{
					throw new IOException("输出文件为只读，请修改权限或更改输出位置。");
				}
				Identity = $"{information.VolumeSerialNumber:x8}:{information.FileIndexHigh:x8}{information.FileIndexLow:x8}";
				// The read lease hashes the entire original under the same handle.
				// Batch small reads without changing the durable staging write.
				Stream = new FileStream(handle, write ? FileAccess.ReadWrite : FileAccess.Read,
					write ? 4096 : 64 * 1024, isAsync: false);
			}
			catch
			{
				handle.Dispose();
				throw;
			}
		}

		internal static FileLease Open(string path)
		{
			return Create(path, create: false);
		}

		internal static FileLease Create(string path, bool create = true)
		{
			SafeFileHandle safeFileHandle = CreateFile(path, (uint)(-2147418112 | (create ? 1073741824 : 0)), 1u, IntPtr.Zero, create ? 1u : 3u, 136314880u, IntPtr.Zero);
			if (safeFileHandle.IsInvalid)
			{
				int code = Marshal.GetLastWin32Error();
				safeFileHandle.Dispose();
				throw new IOException("输出文件被占用、只读或不可写，请关闭占用后重试或更改输出位置。", new Win32Exception(code));
			}
			return new FileLease(safeFileHandle, create);
		}

		internal string Hash()
		{
			Stream.Position = 0L;
			return Convert.ToHexString(SHA256.HashData(Stream));
		}

		internal void Rename(string target)
		{
			byte[] bytes = Encoding.Unicode.GetBytes(Path.GetFullPath(target));
			int num = ((IntPtr.Size == 8) ? 8 : 4);
			int num2 = num + IntPtr.Size;
			int num3 = num2 + 4;
			nint num4 = Marshal.AllocHGlobal(num3 + bytes.Length + 2);
			try
			{
				Marshal.Copy(new byte[num3 + bytes.Length + 2], 0, num4, num3 + bytes.Length + 2);
				Marshal.WriteIntPtr(num4, num, IntPtr.Zero);
				Marshal.WriteInt32(num4, num2, bytes.Length);
				Marshal.Copy(bytes, 0, num4 + num3, bytes.Length);
				if (!SetFileInformationByHandle(Stream.SafeFileHandle, 3, num4, (uint)(num3 + bytes.Length + 2)))
				{
					throw new IOException("输出位置发生冲突或不可写，本次未覆盖其他文件。", new Win32Exception(Marshal.GetLastWin32Error()));
				}
			}
			finally
			{
				Marshal.FreeHGlobal(num4);
			}
		}

		internal void Delete()
		{
			nint num = Marshal.AllocHGlobal(1);
			try
			{
				Marshal.WriteByte(num, 1);
				if (!SetFileInformationByHandle(Stream.SafeFileHandle, 4, num, 1u))
				{
					throw new IOException("无法清理本次输出临时文件。", new Win32Exception(Marshal.GetLastWin32Error()));
				}
			}
			finally
			{
				Marshal.FreeHGlobal(num);
			}
		}

		public void Dispose()
		{
			Stream.Dispose();
		}
	}

	private struct FileInformation
	{
		public uint Attributes;

		public FILETIME CreationTime;

		public FILETIME AccessTime;

		public FILETIME WriteTime;

		public uint VolumeSerialNumber;

		public uint SizeHigh;

		public uint SizeLow;

		public uint NumberOfLinks;

		public uint FileIndexHigh;

		public uint FileIndexLow;
	}

	internal static string OutputPath(string folder, string name)
	{
		string name2;
		if (!name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
		{
			name2 = name;
		}
		else
		{
			name2 = name.Substring(0, name.Length - 4);
		}
		string text = PdfAssembly.SafeFileName(name2);
		return Path.GetFullPath(Path.Combine(folder, text + ".pdf"));
	}

	internal static Approval Capture(string path, IEnumerable<string> protectedPaths)
	{
		path = Path.GetFullPath(path);
		string[] source = protectedPaths.Select(Path.GetFullPath).ToArray();
		if (source.Any((string a) => string.Equals(a, path, StringComparison.OrdinalIgnoreCase)))
		{
			throw new IOException("合并输出不能覆盖来源文件或已打开的文档。请选择其他文件名或目录。");
		}
		if (Directory.Exists(path))
		{
			throw new IOException("输出位置已存在同名文件夹，请更改文件名。");
		}
		if (!File.Exists(path))
		{
			return new Approval(path, null, null);
		}
		FileLease lease = FileLease.Open(path);
		try
		{
			if (source.Any((string path2) => ExistingIdentity(path2) == lease.Identity))
			{
				throw new IOException("合并输出不能覆盖来源文件或已打开的文档。请选择其他文件名或目录。");
			}
			return new Approval(path, lease.Identity, lease.Hash());
		}
		finally
		{
			if (lease != null)
			{
				((IDisposable)lease).Dispose();
			}
		}
	}

	internal static string? ExistingIdentity(string path, long? expectedLength = null, bool forSave = false)
	{
		using SafeFileHandle safeFileHandle = CreateFile(path, 128u, 7u, IntPtr.Zero, 3u, 0u, IntPtr.Zero);
		if (safeFileHandle.IsInvalid)
		{
			int code = Marshal.GetLastWin32Error();
			if (forSave && code != 2) // ERROR_FILE_NOT_FOUND is a real version conflict.
				throw new IOException("无法核验输出文件身份。", new Win32Exception(code));
			return null;
		}
		return HandleIdentity(safeFileHandle, expectedLength);
	}

	internal static string? HandleIdentity(SafeFileHandle safeFileHandle, long? expectedLength = null)
	{
		if (!GetFileInformationByHandle(safeFileHandle, out var information))
		{
			throw new IOException("无法核验输出文件身份。", new Win32Exception(Marshal.GetLastWin32Error()));
		}
		if (expectedLength.HasValue && ((long)information.SizeHigh << 32 | information.SizeLow) != expectedLength.Value)
			return null;
		return $"{information.VolumeSerialNumber:x8}:{information.FileIndexHigh:x8}{information.FileIndexLow:x8}";
	}

	internal sealed class VersionConflictException(Exception? cause = null)
		: IOException("输出文件在确认后已改变；本次未替换。请重新确认后重试。", cause);

	// Never approve an existing target by reading it again at save time. Only the
	// opened version (or the previous staged file we published) may be replaced.
	internal sealed class SavePhases
	{
		private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
		private readonly StringBuilder report = new();
		private double last;
		internal void Mark(string name)
		{
			double now = clock.Elapsed.TotalMilliseconds;
			report.Append(FormattableString.Invariant($"{name}Ms={now - last:F1} "));
			last = now;
		}
		internal double RecoveryWaitMs { get; set; }
		internal double RecoveryBuildMs { get; set; }
		internal double RecoveryStoreMs { get; set; }
		internal bool RecoveryReused { get; set; }
		internal ProtectedPdfStore.HistoryTiming History { get; } = new();
		public override string ToString() => report.ToString() + FormattableString.Invariant(
			$"recoveryWaitMs={RecoveryWaitMs:F1} recoveryBuildMs={RecoveryBuildMs:F1} recoveryStoreMs={RecoveryStoreMs:F1} recoveryReuse={RecoveryReused} historyReadMs={History.ReadMs:F1} historyEncryptMs={History.EncryptMs:F1} historyWriteMs={History.WriteMs:F1} historyEncodeMs={History.EncodeMs:F1} historyFlushMs={History.FlushMs:F1} historyReadbackMs={History.ReadbackMs:F1}");
	}

	internal static Approval SaveDocument(Approval? opened, string target, bool createNew,
		PdfDocument snapshot, Action<string>? retainedBackup = null, SaveIntent? intent = null, SavePhases? phases = null)
	{
		string path = Path.GetFullPath(target);
		var approval = createNew ? new Approval(path, null, null) : opened;
		if (approval == null || (!createNew && (approval.Identity == null || approval.Sha256 == null ||
			!string.Equals(approval.Path, path, StringComparison.OrdinalIgnoreCase))))
			throw new VersionConflictException();

		Approval? next = null;
		string sha256 = null!;
		long length = 0;
		PublishCore(approval, stream =>
		{
			sha256 = snapshot.WriteOriginalWithDigest(stream);
			length = stream.Position;
		}, CancellationToken.None, retainedBackup: retainedBackup,
			stagedIdentity: id => next = new Approval(path, id, sha256, length),
			intent: createNew ? null : intent, verifiedHash: () => sha256, phases: phases);
		return next!;
	}

	internal static List<string> Publish(Approval approval, byte[] bytes, CancellationToken cancellation, Action<int, int>? progress = null, Action? beforeCommit = null, Action? afterBackup = null, Action<string>? retainedBackup = null, Action<string>? stagedIdentity = null)
	{
		return PublishCore(approval, stream =>
		{
			int offset = 0;
			while (offset < bytes.Length)
			{
				cancellation.ThrowIfCancellationRequested();
				int count = Math.Min(1048576, bytes.Length - offset);
				stream.Write(bytes, offset, count);
				offset += count;
			}
		}, cancellation, progress, beforeCommit, afterBackup, retainedBackup, stagedIdentity);
	}

	internal static List<string> PublishCore(Approval approval, Action<Stream> write, CancellationToken cancellation,
		Action<int, int>? progress = null, Action? beforeCommit = null, Action? afterBackup = null,
		Action<string>? retainedBackup = null, Action<string>? stagedIdentity = null, Action<RenameStep>? beforeAcknowledgement = null,
		SaveIntent? intent = null, Func<string>? verifiedHash = null, SavePhases? phases = null)
	{
		string directoryName = Path.GetDirectoryName(approval.Path) ?? throw new IOException("Missing destination folder.");
		if (approval.Identity == null) Directory.CreateDirectory(directoryName);
		using (HoldDirectory(directoryName))
		{
			Guid id = Guid.NewGuid();
			string path = InterruptedSave.StagingPath(approval.Path, id);
			string text = InterruptedSave.BackupPath(approval.Path, id);
			using FileLease fileLease = FileLease.Create(path);
			FileLease? fileLease2 = null;
			bool flag = false;
			bool flag2 = false;
			Exception? ex = null;
			try
			{
				write(fileLease.Stream);
				fileLease.Stream.Flush(flushToDisk: true);
				phases?.Mark("writeFlush");
				stagedIdentity?.Invoke(fileLease.Identity);
				beforeCommit?.Invoke();
				cancellation.ThrowIfCancellationRequested();
				if (approval.Identity != null)
				{
					try { fileLease2 = FileLease.Open(approval.Path); }
					catch (IOException error) when (SaveIoErrors.Code(error) == 2)
					{
						throw new VersionConflictException(error);
					}
					if (fileLease2.Identity != approval.Identity || fileLease2.Hash() != approval.Sha256)
					{
						throw new VersionConflictException();
					}
				}
				else if (File.Exists(approval.Path) || Directory.Exists(approval.Path))
				{
					throw new VersionConflictException();
				}
				cancellation.ThrowIfCancellationRequested();
				phases?.Mark("conflictCheck");
				if (fileLease2 != null)
				{
					if (intent != null)
					{
						// Both leases exclude writers. The validated PDF snapshot supplied
						// the output digest, and the original was just hashed under lease.
						intent.Begin(id, approval.Path,
							new(fileLease2.Identity, approval.Sha256!, fileLease2.Stream.Length),
							new(fileLease.Identity, verifiedHash?.Invoke() ?? fileLease.Hash(), fileLease.Stream.Length));
						phases?.Mark("journal");
						intent.Backup(fileLease2.Stream, phases?.History);
						phases?.Mark("backup");
					}
					Rename(fileLease2, text, RenameStep.Backup);
					flag = true;
					afterBackup?.Invoke();
				}
				cancellation.ThrowIfCancellationRequested();
				Rename(fileLease, approval.Path, RenameStep.Publish);
				flag2 = true;
				intent?.Published();
				phases?.Mark("commit");
				if (fileLease2 != null)
				{
					try
					{
						fileLease2.Delete();
					}
					catch
					{
						retainedBackup?.Invoke(text);
					}
				}
				progress?.Invoke(1, 1);
				List<string> list = [approval.Path];
				return list;
			}
			catch (Exception ex2)
			{
				ex = ex2;
				if (flag && !flag2 && fileLease2 != null && ex2 is not UnconfirmedSaveException)
				{
					try
					{
						Rename(fileLease2, approval.Path, RenameStep.Restore);
					}
					catch (UnconfirmedSaveException uncertain)
					{
						ex = uncertain;
						throw;
					}
					catch (Exception ex3)
					{
						ex = new RecoveryException(text, new AggregateException(ex2, ex3));
						throw ex;
					}
				}
				throw;
			}
			finally
			{
				try
				{
					// Never mark a handle for deletion after an ambiguous rename. It may
					// now name the user's saved PDF rather than the staging file.
					if (!flag2 && ex is not UnconfirmedSaveException &&
						!(ex is RecoveryException && intent?.Entry != null))
					{
						try
						{
							fileLease.Delete();
						}
						catch (Exception ex4)
						{
							if (ex == null)
							{
								throw;
							}
							ex.Data["StagingCleanupError"] = ex4.Message;
						}
					}
				}
				finally
				{
					fileLease2?.Dispose();
					if (!flag2 && ex is not (UnconfirmedSaveException or RecoveryException))
						intent?.Retire();
				}
			}

			void Rename(FileLease lease, string destination, RenameStep step)
			{
				try
				{
					lease.Rename(destination);
					beforeAcknowledgement?.Invoke(step);
					intent?.AcknowledgementProbe?.Invoke(step);
				}
				catch (IOException error) when (SaveIoErrors.MayHaveLostAcknowledgement(error))
				{
					throw new UnconfirmedSaveException(step, approval.Identity == null ? null : text, path, error);
				}
			}
		}
	}

	private static SafeFileHandle HoldDirectory(string path)
	{
		SafeFileHandle safeFileHandle = CreateFile(path, 128u, 3u, IntPtr.Zero, 3u, 33554432u, IntPtr.Zero);
		if (safeFileHandle.IsInvalid)
		{
			int code = Marshal.GetLastWin32Error();
			safeFileHandle.Dispose();
			throw new IOException("无法保持输出目录稳定，请检查目录是否可用。", new Win32Exception(code));
		}
		return safeFileHandle;
	}

	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateFileW", SetLastError = true)]
	private static extern SafeFileHandle CreateFile(string fileName, uint access, uint share, nint security, uint creation, uint flags, nint template);

	[DllImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass, nint information, uint size);

	[DllImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);
}
