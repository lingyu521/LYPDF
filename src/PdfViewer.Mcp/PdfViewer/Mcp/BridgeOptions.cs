using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using PdfViewer.Automation;

namespace PdfViewer.Mcp;

internal sealed class BridgeOptions
{
	public const string HelpText = "LYPDF MCP local stdio bridge (no network listener)\nRun: LYPDF.Mcp.exe [--config <file>] [--mode worker] [--worker <exe>]\n     LYPDF.Mcp.exe --endpoint <LYPDF instance endpoint.json>\n     LYPDF.Mcp.exe --mode app --pipe <name> --token-file <protected file> [--config <file>]\nConfigure locally (disabled unless --enable is explicit):\n     LYPDF.Mcp.exe --configure [--config <file>] --workspace <directory> [--workspace <directory>]\n         [--output <directory>] [--allow-create] [--enable]\n--configure replaces the selected configuration. No tools can enable access or change roots.\nProduct tool stdout is MCP JSON only; diagnostic logs use stderr.\n--help / --version print human-readable output and exit.";

	public string ConfigPath { get; private set; } = AutomationConfigurationStore.DefaultPath;

	public string Mode { get; private set; } = "worker";

	public string? PipeName { get; private set; }

	public string? TokenFile { get; private set; }

	public string? Endpoint { get; private set; }

	public string? WorkerPath { get; private set; }

	public bool Help { get; private set; }

	public bool Version { get; private set; }

	public bool Configure { get; private set; }

	public bool Enable { get; private set; }

	public bool AllowCreate { get; private set; }

	public List<string> Workspaces { get; } = new List<string>();

	public List<string> Outputs { get; } = new List<string>();

	public static BridgeOptions Parse(string[] args)
	{
		BridgeOptions bridgeOptions = new BridgeOptions();
		int i;
		for (i = 0; i < args.Length; i++)
		{
			switch (args[i])
			{
			case "--help":
			case "-h":
				bridgeOptions.Help = true;
				break;
			case "--version":
				bridgeOptions.Version = true;
				break;
			case "--config":
				bridgeOptions.ConfigPath = Path.GetFullPath(Value());
				break;
			case "--mode":
				bridgeOptions.Mode = Value();
				break;
			case "--pipe":
				bridgeOptions.PipeName = Value();
				break;
			case "--token-file":
				bridgeOptions.TokenFile = Path.GetFullPath(Value());
				break;
			case "--endpoint":
				bridgeOptions.Endpoint = Path.GetFullPath(Value());
				bridgeOptions.Mode = "app";
				break;
			case "--worker":
				bridgeOptions.WorkerPath = Path.GetFullPath(Value());
				break;
			case "--configure":
				bridgeOptions.Configure = true;
				break;
			case "--enable":
				bridgeOptions.Enable = true;
				break;
			case "--allow-create":
				bridgeOptions.AllowCreate = true;
				break;
			case "--workspace":
				bridgeOptions.Workspaces.Add(Path.GetFullPath(Value()));
				break;
			case "--output":
				bridgeOptions.Outputs.Add(Path.GetFullPath(Value()));
				break;
			default:
				throw new ArgumentException("Unknown option: " + args[i]);
			}
		}
		string mode = bridgeOptions.Mode;
		if ((!(mode == "worker") && !(mode == "app")))
		{
			throw new ArgumentException("--mode must be worker or app.");
		}
		if (!bridgeOptions.Configure && !bridgeOptions.Help && !bridgeOptions.Version && (bridgeOptions.Enable || bridgeOptions.AllowCreate || bridgeOptions.Workspaces.Count > 0 || bridgeOptions.Outputs.Count > 0))
		{
			throw new ArgumentException("Permission flags require the explicit local --configure command.");
		}
		if (bridgeOptions.Endpoint != null)
		{
			bridgeOptions.LoadEndpoint();
		}
		if (!bridgeOptions.Configure && !bridgeOptions.Help && !bridgeOptions.Version && bridgeOptions.Mode == "app" && (string.IsNullOrWhiteSpace(bridgeOptions.PipeName) || bridgeOptions.TokenFile == null))
		{
			throw new ArgumentException("App mode requires --endpoint or both --pipe and --token-file.");
		}
		return bridgeOptions;
		string Value()
		{
			if (++i >= args.Length)
			{
				throw new ArgumentException("Missing value after " + args[i - 1]);
			}
			return args[i];
		}
	}

	private void LoadEndpoint()
	{
		byte[] array = File.ReadAllBytes(Endpoint);
		if (array.Length > 32768)
		{
			throw new InvalidDataException("Endpoint file too large.");
		}
		using JsonDocument jsonDocument = JsonDocument.Parse(array);
		JsonElement rootElement = jsonDocument.RootElement;
		if (rootElement.GetProperty("contractVersion").GetInt32() != 1)
		{
			throw new InvalidDataException("Unsupported endpoint contract.");
		}
		using Process process = Process.GetProcessById(rootElement.GetProperty("processId").GetInt32());
		DateTimeOffset dateTimeOffset = rootElement.GetProperty("processStartUtc").GetDateTimeOffset();
		if (process.HasExited || Math.Abs((process.StartTime.ToUniversalTime() - dateTimeOffset.UtcDateTime).TotalSeconds) > 1.0)
		{
			throw new InvalidDataException("The selected LYPDF instance is no longer running.");
		}
		PipeName = rootElement.GetProperty("pipeName").GetString() ?? throw new InvalidDataException("Missing pipe name.");
		TokenFile = Path.GetFullPath(rootElement.GetProperty("tokenFilePath").GetString() ?? throw new InvalidDataException("Missing token file."));
		ConfigPath = Path.GetFullPath(rootElement.GetProperty("configPath").GetString() ?? throw new InvalidDataException("Missing configuration path."));
	}
}
