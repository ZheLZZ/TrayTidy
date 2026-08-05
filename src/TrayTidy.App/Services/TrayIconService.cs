using System.Drawing;

namespace TrayTidy.App.Services;

public sealed class TrayIconService : IDisposable
{
    private readonly System.Windows.Forms.NotifyIcon _icon;
    private bool _disposed;

    public TrayIconService(Action open, Action scan, Action exit)
    {
        _icon = new System.Windows.Forms.NotifyIcon
        {
            Text = "后台整理",
            Icon = LoadTrayIcon()
        };
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("打开后台整理", null, (_, _) => open());
        menu.Items.Add("重新扫描", null, (_, _) => scan());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => exit());
        _icon.ContextMenuStrip = menu;
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == System.Windows.Forms.MouseButtons.Left) open();
        };
    }

    public void SetVisible(bool visible)
    {
        if (!_disposed) _icon.Visible = visible;
    }

    private static Icon LoadTrayIcon()
    {
        var resource = System.Windows.Application.GetResourceStream(
            new Uri("pack://application:,,,/Assets/TrayTidy_TrayIcon.ico"))
            ?? throw new InvalidOperationException("找不到托盘图标资源。");
        using var stream = resource.Stream;
        using var temporary = new Icon(stream);
        return (Icon)temporary.Clone();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _icon.Visible = false;
        _icon.Icon?.Dispose();
        _icon.ContextMenuStrip?.Dispose();
        _icon.Dispose();
    }
}
