using PotatoLauncher.LauncherEngine.Install;
using Xunit;

namespace PotatoLauncher.Tests.Engine;

public sealed class DownloadSchedulerTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task RunAsync_NeverExceedsConfiguredConcurrency(int maximum)
    {
        var scheduler = new DownloadScheduler(maximum);
        var active = 0;
        var peak = 0;
        var operations = Enumerable.Range(0, 24).Select(_ =>
            scheduler.RunAsync(async cancellationToken =>
            {
                var current = Interlocked.Increment(ref active);
                UpdateMaximum(ref peak, current);
                await Task.Delay(25, cancellationToken);
                Interlocked.Decrement(ref active);
            }, CancellationToken.None));

        await Task.WhenAll(operations);

        Assert.Equal(0, active);
        Assert.InRange(peak, 1, maximum);
        Assert.Equal(maximum, peak);
    }

    [Fact]
    public async Task WaitingOperation_CanBeCancelledWithoutReleasingAnotherOperation()
    {
        var scheduler = new DownloadScheduler(1);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = scheduler.RunAsync(async cancellationToken =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(cancellationToken);
        }, CancellationToken.None);
        await entered.Task;

        using var cancellation = new CancellationTokenSource();
        var second = scheduler.RunAsync(_ => Task.CompletedTask, cancellation.Token);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        release.TrySetResult();
        await first;
    }

    private static void UpdateMaximum(ref int target, int value)
    {
        while (true)
        {
            var current = Volatile.Read(ref target);
            if (value <= current || Interlocked.CompareExchange(ref target, value, current) == current)
                return;
        }
    }
}
