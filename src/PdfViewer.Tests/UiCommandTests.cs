using PdfViewer.WinUI;
using Xunit;

namespace PdfViewer.Tests;

public sealed class UiCommandTests
{
    [Fact]
    public async Task StartsInCallerAndObservesDelayedFailureExactlyOnce()
    {
        var work = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var error = new InvalidOperationException();
        List<Exception> reports = [];
        int thread = Environment.CurrentManagedThreadId;
        int invokedOn = -1;
        var completion = UiCommand.RunAsync(() =>
        {
            invokedOn = Environment.CurrentManagedThreadId;
            return work.Task;
        }, reports.Add, nameof(StartsInCallerAndObservesDelayedFailureExactlyOnce));

        Assert.Equal(thread, invokedOn);
        Assert.False(completion.IsCompleted);
        Assert.Empty(reports);
        work.SetException(error);
        await completion;
        Assert.Same(error, Assert.Single(reports));
    }

    [Fact]
    public async Task CatchesFailureBeforeCommandCanReturnATask()
    {
        var error = new IOException();
        List<Exception> reports = [];
        await UiCommand.RunAsync(() => throw error, reports.Add, nameof(CatchesFailureBeforeCommandCanReturnATask));
        Assert.Same(error, Assert.Single(reports));
    }

    [Fact]
    public async Task HandlesCanceledTaskWithoutReportingAnError()
    {
        List<Exception> reports = [];
        await UiCommand.RunAsync(() => Task.FromCanceled(new CancellationToken(true)), reports.Add,
            nameof(HandlesCanceledTaskWithoutReportingAnError));
        Assert.Empty(reports);
    }

    [Fact]
    public async Task RequiredSelfTestReportsCanceledPhaseAsFailure()
    {
        List<Exception> reports = [];
        await UiCommand.RunAsync(() => Task.FromCanceled(new CancellationToken(true)), reports.Add,
            nameof(RequiredSelfTestReportsCanceledPhaseAsFailure), cancellationIsFailure: true);
        Assert.IsAssignableFrom<OperationCanceledException>(Assert.Single(reports));
    }

    [Fact]
    public async Task FaultedCancellationExceptionIsDistinctFromCanceledTask()
    {
        var failure = new OperationCanceledException();
        List<Exception> reports = [];
        await UiCommand.RunAsync(() => Task.FromException(failure), reports.Add,
            nameof(FaultedCancellationExceptionIsDistinctFromCanceledTask));
        Assert.Same(failure, Assert.Single(reports));
    }

    [Fact]
    public async Task ClosedWindowCannotPropagateSecondaryFailureToDispatcher()
    {
        bool notified = false;
        await UiCommand.RunAsync(() => Task.FromException(new IOException()), _ =>
        {
            notified = true;
            throw new ObjectDisposedException("window");
        }, nameof(ClosedWindowCannotPropagateSecondaryFailureToDispatcher));
        Assert.True(notified);
    }

    [Fact]
    public void SynchronousCallbackObservesFaultedOperation()
    {
        List<Exception> reports = [];
        UiCommand.Start(() => Task.CompletedTask, reports.Add);
        UiCommand.Start(() => Task.FromException(new IOException()), reports.Add);
        Assert.IsType<IOException>(Assert.Single(reports));
    }
}
