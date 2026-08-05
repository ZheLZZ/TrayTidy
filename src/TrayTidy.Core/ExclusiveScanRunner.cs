namespace TrayTidy.Core;

public sealed class ExclusiveScanRunner : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _sync = new();
    private readonly TaskCompletionSource _disposeCompleted =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CancellationTokenSource? _current;
    private bool _disposeStarted;

    public async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken = default)
    {
        CancellationTokenSource? previous;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposeStarted, this);
            previous = _current;
        }
        TryCancel(previous);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        CancellationTokenSource? linked = null;
        try
        {
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposeStarted, this);
                linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                _current = linked;
            }
            return await operation(linked.Token).ConfigureAwait(false);
        }
        finally
        {
            lock (_sync) { if (ReferenceEquals(_current, linked)) _current = null; }
            linked?.Dispose();
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        CancellationTokenSource? current;
        var waitForExistingDispose = false;
        lock (_sync)
        {
            if (_disposeStarted)
            {
                current = null;
                waitForExistingDispose = true;
            }
            else
            {
                _disposeStarted = true;
                current = _current;
            }
        }

        if (waitForExistingDispose)
        {
            await _disposeCompleted.Task.ConfigureAwait(false);
            return;
        }

        try
        {
            TryCancel(current);
            await _gate.WaitAsync().ConfigureAwait(false);
            _gate.Release();
        }
        finally
        {
            _disposeCompleted.TrySetResult();
        }
    }

    private static void TryCancel(CancellationTokenSource? source)
    {
        if (source is null) return;
        try { source.Cancel(); }
        catch (ObjectDisposedException) { }
    }
}
