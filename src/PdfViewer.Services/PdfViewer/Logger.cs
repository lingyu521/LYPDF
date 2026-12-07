using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace PdfViewer;

public static class Logger
{
	private static Channel<string>? _messages;
	private static Task? _writer;
	private static int _memHighLogged;

	public static void Init()
	{
		string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LYPDF");
		var messages = Channel.CreateBounded<string>(new BoundedChannelOptions(512)
		{
			SingleReader = true,
			FullMode = BoundedChannelFullMode.DropOldest
		});
		_messages = messages;
		_writer = Task.Run(() => WriteLogAsync(directory, messages.Reader));
		Info("=== App start ===");
	}

	public static void Disable()
	{
		Interlocked.Exchange(ref _messages, null)?.Writer.TryComplete();
		try { _writer?.Wait(300); }
		catch (AggregateException) { }
	}

	private static async Task WriteLogAsync(string directory, ChannelReader<string> reader)
	{
		string path = Path.Combine(directory, "app.log");
		using var gate = new Mutex(false, @"Local\LYPDF.AppLog");
		await foreach (string first in reader.ReadAllAsync())
		{
			bool acquired = false;
			try
			{
				try { acquired = gate.WaitOne(60); }
				catch (AbandonedMutexException) { acquired = true; }
				if (!acquired) continue;
				Directory.CreateDirectory(directory);
				if (File.Exists(path) && new FileInfo(path).Length >= 2_000_000)
				{
					File.Move(path, path + ".1", overwrite: true);
				}
				using var log = new StreamWriter(path, append: true);
				log.Write(first);
				for (int i = 0; i < 24 && reader.TryRead(out string? next); i++)
				{
					log.Write(next);
				}
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
			finally
			{
				if (acquired) gate.ReleaseMutex();
			}
		}
	}

	private static void Write(string level, string msg)
	{
		const int limit = 4000;
		string abbreviated = msg.Length > limit ? msg.Substring(0, limit) : msg;
		_messages?.Writer.TryWrite($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] [{Environment.ProcessId}#{Thread.CurrentThread.ManagedThreadId}] {abbreviated}\n");
	}

	public static void Info(string msg) => Write("INFO", msg);
	public static void Warn(string msg) => Write("WARN", msg);
	public static void Error(string msg) => Write("ERROR", msg);

	public static void Exception(string where, Exception ex)
	{
		Exception? failure = ex?.GetBaseException();
		if (failure != null)
		{
			Write("ERROR", $"{where}: {failure.GetType().Name}: {failure.Message}\n{failure.StackTrace}");
		}
	}

	public static void MemoryHigh(long totalBytes, int docCount)
	{
		if (Interlocked.Exchange(ref _memHighLogged, 1) == 0)
			Warn($"内存占用高：{totalBytes >> 20} MB across {docCount} docs（建议关闭不用的标签页）");
	}

	public static void ResetMemoryHigh() => Interlocked.Exchange(ref _memHighLogged, 0);
}
