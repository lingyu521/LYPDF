using System;
using System.Threading;

namespace PdfViewer;

public static class AppShellGuard
{
	public const string MutexName = "Local\\LYPDF.SetupGuard";

	private static Mutex? _guard;

	public static void Acquire()
	{
		try
		{
			_guard = new Mutex(initiallyOwned: false, "Local\\LYPDF.SetupGuard");
			Logger.Info("=== SetupGuard mutex held ===");
		}
		catch (Exception ex)
		{
			try
			{
				Logger.Warn("SetupGuard 互斥体创建失败（不影响本次启动）：" + ex.Message);
			}
			catch
			{
			}
		}
	}
}
