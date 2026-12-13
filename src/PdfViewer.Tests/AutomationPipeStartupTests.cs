using System.Security.Cryptography;
using System.Text.Json;
using PdfViewer.Automation;
using Xunit;

namespace PdfViewer.Tests;

public sealed class AutomationPipeStartupTests
{
    private sealed class UnusedBackend : IAutomationBackend
    {
        public Task<JsonElement> InvokeAsync(string name, JsonElement args, AutomationCallContext context,
            CancellationToken cancellationToken) => throw new InvalidOperationException("No tool should be invoked.");
    }

    private static AutomationPipeServer Create(string pipeName) => new(pipeName,
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)), new UnusedBackend(),
        new AutomationCallContext(new AutomationGrant(), "test"));

    [Fact]
    public async Task CancelledStartupCannotAdvertiseAListener()
    {
        await using var server = Create("LYPDF.Test." + Guid.NewGuid().ToString("N"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => server.StartAsync(new CancellationToken(true)));
    }

    [Fact]
    public async Task DisposedServerCannotRegisterAnotherListener()
    {
        var server = Create("LYPDF.Test." + Guid.NewGuid().ToString("N"));
        await server.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => server.StartAsync());
    }

    [Fact]
    public async Task DuplicateEndpointFailsAtStartupAndReleasesNoOtherListener()
    {
        string name = "LYPDF.Test." + Guid.NewGuid().ToString("N");
        await using (var owner = Create(name))
        {
            await owner.StartAsync();
            for (int i = 0; i < 2; i++)
            {
                await using var duplicate = Create(name);
                var failure = await Assert.ThrowsAsync<AutomationException>(() => duplicate.StartAsync());
                Assert.Contains(failure.Code, new[] { "IPC_LISTEN_DENIED", "IPC_LISTEN_FAILED" });
                Assert.DoesNotContain(name, failure.Message);
            }
        }
        await using var replacement = Create(name);
        await replacement.StartAsync();
    }
}
