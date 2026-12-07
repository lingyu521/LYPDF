using System;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using PdfViewer.Automation;

namespace PdfViewer.Mcp;

internal static class Program
{
	internal static string VersionText => typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

	public static async Task<int> Main(string[] args)
	{
		try
		{
			BridgeOptions bridgeOptions = BridgeOptions.Parse(args);
			if (bridgeOptions.Help)
			{
				Console.WriteLine("LYPDF MCP local stdio bridge (no network listener)\nRun: LYPDF.Mcp.exe [--config <file>] [--mode worker] [--worker <exe>]\n     LYPDF.Mcp.exe --endpoint <LYPDF instance endpoint.json>\n     LYPDF.Mcp.exe --mode app --pipe <name> --token-file <protected file> [--config <file>]\nConfigure locally (disabled unless --enable is explicit):\n     LYPDF.Mcp.exe --configure [--config <file>] --workspace <directory> [--workspace <directory>]\n         [--output <directory>] [--allow-create] [--enable]\n--configure replaces the selected configuration. No tools can enable access or change roots.\nProduct tool stdout is MCP JSON only; diagnostic logs use stderr.\n--help / --version print human-readable output and exit.");
				return 0;
			}
			if (bridgeOptions.Version)
			{
				Console.WriteLine("LYPDF.Mcp " + VersionText + " contract=1 sdk=2.2.0");
				return 0;
			}
			if (bridgeOptions.Configure)
			{
				return Configure(bridgeOptions);
			}
			int result;
			await using (BridgeBackend backend = new BridgeBackend(bridgeOptions))
			{
				HostApplicationBuilder hostApplicationBuilder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
				{
					Args = Array.Empty<string>(),
					DisableDefaults = true
				});
				hostApplicationBuilder.Logging.ClearProviders();
				hostApplicationBuilder.Logging.AddConsole((ConsoleLoggerOptions log) =>
				{
					log.LogToStandardErrorThreshold = LogLevel.Trace;
				});
				hostApplicationBuilder.Logging.SetMinimumLevel(LogLevel.Warning);
				hostApplicationBuilder.Services.AddMcpServer((McpServerOptions server) =>
				{
					server.ServerInfo = new Implementation
					{
						Name = "LYPDF",
						Version = VersionText
					};
				}).WithStdioServerTransport().WithTools(ToolCatalog.Create(backend));
				using IHost host = hostApplicationBuilder.Build();
				await host.RunAsync();
				result = 0;
			}
			return result;
		}
		catch (Exception ex)
		{
			Console.Error.WriteLine("LYPDF MCP startup failed: " + ex.Message);
			return 2;
		}
	}

	private static int Configure(BridgeOptions options)
	{
		AutomationConfiguration automationConfiguration = new AutomationConfiguration
		{
			Enabled = options.Enable,
			WorkspaceRoots = options.Workspaces.ToArray(),
			OutputRoots = options.Outputs.ToArray(),
			AllowCreateOutputs = options.AllowCreate
		};
		AutomationConfigurationStore.CreateGrant(automationConfiguration);
		AutomationConfigurationStore.Save(automationConfiguration, options.ConfigPath);
		Console.WriteLine($"Configuration saved: {options.ConfigPath}; enabled={automationConfiguration.Enabled}; createOutputs={automationConfiguration.AllowCreateOutputs}");
		return 0;
	}
}
