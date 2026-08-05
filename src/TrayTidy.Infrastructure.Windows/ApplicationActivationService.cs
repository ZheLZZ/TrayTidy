using TrayTidy.Core;

namespace TrayTidy.Infrastructure.Windows;

public sealed class ApplicationActivationService : IApplicationActivationService
{
    private const int SwRestore = 9;

    public bool TryActivate(ApplicationGroup application)
    {
        var processIds = application.Processes.Select(p => p.Identity.ProcessId).ToHashSet();
        var window = WindowsWindowInspector.GetTopLevelWindows(processIds)
            .FirstOrDefault(NativeMethods.IsWindowVisible);
        if (window == nint.Zero) return false;
        NativeMethods.ShowWindowAsync(window, SwRestore);
        return NativeMethods.SetForegroundWindow(window);
    }
}
