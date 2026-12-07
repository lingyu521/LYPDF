using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using PdfViewer.Automation;

namespace PdfViewer.Mcp;

internal sealed class BridgeTool(Tool tool, BridgeBackend backend, HashSet<string> allowed, string[] required) : McpServerTool
{
	public override Tool ProtocolTool => tool;

	public override IReadOnlyList<object> Metadata => Array.Empty<object>();

	public override async ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default(CancellationToken))
	{
		try
		{
			JsonElement arguments = JsonSerializer.SerializeToElement(request.Params?.Arguments ?? new Dictionary<string, JsonElement>());
			if (arguments.GetRawText().Length > 262144)
			{
				return Error("argument_limit", "Tool arguments exceed 256 KiB.");
			}
			foreach (JsonProperty item in arguments.EnumerateObject())
			{
				if (!allowed.Contains(item.Name))
				{
					return Error("unknown_argument", "Unknown argument: " + item.Name);
				}
			}
			string[] array = required;
			bool flag;
			foreach (string text in array)
			{
				flag = !arguments.TryGetProperty(text, out var value);
				if (!flag)
				{
					JsonValueKind valueKind = value.ValueKind;
					bool flag2 = ((valueKind == JsonValueKind.Undefined || valueKind == JsonValueKind.Null));
					flag = flag2;
				}
				if (flag && (!(text == "page") || !arguments.TryGetProperty("pageNumber", out var value2) || value2.ValueKind != JsonValueKind.Number))
				{
					return Error("missing_argument", "Required argument: " + text);
				}
			}
			if (arguments.TryGetProperty("page", out var value3) && arguments.TryGetProperty("pageNumber", out var value4) && value3.GetRawText() != value4.GetRawText())
			{
				return Error("conflicting_arguments", "page and pageNumber must identify the same page.");
			}
			JsonElement value5 = await backend.InvokeAsync(tool.Name, arguments, cancellationToken);
			flag = value5.ValueKind == JsonValueKind.Object;
			if (flag)
			{
				bool flag2 = value5.TryGetProperty("error", out var value6);
				if (flag2)
				{
					JsonValueKind valueKind = value6.ValueKind;
					bool flag3 = ((valueKind == JsonValueKind.Undefined || valueKind == JsonValueKind.Null));
					flag2 = !flag3;
				}
				flag = flag2 || (value5.TryGetProperty("ok", out var value7) && value7.ValueKind == JsonValueKind.False);
			}
			bool flag4 = flag;
			if (!flag4 && tool.Name == "lypdf_render_page" && value5.TryGetProperty("base64", out var value8) && value8.ValueKind == JsonValueKind.String)
			{
				byte[] array2 = Convert.FromBase64String(value8.GetString());
				JsonObject jsonObject = JsonNode.Parse(value5.GetRawText()).AsObject();
				jsonObject.Remove("base64");
				CallToolResult callToolResult = Result(JsonSerializer.SerializeToElement(jsonObject), isError: false);
				callToolResult.Content.Add(ImageContentBlock.FromBytes(array2, "image/png"));
				return callToolResult;
			}
			return Result(value5, flag4);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (AutomationException ex2)
		{
			return Error(ex2.Code, ex2.Message);
		}
		catch (Exception ex3)
		{
			await Console.Error.WriteLineAsync($"Tool {tool.Name} failed: {ex3.GetType().Name}: {ex3.Message}");
			return Error("backend_unavailable", "The selected LYPDF backend could not complete the request. Check the instance, local permission settings and diagnostic log; do not blindly retry writes.");
		}
	}

	private static CallToolResult Error(string code, string message)
	{
		return Result(JsonSerializer.SerializeToElement(new
		{
			error = new { code, message }
		}), isError: true);
	}

	private static CallToolResult Result(JsonElement value, bool isError)
	{
		CallToolResult callToolResult = new CallToolResult
		{
			IsError = isError,
			StructuredContent = value
		};
		List<ContentBlock> list =
		[
			new TextContentBlock
			{
				Text = value.GetRawText()
			},
		];
		callToolResult.Content = list;
		return callToolResult;
	}
}
