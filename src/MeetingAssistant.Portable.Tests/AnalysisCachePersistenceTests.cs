using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Data;
using MeetingAssistant.Core.Models;
using Xunit;

namespace MeetingAssistant.Portable.Tests;

public sealed class AnalysisCachePersistenceTests : IDisposable
{
    private readonly string _tempDir;

    public AnalysisCachePersistenceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "MeetingAssistant_CacheTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
    }

    [Fact]
    public async Task Repository_PersistsAndRetrievesReportByAnalysisIdentity_WithUsageAndCost()
    {
        var settings = new AppSettings { DataDirectory = _tempDir };
        var repo = new SqliteMeetingRepository(settings);
        await repo.InitializeAsync();

        var meeting = new MeetingRecord { Id = "m-cache-1", Title = "Sprint 4B Review", Status = MeetingStatus.TranscriptReady };
        await repo.UpsertMeetingAsync(meeting);

        var identity = "SHA256_TEST_IDENTITY_ABC123";
        await repo.SaveReportAsync(new MeetingReportRecord
        {
            MeetingId = meeting.Id,
            Version = 1,
            InputFingerprint = "fp-1",
            MeetingType = MeetingTypeKind.Other,
            ReportJson = "{\"meeting_type\":\"status_update\"}",
            UnverifiedCount = 0,
            ModelName = "gpt-5.4-mini",
            AnalysisIdentity = identity,
            InputTokens = 1200,
            OutputTokens = 350,
            TotalTokens = 1550,
            CachedInputTokens = 200,
            EstimatedCostAmount = 0.00125m,
            EstimatedCostCurrency = "USD",
            EstimatedCostBasis = "provider-reported tokens; configured prices"
        });

        var cached = await repo.GetReportByAnalysisIdentityAsync(meeting.Id, identity);
        Assert.NotNull(cached);
        Assert.Equal(identity, cached!.AnalysisIdentity);
        Assert.Equal(1200, cached.InputTokens);
        Assert.Equal(350, cached.OutputTokens);
        Assert.Equal(1550, cached.TotalTokens);
        Assert.Equal(200, cached.CachedInputTokens);
        Assert.Equal(0.00125m, cached.EstimatedCostAmount);
        Assert.Equal("USD", cached.EstimatedCostCurrency);
        Assert.Equal("provider-reported tokens; configured prices", cached.EstimatedCostBasis);

        var miss = await repo.GetReportByAnalysisIdentityAsync(meeting.Id, "DIFFERENT_IDENTITY");
        Assert.Null(miss);
    }

    [Fact]
    public void AppSettings_CreateAnalysisProviderOptions_RespectsBudgetsAndOptionalPricing()
    {
        var settings = new AppSettings
        {
            AnalysisInputTokenLimit = 32_000,
            AnalysisOutputTokenLimit = 4_000,
            AnalysisContextWindow = 64_000,
            AnalysisInputPricePerMillion = 0.40m,
            AnalysisOutputPricePerMillion = 1.60m,
            AnalysisCachedInputPricePerMillion = 0.10m,
            AnalysisPriceCurrency = "USD"
        };

        var opts = settings.CreateAnalysisProviderOptions();
        Assert.Equal(32_000, opts.Budget.InputLimit);
        Assert.Equal(4_000, opts.Budget.OutputLimit);
        Assert.Equal(64_000, opts.Budget.ContextWindow);
        Assert.NotNull(opts.Pricing);
        Assert.Equal("USD", opts.Pricing!.Currency);
        Assert.Equal(0.40m, opts.Pricing.InputPerMillion);
        Assert.Equal(1.60m, opts.Pricing.OutputPerMillion);
        Assert.Equal(0.10m, opts.Pricing.CachedInputPerMillion);
    }

    [Fact]
    public void ProviderUsage_ParsesReasoningTokens_AndPreservesNullForUnknownUsage()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("""
            {
              "model": "gpt-5.4-mini-2026-01",
              "usage": {
                "prompt_tokens": 500,
                "completion_tokens": 180,
                "total_tokens": 680,
                "prompt_tokens_details": { "cached_tokens": 120 },
                "completion_tokens_details": { "reasoning_tokens": 64 }
              }
            }
            """);
        var parsed = MeetingAssistant.Core.Analysis.ProviderUsage.Parse(doc.RootElement);
        Assert.Equal(500, parsed.InputTokens);
        Assert.Equal(180, parsed.OutputTokens);
        Assert.Equal(680, parsed.TotalTokens);
        Assert.Equal(120, parsed.CachedInputTokens);
        Assert.Equal(64, parsed.ReasoningTokens);

        using var unknownDoc = System.Text.Json.JsonDocument.Parse("{\"model\":\"gpt-5.4-mini\"}");
        var unknown = MeetingAssistant.Core.Analysis.ProviderUsage.Parse(unknownDoc.RootElement);
        Assert.Null(unknown.InputTokens);
        Assert.Null(unknown.OutputTokens);
        Assert.Null(unknown.ReasoningTokens);
        Assert.Null(unknown.CachedInputTokens);
    }

    [Fact]
    public async Task Repository_RecordsSucceededAndFailedBillableAttempts_WithPricingSnapshot_AndAggregatesSummary()
    {
        var settings = new AppSettings { DataDirectory = _tempDir };
        var repo = new SqliteMeetingRepository(settings);
        await repo.InitializeAsync();
        await repo.UpsertMeetingAsync(new MeetingRecord { Id = "m-ledger-1", Title = "Ledger Test", Status = MeetingStatus.TranscriptReady });

        await repo.RecordAnalysisAttemptAsync(new AnalysisAttemptRecord
        {
            MeetingId = "m-ledger-1",
            AnalysisIdentity = "id-1",
            ConfiguredModel = "gpt-5.4-mini",
            ProviderModel = "gpt-5.4-mini-snap",
            Outcome = "Succeeded",
            InputTokens = 1000,
            OutputTokens = 200,
            ReasoningTokens = 40,
            CachedInputTokens = 100,
            TotalTokens = 1200,
            EstimatedCostAmount = 0.0007m,
            EstimatedCostCurrency = "USD",
            PricingSnapshotJson = "{\"Currency\":\"USD\",\"InputPerMillion\":0.40,\"OutputPerMillion\":1.60}"
        });
        await repo.RecordAnalysisAttemptAsync(new AnalysisAttemptRecord
        {
            MeetingId = "m-ledger-1",
            AnalysisIdentity = "id-2",
            ConfiguredModel = "gpt-5.4-mini",
            Outcome = "MalformedResponse",
            InputTokens = 800,
            OutputTokens = 150,
            ReasoningTokens = 20,
            TotalTokens = 950,
            EstimatedCostAmount = 0.0005m,
            EstimatedCostCurrency = "USD",
            PricingSnapshotJson = "{\"Currency\":\"USD\",\"InputPerMillion\":0.40,\"OutputPerMillion\":1.60}"
        });

        var attempts = await repo.GetAnalysisAttemptsAsync("m-ledger-1");
        Assert.Equal(2, attempts.Count);
        Assert.Contains(attempts, a => a.Outcome == "MalformedResponse" && a.ReasoningTokens == 20 && a.PricingSnapshotJson!.Contains("0.40"));

        var summary = await repo.GetAggregateUsageSummaryAsync();
        Assert.Equal(2, summary.TotalAttempts);
        Assert.Equal(1, summary.SucceededAttempts);
        Assert.Equal(1, summary.FailedBillableAttempts);
        Assert.Equal(1800, summary.KnownInputTokens);
        Assert.Equal(350, summary.KnownOutputTokens);
        Assert.Equal(60, summary.KnownReasoningTokens);
        Assert.Equal(0.0012m, summary.TotalEstimatedCost);
        Assert.Equal("USD", summary.CostCurrency);
    }
}
