using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace PdfViewer;

public static class SingleInstanceGate
{
	public const string ProtocolHeader = "LYPDF/1";

	private const string Ack = "OK";

	public const int DefaultConnectTimeoutMs = 1500;

	private const int MaxFilesPerMessage = 64;

	private static readonly object Sync = new object();

	private static string? _instanceKey;

	private static Mutex? _mutex;

	private static CancellationTokenSource? _cts;

	private static NamedPipeServerStream? _listening;

	private static string InstanceKey
	{
		get
		{
			lock (Sync)
			{
				if (_instanceKey != null)
				{
					return _instanceKey;
				}
				string text = FileAssociation.ResolveExePath();
				string s = ((text.Length == 0) ? "lypdf" : text).Replace('\\', '/').ToLowerInvariant();
				using MD5 mD = MD5.Create();
				byte[] array = mD.ComputeHash(Encoding.UTF8.GetBytes(s));
				StringBuilder stringBuilder = new StringBuilder(16);
				for (int i = 0; i < 8; i++)
				{
					stringBuilder.Append(array[i].ToString("x2"));
				}
				return _instanceKey = stringBuilder.ToString();
			}
		}
	}

	public static string DefaultMutexName => "Local\\LYPDF.SingleInstance." + InstanceKey;

	public static string DefaultPipeName => "LYPDF.Pipe." + InstanceKey;

	public static string EncodeMessage(IEnumerable<string>? paths)
	{
		List<string> list = new List<string>();
		if (paths != null)
		{
			foreach (string path in paths)
			{
				if (!string.IsNullOrWhiteSpace(path) && path.IndexOf('\n') < 0 && path.IndexOf('\r') < 0)
				{
					list.Add(path);
				}
			}
		}
		StringBuilder stringBuilder = new StringBuilder();
		stringBuilder.Append("LYPDF/1").Append('\n');
		stringBuilder.Append(list.Count).Append('\n');
		foreach (string item in list)
		{
			stringBuilder.Append(item).Append('\n');
		}
		return stringBuilder.ToString();
	}

	public static List<string> DecodeMessage(string? payload)
	{
		List<string> list = new List<string>();
		if (string.IsNullOrEmpty(payload))
		{
			return list;
		}
		string[] array = payload.Split('\n');
		int num = 0;
		if (num >= array.Length || array[num].TrimEnd('\r').Trim() != "LYPDF/1")
		{
			return list;
		}
		num++;
		if (num >= array.Length)
		{
			return list;
		}
		if (!int.TryParse(array[num].Trim(), out var result) || result < 0)
		{
			return list;
		}
		num++;
		int num2 = 0;
		while (num2 < result && num < array.Length)
		{
			string text = array[num].TrimEnd('\r');
			if (text.Length != 0)
			{
				list.Add(text);
			}
			num2++;
			num++;
		}
		return list;
	}

	public static bool TryForward(IReadOnlyList<string>? files, int timeoutMs = 1500, string? pipeName = null)
	{
		if (files == null || files.Count == 0)
		{
			return false;
		}
		string pipeName2 = pipeName ?? DefaultPipeName;
		try
		{
			using NamedPipeClientStream namedPipeClientStream = new NamedPipeClientStream(".", pipeName2, PipeDirection.InOut, PipeOptions.None);
			namedPipeClientStream.Connect(timeoutMs);
			TryGrantForegroundToPipeServer(namedPipeClientStream);
			using (StreamWriter streamWriter = new StreamWriter(namedPipeClientStream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), 1024, leaveOpen: true)
			{
				AutoFlush = true
			})
			{
				streamWriter.Write(EncodeMessage(files));
			}
			using StreamReader streamReader = new StreamReader(namedPipeClientStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, 1024, leaveOpen: true);
			Task<string> task = streamReader.ReadLineAsync();
			string text = null;
			if (task.Wait(timeoutMs))
			{
				text = task.Result;
			}
			else
			{
				task.ContinueWith((Task<string?> t) => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
			}
			if (text == null || text.Trim() != "OK")
			{
				Logger.Warn("管道转发未收到确认，回退为多实例启动");
				return false;
			}
			Logger.Info($"已向既有实例转发 {files.Count} 个文件");
			return true;
		}
		catch (TimeoutException)
		{
			Logger.Info("未找到可复用的 LYPDF 实例（连接超时），按新实例启动");
			return false;
		}
		catch (Exception ex2)
		{
			Logger.Warn("管道转发失败，按新实例启动：" + ex2.GetType().Name + ": " + ex2.Message);
			return false;
		}
	}

	private static void TryGrantForegroundToPipeServer(NamedPipeClientStream client)
	{
		if (!OperatingSystem.IsWindows())
		{
			return;
		}
		try
		{
			if (!GetNamedPipeServerProcessId(client.SafePipeHandle, out var serverProcessId))
			{
				Logger.Warn($"无法读取转发目标进程，继续文件投递：Win32={Marshal.GetLastWin32Error()}");
			}
			else if (serverProcessId == 0)
			{
				Logger.Warn("转发目标进程无效，继续文件投递");
			}
			else if (!AllowSetForegroundWindow(serverProcessId))
			{
				Logger.Info($"前台权限转交未获允许，继续文件投递：pid={serverProcessId} Win32={Marshal.GetLastWin32Error()}");
			}
			else
			{
				Logger.Info($"已向转发目标授予本次前台权限：pid={serverProcessId}");
			}
		}
		catch (Exception ex)
		{
			Logger.Warn("前台权限转交失败，继续文件投递：" + ex.GetType().Name + ": " + ex.Message);
		}
	}

	[DllImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);

	[DllImport("user32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool AllowSetForegroundWindow(uint processId);

	public static bool TryBecomePrimary(string? mutexName = null)
	{
		string name = mutexName ?? DefaultMutexName;
		try
		{
			Mutex mutex = new Mutex(initiallyOwned: false, name);
			try
			{
				if (!mutex.WaitOne(0))
				{
					mutex.Dispose();
					return false;
				}
			}
			catch (AbandonedMutexException)
			{
				Logger.Warn("检测到上一次实例异常退出，接管为主实例");
			}
			lock (Sync)
			{
				_mutex = mutex;
			}
			return true;
		}
		catch (Exception ex2)
		{
			Logger.Warn("创建单实例名量失败，退化为多实例启动：" + ex2.GetType().Name + ": " + ex2.Message);
			return false;
		}
	}

	public static void StartServer(Func<IReadOnlyList<string>, bool> acceptFiles, string? pipeName = null)
	{
		string name = pipeName ?? DefaultPipeName;
		CancellationTokenSource cancellationTokenSource;
		lock (Sync)
		{
			if (_cts != null)
			{
				Logger.Warn("单实例管道服务端已在运行，忽略重复启动");
				return;
			}
			cancellationTokenSource = (_cts = new CancellationTokenSource());
		}
		CancellationToken token = cancellationTokenSource.Token;
		Task.Run(() => ServerLoopAsync(name, token, acceptFiles), CancellationToken.None);
		Logger.Info("单实例管道服务端已启动：" + name);
	}

	private static async Task ServerLoopAsync(string pipeName, CancellationToken ct, Func<IReadOnlyList<string>, bool> acceptFiles)
	{
		while (!ct.IsCancellationRequested)
		{
			NamedPipeServerStream server = null;
			try
			{
				server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
				lock (Sync)
				{
					_listening = server;
				}
				await server.WaitForConnectionAsync(ct).ConfigureAwait(continueOnCapturedContext: false);
				List<string> list = await ReadMessageAsync(server, ct).ConfigureAwait(continueOnCapturedContext: false);
				bool accepted = list.Count > 0 && acceptFiles(list);
				using StreamWriter streamWriter = new StreamWriter(server, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), 1024, leaveOpen: true)
				{
					AutoFlush = true
				};
				streamWriter.WriteLine(accepted ? Ack : "RETRY");
			}
			catch (OperationCanceledException)
			{
				break;
			}
			catch (ObjectDisposedException)
			{
				break;
			}
			catch (IOException) when (ct.IsCancellationRequested)
			{
				break;
			}
			catch (Exception ex6)
			{
				Logger.Warn("单实例管道服务端异常（继续监听）：" + ex6.GetType().Name + ": " + ex6.Message);
			}
			finally
			{
				lock (Sync)
				{
					if (_listening == server)
					{
						_listening = null;
					}
				}
				try
				{
					server?.Dispose();
				}
				catch
				{
				}
			}
		}
	}

	private static async Task<List<string>> ReadMessageAsync(Stream stream, CancellationToken ct)
	{
		List<string> result = new List<string>();
		using StreamReader reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, 1024, leaveOpen: true);
		string text = await reader.ReadLineAsync(ct).ConfigureAwait(continueOnCapturedContext: false);
		if (text == null || text.Trim() != "LYPDF/1")
		{
			return result;
		}
		string text2 = await reader.ReadLineAsync(ct).ConfigureAwait(continueOnCapturedContext: false);
		if (text2 == null || !int.TryParse(text2.Trim(), out var count) || count < 0)
		{
			return result;
		}
		if (count > 64)
		{
			count = 64;
		}
		for (int i = 0; i < count; i++)
		{
			string text3 = await reader.ReadLineAsync(ct).ConfigureAwait(continueOnCapturedContext: false);
			if (text3 == null)
			{
				break;
			}
			if (text3.Length != 0)
			{
				result.Add(text3);
			}
		}
		return result;
	}

	public static void Shutdown()
	{
		CancellationTokenSource cts;
		NamedPipeServerStream listening;
		Mutex mutex;
		lock (Sync)
		{
			cts = _cts;
			_cts = null;
			listening = _listening;
			_listening = null;
			mutex = _mutex;
			_mutex = null;
		}
		try
		{
			cts?.Cancel();
		}
		catch
		{
		}
		try
		{
			listening?.Dispose();
		}
		catch
		{
		}
		try
		{
			mutex?.ReleaseMutex();
		}
		catch
		{
		}
		try
		{
			mutex?.Dispose();
		}
		catch
		{
		}
		try
		{
			cts?.Dispose();
		}
		catch
		{
		}
	}
}
