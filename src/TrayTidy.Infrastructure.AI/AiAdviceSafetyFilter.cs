using TrayTidy.Core;

namespace TrayTidy.Infrastructure.AI;

public sealed class AiAdviceSafetyFilter
{
    public AiApplicationInsight Apply(ApplicationGroup application, AiApplicationInsight insight)
    {
        if (insight.Advice != AiAdviceKind.CloseIfUnused) return insight;

        if (!application.IsIdentityReliable)
            return Downgrade(insight, AiAdviceKind.Unknown,
                "无法可靠识别应用身份，AI 说明仅供参考。");
        if (application.HasModalWindow)
            return Downgrade(insight, AiAdviceKind.KeepRunning,
                "当前应用可能正在等待确认，建议继续保留。");
        if (application.IsCurrentForeground || application.HasActiveChildProcess ||
            application.Recommendation.BlockingReasons.Any(IsActivityBlock))
            return Downgrade(insight, AiAdviceKind.KeepRunning,
                "当前检测到应用活动，建议继续保留。");
        if (application.IsProtected || application.Rule.Policy == AppCleanupPolicy.AlwaysKeep ||
            application.Recommendation.BlockingReasons.Count > 0)
            return Downgrade(insight, AiAdviceKind.KeepRunning,
                "本地保护规则要求继续保留此应用。");
        return insight;
    }

    private static bool IsActivityBlock(string reason) =>
        reason.Contains("活动", StringComparison.Ordinal) ||
        reason.Contains("正在使用", StringComparison.Ordinal) ||
        reason.Contains("刚启动", StringComparison.Ordinal) ||
        reason.Contains("等待", StringComparison.Ordinal);

    private static AiApplicationInsight Downgrade(
        AiApplicationInsight insight,
        AiAdviceKind advice,
        string adviceText) => insight with
        {
            Advice = advice,
            AdviceText = adviceText,
            Cautions = insight.Cautions.Take(2).ToList()
        };
}
