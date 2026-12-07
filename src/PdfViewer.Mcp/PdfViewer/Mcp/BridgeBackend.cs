using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PdfViewer.Automation;

namespace PdfViewer.Mcp;

internal sealed class BridgeBackend(BridgeOptions options) : IAsyncDisposable
{
	private readonly SemaphoreSlim _startup = new SemaphoreSlim(1, 1);

	private AutomationPipeClient? _client;

	private Process? _worker;

	private string? _ownedTokenFile;

	private Task? _stderrPump;

	private Task? _stdoutPump;

	public async Task<JsonElement> InvokeAsync(string name, JsonElement arguments, CancellationToken cancellationToken)
	{
		if (!AutomationConfigurationStore.Load(options.ConfigPath).Enabled)
		{
			return JsonSerializer.SerializeToElement(new
			{
				error = new
				{
					code = "automation_disabled",
					message = "Enable local agent access in LYPDF settings or explicit local configuration first."
				}
			});
		}
		await EnsureClientAsync(cancellationToken);
		string operationId = ((arguments.TryGetProperty("operationId", out var value) && value.ValueKind == JsonValueKind.String) ? value.GetString() : null);
		return await _client.InvokeAsync(name, arguments, operationId, cancellationToken);
	}

	private async Task EnsureClientAsync(CancellationToken cancellationToken)
	{
		if (_client != null)
		{
			return;
		}
		await _startup.WaitAsync(cancellationToken);
		try
		{
			if (_client != null)
			{
				return;
			}
			if (options.Mode == "app")
			{
				_client = new AutomationPipeClient(options.PipeName, AutomationTokenStore.Load(options.TokenFile));
				return;
			}
			string text = options.WorkerPath ?? Path.Combine(AppContext.BaseDirectory, "worker", "LYPDF.Automation.Worker.exe");
			if (!File.Exists(text))
			{
				throw new FileNotFoundException("Automation Worker is missing. Install/publish the optional MCP component, or specify --worker.", text);
			}
			string text2 = "LYPDF.Automation.Worker." + Environment.ProcessId + "." + Guid.NewGuid().ToString("N");
			string text3 = Path.Combine(Path.GetDirectoryName(options.ConfigPath), "runtime");
			Directory.CreateDirectory(text3);
			_ownedTokenFile = Path.Combine(text3, "worker-" + Guid.NewGuid().ToString("N") + ".token");
			string token = AutomationTokenStore.LoadOrCreate(_ownedTokenFile);
			ProcessStartInfo processStartInfo = new ProcessStartInfo(text)
			{
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				RedirectStandardInput = true,
				WorkingDirectory = Path.GetDirectoryName(text)
			};
			string[] array = new string[8]
			{
				"--pipe",
				text2,
				"--token-file",
				_ownedTokenFile,
				"--config",
				options.ConfigPath,
				"--parent",
				Environment.ProcessId.ToString()
			};
			foreach (string item in array)
			{
				processStartInfo.ArgumentList.Add(item);
			}
			(string key, string? value)[] array2 = (from text4 in new string[12]
				{
					"SystemRoot", "WINDIR", "PATH", "TEMP", "TMP", "USERPROFILE", "LOCALAPPDATA", "APPDATA", "ProgramFiles", "ProgramFiles(x86)",
					"DOTNET_ROOT", "DOTNET_ROOT_X64"
				}
				select (key: text4, value: Environment.GetEnvironmentVariable(text4)) into x
				where x.value != null
				select x).ToArray();
			processStartInfo.Environment.Clear();
			(string, string)[] array3 = array2;
			for (int i = 0; i < array3.Length; i++)
			{
				var (key, value) = array3[i];
				processStartInfo.Environment[key] = value;
			}
			_worker = Process.Start(processStartInfo) ?? throw new IOException("Could not start Automation Worker.");
			_stderrPump = PumpAsync(_worker.StandardError);
			_stdoutPump = PumpAsync(_worker.StandardOutput);
			AutomationPipeClient client = new AutomationPipeClient(text2, token);
			Stopwatch deadline = Stopwatch.StartNew();
			Exception last = null;
			while (deadline.Elapsed < TimeSpan.FromSeconds(20L))
			{
				cancellationToken.ThrowIfCancellationRequested();
				if (_worker.HasExited)
				{
					throw new IOException($"Automation Worker exited ({_worker.ExitCode}).");
				}
				try
				{
					await client.InvokeAsync("lypdf_get_app_status", JsonSerializer.SerializeToElement(new { }), null, cancellationToken);
					_client = client;
					return;
				}
				catch (Exception ex) when ((ex is IOException || ex is TimeoutException))
				{
					last = ex;
				}
				await Task.Delay(150, cancellationToken);
			}
			throw new IOException("Automation Worker did not become ready.", last);
		}
		catch
		{
			await StopOwnedWorkerAsync();
			throw;
		}
		finally
		{
			_startup.Release();
		}
	}

	private static async Task PumpAsync(StreamReader reader)
	{
		while (true)
		{
			string text = await reader.ReadLineAsync();
			if (text == null)
			{
				break;
			}
			await Console.Error.WriteLineAsync("[worker] " + ((text.Length > 2048) ? text.Substring(0, 2048) : text));
		}
	}

	private async Task StopOwnedWorkerAsync()
	{
		Process worker = _worker;
		if (worker != null)
		{
			_worker = null;
			try
			{
				worker.StandardInput.Close();
			}
			catch (IOException)
			{
			}
			try
			{
				await worker.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5L));
			}
			catch (TimeoutException)
			{
			}
			try
			{
				if (!worker.HasExited)
				{
					worker.Kill(entireProcessTree: true);
				}
			}
			catch (InvalidOperationException)
			{
			}
			try
			{
				await worker.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3L));
			}
			catch (Exception)
			{
			}
			worker.Dispose();
		}
		if (_stderrPump != null)
		{
			try
			{
				await _stderrPump.WaitAsync(TimeSpan.FromSeconds(1L));
			}
			catch (Exception)
			{
			}
		}
		if (_stdoutPump != null)
		{
			try
			{
				await _stdoutPump.WaitAsync(TimeSpan.FromSeconds(1L));
			}
			catch (Exception)
			{
			}
		}
		if (_ownedTokenFile != null)
		{
			try
			{
				File.Delete(_ownedTokenFile);
			}
			catch (IOException)
			{
			}
		}
		_ownedTokenFile = null;
		_stderrPump = (_stdoutPump = null);
	}

	public async ValueTask DisposeAsync()
	{
		await StopOwnedWorkerAsync();
		_startup.Dispose();
	}
}
