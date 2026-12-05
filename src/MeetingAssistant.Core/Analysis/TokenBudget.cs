using System.Text;

namespace MeetingAssistant.Core.Analysis;

public sealed record TokenEstimate(long Tokens, string Method = "UTF-8 byte ceiling v1 (estimated)", bool IsEstimated = true);

public static class TokenEstimator
{
    // Deliberately pessimistic: one token per UTF-8 byte, rather than a language-specific chars/4 guess.
    // Not a model tokenizer or a guarantee about provider-added framing. Framing is reserved separately.
    public static TokenEstimate Estimate(string text) => new(Encoding.UTF8.GetByteCount(text));
}

public sealed record TokenBudgetOptions(long InputLimit = 64_000, int OutputLimit = 8_000,
    long ContextWindow = 80_000, int ModelOutputLimit = 8_000, int FramingReserve = 256);
public enum BudgetDisposition { Fits, RequiresChunkingOrReview }
public sealed record TokenBudgetResult(TokenEstimate Input, int ReservedOutput, BudgetDisposition Disposition, string? Reason);

public static class TokenBudget
{
    public static TokenBudgetResult Evaluate(string systemPrompt, string transcript, string schema, TokenBudgetOptions options)
    {
        if (options.InputLimit <= 0 || options.OutputLimit <= 0 || options.ContextWindow <= 0 ||
            options.ModelOutputLimit <= 0 || options.FramingReserve < 0 || options.OutputLimit > options.ModelOutputLimit ||
            options.OutputLimit > options.ContextWindow)
            throw new ArgumentOutOfRangeException(nameof(options), "Invalid token budget or output capacity.");
        long input = checked(TokenEstimator.Estimate(systemPrompt).Tokens + TokenEstimator.Estimate(transcript).Tokens +
                             TokenEstimator.Estimate(schema).Tokens + options.FramingReserve);
        string? reason = input > options.InputLimit ? "Estimated input exceeds the configured input limit." :
            input > options.ContextWindow - options.OutputLimit ? "Estimated input leaves insufficient reserved output capacity." : null;
        return new(new TokenEstimate(input), options.OutputLimit,
            reason is null ? BudgetDisposition.Fits : BudgetDisposition.RequiresChunkingOrReview, reason);
    }
}

public sealed class AnalysisBudgetException(TokenBudgetResult result) : InvalidOperationException(result.Reason)
{
    public TokenBudgetResult Result { get; } = result;
}
