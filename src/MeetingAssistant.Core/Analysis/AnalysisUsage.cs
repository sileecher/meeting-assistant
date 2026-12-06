using System.Text.Json;

namespace MeetingAssistant.Core.Analysis;

/// <summary>Provider-reported token counts. Null means unavailable, never zero by assumption.</summary>
public sealed record ProviderUsage(string? Model, long? InputTokens, long? OutputTokens, long? TotalTokens,
    long? CachedInputTokens, long? ReasoningTokens = null)
{
    public static ProviderUsage Parse(JsonElement response)
    {
        static long? Count(JsonElement node, string name) => node.ValueKind == JsonValueKind.Object &&
            node.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
            value.TryGetInt64(out long count) && count >= 0 ? count : null;
        var model = response.TryGetProperty("model", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
        if (!response.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
            return new(model, null, null, null, null, null);
        long? cached = usage.TryGetProperty("prompt_tokens_details", out var details) ? Count(details, "cached_tokens") : null;
        long? reasoning = usage.TryGetProperty("completion_tokens_details", out var compDetails) ? Count(compDetails, "reasoning_tokens") : null;
        return new(model, Count(usage, "prompt_tokens"), Count(usage, "completion_tokens"), Count(usage, "total_tokens"), cached, reasoning);
    }
}

public sealed record TokenPricing(string Currency, decimal InputPerMillion, decimal OutputPerMillion,
    decimal? CachedInputPerMillion = null);
public sealed record EstimatedCost(decimal Amount, string Currency, string Basis, bool IsEstimated = true);

public static class AnalysisCost
{
    public static EstimatedCost Estimate(long input, long output, TokenPricing pricing, long cachedInput = 0,
        string basis = "estimated token usage")
    {
        if (input < 0 || output < 0 || cachedInput < 0 || cachedInput > input || pricing.InputPerMillion < 0 ||
            pricing.OutputPerMillion < 0 || pricing.CachedInputPerMillion < 0 || string.IsNullOrWhiteSpace(pricing.Currency))
            throw new ArgumentOutOfRangeException(nameof(pricing));
        return new(((input - cachedInput) * pricing.InputPerMillion +
            cachedInput * (pricing.CachedInputPerMillion ?? pricing.InputPerMillion) + output * pricing.OutputPerMillion) / 1_000_000m,
            pricing.Currency, basis);
    }

    public static EstimatedCost? FromProvider(ProviderUsage usage, TokenPricing pricing) =>
        usage.InputTokens is { } input && usage.OutputTokens is { } output &&
        (usage.CachedInputTokens ?? 0) <= input
            ? Estimate(input, output, pricing, usage.CachedInputTokens ?? 0, "provider-reported tokens; configured prices") : null;
}

// Billed cost is independent of token-based estimates and must come from independent billing evidence.
public sealed record ActualBilledCost(decimal Amount, string Currency, string BillingReference);
