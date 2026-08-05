using TrayTidy.Core;
using TrayTidy.Infrastructure.Windows;

namespace TrayTidy.Windows.IntegrationTests;

public sealed class SystemGuardTests
{
    private readonly SystemProcessGuard _guard = new();

    [Fact] public void Critical_name_is_hard_protected() => Assert.NotNull(_guard.GetProtectionReason(Snapshot("svchost", @"C:\Windows\System32\svchost.exe")));
    [Fact] public void Session_zero_is_hard_protected() => Assert.NotNull(_guard.GetProtectionReason(Snapshot("service", @"C:\Apps\service.exe", 0, true)));
    [Fact] public void Other_user_session_is_hard_protected() => Assert.NotNull(_guard.GetProtectionReason(Snapshot("other", @"C:\Apps\other.exe", 2, false)));
    [Fact] public void Missing_path_is_hard_protected() => Assert.NotNull(_guard.GetProtectionReason(Snapshot("unknown", null)));

    private static ProcessSnapshot Snapshot(string name, string? path, int session = 1, bool current = true) => new()
    {
        Identity = new ProcessIdentity(50000, DateTimeOffset.UtcNow.AddHours(-1)),
        ProcessName = name,
        SessionId = session,
        ExecutablePath = path,
        IsCurrentUserSession = current,
        IdentityReadable = path is not null
    };
}
