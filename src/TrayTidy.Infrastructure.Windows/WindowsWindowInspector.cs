using System.Collections.Concurrent;

namespace TrayTidy.Infrastructure.Windows;

internal sealed class WindowsWindowInspector
{
    public IReadOnlyDictionary<int, WindowState> Capture()
    {
        var windows = new Dictionary<int, List<nint>>();
        NativeMethods.EnumWindows((handle, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(handle, out var pid);
            if (pid == 0) return true;
            if (!windows.TryGetValue((int)pid, out var list)) windows[(int)pid] = list = [];
            list.Add(handle);
            return true;
        }, nint.Zero);

        var result = new Dictionary<int, WindowState>();
        foreach (var pair in windows)
        {
            var visible = pair.Value.Where(NativeMethods.IsWindowVisible).ToList();
            var hasModal = visible.Any(IsLikelyDialog);
            result[pair.Key] = new WindowState(pair.Value, visible.Count > 0, hasModal, 0);
        }
        return result;
    }

    public static IReadOnlyList<nint> GetTopLevelWindows(IReadOnlySet<int> processIds)
    {
        var result = new List<nint>();
        NativeMethods.EnumWindows((handle, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(handle, out var pid);
            if (processIds.Contains((int)pid)) result.Add(handle);
            return true;
        }, nint.Zero);
        return result;
    }

    private static bool IsLikelyDialog(nint handle)
    {
        var className = new char[64];
        var length = NativeMethods.GetClassNameW(handle, className, className.Length);
        if (length > 0 && new string(className, 0, length).Equals("#32770", StringComparison.Ordinal))
            return true;

        // An owned tool window is not necessarily modal. A disabled owner is the stronger signal.
        var owner = NativeMethods.GetWindowLongPtr(handle, NativeMethods.GwlOwner);
        return owner != nint.Zero && !NativeMethods.IsWindowEnabled(owner);
    }
}

internal sealed record WindowState(IReadOnlyList<nint> Handles, bool HasVisibleWindow, bool HasModalWindow, int ConsecutiveUnresponsiveChecks);
