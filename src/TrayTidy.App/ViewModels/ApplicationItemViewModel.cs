using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using TrayTidy.Core;

namespace TrayTidy.App.ViewModels;

public sealed class ApplicationItemViewModel : ObservableObject
{
    private bool _isSelected;
    private AiApplicationInsight? _aiInsight;
    private bool _isAiAnalyzing;
    private bool _isAiPanelOpen;
    private string _aiErrorText = string.Empty;
    private readonly RecommendationOptions _options;

    public ApplicationItemViewModel(ApplicationGroup model, IApplicationIconProvider icons,
        RecommendationOptions? options = null)
    {
        Model = model;
        _options = options ?? new RecommendationOptions();
        _isSelected = model.Recommendation.IsPreselected && CanSelect;
        Icon = LoadIcon(icons.TryGetIconPng(model.PrimaryExecutablePath));
    }

    public ApplicationGroup Model { get; private set; }
    public string AppKey => Model.AppKey;
    public string DisplayName => Model.DisplayName;
    public ImageSource? Icon { get; }
    public int ProcessCount => Model.ProcessCount;
    public bool CanOpen => Model.HasVisibleWindow;
    public bool IsRecommended => Model.Recommendation.Level == RecommendationLevel.Recommended;
    public int RecommendationScore => Model.Recommendation.Score;
    public bool WasLastChosenForCleanup =>
        Model.DecisionHistory is { LastClosedAtUtc: { } lastClosed, LastDecisionAtUtc: { } lastDecision } &&
        lastClosed == lastDecision;
    public bool IsActive => Model.IsCurrentForeground || Model.HasActiveChildProcess ||
                            Model.AverageCpuPercent >= Math.Max(_options.MinimumCpuPercent,
                                _options.CpuActiveCoreFractionPercent / Math.Max(1, Environment.ProcessorCount)) ||
                            Model.IoBytesPerSecond >= _options.IoActiveBytesPerSecond;
    public bool CanSelect => !Model.IsProtected && Model.IsIdentityReliable;
    public AiApplicationInsight? AiInsight
    {
        get => _aiInsight;
        private set => SetProperty(ref _aiInsight, value);
    }

    public bool IsAiAnalyzing
    {
        get => _isAiAnalyzing;
        private set
        {
            if (SetProperty(ref _isAiAnalyzing, value)) NotifyAiProperties();
        }
    }

    public bool IsAiInsightVisible => _isAiPanelOpen &&
        (IsAiAnalyzing || AiInsight is not null || _aiErrorText.Length > 0);
    public string AiInsightText => IsAiAnalyzing && AiInsight is null
        ? "正在生成应用用途说明……"
        : _aiErrorText.Length > 0
            ? _aiErrorText
            : AiInsight is null
                ? string.Empty
                : $"{AiInsight.IdentifiedName}：{AiInsight.Description}";
    public string AiAdviceText => AiInsight?.AdviceText ?? string.Empty;
    public string AiConfidenceText => AiInsight?.Confidence switch
    {
        RecommendationConfidence.High => "较高置信度",
        RecommendationConfidence.Medium => "中等置信度",
        RecommendationConfidence.Low => "较低置信度",
        _ => string.Empty
    };

    public string StatusText
    {
        get
        {
            if (!Model.IsSamplingComplete || Model.Recommendation.Level == RecommendationLevel.InsufficientData)
                return "正在扫描";
            if (IsActive) return "正在活动";
            return Model.Recommendation.Level switch
            {
                RecommendationLevel.Recommended => "建议清理",
                RecommendationLevel.Optional => "可考虑清理",
                RecommendationLevel.Protected => "建议保留",
                _ => "建议保留"
            };
        }
    }

    public string StatusDetail
    {
        get
        {
            if (Model.Recommendation.BlockingReasons.Count > 0)
                return Model.Recommendation.BlockingReasons[0];
            if (Model.Recommendation.Reasons.Count > 0)
                return string.Join(" · ", Model.Recommendation.Reasons.Take(2));
            return "正在确认当前活动状态";
        }
    }

    public string NoticeText => Model.Anomalies.Count == 0
        ? string.Empty
        : string.Join(" · ", Model.Anomalies.Select(anomaly => $"{anomaly.Title}：{anomaly.RiskNotice}"));

    public string CompactDetailText => string.IsNullOrWhiteSpace(NoticeText)
        ? $"{StatusDetail} · {ResourceText}"
        : $"{NoticeText} · {ResourceText}";

    public string ResourceText
    {
        get
        {
            var processText = ProcessCount == 1 ? "1 个进程" : $"{ProcessCount} 个进程";
            return $"{FormatBytes(Model.TotalWorkingSetBytes)} · {processText} · CPU {Model.AverageCpuPercent:0.0}%";
        }
    }

    public string CategoryText => Model.Category switch
    {
        AppCategory.Task => "任务应用",
        AppCategory.Communication => "通讯应用",
        AppCategory.Resident => "常驻工具",
        _ => "用户应用"
    };

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, CanSelect && value);
    }

    public void UpdateRule(AppRule rule)
    {
        Model = Model with { Rule = rule, Policy = rule.Policy, Category = rule.Category };
        OnPropertyChanged(nameof(CategoryText));
        OnPropertyChanged(nameof(CanSelect));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusDetail));
    }

    public void ApplyAiInsight(AiApplicationInsight insight)
    {
        ArgumentNullException.ThrowIfNull(insight);
        if (!insight.AppKey.Equals(AppKey, StringComparison.OrdinalIgnoreCase)) return;
        _aiErrorText = string.Empty;
        AiInsight = insight;
        IsAiAnalyzing = false;
        NotifyAiProperties();
    }

    public void ClearAiInsight(string? message = null)
    {
        AiInsight = null;
        _aiErrorText = string.IsNullOrWhiteSpace(message) ? string.Empty : message.Trim();
        IsAiAnalyzing = false;
        NotifyAiProperties();
    }

    public void SetAiAnalyzing(bool value)
    {
        if (value) _aiErrorText = string.Empty;
        IsAiAnalyzing = value;
        NotifyAiProperties();
    }

    public void SetAiPanelOpen(bool value)
    {
        if (_isAiPanelOpen == value) return;
        _isAiPanelOpen = value;
        OnPropertyChanged(nameof(IsAiInsightVisible));
    }

    private void NotifyAiProperties()
    {
        OnPropertyChanged(nameof(AiInsight));
        OnPropertyChanged(nameof(IsAiInsightVisible));
        OnPropertyChanged(nameof(AiInsightText));
        OnPropertyChanged(nameof(AiAdviceText));
        OnPropertyChanged(nameof(AiConfidenceText));
    }

    private static ImageSource? LoadIcon(byte[]? bytes)
    {
        if (bytes is null) return null;
        try
        {
            using var stream = new MemoryStream(bytes);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.DecodePixelWidth = 32;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }

    public static string FormatBytes(long value) => value >= 1024L * 1024 * 1024
        ? $"{value / (1024d * 1024 * 1024):0.0} GB"
        : $"{Math.Max(0, value) / (1024d * 1024):0} MB";
}

public sealed class ProtectedApplicationItemViewModel : ObservableObject
{
    private string _displayName;

    public ProtectedApplicationItemViewModel(AppRule rule, string displayName)
    {
        Rule = rule;
        _displayName = displayName;
    }

    public AppRule Rule { get; private set; }
    public string AppKey => Rule.AppKey;
    public string DisplayName
    {
        get => _displayName;
        private set => SetProperty(ref _displayName, value);
    }

    public void Update(AppRule rule, string? displayName = null)
    {
        Rule = rule;
        if (!string.IsNullOrWhiteSpace(displayName)) DisplayName = displayName;
        OnPropertyChanged(nameof(AppKey));
    }
}
