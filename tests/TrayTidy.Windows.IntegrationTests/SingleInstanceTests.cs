using TrayTidy.Infrastructure.Windows;

namespace TrayTidy.Windows.IntegrationTests;

public sealed class SingleInstanceTests
{
    [Fact]
    public async Task Second_instance_notifies_existing_instance()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var mutexName = $"Local\\TrayTidy.Tests.{suffix}";
        var pipeName = $"TrayTidy.Tests.Activate.{suffix}";
        using var ownerReady = new ManualResetEventSlim();
        using var releaseOwner = new ManualResetEventSlim();
        var ownerThread = new Thread(() =>
        {
            using var mutex = new Mutex(false, mutexName);
            mutex.WaitOne();
            ownerReady.Set();
            releaseOwner.Wait();
            mutex.ReleaseMutex();
        })
        {
            IsBackground = true,
            Name = "TrayTidy test mutex owner"
        };
        ownerThread.Start();
        Assert.True(ownerReady.Wait(TimeSpan.FromSeconds(5)));

        try
        {
            await using var existing = new SingleInstanceService(mutexName, pipeName);
            await using var second = new SingleInstanceService(mutexName, pipeName);
            Assert.False(second.TryAcquire());
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var activated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            existing.ActivationRequested += (_, _) => activated.TrySetResult();
            var listener = existing.RunListenerAsync(cancellation.Token);
            await Task.Delay(50, cancellation.Token);
            await second.NotifyExistingAsync(cancellation.Token);
            await activated.Task.WaitAsync(TimeSpan.FromSeconds(3), cancellation.Token);
            cancellation.Cancel();
            await listener;
        }
        finally
        {
            releaseOwner.Set();
            Assert.True(ownerThread.Join(TimeSpan.FromSeconds(5)));
        }
    }

    [Fact]
    public async Task Existing_but_unowned_mutex_can_be_acquired()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var mutexName = $"Local\\TrayTidy.Tests.{suffix}";
        using var existingHandle = new Mutex(false, mutexName, out var createdNew);
        Assert.True(createdNew);

        await using var service = new SingleInstanceService(mutexName, $"TrayTidy.Tests.Activate.{suffix}");
        Assert.True(service.TryAcquire());
    }
}
