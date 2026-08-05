using TrayTidy.Core;

namespace TrayTidy.Infrastructure.Windows;

public sealed class SystemProcessGuard : ISystemProcessGuard
{
    private static readonly HashSet<string> ProtectedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Registry", "Idle", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "svchost",
        "dwm", "fontdrvhost", "audiodg", "sihost", "taskhostw", "explorer", "ctfmon", "SearchHost",
        "StartMenuExperienceHost", "ShellExperienceHost", "SecurityHealthService", "MsMpEng", "msiexec"
    };
    private static readonly string WindowsDirectory = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.Windows));

    public string? GetProtectionReason(ProcessSnapshot process)
    {
        if (process.Identity.ProcessId == Environment.ProcessId) return "TrayTidy 自身进程";
        if (process.SessionId == 0) return "Session 0 服务进程";
        if (!process.IsCurrentUserSession) return "其他用户会话进程";
        if (!process.IdentityReadable || string.IsNullOrWhiteSpace(process.ExecutablePath)) return "无法可靠读取进程身份或路径";
        if (ProtectedNames.Contains(process.ProcessName)) return "Windows 关键进程防御名单";
        var name = process.ProcessName;
        if (name.Contains("install", StringComparison.OrdinalIgnoreCase) || name.Contains("update", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("unins", StringComparison.OrdinalIgnoreCase)) return "安装、更新或卸载进程";
        try
        {
            var fullPath = Path.GetFullPath(process.ExecutablePath);
            if (fullPath.StartsWith(WindowsDirectory, StringComparison.OrdinalIgnoreCase)) return "Windows 系统目录组件";
        }
        catch { return "进程路径无法规范化"; }
        return null;
    }
}
