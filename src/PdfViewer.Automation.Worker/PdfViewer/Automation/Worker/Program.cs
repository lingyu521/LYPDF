using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using PdfViewer.Services.Automation;

namespace PdfViewer.Automation.Worker;

internal static class Program
{
	public static async Task<int> Main(string[] args)
	{
		try
		{
			if (args.Length == 1 && args[0] == "--help")
			{
				Console.WriteLine("LYPDF Automation Worker (local authenticated pipe, no GUI/network)\n--pipe <name> --token-file <DPAPI protected token> [--config <file>] [--parent <pid>]\nThis executable is normally launched by LYPDF.Mcp; local automation is disabled by default.");
				return 0;
			}
			if (args.Length == 1 && args[0] == "--version")
			{
				Console.WriteLine("LYPDF.Automation.Worker " + typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion + " contract=1");
				return 0;
			}
			Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.Ordinal);
			int num;
			for (num = 0; num < args.Length; num++)
			{
				bool flag;
				switch (args[num])
				{
				case "--pipe":
				case "--token-file":
				case "--config":
				case "--parent":
					flag = true;
					break;
				default:
					flag = false;
					break;
				}
				if (!flag || ++num >= args.Length)
				{
					throw new ArgumentException("Invalid Worker arguments. Use --help.");
				}
				if (!values.TryAdd(args[num - 1], args[num]))
				{
					throw new ArgumentException("Duplicate Worker option.");
				}
			}
			string configPath = values.GetValueOrDefault("--config") ?? AutomationConfigurationStore.DefaultPath;
			string token = AutomationTokenStore.Load(Required("--token-file"));
			string scope = "worker-" + Guid.NewGuid().ToString("N");
			AutomationConfigurationStore.CreateGrant(AutomationConfigurationStore.Load(configPath)).RequireEnabled();
			CancellationTokenSource shutdown = new CancellationTokenSource();
			try
			{
				Console.CancelKeyPress += (object? _, ConsoleCancelEventArgs e) =>
				{
					e.Cancel = true;
					shutdown.Cancel();
				};
				Task task;
				if (!values.TryGetValue("--parent", out string value))
				{
					task = Task.CompletedTask;
				}
				else
				{
					task = Task.WhenAll(WatchParentAsync(int.Parse(value), shutdown), WatchStandardInputAsync(shutdown));
				}
				Task parentMonitor = task;
				using (PdfiumGate.Enter())
				{
					PdfiumNative.FPDF_InitLibrary();
				}
				try
				{
					await using FileAutomationBackend backend = new FileAutomationBackend(null, () => AutomationOcrFactory.CreateDefault(), () => AutomationConfigurationStore.CreateGrant(AutomationConfigurationStore.Load(configPath)), Path.Combine(Path.GetDirectoryName(Path.GetFullPath(configPath)), "worker-jobs"));
					Task configMonitor = WatchConfigurationAsync(configPath, scope, backend, shutdown.Token);
					await using AutomationPipeServer server = new AutomationPipeServer(Required("--pipe"), token, backend, () => new AutomationCallContext(AutomationConfigurationStore.CreateGrant(AutomationConfigurationStore.Load(configPath)), scope));
					try
					{
						await server.RunAsync(shutdown.Token);
					}
					catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
					{
					}
					finally
					{
						shutdown.Cancel();
						try
						{
							await configMonitor;
						}
						catch (OperationCanceledException)
						{
						}
					}
				}
				finally
				{
					shutdown.Cancel();
					using (PdfiumGate.Enter())
					{
						PdfiumNative.FPDF_DestroyLibrary();
					}
					try
					{
						await parentMonitor;
					}
					catch (OperationCanceledException)
					{
					}
				}
				return 0;
			}
			finally
			{
				if (shutdown != null)
				{
					((IDisposable)shutdown).Dispose();
				}
			}
			string Required(string key)
			{
				if (!values.TryGetValue(key, out string value2))
				{
					throw new ArgumentException("Required option: " + key);
				}
				return value2;
			}
		}
		catch (Exception ex4)
		{
			Console.Error.WriteLine("LYPDF Automation Worker failed: " + ex4.GetType().Name + ": " + ex4.Message);
			return 2;
		}
	}

	private static async Task WatchConfigurationAsync(string configPath, string scope, FileAutomationBackend backend, CancellationToken ct)
	{
		string fingerprint = Fingerprint();
		while (!ct.IsCancellationRequested)
		{
			await Task.Delay(500, ct);
			string text = Fingerprint();
			if (!(text == fingerprint))
			{
				fingerprint = text;
				backend.RevokeScope(scope);
			}
		}
		string Fingerprint()
		{
			try
			{
				if (!File.Exists(configPath))
				{
					return "missing";
				}
				if (new FileInfo(configPath).Length > 65536)
				{
					return "invalid_oversize";
				}
				return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(configPath)));
			}
			catch (IOException)
			{
				return "unreadable";
			}
			catch (UnauthorizedAccessException)
			{
				return "unreadable";
			}
		}
	}

	private static async Task WatchParentAsync(int parentId, CancellationTokenSource shutdown)
	{
		try
		{
			using Process parent = Process.GetProcessById(parentId);
			await parent.WaitForExitAsync(shutdown.Token);
			shutdown.Cancel();
		}
		catch (ArgumentException)
		{
			shutdown.Cancel();
		}
		catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
		{
		}
	}

	private static async Task WatchStandardInputAsync(CancellationTokenSource shutdown)
	{
		try
		{
			using Stream input = Console.OpenStandardInput();
			byte[] buffer = new byte[1];
			while (await input.ReadAsync(buffer, shutdown.Token) != 0)
			{
			}
			shutdown.Cancel();
		}
		catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
		{
		}
		catch (IOException)
		{
			shutdown.Cancel();
		}
	}
}
