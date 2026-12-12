using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using PdfViewer.Automation;
using PdfViewer.Drawings;

namespace PdfViewer.Services.Drawings;

public sealed class DrawingFolderExecutor
{
	private sealed class Entry
	{
		public DrawingFolderOperationEntry Item { get; set; }

		public string SourceIdentity { get; set; } = "";

		public string OwnedIdentity { get; set; } = "";

		public bool ContentComplete { get; set; }

		public string StagePath { get; set; } = "";

		public string State { get; set; } = "planned";
	}

	private sealed class Journal : IDisposable
	{
		private readonly FileStream _file;

		private readonly StreamWriter _writer;

		public DrawingFolderOperationPlan Plan { get; }

		public List<Entry> Entries { get; }

		private Journal(FileStream file, DrawingFolderOperationPlan plan, List<Entry> entries)
		{
			_file = file;
			_writer = new StreamWriter(file, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), 4096, leaveOpen: true);
			Plan = plan;
			Entries = entries;
		}

		public static Journal Create(string path, DrawingFolderOperationPlan plan, List<Entry> entries)
		{
			var anon = new
			{
				kind = "header",
				schemaVersion = 1,
				createdUtc = DateTimeOffset.UtcNow,
				plan = plan,
				entries = entries
			};
			if (JsonSerializer.SerializeToUtf8Bytes(anon, Json).Length > 8388608)
			{
				throw new InvalidDataException("Recovery record is too large; split the drawing batch before modifying files.");
			}
			Journal journal = new Journal(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read), plan, entries);
			try
			{
				journal.Append(anon);
				return journal;
			}
			catch
			{
				journal.Dispose();
				throw;
			}
		}

		public void Record(Entry entry, string state)
		{
			entry.State = state;
			Append(new
			{
				kind = "entry",
				rowId = entry.Item.RowId,
				state = state,
				StagePath = entry.StagePath,
				OwnedIdentity = entry.OwnedIdentity,
				ContentComplete = entry.ContentComplete,
				utc = DateTimeOffset.UtcNow
			});
		}

		public void Complete(string state)
		{
			Append(new
			{
				kind = "batch",
				state = state,
				utc = DateTimeOffset.UtcNow
			});
		}

		public void TryComplete(string state)
		{
			try
			{
				Complete(state);
			}
			catch (IOException)
			{
			}
		}

		private void Append<T>(T data)
		{
			_writer.WriteLine(JsonSerializer.Serialize(data, Json));
			_writer.Flush();
			_file.Flush(flushToDisk: true);
		}

		public static Journal Load(string path)
		{
			ValidateLocal(path);
			using FileStream fileStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
			if (fileStream.Length > 67108864)
			{
				throw new InvalidDataException("Recovery journal exceeds the size limit.");
			}
			using StreamReader streamReader = new StreamReader(fileStream, Encoding.UTF8);
			using JsonDocument jsonDocument = JsonDocument.Parse(streamReader.ReadLine() ?? throw new InvalidDataException("Empty recovery journal."));
			if (jsonDocument.RootElement.GetProperty("kind").GetString() != "header" || jsonDocument.RootElement.GetProperty("schemaVersion").GetInt32() != 1)
			{
				throw new InvalidDataException("Unsupported recovery journal.");
			}
			DrawingFolderOperationPlan plan = jsonDocument.RootElement.GetProperty("plan").Deserialize<DrawingFolderOperationPlan>(Json) ?? throw new InvalidDataException("Missing plan.");
			List<Entry> list = jsonDocument.RootElement.GetProperty("entries").Deserialize<List<Entry>>(Json) ?? throw new InvalidDataException("Missing entries.");
			if (list.Count != plan.Entries.Count || list.Where((Entry entry, int i) => entry.Item != plan.Entries[i]).Any())
			{
				throw new InvalidDataException("Recovery entries do not match the plan.");
			}
			Dictionary<string, Entry> dictionary = list.ToDictionary((Entry e) => e.Item.RowId, StringComparer.Ordinal);
			bool flag = false;
			while (true)
			{
				string text = streamReader.ReadLine();
				if (text == null)
				{
					break;
				}
				if (string.IsNullOrWhiteSpace(text))
				{
					continue;
				}
				JsonDocument jsonDocument2;
				try
				{
					jsonDocument2 = JsonDocument.Parse(text);
				}
				catch (JsonException) when (streamReader.EndOfStream)
				{
					flag = true;
					break;
				}
				using (jsonDocument2)
				{
					JsonElement rootElement = jsonDocument2.RootElement;
					if (!(rootElement.GetProperty("kind").GetString() != "entry"))
					{
						if (!dictionary.TryGetValue(rootElement.GetProperty("rowId").GetString(), out var value))
						{
							throw new InvalidDataException("Unknown recovery row.");
						}
						value.State = rootElement.GetProperty("state").GetString();
						value.StagePath = rootElement.GetProperty("stagePath").GetString();
						value.OwnedIdentity = rootElement.GetProperty("ownedIdentity").GetString();
						value.ContentComplete = rootElement.TryGetProperty("contentComplete", out var value2) && value2.GetBoolean();
					}
				}
			}
			streamReader.Dispose();
			fileStream.Dispose();
			FileStream fileStream2 = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
			if (flag)
			{
				long num;
				for (num = fileStream2.Length - 1; num >= 0; num--)
				{
					fileStream2.Position = num;
					if (fileStream2.ReadByte() == 10)
					{
						break;
					}
				}
				fileStream2.SetLength(num + 1);
			}
			fileStream2.Seek(0L, SeekOrigin.End);
			if (fileStream2.Length > 0)
			{
				fileStream2.Position--;
				if (fileStream2.ReadByte() != 10)
				{
					fileStream2.WriteByte(10);
				}
			}
			return new Journal(fileStream2, plan, list);
		}

		public void Dispose()
		{
			_writer.Dispose();
			_file.Dispose();
		}
	}

	private sealed class FileLease : IDisposable
	{
		public FileStream Stream { get; }

		public string Identity { get; }

		private FileLease(SafeFileHandle handle, bool write)
		{
			try
			{
				if (!GetFileInformationByHandle(handle, out var information))
				{
					throw new IOException("Cannot verify file identity.", new Win32Exception(Marshal.GetLastWin32Error()));
				}
				if (information.NumberOfLinks != 1 || (information.Attributes & 0x400) != 0)
				{
					throw new IOException("Hard links and reparse files are not permitted.");
				}
				Identity = $"{information.VolumeSerialNumber:x8}:{information.FileIndexHigh:x8}{information.FileIndexLow:x8}";
				Stream = new FileStream(handle, (!write) ? FileAccess.Read : FileAccess.ReadWrite, 4096, isAsync: false);
			}
			catch
			{
				handle.Dispose();
				throw;
			}
		}

		public static FileLease Open(string path, bool delete, bool shareDelete = false)
		{
			path = ValidateLocal(path);
			return Create(path, create: false, write: false, delete, shareDelete);
		}

		public static FileLease Create(string path)
		{
			path = ValidateLocal(path);
			return Create(path, create: true, write: true, delete: true, shareDelete: false);
		}

		private static FileLease Create(string path, bool create, bool write, bool delete, bool shareDelete)
		{
			SafeFileHandle safeFileHandle = CreateFile(path, (uint)(int.MinValue | (write ? 1073741824 : 0) | (delete ? 65536 : 0)), (uint)(1 | (shareDelete ? 4 : 0)), IntPtr.Zero, create ? 1u : 3u, 134217728u, IntPtr.Zero);
			if (safeFileHandle.IsInvalid)
			{
				safeFileHandle.Dispose();
				throw new IOException("File is occupied, missing or not writable: " + path, new Win32Exception(Marshal.GetLastWin32Error()));
			}
			return new FileLease(safeFileHandle, write);
		}

		public void Rename(string target)
		{
			target = ValidateLocal(target);
			if (File.Exists(target) || Directory.Exists(target))
			{
				throw new IOException("Destination appeared during operation; nothing overwritten: " + target);
			}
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
					throw new IOException("Identity-bound rename failed; nothing overwritten: " + target, new Win32Exception(Marshal.GetLastWin32Error()));
				}
			}
			finally
			{
				Marshal.FreeHGlobal(num4);
			}
		}

		public void Delete()
		{
			nint num = Marshal.AllocHGlobal(1);
			try
			{
				Marshal.WriteByte(num, 1);
				if (!SetFileInformationByHandle(Stream.SafeFileHandle, 4, num, 1u))
				{
					throw new IOException("Cannot remove this batch's owned file.", new Win32Exception(Marshal.GetLastWin32Error()));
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

	private readonly string _journalDirectory;

	private readonly SemaphoreSlim _requests = new SemaphoreSlim(1, 1);

	private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

	private static StringComparer Paths => StringComparer.OrdinalIgnoreCase;

	public DrawingFolderExecutor(string? journalDirectory = null)
	{
		_journalDirectory = Path.GetFullPath(journalDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LYPDF", "DrawingFolderOperations"));
	}

	public IReadOnlyList<DrawingFolderRecoveryJournal> ListRecoveryJournals(int maximum = 100)
	{
		maximum = Math.Clamp(maximum, 1, 100);
		if (!Directory.Exists(_journalDirectory))
		{
			return Array.Empty<DrawingFolderRecoveryJournal>();
		}
		ValidateLocal(_journalDirectory, directory: true);
		List<DrawingFolderRecoveryJournal> list = new List<DrawingFolderRecoveryJournal>();
		FileInfo[] array = (from path in Directory.EnumerateFiles(_journalDirectory, "*.jsonl", SearchOption.TopDirectoryOnly)
			select new FileInfo(path) into info
			where Guid.TryParseExact(Path.GetFileNameWithoutExtension(info.Name), "N", out var _)
			orderby info.LastWriteTimeUtc descending
			select info).Take(100).ToArray();
		foreach (FileInfo fileInfo in array)
		{
			try
			{
				ValidateLocal(fileInfo.FullName);
				using FileStream fileStream = new FileStream(fileInfo.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
				long length = fileStream.Length;
				bool flag = ((length < 1 || length > 67108864));
				if (flag || (OperatingSystem.IsWindows() && (!GetFileInformationByHandle(fileStream.SafeFileHandle, out var information) || information.NumberOfLinks != 1 || (information.Attributes & 0x400) != 0)))
				{
					continue;
				}
				using JsonDocument jsonDocument = JsonDocument.Parse(ReadBoundedHeader(fileStream));
				if (jsonDocument.RootElement.GetProperty("kind").GetString() != "header" || jsonDocument.RootElement.GetProperty("schemaVersion").GetInt32() != 1)
				{
					continue;
				}
				DrawingFolderOperationPlan drawingFolderOperationPlan = jsonDocument.RootElement.GetProperty("plan").Deserialize<DrawingFolderOperationPlan>(Json);
				flag = (object)drawingFolderOperationPlan == null || drawingFolderOperationPlan.Entries == null || drawingFolderOperationPlan.Entries.Any((DrawingFolderOperationEntry e) => (object)e == null) || drawingFolderOperationPlan.SchemaVersion != 1;
				if (!flag)
				{
					int count = drawingFolderOperationPlan.Entries.Count;
					bool flag2 = ((count < 1 || count > 10000));
					flag = flag2;
				}
				if (!flag && Guid.TryParseExact(drawingFolderOperationPlan.Id, "N", out var _) && Enum.IsDefined(drawingFolderOperationPlan.Mode) && Paths.Equals(Path.GetFileNameWithoutExtension(fileInfo.Name), drawingFolderOperationPlan.Id) && string.Equals(ComputePlanHash(drawingFolderOperationPlan), drawingFolderOperationPlan.PlanHash, StringComparison.OrdinalIgnoreCase))
				{
					string text = ReadLastJournalState(fileStream);
					flag = ((text == "undone" || text == "rolledBack"));
					bool flag3 = flag;
					bool flag4 = drawingFolderOperationPlan.Entries.Any((DrawingFolderOperationEntry e) => !string.Equals(e.SourcePath, e.TargetPath, StringComparison.Ordinal));
					list.Add(new DrawingFolderRecoveryJournal(fileInfo.FullName, drawingFolderOperationPlan.Id, drawingFolderOperationPlan.Mode, new DateTimeOffset(fileInfo.LastWriteTimeUtc), text, drawingFolderOperationPlan.Entries.Count, (text == "completed") & flag4, !flag3 && text != "completed"));
					if (list.Count == maximum)
					{
						break;
					}
				}
			}
			catch (Exception ex) when (IsExpected(ex))
			{
			}
		}
		return list;
	}

	private static string ReadBoundedHeader(FileStream stream)
	{
		using MemoryStream memoryStream = new MemoryStream();
		byte[] array = new byte[32768];
		int num;
		while ((num = stream.Read(array, 0, array.Length)) > 0)
		{
			int num2 = Array.IndexOf(array, (byte)10, 0, num);
			int num3 = ((num2 < 0) ? num : num2);
			if (memoryStream.Length + num3 > 8388608)
			{
				throw new InvalidDataException("Recovery header is too large.");
			}
			memoryStream.Write(array, 0, num3);
			if (num2 >= 0)
			{
				break;
			}
		}
		return Encoding.UTF8.GetString(memoryStream.GetBuffer(), 0, checked((int)memoryStream.Length)).TrimEnd('\r');
	}

	private static string ReadLastJournalState(FileStream stream)
	{
		long num = (stream.Position = Math.Max(0L, stream.Length - 65536));
		using StreamReader streamReader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, 4096, leaveOpen: true);
		string[] array = streamReader.ReadToEnd().Split('\n');
		for (int num3 = array.Length - 1; num3 >= ((num > 0) ? 1 : 0); num3--)
		{
			if (!string.IsNullOrWhiteSpace(array[num3]))
			{
				try
				{
					using JsonDocument jsonDocument = JsonDocument.Parse(array[num3]);
					JsonElement rootElement = jsonDocument.RootElement;
					return (rootElement.GetProperty("kind").GetString() == "batch") ? (rootElement.GetProperty("state").GetString() ?? "interrupted") : "interrupted";
				}
				catch (JsonException)
				{
				}
			}
		}
		return "interrupted";
	}

	public static string ComputePlanHash(DrawingFolderOperationPlan plan)
	{
		return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
		{
			SchemaVersion = plan.SchemaVersion,
			Id = plan.Id,
			BatchId = plan.BatchId,
			SourceDirectory = plan.SourceDirectory,
			OutputDirectory = plan.OutputDirectory,
			mode = (int)plan.Mode,
			entries = plan.Entries.Select((DrawingFolderOperationEntry e) => new { e.RowId, e.SourcePath, e.TargetPath, e.SourceSha256, e.SourceLength }).ToArray()
		}, Json))).ToLowerInvariant();
	}

	public async Task<DrawingFolderOperationResult> ExecuteAsync(DrawingFolderOperationPlan plan, IReadOnlyCollection<string>? blockedPaths = null, IProgress<DrawingFolderProgress>? progress = null, CancellationToken ct = default(CancellationToken))
	{
		await _requests.WaitAsync(ct).ConfigureAwait(continueOnCapturedContext: false);
		Dictionary<string, FileLease> sourceLeases = new Dictionary<string, FileLease>(Paths);
		Dictionary<string, FileLease> outputLeases = new Dictionary<string, FileLease>(StringComparer.Ordinal);
		List<SafeFileHandle> directoryPins = new List<SafeFileHandle>();
		Journal journal = null;
		string journalPath = "";
		try
		{
			RequireWindows();
			plan = FreezeAndValidate(plan, blockedPaths);
			List<Entry> entries = new List<Entry>();
			int done = 0;
			foreach (DrawingFolderOperationEntry item in plan.Entries)
			{
				ct.ThrowIfCancellationRequested();
				PinDirectories(item.SourcePath, directoryPins);
				FileLease lease = FileLease.Open(item.SourcePath, plan.Mode == DrawingFolderOutputMode.RenameInPlace);
				sourceLeases.Add(item.SourcePath, lease);
				await VerifyAsync(lease.Stream, item.SourceLength, item.SourceSha256, ct).ConfigureAwait(continueOnCapturedContext: false);
				entries.Add(new Entry
				{
					Item = item,
					SourceIdentity = lease.Identity,
					OwnedIdentity = ((plan.Mode == DrawingFolderOutputMode.RenameInPlace) ? lease.Identity : ""),
					ContentComplete = (plan.Mode == DrawingFolderOutputMode.RenameInPlace),
					StagePath = Path.Combine(Path.GetDirectoryName(item.TargetPath), $".lypdf-{plan.Id}-{done:D5}-{Guid.NewGuid():N}.tmp"),
					State = (string.Equals(item.SourcePath, item.TargetPath, StringComparison.Ordinal) ? "skipped" : "planned")
				});
				if (progress != null)
				{
					int num = done + 1;
					done = num;
					progress.Report(new DrawingFolderProgress("verifySources", num, plan.Entries.Count, null, item.SourcePath));
				}
			}
			if (plan.Mode == DrawingFolderOutputMode.Copy)
			{
				EnsureDirectory(plan.OutputDirectory, directoryPins);
				foreach (DrawingFolderOperationEntry entry2 in plan.Entries)
				{
					EnsureDirectory(Path.GetDirectoryName(entry2.TargetPath), directoryPins);
				}
			}
			foreach (DrawingFolderOperationEntry entry3 in plan.Entries)
			{
				PinDirectories(entry3.TargetPath, directoryPins);
			}
			ValidateDestinations(plan);
			Directory.CreateDirectory(_journalDirectory);
			ValidateLocal(_journalDirectory, directory: true);
			journalPath = Path.Combine(_journalDirectory, plan.Id + ".jsonl");
			PinDirectories(journalPath, directoryPins);
			journal = Journal.Create(journalPath, plan, entries);
			foreach (Entry entry in entries.Where((Entry e) => e.State != "skipped"))
			{
				ct.ThrowIfCancellationRequested();
				if (plan.Mode == DrawingFolderOutputMode.Copy)
				{
					FileLease lease = FileLease.Create(entry.StagePath);
					outputLeases.Add(entry.Item.RowId, lease);
					entry.OwnedIdentity = lease.Identity;
					journal.Record(entry, "copyCreated");
					FileStream stream = sourceLeases[entry.Item.SourcePath].Stream;
					stream.Position = 0L;
					await stream.CopyToAsync(lease.Stream, ct).ConfigureAwait(continueOnCapturedContext: false);
					await lease.Stream.FlushAsync(ct).ConfigureAwait(continueOnCapturedContext: false);
					lease.Stream.Flush(flushToDisk: true);
					await VerifyAsync(lease.Stream, entry.Item.SourceLength, entry.Item.SourceSha256, ct).ConfigureAwait(continueOnCapturedContext: false);
					entry.ContentComplete = true;
					journal.Record(entry, "copyComplete");
				}
				else
				{
					journal.Record(entry, "renameIntent");
					sourceLeases[entry.Item.SourcePath].Rename(entry.StagePath);
					journal.Record(entry, "staged");
				}
				progress?.Report(new DrawingFolderProgress("stageFiles", Enumerable.Count(entries, (Entry e) =>
				{
					switch (e.State)
					{
					case "staged":
					case "copyComplete":
					case "skipped":
						return true;
					default:
						return false;
					}
				}), entries.Count, null, entry.Item.SourcePath));
			}
			done = Enumerable.Count(entries, (Entry e) => e.State == "skipped");
			foreach (Entry item2 in entries.Where((Entry e) => e.State != "skipped"))
			{
				ct.ThrowIfCancellationRequested();
				if (plan.Mode == DrawingFolderOutputMode.RenameInPlace)
				{
					CheckBlocked(item2.Item.SourcePath, blockedPaths);
				}
				CheckBlocked(item2.Item.TargetPath, blockedPaths);
				journal.Record(item2, "publishIntent");
				((plan.Mode == DrawingFolderOutputMode.Copy) ? outputLeases[item2.Item.RowId] : sourceLeases[item2.Item.SourcePath]).Rename(item2.Item.TargetPath);
				journal.Record(item2, "published");
				if (progress != null)
				{
					int num = done + 1;
					done = num;
					progress.Report(new DrawingFolderProgress("publishFiles", num, entries.Count, null, item2.Item.TargetPath));
				}
			}
			journal.Complete("completed");
			return new DrawingFolderOperationResult(journalPath, Enumerable.Count(entries, (Entry e) => e.State == "published"), 0, Enumerable.Count(entries, (Entry e) => e.State == "skipped"), Cancelled: false, entries.Any((Entry e) => e.State == "published"), Array.Empty<string>());
		}
		catch (Exception ex) when (IsExpected(ex))
		{
			List<string> errors = new List<string> { Message(ex) };
			foreach (FileLease value in outputLeases.Values)
			{
				value.Dispose();
			}
			outputLeases.Clear();
			foreach (FileLease value2 in sourceLeases.Values)
			{
				value2.Dispose();
			}
			sourceLeases.Clear();
			if (journal != null)
			{
				try
				{
					await RestoreAsync(journal, blockedPaths, progress, CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
					journal.Complete("rolledBack");
				}
				catch (Exception ex2) when (IsExpected(ex2))
				{
					errors.Add("Recovery required: " + Message(ex2));
					journal.TryComplete("recoveryRequired");
				}
			}
			Journal journal2 = journal;
			int num2 = ((journal2 != null) ? Enumerable.Count(journal2.Entries, (Entry e) =>
			{
				bool flag;
				switch (e.State)
				{
				case "planned":
				case "skipped":
				case "restored":
				case "removed":
					flag = true;
					break;
				default:
					flag = false;
					break;
				}
				return !flag;
			}) : 0);
			return new DrawingFolderOperationResult(journalPath, 0, Math.Max(1, num2), 0, ex is OperationCanceledException, num2 > 0, errors);
		}
		finally
		{
			journal?.Dispose();
			foreach (FileLease value3 in outputLeases.Values)
			{
				value3.Dispose();
			}
			foreach (FileLease value4 in sourceLeases.Values)
			{
				value4.Dispose();
			}
			foreach (SafeFileHandle item3 in directoryPins)
			{
				item3.Dispose();
			}
			_requests.Release();
		}
	}

	public async Task<DrawingFolderOperationResult> UndoAsync(string journalPath, IReadOnlyCollection<string>? blockedPaths = null, IProgress<DrawingFolderProgress>? progress = null, CancellationToken ct = default(CancellationToken))
	{
		await _requests.WaitAsync(ct).ConfigureAwait(continueOnCapturedContext: false);
		Journal journal = null;
		List<SafeFileHandle> pins = new List<SafeFileHandle>();
		try
		{
			RequireWindows();
			journalPath = ValidateLocal(journalPath);
			if (!Contained(journalPath, _journalDirectory))
			{
				throw new InvalidDataException("Journal is outside this executor's record directory.");
			}
			PinDirectories(journalPath, pins);
			journal = Journal.Load(journalPath);
			FreezeAndValidate(journal.Plan, blockedPaths, recovery: true);
			await RestoreAsync(journal, blockedPaths, progress, ct).ConfigureAwait(continueOnCapturedContext: false);
			journal.Complete("undone");
			return new DrawingFolderOperationResult(journalPath, Enumerable.Count(journal.Entries, (Entry e) =>
			{
				string state = e.State;
				return (state == "restored" || state == "removed");
			}), 0, Enumerable.Count(journal.Entries, (Entry e) =>
			{
				string state = e.State;
				return (state == "planned" || state == "skipped");
			}), Cancelled: false, CanUndo: false, Array.Empty<string>());
		}
		catch (Exception ex) when (IsExpected(ex))
		{
			journal?.TryComplete("recoveryRequired");
			return new DrawingFolderOperationResult(journalPath, 0, 1, 0, ex is OperationCanceledException, journal != null, [Message(ex)]);
		}
		finally
		{
			journal?.Dispose();
			foreach (SafeFileHandle item in pins)
			{
				item.Dispose();
			}
			_requests.Release();
		}
	}

	public Task<DrawingFolderOperationResult> RecoverAsync(string journalPath, IReadOnlyCollection<string>? blockedPaths = null, IProgress<DrawingFolderProgress>? progress = null, CancellationToken ct = default(CancellationToken))
	{
		return UndoAsync(journalPath, blockedPaths, progress, ct);
	}

	private static async Task RestoreAsync(Journal journal, IReadOnlyCollection<string>? blocked, IProgress<DrawingFolderProgress>? progress, CancellationToken ct)
	{
		Dictionary<Entry, FileLease> leases = new Dictionary<Entry, FileLease>();
		List<SafeFileHandle> pins = new List<SafeFileHandle>();
		try
		{
			Entry[] pending = journal.Entries.Where((Entry e) =>
			{
				bool flag;
				switch (e.State)
				{
				case "planned":
				case "skipped":
				case "restored":
				case "removed":
					flag = true;
					break;
				default:
					flag = false;
					break;
				}
				return !flag;
			}).ToArray();
			Entry[] array = pending;
			foreach (Entry entry in array)
			{
				ct.ThrowIfCancellationRequested();
				if (journal.Plan.Mode == DrawingFolderOutputMode.RenameInPlace)
				{
					CheckBlocked(entry.Item.SourcePath, blocked);
				}
				CheckBlocked(entry.Item.TargetPath, blocked);
				PinDirectories(entry.Item.SourcePath, pins);
				PinDirectories(entry.Item.TargetPath, pins);
				ValidateStagePath(journal.Plan, entry);
				if (string.IsNullOrEmpty(entry.OwnedIdentity))
				{
					throw new InvalidDataException("Cannot identify an interrupted output; preserve it for manual inspection.");
				}
				IEnumerable<string> enumerable = new string[3]
				{
					entry.StagePath,
					entry.Item.TargetPath,
					entry.Item.SourcePath
				}.Distinct(Paths);
				FileLease owned = null;
				foreach (string item in enumerable)
				{
					if (File.Exists(item))
					{
						FileLease fileLease = FileLease.Open(item, delete: true);
						if (fileLease.Identity == entry.OwnedIdentity)
						{
							owned = fileLease;
							break;
						}
						fileLease.Dispose();
					}
				}
				if (owned == null)
				{
					throw new IOException("A recorded file is missing or was replaced: " + entry.Item.TargetPath);
				}
				leases.Add(entry, owned);
				if (journal.Plan.Mode == DrawingFolderOutputMode.Copy)
				{
					using FileLease source = FileLease.Open(entry.Item.SourcePath, delete: false);
					await VerifyAsync(source.Stream, entry.Item.SourceLength, entry.Item.SourceSha256, ct).ConfigureAwait(continueOnCapturedContext: false);
					if (entry.ContentComplete)
					{
						await VerifyAsync(owned.Stream, entry.Item.SourceLength, entry.Item.SourceSha256, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
				}
				else
				{
					await VerifyAsync(owned.Stream, entry.Item.SourceLength, entry.Item.SourceSha256, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
			}
			Entry[] array2;
			if (journal.Plan.Mode == DrawingFolderOutputMode.RenameInPlace)
			{
				HashSet<string> hashSet = leases.Values.Select((FileLease l) => l.Identity).ToHashSet(StringComparer.Ordinal);
				array2 = pending;
				foreach (Entry entry2 in array2)
				{
					if (!File.Exists(entry2.Item.SourcePath) && !Directory.Exists(entry2.Item.SourcePath))
					{
						continue;
					}
					using FileLease fileLease2 = FileLease.Open(entry2.Item.SourcePath, delete: false, shareDelete: true);
					if (!hashSet.Contains(fileLease2.Identity))
					{
						throw new IOException("Original name is occupied; no file was overwritten: " + entry2.Item.SourcePath);
					}
				}
				array2 = pending;
				foreach (Entry entry3 in array2)
				{
					ct.ThrowIfCancellationRequested();
					entry3.StagePath = Path.Combine(Path.GetDirectoryName(entry3.Item.SourcePath), $".lypdf-{journal.Plan.Id}-undo-{Guid.NewGuid():N}.tmp");
					journal.Record(entry3, "restoreStageIntent");
					leases[entry3].Rename(entry3.StagePath);
					journal.Record(entry3, "restoreStaged");
				}
			}
			int num3 = 0;
			array2 = pending;
			foreach (Entry entry4 in array2)
			{
				ct.ThrowIfCancellationRequested();
				if (journal.Plan.Mode == DrawingFolderOutputMode.Copy)
				{
					journal.Record(entry4, "removeIntent");
					leases[entry4].Delete();
					journal.Record(entry4, "removed");
				}
				else
				{
					journal.Record(entry4, "restoreIntent");
					leases[entry4].Rename(entry4.Item.SourcePath);
					journal.Record(entry4, "restored");
				}
				progress?.Report(new DrawingFolderProgress("undoFiles", ++num3, pending.Length, null, entry4.Item.SourcePath));
			}
		}
		finally
		{
			foreach (FileLease value in leases.Values)
			{
				value.Dispose();
			}
			foreach (SafeFileHandle item2 in pins)
			{
				item2.Dispose();
			}
		}
	}

	private static DrawingFolderOperationPlan FreezeAndValidate(DrawingFolderOperationPlan plan, IReadOnlyCollection<string>? blocked, bool recovery = false)
	{
		ArgumentNullException.ThrowIfNull(plan, "plan");
		plan = plan with
		{
			Entries = plan.Entries.ToArray()
		};
		bool flag = plan.SchemaVersion != 1 || !Guid.TryParseExact(plan.Id, "N", out var _) || !Enum.IsDefined(plan.Mode);
		if (!flag)
		{
			int count = plan.Entries.Count;
			bool flag2 = ((count < 1 || count > 10000));
			flag = flag2;
		}
		if (flag || !string.Equals(ComputePlanHash(plan), plan.PlanHash, StringComparison.OrdinalIgnoreCase))
		{
			throw new InvalidDataException("The reviewed plan changed or is invalid; prepare and review a new plan.");
		}
		string text = ValidateLocal(plan.SourceDirectory, directory: true);
		string text2 = ValidateLocal(plan.OutputDirectory);
		if (File.Exists(text2))
		{
			throw new IOException("Output directory name is occupied by a file.");
		}
		if (plan.Mode == DrawingFolderOutputMode.RenameInPlace && !Paths.Equals(text, text2))
		{
			throw new InvalidDataException("In-place rename must keep the original root.");
		}
		HashSet<string> hashSet = new HashSet<string>(Paths);
		HashSet<string> hashSet2 = new HashSet<string>(Paths);
		HashSet<string> hashSet3 = new HashSet<string>(StringComparer.Ordinal);
		foreach (DrawingFolderOperationEntry entry in plan.Entries)
		{
			string text3 = ValidateLocal(entry.SourcePath);
			string text4 = ValidateLocal(entry.TargetPath);
			if (!hashSet3.Add(entry.RowId) || !hashSet.Add(text3) || !hashSet2.Add(text4) || !Contained(text3, text) || !Contained(text4, text2) || !Path.GetExtension(text3).Equals(".pdf", StringComparison.OrdinalIgnoreCase) || !Path.GetExtension(text4).Equals(".pdf", StringComparison.OrdinalIgnoreCase) || entry.SourceLength < 0 || entry.SourceSha256.Length != 64 || !entry.SourceSha256.All(Uri.IsHexDigit))
			{
				throw new InvalidDataException("Plan has duplicate, malformed or out-of-root PDF paths.");
			}
			if (plan.Mode == DrawingFolderOutputMode.RenameInPlace && !Paths.Equals(Path.GetDirectoryName(text3), Path.GetDirectoryName(text4)))
			{
				throw new InvalidDataException("In-place rename cannot move a file into another directory.");
			}
			if (plan.Mode == DrawingFolderOutputMode.RenameInPlace && !Directory.Exists(Path.GetDirectoryName(text4)))
			{
				throw new DirectoryNotFoundException("In-place source directory is missing.");
			}
			if (plan.Mode == DrawingFolderOutputMode.RenameInPlace)
			{
				CheckBlocked(text3, blocked);
			}
			CheckBlocked(text4, blocked);
		}
		if (!recovery)
		{
			ValidateDestinations(plan);
		}
		return plan;
	}

	private static void ValidateDestinations(DrawingFolderOperationPlan plan)
	{
		HashSet<string> hashSet = plan.Entries.Select((DrawingFolderOperationEntry e) => e.SourcePath).ToHashSet(Paths);
		foreach (DrawingFolderOperationEntry entry in plan.Entries)
		{
			if (Directory.Exists(entry.TargetPath))
			{
				throw new IOException("A directory occupies the output name: " + entry.TargetPath);
			}
			if (File.Exists(entry.TargetPath) && (plan.Mode != DrawingFolderOutputMode.RenameInPlace || !hashSet.Contains(entry.TargetPath)))
			{
				throw new IOException("Output already exists; no files were overwritten: " + entry.TargetPath);
			}
		}
	}

	private static async Task VerifyAsync(FileStream stream, long length, string expected, CancellationToken ct)
	{
		if (stream.Length != length)
		{
			throw new IOException("Source length changed after review.");
		}
		stream.Position = 0L;
		if (!Convert.ToHexString(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(continueOnCapturedContext: false)).Equals(expected, StringComparison.OrdinalIgnoreCase))
		{
			throw new IOException("Source contents changed after review.");
		}
		stream.Position = 0L;
	}

	public static string NormalizeUserPath(string path)
	{
		if (string.IsNullOrWhiteSpace(path) || path.Length > 32700 || path.IndexOf('\0') >= 0)
		{
			throw new InvalidDataException("The selected file path is empty or invalid.");
		}
		string text = path.Replace('/', '\\');
		if (text.StartsWith("\\\\?\\UNC\\", StringComparison.OrdinalIgnoreCase))
		{
			text = "\\\\" + text.Substring(8);
		}
		else if (text.StartsWith("\\\\?\\", StringComparison.Ordinal) && text.Length >= 7 && char.IsAsciiLetter(text[4]) && text[5] == ':' && text[6] == '\\')
		{
			text = text.Substring(4);
		}
		if (text.StartsWith("\\\\?\\", StringComparison.Ordinal) || text.StartsWith("\\\\.\\", StringComparison.Ordinal) || text.StartsWith("\\??\\", StringComparison.Ordinal) || path.Contains("://", StringComparison.Ordinal))
		{
			throw new InvalidDataException("Choose a filesystem folder, not a URL or a Windows device path.");
		}
		if (!Path.IsPathFullyQualified(text))
		{
			throw new InvalidDataException("Choose an absolute drive or shared-folder path.");
		}
		bool flag = text.StartsWith("\\\\", StringComparison.Ordinal);
		string[] array = text.Split('\\', StringSplitOptions.RemoveEmptyEntries);
		if (flag && (array.Length < 2 || array[0].Length == 0 || array[1].Length == 0))
		{
			throw new InvalidDataException("A shared-folder path must include its server and share name.");
		}
		for (int i = 0; i < array.Length; i++)
		{
			string text2 = array[i];
			if (!flag && i == 0 && text2.Length == 2 && char.IsAsciiLetter(text2[0]) && text2[1] == ':')
			{
				continue;
			}
			string text3 = text2.Split('.')[0];
			bool flag2 = text3.Equals("CON", StringComparison.OrdinalIgnoreCase) || text3.Equals("PRN", StringComparison.OrdinalIgnoreCase) || text3.Equals("AUX", StringComparison.OrdinalIgnoreCase) || text3.Equals("NUL", StringComparison.OrdinalIgnoreCase);
			if (!flag2)
			{
				bool flag3 = text3.Length == 4 && (text3.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || text3.StartsWith("LPT", StringComparison.OrdinalIgnoreCase));
				if (flag3)
				{
					bool flag4;
					switch (text3[3])
					{
					case '1':
					case '2':
					case '3':
					case '4':
					case '5':
					case '6':
					case '7':
					case '8':
					case '9':
					case '²':
					case '³':
					case '¹':
						flag4 = true;
						break;
					default:
						flag4 = false;
						break;
					}
					flag3 = flag4;
				}
				flag2 = flag3;
			}
			bool flag5 = flag2;
			flag2 = ((text2 == "." || text2 == ".."));
			if ((flag2 || text2.EndsWith(' ') || text2.EndsWith('.') || text2.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) | flag5)
			{
				throw new InvalidDataException("The selected filesystem path contains an invalid path segment.");
			}
		}
		return Path.TrimEndingDirectorySeparator(Path.GetFullPath(text));
	}

	private static string ValidateLocal(string path, bool directory = false)
	{
		string text = NormalizeUserPath(path);
		string text2 = text;
		while (!string.IsNullOrEmpty(text2))
		{
			if ((File.Exists(text2) || Directory.Exists(text2)) && (File.GetAttributes(text2) & FileAttributes.ReparsePoint) != 0)
			{
				throw new IOException("Symbolic links and reparse points are not permitted: " + text2);
			}
			if (text2 == Path.GetPathRoot(text2))
			{
				break;
			}
			text2 = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(text2));
		}
		if (directory && !Directory.Exists(text))
		{
			throw new DirectoryNotFoundException(text);
		}
		if (Path.GetFileName(text).IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 && !directory)
		{
			throw new InvalidDataException("Invalid destination file name.");
		}
		return Path.TrimEndingDirectorySeparator(text);
	}

	private static bool Contained(string path, string root)
	{
		return path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
	}

	private static void CheckBlocked(string path, IReadOnlyCollection<string>? blocked)
	{
		if (blocked != null && blocked.Any((string p) => Paths.Equals(Path.GetFullPath(p), Path.GetFullPath(path))))
		{
			throw new IOException("A source or destination is open in LYPDF: " + path);
		}
	}

	private static void RequireWindows()
	{
		if (!OperatingSystem.IsWindows())
		{
			throw new PlatformNotSupportedException("Identity-bound drawing file operations require Windows.");
		}
	}

	private static bool IsExpected(Exception ex)
	{
		if (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException || ex is ArgumentException || ex is OperationCanceledException || ex is AutomationException || ex is PlatformNotSupportedException || ex is JsonException || ex is KeyNotFoundException || ex is InvalidOperationException)
		{
			return true;
		}
		return false;
	}

	private static string Message(Exception ex)
	{
		if (!(ex is OperationCanceledException))
		{
			return ex.Message;
		}
		return "Operation cancelled; recovery was attempted.";
	}

	private static void ValidateStagePath(DrawingFolderOperationPlan plan, Entry entry)
	{
		string text = ValidateLocal(entry.StagePath);
		string directoryName = Path.GetDirectoryName((plan.Mode == DrawingFolderOutputMode.Copy) ? entry.Item.TargetPath : entry.Item.SourcePath);
		if (!Paths.Equals(Path.GetDirectoryName(text), directoryName) || !Path.GetFileName(text).StartsWith(".lypdf-" + plan.Id + "-", StringComparison.Ordinal) || !text.EndsWith(".tmp", StringComparison.Ordinal))
		{
			throw new InvalidDataException("Recovery staging path is not an owned operation path.");
		}
	}

	private static void EnsureDirectory(string path, List<SafeFileHandle> pins)
	{
		path = ValidateLocal(path);
		if (!Directory.Exists(path))
		{
			if (File.Exists(path))
			{
				throw new IOException("Output directory is occupied by a file: " + path);
			}
			EnsureDirectory(Path.GetDirectoryName(path) ?? throw new IOException("Invalid output directory."), pins);
			PinDirectories(path, pins);
			Directory.CreateDirectory(path);
			ValidateLocal(path, directory: true);
			PinDirectories(Path.Combine(path, ".lypdf-directory-check"), pins);
		}
	}

	private static void PinDirectories(string filePath, List<SafeFileHandle> pins)
	{
		filePath = ValidateLocal(filePath);
		string directoryName = Path.GetDirectoryName(filePath);
		while (!string.IsNullOrEmpty(directoryName))
		{
			SafeFileHandle safeFileHandle = CreateFile(directoryName, 128u, 3u, IntPtr.Zero, 3u, 35651584u, IntPtr.Zero);
			if (safeFileHandle.IsInvalid)
			{
				safeFileHandle.Dispose();
				throw new IOException("Cannot hold the file directory stable: " + directoryName, new Win32Exception(Marshal.GetLastWin32Error()));
			}
			if (!GetFileInformationByHandle(safeFileHandle, out var information) || (information.Attributes & 0x400) != 0)
			{
				safeFileHandle.Dispose();
				throw new IOException("The directory changed into a reparse point: " + directoryName);
			}
			pins.Add(safeFileHandle);
			if (!(directoryName == Path.GetPathRoot(directoryName)))
			{
				directoryName = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(directoryName));
				continue;
			}
			break;
		}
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
