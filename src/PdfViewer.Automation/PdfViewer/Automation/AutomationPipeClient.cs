using System;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PdfViewer.Automation;

public sealed class AutomationPipeClient
{
	private readonly string _pipeName;

	private readonly string _token;

	public AutomationPipeClient(string pipeName, string token)
	{
		AutomationPipe.ValidateName(pipeName);
		AutomationTokenStore.ValidateToken(token);
		_pipeName = pipeName;
		_token = token;
	}

	public async Task<JsonElement> InvokeAsync(string toolName, JsonElement arguments, string? operationId = null, CancellationToken cancellationToken = default(CancellationToken))
	{
		AutomationProtocol.ValidateOperationId(operationId);
		JsonElement result;
		await using (NamedPipeClientStream pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
		{
			using CancellationTokenSource handshakeTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			handshakeTimeout.CancelAfter(TimeSpan.FromSeconds(10L));
			try
			{
				await pipe.ConnectAsync(5000, handshakeTimeout.Token).ConfigureAwait(continueOnCapturedContext: false);
			}
			catch (UnauthorizedAccessException ex)
			{
				// No handshake or tool request has been sent. Never retry with weaker pipe options.
				throw new AutomationException("IPC_ACCESS_DENIED", "系统拒绝连接本机自动化管道，尚未发送工具请求。请检查客户端与阅读器是否位于同一用户会话，且允许本机管道通信。", ex);
			}
			await AutomationPipe.WriteAsync(pipe, new AutomationHandshake(_token), handshakeTimeout.Token).ConfigureAwait(continueOnCapturedContext: false);
			EnsureSuccess(await AutomationPipe.ReadAsync<AutomationResponse>(pipe, handshakeTimeout.Token).ConfigureAwait(continueOnCapturedContext: false));
			await AutomationPipe.WriteAsync(pipe, new AutomationRequest(toolName, arguments, operationId), cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
			AutomationResponse automationResponse = await AutomationPipe.ReadAsync<AutomationResponse>(pipe, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
			EnsureSuccess(automationResponse);
			result = automationResponse.Result ?? AutomationJson.Serialize(new { });
		}
		return result;
	}

	private static void EnsureSuccess(AutomationResponse response)
	{
		if (response.ContractVersion != 1)
		{
			throw new AutomationException("CONTRACT_VERSION_UNSUPPORTED", "应用自动化接口版本不匹配。");
		}
		if (!response.Success)
		{
			throw new AutomationException(response.Error?.Code ?? "IPC_ERROR", response.Error?.Message ?? "本地调用失败。");
		}
	}
}
