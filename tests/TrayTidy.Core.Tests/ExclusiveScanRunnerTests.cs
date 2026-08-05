using TrayTidy.Core;

namespace TrayTidy.Core.Tests;

public sealed class ExclusiveScanRunnerTests
{
    [Fact]
    public async Task Rescan_cancels_previous_and_never_runs_two_operations_concurrently()
    {
        await using var runner = new ExclusiveScanRunner();
        var active = 0; var maximum = 0; var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = runner.RunAsync(async token =>
        {
            var now = Interlocked.Increment(ref active); maximum = Math.Max(maximum, now); entered.SetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); return 1; }
            finally { Interlocked.Decrement(ref active); }
        });
        await entered.Task;
        var second = runner.RunAsync(async token =>
        {
            var now = Interlocked.Increment(ref active); maximum = Math.Max(maximum, now);
            try { await Task.Yield(); return 2; }
            finally { Interlocked.Decrement(ref active); }
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.Equal(2, await second); Assert.Equal(1, maximum);
    }

    [Fact]
    public async Task Dispose_cancels_and_waits_for_the_active_operation()
    {
        var runner = new ExclusiveScanRunner();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = runner.RunAsync(async token =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return 1;
        });
        await entered.Task;

        var dispose = runner.DisposeAsync().AsTask();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        await dispose;
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            runner.RunAsync(_ => Task.FromResult(2)));
    }
}
