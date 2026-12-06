using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MeetingAssistant.Core.Analysis;
using MeetingAssistant.Core.Config;
using Microsoft.Extensions.Logging;

namespace MeetingAssistant.Core.Providers;

/// <summary>Single-request bilingual analysis with local budget and source-reference validation.</summary>
public sealed class OpenAiGpt54MiniProvider : IReportProvider
{
    private readonly HttpClient _http;
    private readonly AppSettings _settings;
    private readonly ISecretStore _secretStore;
    private readonly ILogger<OpenAiGpt54MiniProvider> _logger;
    private readonly AnalysisProviderOptions _options;
    private readonly ConcurrentDictionary<string, byte> _inFlight = new(StringComparer.Ordinal);

    public string ModelName => _settings.OpenAiReportModel;

    public OpenAiGpt54MiniProvider(HttpClient httpClient, AppSettings settings, ISecretStore secretStore,
        ILogger<OpenAiGpt54MiniProvider> logger, AnalysisProviderOptions? options = null)
    {
        _http = httpClient;
        _settings = settings;
        _secretStore = secretStore;
        _logger = logger;
        _options = options ?? settings.CreateAnalysisProviderOptions();
        if (_options.MaximumRateLimitRetries is < 0 or > 2 || _options.MaximumRetryDelay < TimeSpan.Zero ||
            _options.MaximumRetryDelay > TimeSpan.FromSeconds(30))
            throw new ArgumentOutOfRangeException(nameof(options));
        if (_options.Pricing is { } pricing) _ = AnalysisCost.Estimate(0, 0, pricing);
    }

    public async Task<ReportGenerationResult> GenerateBilingualReportAsync(ReportGenerationRequest request,
        CancellationToken ct = default) => (await GenerateAnalysisAsync(request, ct).ConfigureAwait(false)).Generation;

    /// <summary>Opt-in metadata contract; IReportProvider and existing domain/persistence contracts remain intact.</summary>
    public async Task<AnalysisExecutionResult> GenerateAnalysisAsync(ReportGenerationRequest request, CancellationToken ct = default,
        IEnumerable<long>? excludedSegmentIds = null)
    {
        ct.ThrowIfCancellationRequested();
        var prepared = TranscriptPreparation.Prepare(request);
        var schema = BuildStrictReportJsonSchema();
        var systemPrompt = BuildSystemPrompt();
        string model = ModelName;
        string endpoint = _settings.OpenAiApiBaseUrl.TrimEnd('/');
        var budget = TokenBudget.Evaluate(systemPrompt, prepared.Json, schema.ToJsonString(), _options.Budget);
        if (budget.Disposition != BudgetDisposition.Fits) throw new AnalysisBudgetException(budget);
        if (!request.ActiveSegments.Any(s => !prepared.ExcludedSegmentIds.Contains(s.Id)))
            throw new ArgumentException("No included transcript segments.", nameof(request));
        var reasoningEffort = string.IsNullOrWhiteSpace(_settings.OpenAiReasoningEffort) ? "none" : _settings.OpenAiReasoningEffort.Trim();
        var configuration = new AnalysisConfiguration(model, endpoint, ReportPrompt.Version, ReportPrompt.SchemaVersion,
            ["tr", "en"], _options.Budget.OutputLimit, new Dictionary<string, string> { ["reasoning_effort"] = reasoningEffort });
        string identity = AnalysisIdentity.Compute(prepared, configuration, excludedSegmentIds, systemPrompt, schema.ToJsonString());
        var apiKey = _secretStore.Load().OpenAiApiKey;
        if (string.IsNullOrWhiteSpace(apiKey)) throw new AnalysisProviderException(ProviderFailureKind.Authentication, false);
        if (!_inFlight.TryAdd(identity, 0)) throw new AnalysisAlreadyRunningException(identity);
        try
        {
            var body = new JsonObject
            {
                ["model"] = model,
                ["store"] = false,
                ["reasoning_effort"] = reasoningEffort,
                ["max_completion_tokens"] = _options.Budget.OutputLimit,
                ["messages"] = new JsonArray
                {
                    new JsonObject { ["role"] = "system", ["content"] = systemPrompt },
                    new JsonObject { ["role"] = "user", ["content"] = prepared.Json }
                },
                ["response_format"] = new JsonObject
                {
                    ["type"] = "json_schema",
                    ["json_schema"] = new JsonObject { ["name"] = "bilingual_meeting_report", ["strict"] = true, ["schema"] = schema }
                }
            }.ToJsonString();
            int retries = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint + "/chat/completions");
                httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                httpRequest.Content = new StringContent(body, Encoding.UTF8, "application/json");
                HttpResponseMessage response;
                string responseBody;
                try
                {
                    response = await _http.SendAsync(httpRequest, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
                { throw ProviderFailureClassifier.FromException(ex, ct); }
                using (response)
                {
                    try { responseBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
                    { throw ProviderFailureClassifier.FromException(ex, ct); }
                    if (!response.IsSuccessStatusCode)
                    {
                        var error = ProviderFailureClassifier.FromHttp(response.StatusCode, responseBody);
                        var retryAfter = response.Headers.RetryAfter;
                        var delay = retryAfter?.Delta ?? (retryAfter?.Date is { } date ? date - DateTimeOffset.UtcNow : TimeSpan.FromSeconds(1 << retries));
                        if (delay < TimeSpan.Zero) delay = TimeSpan.Zero;
                        if (!ProviderFailureClassifier.CanRetry(error, retries, _options.MaximumRateLimitRetries) || delay > _options.MaximumRetryDelay)
                            throw error;
                        retries++;
                        await Task.Delay(delay, ct).ConfigureAwait(false);
                        continue;
                    }
                }
                ProviderUsage? usage = null;
                try
                {
                    using var document = JsonDocument.Parse(responseBody);
                    var root = document.RootElement;
                    usage = ProviderUsage.Parse(root);
                    var choice = root.GetProperty("choices")[0];
                    var message = choice.GetProperty("message");
                    if (message.TryGetProperty("refusal", out var refusal) && refusal.ValueKind == JsonValueKind.String)
                        throw new AnalysisProviderException(ProviderFailureKind.Refusal, false, usage: usage);
                    if (choice.GetProperty("finish_reason").GetString() != "stop")
                        throw new AnalysisProviderException(ProviderFailureKind.MalformedResponse, false, usage: usage,
                            validationIssues: [new("$", "incomplete_completion")]);
                    var content = message.GetProperty("content").GetString();
                    if (string.IsNullOrWhiteSpace(content)) throw new JsonException("Empty content.");
                    var validation = StructuredReportValidator.Validate(content, BuildStrictReportJsonSchema(), request);
                    if (!validation.IsAcceptable)
                        throw new AnalysisProviderException(ProviderFailureKind.MalformedResponse, false, usage: usage,
                            validationIssues: validation.Issues);
                    // Existing cache compares this field with configured ModelName. Keep the returned snapshot in Usage.
                    var generation = new ReportGenerationResult(validation.Report!, content, model);
                    var pricing = _options.Pricing;
                    var estimated = pricing is null ? null : AnalysisCost.Estimate(budget.Input.Tokens, budget.ReservedOutput, pricing);
                    var usageCost = pricing is null ? null : AnalysisCost.FromProvider(usage, pricing);
                    _logger.LogInformation("Generated bilingual report ({Type}) using {Model}", generation.Report.MeetingType, generation.ModelName);
                    return new(generation, identity, budget, estimated, usage, usageCost, validation.Issues);
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException)
                { throw new AnalysisProviderException(ProviderFailureKind.MalformedResponse, false, usage: usage, inner: ex,
                    validationIssues: [new("$", "unreadable_response")]); }
            }
        }
        finally { _inFlight.TryRemove(identity, out _); }
    }

    public static string BuildSystemPrompt() => ReportPrompt.SystemPrompt;
    public static string BuildTranscriptPayload(ReportGenerationRequest request) => TranscriptPreparation.Prepare(request).Json;
    public static JsonObject BuildStrictReportJsonSchema() => ReportPrompt.BuildSchema();
}

public sealed class AnalysisAlreadyRunningException(string identity) : InvalidOperationException("Equivalent analysis is already in progress on this provider instance.")
{
    public string Identity { get; } = identity;
}
