using MeetingAssistant.Core.Providers;

namespace MeetingAssistant.Core.Analysis;

/// <summary>Local guardrails, not verified model capacity or pricing. Configure for the deployed model.</summary>
public sealed record AnalysisProviderOptions
{
    public TokenBudgetOptions Budget { get; init; } = new();
    public TokenPricing? Pricing { get; init; }
    public int MaximumRateLimitRetries { get; init; } = 1;
    public TimeSpan MaximumRetryDelay { get; init; } = TimeSpan.FromSeconds(30);
}

public sealed record AnalysisExecutionResult(ReportGenerationResult Generation, string Identity,
    TokenBudgetResult Budget, EstimatedCost? EstimatedMaximumCost, ProviderUsage Usage,
    EstimatedCost? UsageBasedEstimatedCost, IReadOnlyList<ReportValidationIssue> ValidationIssues);
