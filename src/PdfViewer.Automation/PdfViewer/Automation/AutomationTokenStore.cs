using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace PdfViewer.Automation;

public static class AutomationTokenStore
{
	private struct DataBlob
	{
		public int Size;

		public nint Data;
	}

	public static string LoadOrCreate(string path)
	{
		if (File.Exists(path))
		{
			return Load(path);
		}
		EnsureWindows();
		Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
		string text = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
		byte[] array = Protect(Encoding.ASCII.GetBytes(text), decrypt: false);
		try
		{
			using FileStream fileStream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
			fileStream.Write(array);
			fileStream.Flush(flushToDisk: true);
			return text;
		}
		catch (IOException) when (File.Exists(path))
		{
			return Load(path);
		}
		finally
		{
			CryptographicOperations.ZeroMemory(array);
		}
	}

	public static string Load(string path)
	{
		EnsureWindows();
		FileInfo fileInfo = new FileInfo(path);
		bool flag = !fileInfo.Exists;
		if (!flag)
		{
			long length = fileInfo.Length;
			bool flag2 = ((length < 1 || length > 16384));
			flag = flag2;
		}
		if (flag)
		{
			throw new AutomationException("INVALID_TOKEN", "本地认证凭据不存在或无效。");
		}
		byte[] array = File.ReadAllBytes(path);
		byte[] array2 = null;
		try
		{
			array2 = Protect(array, decrypt: true);
			string text = Encoding.ASCII.GetString(array2);
			ValidateToken(text);
			return text;
		}
		finally
		{
			CryptographicOperations.ZeroMemory(array);
			if (array2 != null)
			{
				CryptographicOperations.ZeroMemory(array2);
			}
		}
	}

	public static bool FixedTimeEquals(string? candidate, string? expected)
	{
		if (candidate == null || expected == null)
		{
			return false;
		}
		byte[] array = null;
		byte[] array2 = null;
		try
		{
			array = Convert.FromBase64String(candidate);
			array2 = Convert.FromBase64String(expected);
			return array.Length == 32 && array2.Length == 32 && CryptographicOperations.FixedTimeEquals(array, array2);
		}
		catch (FormatException)
		{
			return false;
		}
		finally
		{
			if (array != null)
			{
				CryptographicOperations.ZeroMemory(array);
			}
			if (array2 != null)
			{
				CryptographicOperations.ZeroMemory(array2);
			}
		}
	}

	public static void ValidateToken(string token)
	{
		if (!FixedTimeEquals(token, token))
		{
			throw new AutomationException("INVALID_TOKEN", "认证凭据必须为随机生成的 256 位值。");
		}
	}

	private static void EnsureWindows()
	{
		if (!OperatingSystem.IsWindows())
		{
			throw new PlatformNotSupportedException("LYPDF 本地认证凭据使用 Windows 当前用户 DPAPI。");
		}
	}

	private static byte[] Protect(byte[] input, bool decrypt)
	{
		nint num = Marshal.AllocHGlobal(input.Length);
		DataBlob output = default;
		try
		{
			Marshal.Copy(input, 0, num, input.Length);
			DataBlob input2 = new DataBlob
			{
				Size = input.Length,
				Data = num
			};
			if (!(decrypt ? CryptUnprotectData(ref input2, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out output) : CryptProtectData(ref input2, "LYPDF local automation", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out output)))
			{
				throw new AutomationException("TOKEN_PROTECTION_FAILED", "无法读取当前 Windows 用户的本地认证凭据。");
			}
			byte[] array = new byte[output.Size];
			Marshal.Copy(output.Data, array, 0, output.Size);
			return array;
		}
		finally
		{
			for (int i = 0; i < input.Length; i++)
			{
				Marshal.WriteByte(num, i, 0);
			}
			Marshal.FreeHGlobal(num);
			if (output.Data != IntPtr.Zero)
			{
				LocalFree(output.Data);
			}
		}
	}

	[DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool CryptProtectData(ref DataBlob input, string description, nint entropy, nint reserved, nint prompt, int flags, out DataBlob output);

	[DllImport("crypt32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool CryptUnprotectData(ref DataBlob input, nint description, nint entropy, nint reserved, nint prompt, int flags, out DataBlob output);

	[DllImport("kernel32.dll")]
	private static extern nint LocalFree(nint memory);
}
