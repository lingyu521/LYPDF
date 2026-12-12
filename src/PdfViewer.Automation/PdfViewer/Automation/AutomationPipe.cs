using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace PdfViewer.Automation;

internal static class AutomationPipe
{
	public static void ValidateName(string pipeName)
	{
		if (string.IsNullOrWhiteSpace(pipeName) || pipeName.Length > 180 || pipeName.Any((char c) =>
		{
			bool flag = char.IsAsciiLetterOrDigit(c);
			if (!flag)
			{
				bool flag2 = ((c == '-' || c == '.' || c == '_'));
				flag = flag2;
			}
			return !flag;
		}))
		{
			throw new AutomationException("INVALID_PIPE_NAME", "本地接口名称无效。");
		}
	}

	public static async Task<T> ReadAsync<T>(Stream stream, CancellationToken cancellationToken, int maximumBytes = 4194304)
	{
		byte[] header = new byte[4];
		await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
		int num = BinaryPrimitives.ReadInt32LittleEndian(header);
		if (num <= 0 || num > maximumBytes)
		{
			throw new AutomationException("FRAME_TOO_LARGE", "本地接口数据帧超出限制。");
		}
		byte[] payload = new byte[num];
		await stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
		T val = JsonSerializer.Deserialize<T>(payload, AutomationJson.Options);
		if (val == null)
		{
			throw new AutomationException("INVALID_REQUEST", "本地接口数据为空。");
		}
		return val;
	}

	public static async Task WriteAsync<T>(Stream stream, T value, CancellationToken cancellationToken)
	{
		byte[] payload = JsonSerializer.SerializeToUtf8Bytes(value, AutomationJson.Options);
		if (payload.Length > 4194304)
		{
			throw new AutomationException("FRAME_TOO_LARGE", "本地接口结果超出限制，请缩小范围。");
		}
		byte[] array = new byte[4];
		BinaryPrimitives.WriteInt32LittleEndian(array, payload.Length);
		await stream.WriteAsync(array, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
		await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
		await stream.FlushAsync(cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
	}

	public static void VerifyLocalInteractiveSession(NamedPipeServerStream pipe)
	{
		if (OperatingSystem.IsWindows())
		{
			StringBuilder stringBuilder = new StringBuilder(256);
			bool namedPipeClientComputerName = GetNamedPipeClientComputerName(pipe.SafePipeHandle, stringBuilder, (uint)stringBuilder.Capacity);
			int lastWin32Error = Marshal.GetLastWin32Error();
			if (namedPipeClientComputerName || lastWin32Error != 229 || !GetNamedPipeClientSessionId(pipe.SafePipeHandle, out var sessionId) || sessionId != (uint)Process.GetCurrentProcess().SessionId)
			{
				throw new AutomationException("REMOTE_CLIENT_DENIED", "仅允许当前用户交互会话中的本机连接。");
			}
		}
	}

	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool GetNamedPipeClientComputerName(SafePipeHandle pipe, StringBuilder computer, uint length);

	[DllImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool GetNamedPipeClientSessionId(SafePipeHandle pipe, out uint sessionId);
}
