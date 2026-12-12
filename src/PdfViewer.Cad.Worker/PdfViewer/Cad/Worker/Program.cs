using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PdfViewer.Services.Cad;

namespace PdfViewer.Cad.Worker;

internal static class Program
{
	private sealed class InlineProgress(Action<CadProgress> report) : IProgress<CadProgress>
	{
		public void Report(CadProgress value)
		{
			report(value);
		}
	}

	public static async Task<int> Main(string[] args)
	{
		Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
		Console.InputEncoding = Encoding.UTF8;
		if (args.Length == 1 && args[0] == "--version")
		{
			Console.WriteLine("LYPDF.Cad.Worker " + typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion + " cad-contract=1");
			return 0;
		}
		if (args.Length == 1 && args[0] == "--help")
		{
			Console.WriteLine("LYPDF isolated CAD conversion worker\n--job-stdin: one bounded JSON job, JSONL progress/result on stdout. Normally launched by LYPDF; no GUI, network or shell commands.");
			return 0;
		}
		CancellationTokenSource lifetime = new CancellationTokenSource();
		try
		{
			Task parentMonitor = null;
			bool conversionStarted = false;
			int result2;
			try
			{
				if (args.Length != 1 || args[0] != "--job-stdin")
				{
					throw new ArgumentException("Invalid worker arguments.");
				}
				CadWorkerRequest cadWorkerRequest = JsonSerializer.Deserialize<CadWorkerRequest>(await ReadRequestAsync(lifetime.Token), CadConversionWorkerClient.JsonOptions) ?? throw new InvalidDataException("A CAD request is required.");
				if (cadWorkerRequest.ProtocolVersion != 1 || cadWorkerRequest.Options == null || cadWorkerRequest.ParentProcessId <= 0 || cadWorkerRequest.ParentProcessId == Environment.ProcessId)
				{
					throw new InvalidDataException("Invalid CAD worker request.");
				}
				Process parent = Process.GetProcessById(cadWorkerRequest.ParentProcessId);
				try
				{
					if (parent.StartTime.ToUniversalTime().Ticks != cadWorkerRequest.ParentStartTimeUtcTicks || parent.HasExited)
					{
						throw new InvalidDataException("The CAD worker parent identity changed.");
					}
					parentMonitor = Task.Run(async () =>
					{
						try
						{
							await parent.WaitForExitAsync(lifetime.Token);
							Environment.Exit(3);
						}
						catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
						{
						}
					});
					conversionStarted = true;
					using (PdfiumGate.Enter())
					{
						PdfiumNative.FPDF_InitLibrary();
					}
					try
					{
						InlineProgress progress = new InlineProgress((CadProgress p) =>
						{
							Emit(new CadWorkerMessage(1, "progress", p));
						});
						CadExportResult result = CadExportService.Export(cadWorkerRequest.InputPdfPath, cadWorkerRequest.OutputPath, cadWorkerRequest.Options, progress, lifetime.Token);
						Emit(new CadWorkerMessage(1, "result", null, result));
					}
					finally
					{
						using (PdfiumGate.Enter())
						{
							PdfiumNative.FPDF_DestroyLibrary();
						}
					}
					result2 = 0;
				}
				finally
				{
					if (parent != null)
					{
						((IDisposable)parent).Dispose();
					}
				}
			}
			catch (Exception error)
			{
				string errorCode = CadConversionErrors.Classify(error, conversionStarted);
				Emit(new CadWorkerMessage(1, "error", null, null, errorCode));
				result2 = 2;
			}
			finally
			{
				lifetime.Cancel();
				if (parentMonitor != null)
				{
					try
					{
						await parentMonitor;
					}
					catch (Exception)
					{
					}
				}
			}
			return result2;
		}
		finally
		{
			if (lifetime != null)
			{
				((IDisposable)lifetime).Dispose();
			}
		}
	}

	private static void Emit(CadWorkerMessage message)
	{
		string text = JsonSerializer.Serialize(message, CadConversionWorkerClient.JsonOptions);
		if (text.Length > 8388608)
		{
			throw new InvalidDataException("CAD response budget exceeded.");
		}
		Console.WriteLine(text);
		Console.Out.Flush();
	}

	private static async Task<byte[]> ReadRequestAsync(CancellationToken cancellationToken)
	{
		using Stream input = Console.OpenStandardInput();
		using MemoryStream bytes = new MemoryStream();
		byte[] buffer = new byte[4096];
		int num2;
		do
		{
			int num = await input.ReadAsync(buffer, cancellationToken);
			if (num == 0)
			{
				throw new InvalidDataException("A newline-terminated CAD request is required.");
			}
			num2 = Array.IndexOf(buffer, (byte)10, 0, num);
			int num3 = ((num2 < 0) ? num : num2);
			if (bytes.Length + num3 > 1048576)
			{
				throw new InvalidDataException("CAD request budget exceeded.");
			}
			bytes.Write(buffer, 0, num3);
		}
		while (num2 < 0);
		return bytes.ToArray();
	}
}
