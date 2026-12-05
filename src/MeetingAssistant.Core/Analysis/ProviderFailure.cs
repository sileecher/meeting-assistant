using System.Net;
using System.Text.Json;

namespace MeetingAssistant.Core.Analysis;

public enum ProviderFailureKind
{
    Authentication, RateLimit, QuotaExceeded, InvalidRequest, ContextLimit, Network,
    Timeout, MalformedResponse, Refusal, Cancellation, UnknownCompletion
}

public sealed class AnalysisProviderException(ProviderFailureKind kind, bool completionUnknown,
    HttpStatusCode? statusCode = null, ProviderUsage? usage = null, Exception? inner = null,
    IReadOnlyList<ReportValidationIssue>? validationIssues = null)
    : Exception($"Analysis provider failure: {kind}.", inner)
{
    public ProviderFailureKind Kind { get; } = kind;
    public bool CompletionUnknown { get; } = completionUnknown;
    public HttpStatusCode? StatusCode { get; } = statusCode;
    public ProviderUsage? Usage { get; } = usage;
    public IReadOnlyList<ReportValidationIssue> ValidationIssues { get; } = validationIssues ?? [];
}

public static class ProviderFailureClassifier
{
    public static AnalysisProviderException FromHttp(HttpStatusCode status, string body)
    {
        string? code = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object &&
                error.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String) code = c.GetString();
        }
        catch (JsonException) { }
        var kind = status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => ProviderFailureKind.Authentication,
            _ when code == "context_length_exceeded" => ProviderFailureKind.ContextLimit,
            HttpStatusCode.TooManyRequests when code is "insufficient_quota" or "billing_hard_limit_reached" => ProviderFailureKind.QuotaExceeded,
            HttpStatusCode.TooManyRequests => ProviderFailureKind.RateLimit,
            HttpStatusCode.RequestTimeout => ProviderFailureKind.Timeout,
            _ when (int)status >= 500 => ProviderFailureKind.UnknownCompletion,
            _ => ProviderFailureKind.InvalidRequest
        };
        return new(kind, kind is ProviderFailureKind.UnknownCompletion or ProviderFailureKind.Timeout, status);
    }

    public static AnalysisProviderException FromException(Exception error, CancellationToken callerToken) => error switch
    {
        OperationCanceledException when callerToken.IsCancellationRequested => new(ProviderFailureKind.Cancellation, true, inner: error),
        OperationCanceledException or TimeoutException => new(ProviderFailureKind.Timeout, true, inner: error),
        HttpRequestException => new(ProviderFailureKind.Network, true, inner: error),
        _ => new(ProviderFailureKind.UnknownCompletion, true, inner: error)
    };

    // Only an explicit temporary rejection is safe to repeat. Never retry ambiguous paid completions.
    public static bool CanRetry(AnalysisProviderException error, int retriesSoFar, int maximumRetries) =>
        maximumRetries is >= 0 and <= 2 && retriesSoFar >= 0 && retriesSoFar < maximumRetries &&
        error.Kind == ProviderFailureKind.RateLimit && !error.CompletionUnknown;
}
