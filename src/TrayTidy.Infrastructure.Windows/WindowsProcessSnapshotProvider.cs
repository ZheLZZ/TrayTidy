using System.Diagnostics;
using Microsoft.Win32.SafeHandles;
using TrayTidy.Core;

namespace TrayTidy.Infrastructure.Windows;

public sealed class WindowsProcessSnapshotProvider : IProcessSnapshotProvider
{
    private readonly ISystemProcessGuard _guard;
    private readonly WindowsWindowInspector _windows = new();

    public WindowsProcessSnapshotProvider(ISystemProcessGuard guard) => _guard = guard;

    public Task<IReadOnlyList<ProcessSnapshot>> CaptureAsync(CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<ProcessSnapshot>>(() => Capture(cancellationToken), cancellationToken);

    private IReadOnlyList<ProcessSnapshot> Capture(CancellationToken cancellationToken)
    {
        var parentIds = CaptureParentIds();
        var windowStates = _windows.Capture();
        var foregroundPid = GetForegroundPid();
        var currentSession = Process.GetCurrentProcess().SessionId;
        var snapshots = new List<ProcessSnapshot>();

        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (process.SessionId != currentSession) continue;
                    var start = new DateTimeOffset(process.StartTime.ToUniversalTime(), TimeSpan.Zero);
                    var path = TryGetPath(process.Id, out var handle, out var critical, out var packageFamilyName);
                    using (handle)
                    {
                        var metadata = TryGetMetadata(path);
                        var io = default(NativeMethods.IoCounters);
                        var ioAvailable = handle is { IsInvalid: false } && NativeMethods.GetProcessIoCounters(handle, out io);
                        var state = windowStates.GetValueOrDefault(process.Id);
                        var snapshot = new ProcessSnapshot
                        {
                            Identity = new ProcessIdentity(process.Id, start),
                            ProcessName = process.ProcessName,
                            ParentProcessId = parentIds.GetValueOrDefault(process.Id),
                            SessionId = process.SessionId,
                            ExecutablePath = path,
                            FileDescription = metadata?.FileDescription,
                            ProductName = metadata?.ProductName,
                            CompanyName = metadata?.CompanyName,
                            WorkingSetBytes = Safe(() => process.WorkingSet64),
                            PrivateMemoryBytes = Safe(() => process.PrivateMemorySize64),
                            TotalProcessorTime = Safe(() => process.TotalProcessorTime),
                            ReadTransferCount = ioAvailable ? ToLong(io.ReadTransferCount) : 0,
                            WriteTransferCount = ioAvailable ? ToLong(io.WriteTransferCount) : 0,
                            HandleCount = (int)Safe(() => process.HandleCount),
                            HasExited = false,
                            HasVisibleWindow = state?.HasVisibleWindow == true,
                            HasTopLevelWindow = state is not null,
                            HasModalWindow = state?.HasModalWindow == true,
                            IsCurrentForeground = foregroundPid == process.Id,
                            IsCurrentUserSession = true,
                            IsSystemProtected = critical,
                            IsPackagedApp = packageFamilyName is not null,
                            PackageFamilyName = packageFamilyName,
                            IdentityReadable = !string.IsNullOrWhiteSpace(path),
                            IoCountersAvailable = ioAvailable,
                            ConsecutiveUnresponsiveChecks = state?.ConsecutiveUnresponsiveChecks ?? 0
                        };
                        var reason = _guard.GetProtectionReason(snapshot);
                        snapshots.Add(snapshot with { IsSystemProtected = snapshot.IsSystemProtected || reason is not null });
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                {
                    // A process may exit or become inaccessible between enumeration and inspection.
                }
            }
        }

        var byId = snapshots.ToDictionary(p => p.Identity.ProcessId);
        return snapshots.Select(p => p.ParentProcessId is int parentId && byId.TryGetValue(parentId, out var parent)
            ? p with { ParentStartTimeUtc = parent.Identity.StartTimeUtc }
            : p).ToList();
    }

    private static Dictionary<int, int?> CaptureParentIds()
    {
        var result = new Dictionary<int, int?>();
        using var snapshot = NativeMethods.CreateToolhelp32Snapshot(NativeMethods.Th32csSnapProcess, 0);
        if (snapshot.IsInvalid) return result;
        var entry = new NativeMethods.ProcessEntry32 { Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.ProcessEntry32>() };
        if (!NativeMethods.Process32FirstW(snapshot, ref entry)) return result;
        do
        {
            result[(int)entry.ProcessId] = entry.ParentProcessId == 0 ? null : (int)entry.ParentProcessId;
            entry.Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.ProcessEntry32>();
        } while (NativeMethods.Process32NextW(snapshot, ref entry));
        return result;
    }

    private static string? TryGetPath(int processId, out SafeProcessHandle? handle, out bool critical, out string? packageFamilyName)
    {
        critical = false; packageFamilyName = null;
        handle = NativeMethods.OpenProcess(NativeMethods.ProcessQueryLimitedInformation, false, processId);
        if (handle.IsInvalid) return null;
        try { NativeMethods.IsProcessCritical(handle, out critical); } catch { critical = false; }
        try
        {
            uint packageLength = 256; var packageBuffer = new char[packageLength];
            if (NativeMethods.GetPackageFamilyName(handle, ref packageLength, packageBuffer) == 0 && packageLength > 1)
                packageFamilyName = new string(packageBuffer, 0, (int)packageLength - 1);
        }
        catch { packageFamilyName = null; }
        var buffer = new char[32768]; uint length = (uint)buffer.Length;
        return NativeMethods.QueryFullProcessImageNameW(handle, 0, buffer, ref length) ? new string(buffer, 0, (int)length) : null;
    }

    private static FileVersionInfo? TryGetMetadata(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return FileVersionInfo.GetVersionInfo(path); } catch { return null; }
    }

    private static int? GetForegroundPid()
    {
        var handle = NativeMethods.GetForegroundWindow(); if (handle == nint.Zero) return null;
        NativeMethods.GetWindowThreadProcessId(handle, out var pid); return pid == 0 ? null : (int)pid;
    }

    private static long Safe(Func<long> read) { try { return read(); } catch { return 0; } }
    private static TimeSpan Safe(Func<TimeSpan> read) { try { return read(); } catch { return TimeSpan.Zero; } }
    private static int Safe(Func<int> read) { try { return read(); } catch { return 0; } }
    private static long ToLong(ulong value) => value > long.MaxValue ? long.MaxValue : (long)value;
}

public sealed class ForegroundWindowProvider : IForegroundWindowProvider
{
    public int? GetForegroundProcessId()
    {
        var handle = NativeMethods.GetForegroundWindow(); if (handle == nint.Zero) return null;
        NativeMethods.GetWindowThreadProcessId(handle, out var pid); return pid == 0 ? null : (int)pid;
    }
}
