using System.IO.Pipes;
using System.Text;
using TrayTidy.Core;

namespace TrayTidy.Infrastructure.Windows;

public sealed class SingleInstanceService : ISingleInstanceService
{
    private const string DefaultMutexName = "Local\\TrayTidy.SingleInstance.v1";
    private const string DefaultPipeName = "TrayTidy.Activate.v1";
    private readonly string _mutexName;
    private readonly string _pipeName;
    private Mutex? _mutex;
    private bool _ownsMutex;

    public SingleInstanceService() : this(DefaultMutexName, DefaultPipeName) { }

    public SingleInstanceService(string mutexName, string pipeName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mutexName);
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        _mutexName = mutexName;
        _pipeName = pipeName;
    }

    public event EventHandler? ActivationRequested;

    public bool TryAcquire()
    {
        if (_mutex is not null) return _ownsMutex;

        _mutex = new Mutex(false, _mutexName);
        try
        {
            _ownsMutex = _mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            // WaitOne transfers ownership to this thread when the previous owner crashed.
            _ownsMutex = true;
        }
        return _ownsMutex;
    }

    public async Task NotifyExistingAsync(CancellationToken cancellationToken = default)
    {
        await using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.Out, PipeOptions.Asynchronous);
        try
        {
            await client.ConnectAsync(1500, cancellationToken).ConfigureAwait(false);
            await client.WriteAsync(Encoding.UTF8.GetBytes("ACTIVATE\n"), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException) { }
    }

    public async Task RunListenerAsync(CancellationToken cancellationToken = default)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await using var server = new NamedPipeServerStream(_pipeName, PipeDirection.In, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            try
            {
                await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                var buffer = new byte[32];
                var count = await server.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (count > 0 && Encoding.UTF8.GetString(buffer, 0, count).StartsWith("ACTIVATE", StringComparison.Ordinal))
                    ActivationRequested?.Invoke(this, EventArgs.Empty);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
            catch (IOException) { }
        }
    }

    public ValueTask DisposeAsync()
    {
        if (_ownsMutex) { try { _mutex?.ReleaseMutex(); } catch (ApplicationException) { } }
        _mutex?.Dispose(); _mutex = null; _ownsMutex = false;
        return ValueTask.CompletedTask;
    }
}
