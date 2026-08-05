using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace TrayTidy.Core;

public static partial class ApplicationIdentity
{
    public static string CreateAppKey(ProcessSnapshot process)
    {
        if (!string.IsNullOrWhiteSpace(process.PackageFamilyName))
            return "pfn:" + process.PackageFamilyName.Trim().ToUpperInvariant();

        var path = NormalizeInstallIdentity(process.ExecutablePath);
        var product = Normalize(process.ProductName);
        var company = Normalize(process.CompanyName);
        var fallback = Normalize(process.ProcessName);
        var source = $"{path}|{product}|{company}|{fallback}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
        return "win:" + hash.ToLowerInvariant();
    }

    public static string GetDisplayName(ProcessSnapshot process)
    {
        var candidate = process.ProductName ?? process.FileDescription ?? process.ProcessName;
        return string.IsNullOrWhiteSpace(candidate) ? "未知应用" : candidate.Trim();
    }

    private static string NormalizeInstallIdentity(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        var full = path.Replace('/', '\\').Trim().ToUpperInvariant();
        var parts = full.Split('\\', StringSplitOptions.RemoveEmptyEntries).ToList();
        for (var i = 0; i < parts.Count - 1; i++)
        {
            if (VersionSegmentRegex().IsMatch(parts[i])) parts[i] = "{VERSION}";
        }
        return string.Join('\\', parts);
    }

    private static string Normalize(string? value) => value?.Trim().ToUpperInvariant() ?? string.Empty;

    [GeneratedRegex(@"^(?:APP-?)?V?\d+(?:[._-]\d+){1,4}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionSegmentRegex();
}
