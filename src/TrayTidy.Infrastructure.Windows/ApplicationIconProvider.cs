using System.Drawing;
using TrayTidy.Core;

namespace TrayTidy.Infrastructure.Windows;

public sealed class ApplicationIconProvider : IApplicationIconProvider
{
    public byte[]? TryGetIconPng(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath)) return null;
        try
        {
            using var icon = Icon.ExtractAssociatedIcon(executablePath);
            if (icon is null) return null;
            using var bitmap = icon.ToBitmap(); using var stream = new MemoryStream();
            bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png); return stream.ToArray();
        }
        catch { return null; }
    }
}
