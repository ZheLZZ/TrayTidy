using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using TrayTidy.Core;

namespace TrayTidy.Infrastructure.AI;

public sealed class AiPayloadSanitizer
{
    private static readonly Regex WindowsPathPattern = new(
        @"(?i)(?:[a-z]:[\\/]|\\\\)[^\r\n\t,，;；\""']+",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    internal const int ShortTextLimit = 120;
    internal const int DescriptionLimit = 240;
    internal const int ProcessNameLimit = 80;
    internal const int MaximumProcessNames = 12;

    private readonly RecommendationOptions _options;
    private readonly TimeProvider _timeProvider;

    public AiPayloadSanitizer(RecommendationOptions? options = null, TimeProvider? timeProvider = null)
    {
        _options = options ?? new RecommendationOptions();
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public AiApplicationRequest Build(ApplicationGroup application, string requestId)
    {
        ArgumentNullException.ThrowIfNull(application);
        var primary = SelectMetadataSource(application);
        var processNames = application.Processes
            .Select(process => Path.GetFileName(process.ExecutablePath) ?? process.ProcessName)
            .Select(value => Clean(value, ProcessNameLimit))
            .Where(value => value.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaximumProcessNames)
            .ToList();

        var executableName = Clean(Path.GetFileName(application.PrimaryExecutablePath), ProcessNameLimit);
        if (executableName.Length == 0)
            executableName = processNames.FirstOrDefault() ?? string.Empty;

        var cpuThreshold = Math.Max(_options.MinimumCpuPercent,
            _options.CpuActiveCoreFractionPercent / Math.Max(1, Environment.ProcessorCount));
        var descriptor = new AiApplicationDescriptor
        {
            RequestId = Clean(requestId, 16),
            DisplayName = CleanDisplayName(application.DisplayName),
            ExecutableFileName = executableName,
            ProcessFileNames = processNames,
            ProductName = CleanNullable(primary?.ProductName, ShortTextLimit),
            FileDescription = CleanNullable(primary?.FileDescription, DescriptionLimit),
            CompanyName = CleanNullable(application.CompanyName ?? primary?.CompanyName, ShortTextLimit),
            PackageFamilyName = CleanNullable(application.PackageFamilyName, ShortTextLimit),
            ProcessCount = Math.Clamp(application.ProcessCount, 0, 999),
            MemoryBucket = GetMemoryBucket(application.TotalWorkingSetBytes),
            CpuActive = application.AverageCpuPercent >= cpuThreshold,
            IoActive = application.IoBytesPerSecond >= _options.IoActiveBytesPerSecond,
            HasVisibleWindow = application.HasVisibleWindow,
            IsForeground = application.IsCurrentForeground,
            HasModalWindow = application.HasModalWindow,
            HasActiveChildProcess = application.HasActiveChildProcess,
            AgeBucket = GetAgeBucket(_timeProvider.GetUtcNow() - application.EarliestProcessStartUtc),
            LocalRecommendationLevel = application.Recommendation.Level.ToString().ToLowerInvariant(),
            CloseCount = Math.Clamp(application.DecisionHistory?.CloseCount ?? 0, 0, 9999),
            KeepCount = Math.Clamp(application.DecisionHistory?.KeepCount ?? 0, 0, 9999)
        };
        return new AiApplicationRequest(application.AppKey, descriptor);
    }

    public static string Clean(string? value, int maximumLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        value = RedactLocalIdentifiers(value.Trim());
        var builder = new StringBuilder(Math.Min(value.Length, maximumLength));
        foreach (var rune in value.EnumerateRunes())
        {
            if (Rune.IsControl(rune)) continue;
            if (builder.Length + rune.Utf16SequenceLength > maximumLength) break;
            builder.Append(rune);
        }
        return builder.ToString().Trim();
    }

    private static string CleanDisplayName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var trimmed = value.Trim();
        if (Path.IsPathFullyQualified(trimmed)) trimmed = Path.GetFileName(trimmed);
        return Clean(trimmed, ShortTextLimit);
    }

    private static string RedactLocalIdentifiers(string value)
    {
        value = WindowsPathPattern.Replace(value, "[local-path]");
        var userName = Environment.UserName;
        if (userName.Length >= 3)
            value = value.Replace(userName, "[user]", StringComparison.OrdinalIgnoreCase);
        return value;
    }

    private static string? CleanNullable(string? value, int maximumLength)
    {
        var cleaned = Clean(value, maximumLength);
        return cleaned.Length == 0 ? null : cleaned;
    }

    private static ProcessSnapshot? SelectMetadataSource(ApplicationGroup application) => application.Processes
        .OrderByDescending(process => process.HasVisibleWindow)
        .ThenByDescending(process => !string.IsNullOrWhiteSpace(process.ProductName))
        .FirstOrDefault();

    private static string GetMemoryBucket(long bytes) => bytes switch
    {
        < 100L * 1024 * 1024 => "under_100_mb",
        < 500L * 1024 * 1024 => "100_to_499_mb",
        < 1024L * 1024 * 1024 => "500_to_1023_mb",
        _ => "1_gb_or_more"
    };

    private static string GetAgeBucket(TimeSpan age) => age switch
    {
        { TotalMinutes: < 1 } => "under_1_minute",
        { TotalMinutes: < 10 } => "1_to_9_minutes",
        { TotalHours: < 1 } => "10_to_59_minutes",
        { TotalHours: < 6 } => "1_to_5_hours",
        _ => "6_hours_or_more"
    };
}
