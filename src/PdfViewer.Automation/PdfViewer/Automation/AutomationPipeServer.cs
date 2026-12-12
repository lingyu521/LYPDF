using System;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PdfViewer.Automation;

public sealed class AutomationPipeServer : IAsyncDisposable
{
	private readonly string _pipeName;

	private readonly string _token;

	private readonly IAutomationBackend _backend;

	private readonly Func<AutomationCallContext> _contextProvider;

	private readonly CancellationTokenSource _stop = new CancellationTokenSource();

	private Task? _running;

	private int _started;

	public AutomationPipeServer(string pipeName, string token, IAutomationBackend backend, AutomationCallContext context)
		: this(pipeName, token, backend, () => context)
	{
	}

	public AutomationPipeServer(string pipeName, string token, IAutomationBackend backend, Func<AutomationCallContext> contextProvider)
	{
		AutomationPipe.ValidateName(pipeName);
		AutomationTokenStore.ValidateToken(token);
		_pipeName = pipeName;
		_token = token;
		_backend = backend;
		_contextProvider = contextProvider;
	}

	public Task StartAsync(CancellationToken cancellationToken = default)
	{
		// WinUI publishes the endpoint immediately after this task completes.
		// Create the first listener synchronously so an unavailable pipe is never advertised.
		Task running = RunAsync(cancellationToken);
		return running.IsCompleted ? running : Task.CompletedTask;
	}

	public Task RunAsync(CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		_stop.Token.ThrowIfCancellationRequested();
		if (Interlocked.Exchange(ref _started, 1) != 0)
		{
			throw new InvalidOperationException("Automation pipe server already started.");
		}
		return _running = RunCoreAsync(cancellationToken, CreateListener());
	}

	private NamedPipeServerStream CreateListener()
	{
		try
		{
			return new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
				PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
		}
		catch (UnauthorizedAccessException ex)
		{
			throw new AutomationException("IPC_LISTEN_DENIED", "系统拒绝创建本机自动化管道。", ex);
		}
		catch (IOException ex)
		{
			throw new AutomationException("IPC_LISTEN_FAILED", "无法创建本机自动化管道，请检查实例是否已启动。", ex);
		}
	}

	private async Task RunCoreAsync(CancellationToken externalCancellation, NamedPipeServerStream? firstListener)
	{
		using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(externalCancellation, _stop.Token);
		CancellationToken cancellation = linked.Token;
		// Take ownership even if cancellation races the initial listener creation.
		do
		{
			await using NamedPipeServerStream pipe = firstListener ?? CreateListener();
			firstListener = null;
			try
			{
				await pipe.WaitForConnectionAsync(cancellation).ConfigureAwait(continueOnCapturedContext: false);
				AutomationPipe.VerifyLocalInteractiveSession(pipe);
				await ProcessConnectionAsync(pipe, cancellation).ConfigureAwait(continueOnCapturedContext: false);
			}
			catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
			{
				break;
			}
			catch (Exception ex2) when ((ex2 is IOException || ex2 is JsonException || ex2 is AutomationException || ex2 is OperationCanceledException))
			{
			}
		}
		while (!cancellation.IsCancellationRequested);
	}

	private async Task ProcessConnectionAsync(NamedPipeServerStream pipe, CancellationToken lifetime)
	{
		using CancellationTokenSource handshakeTimeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
		handshakeTimeout.CancelAfter(TimeSpan.FromSeconds(10L));
		AutomationHandshake automationHandshake = await AutomationPipe.ReadAsync<AutomationHandshake>(pipe, handshakeTimeout.Token, 4096).ConfigureAwait(continueOnCapturedContext: false);
		if (automationHandshake.ContractVersion != 1 || !AutomationTokenStore.FixedTimeEquals(automationHandshake.Token, _token))
		{
			AutomationError error = new AutomationError("AUTHENTICATION_FAILED", "本地认证失败。");
			await AutomationPipe.WriteAsync(pipe, new AutomationResponse(Success: false, null, error), handshakeTimeout.Token).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		await AutomationPipe.WriteAsync(pipe, new AutomationResponse(Success: true), handshakeTimeout.Token).ConfigureAwait(continueOnCapturedContext: false);
		using CancellationTokenSource requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
		requestTimeout.CancelAfter(TimeSpan.FromSeconds(15L));
		AutomationRequest automationRequest = await AutomationPipe.ReadAsync<AutomationRequest>(pipe, requestTimeout.Token).ConfigureAwait(continueOnCapturedContext: false);
		using CancellationTokenSource invocationCancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
		Task disconnect = WatchDisconnectAsync(pipe, invocationCancellation);
		AutomationResponse response;
		try
		{
			try
			{
				if (automationRequest.ContractVersion != 1)
				{
					throw new AutomationException("CONTRACT_VERSION_UNSUPPORTED", "应用自动化接口版本不匹配。");
				}
				if (string.IsNullOrWhiteSpace(automationRequest.ToolName) || automationRequest.ToolName.Length > 128 || automationRequest.Arguments.ValueKind != JsonValueKind.Object)
				{
					throw new AutomationException("INVALID_REQUEST", "工具名称或参数格式无效。");
				}
				AutomationProtocol.ValidateOperationId(automationRequest.OperationId);
				AutomationCallContext automationCallContext = _contextProvider() with
				{
					OperationId = automationRequest.OperationId
				};
				automationCallContext.Grant.RequireEnabled();
				response = new AutomationResponse(Success: true, await _backend.InvokeAsync(automationRequest.ToolName, automationRequest.Arguments, automationCallContext, invocationCancellation.Token).ConfigureAwait(continueOnCapturedContext: false));
			}
			catch (AutomationException ex)
			{
				AutomationError error = new AutomationError(ex.Code, ex.Message);
				response = new AutomationResponse(Success: false, null, error);
			}
			catch (OperationCanceledException)
			{
				AutomationError error = new AutomationError("CANCELLED", "操作已取消。");
				response = new AutomationResponse(Success: false, null, error);
			}
			catch (UnauthorizedAccessException)
			{
				response = new AutomationResponse(Success: false, null, new AutomationError(
					"PATH_ACCESS_DENIED", "系统拒绝访问文件或目录，请检查本地权限和已授权范围。"));
			}
			catch (Exception ex3) when ((ex3 is ArgumentException || ex3 is JsonException))
			{
				AutomationError error = new AutomationError("INVALID_ARGUMENT", "工具参数无效。");
				response = new AutomationResponse(Success: false, null, error);
			}
			catch (Exception)
			{
				AutomationError error = new AutomationError("INTERNAL_ERROR", "操作失败，请查看本地诊断信息。");
				response = new AutomationResponse(Success: false, null, error);
			}
		}
		finally
		{
			await invocationCancellation.CancelAsync().ConfigureAwait(continueOnCapturedContext: false);
			await disconnect.ConfigureAwait(continueOnCapturedContext: false);
		}
		int num = 0;
		try
		{
			await AutomationPipe.WriteAsync(pipe, response, lifetime).ConfigureAwait(continueOnCapturedContext: false);
		}
		catch (AutomationException ex5) when (ex5.Code == "FRAME_TOO_LARGE")
		{
			num = 1;
		}
		if (num == 1)
		{
			AutomationError error = new AutomationError("FRAME_TOO_LARGE", "结果超出本地接口限制，请分页或缩小范围。");
			await AutomationPipe.WriteAsync(pipe, new AutomationResponse(Success: false, null, error), lifetime).ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	private static async Task WatchDisconnectAsync(Stream pipe, CancellationTokenSource invocationCancellation)
	{
		try
		{
			await pipe.ReadAsync(new byte[1], invocationCancellation.Token).ConfigureAwait(continueOnCapturedContext: false);
			await invocationCancellation.CancelAsync().ConfigureAwait(continueOnCapturedContext: false);
		}
		catch (OperationCanceledException) when (invocationCancellation.IsCancellationRequested)
		{
		}
		catch (Exception ex2) when ((ex2 is IOException || ex2 is ObjectDisposedException))
		{
			await invocationCancellation.CancelAsync().ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	public async ValueTask DisposeAsync()
	{
		await _stop.CancelAsync().ConfigureAwait(continueOnCapturedContext: false);
		if (_running != null)
		{
			try
			{
				await _running.ConfigureAwait(continueOnCapturedContext: false);
			}
			catch (OperationCanceledException)
			{
			}
		}
		_stop.Dispose();
	}
}
