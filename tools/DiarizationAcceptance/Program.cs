using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using MeetingAssistant.Core.Audio;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Data;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Pipeline;
using MeetingAssistant.Core.Providers;
using Microsoft.Extensions.Logging.Abstractions;
using SherpaOnnx;

if (args.Length > 0 && args[0] == "--benchmark")
{
    await RunFullBenchmarksAsync(args[1]);
    return;
}
if (args.Length > 0 && args[0] == "--live-openai")
{
    await RunLiveOpenAiAcceptanceAsync(args[1]);
    return;
}

Console.WriteLine("=== Sherpa-ONNX + Silero VAD Compatibility Harness ===");
Console.WriteLine($"Process Architecture: {RuntimeInformation.ProcessArchitecture}");
Console.WriteLine($"BaseDirectory: {AppContext.BaseDirectory}");
var env = Microsoft.ML.OnnxRuntime.OrtEnv.Instance();
Console.WriteLine($"Microsoft.ML.OnnxRuntime.OrtEnv OK: providers=[{string.Join(", ", env.GetAvailableProviders())}]");
Console.WriteLine("=== Harness Completed Successfully ===");

static async Task RunFullBenchmarksAsync(string outputJsonPath)
{
    const string repoRoot = @"C:\Users\Admin\Desktop\meeting-assistant";
    var tmpModels = Path.Combine(repoRoot, ".tmp", "models");
    var tmpDiar = Path.Combine(repoRoot, ".tmp", "diarization-models");
    var tmpFix = Path.Combine(repoRoot, ".tmp", "fixtures");
    var e2eDir = Path.Combine(repoRoot, ".tmp", "sprint-3.2-e2e");
    if (Directory.Exists(e2eDir)) Directory.Delete(e2eDir, true);
    Directory.CreateDirectory(e2eDir);

    // Stage models into isolated e2eDir/models so LocalModelManager can verify them cleanly
    var stagedModels = Path.Combine(e2eDir, "models");
    Directory.CreateDirectory(stagedModels);
    File.Copy(Path.Combine(tmpModels, "ggml-base.bin"), Path.Combine(stagedModels, "ggml-base.bin"), true);
    File.Copy(Path.Combine(tmpModels, "ggml-small.bin"), Path.Combine(stagedModels, "ggml-small.bin"), true);
    File.Copy(Path.Combine(tmpDiar, "pyannote-segmentation-3-0.int8.onnx"), Path.Combine(stagedModels, "pyannote-segmentation-3-0.int8.onnx"), true);
    File.Copy(Path.Combine(tmpDiar, "3dspeaker_speech_eres2net_sv_en_voxceleb_16k.onnx"), Path.Combine(stagedModels, "3dspeaker_speech_eres2net_sv_en_voxceleb_16k.onnx"), true);

    using var http = new HttpClient();
    var transcriptionRuns = new List<object>();

    var fixtures = new[]
    {
        new { Name = "jfk.wav", Path = Path.Combine(tmpFix, "jfk.wav"), Lang = "en", DurationSec = 11.0, Ref = "And so my fellow Americans ask not what your country can do for you ask what you can do for your country" },
        new { Name = "tr-tesekkur-ederim-riff.wav", Path = Path.Combine(tmpFix, "tr-tesekkur-ederim-riff.wav"), Lang = "tr", DurationSec = 4.0, Ref = "Teşekkür ederim" }
    };

    foreach (var modelId in new[] { "base", "small" })
    {
        var settings = new AppSettings { DataDirectory = e2eDir, LocalModelId = modelId, LocalRuntime = "cpu", LocalThreads = 4 };
        var mgr = new LocalModelManager(settings, http);
        var whisper = new WhisperLocalProvider(settings, mgr);

        foreach (var fx in fixtures)
        {
            var sw = Stopwatch.StartNew();
            var res = await whisper.TranscribeAsync(fx.Path, new AsyncSttOptions { Channel = AudioChannelKind.RemoteLoopback, Language = fx.Lang });
            sw.Stop();
            var text = string.Concat(res.Tokens.Select(t => t.Text)).Trim();
            double wer = ComputeWer(fx.Ref, text);
            double rtf = (sw.ElapsedMilliseconds / 1000.0) / fx.DurationSec;
            long peakWorkingSetMb = Process.GetCurrentProcess().PeakWorkingSet64 / (1024 * 1024);

            Console.WriteLine($"[Whisper {modelId}] {fx.Name} ({fx.Lang}): {sw.ElapsedMilliseconds} ms (RTF={rtf:F3}x), WER={wer:F3}, text=\"{text}\"");
            transcriptionRuns.Add(new
            {
                model = modelId,
                fixture = fx.Name,
                language = fx.Lang,
                audioDurationSec = fx.DurationSec,
                elapsedMs = sw.ElapsedMilliseconds,
                rtf = Math.Round(rtf, 3),
                wer = Math.Round(wer, 3),
                tokenCount = res.Tokens.Count,
                peakWorkingSetMb,
                threads = 4,
                runtime = "cpu",
                transcript = text
            });
        }
    }

    // Phase G: Actual Diarization Acceptance on 1-two-speakers-en.wav + Full Combined Pipeline into isolated SQLite DB
    var e2eSettings = new AppSettings { DataDirectory = e2eDir, LocalModelId = "small", LocalRuntime = "cpu", LocalThreads = 4, EnableAutomaticDiarization = true };
    var e2eMgr = new LocalModelManager(e2eSettings, http);
    var diarizer = new SherpaOnnxDiarizer(e2eSettings, e2eMgr, NullLogger<SherpaOnnxDiarizer>.Instance);
    var twoSpeakerWav = Path.Combine(tmpFix, "1-two-speakers-en.wav");

    var diarSw = Stopwatch.StartNew();
    var diarResult = await diarizer.DiarizeAsync(twoSpeakerWav, new DiarizationOptions(MaxThreads: 4));
    diarSw.Stop();
    Console.WriteLine($"[Diarizer] 1-two-speakers-en.wav: {diarSw.ElapsedMilliseconds} ms, speakers={diarResult.SpeakerCount}, segments={diarResult.Segments.Count}");

    // Full combined pipeline: Whisper small + SherpaOnnxDiarizer + SpeakerDiarizationAligner + TranscriptPostProcessor + SqliteMeetingRepository
    var e2eWhisper = new WhisperLocalProvider(e2eSettings, e2eMgr);
    var sttSw = Stopwatch.StartNew();
    var sttResult = await e2eWhisper.TranscribeAsync(twoSpeakerWav, new AsyncSttOptions { Channel = AudioChannelKind.RemoteLoopback, Language = "en" });
    sttSw.Stop();

    var aligned = SpeakerDiarizationAligner.Align(sttResult.Tokens, diarResult.Segments, AudioChannelKind.RemoteLoopback);
    var post = new TranscriptPostProcessor(e2eSettings);
    var meetingId = "e2e-sprint32-test";
    var processed = post.Process(meetingId, new[] { new ChannelTokenStream(AudioChannelKind.RemoteLoopback, false, aligned.Tokens) });

    var repo = new SqliteMeetingRepository(e2eSettings);
    await repo.InitializeAsync();
    await repo.UpsertMeetingAsync(new MeetingRecord
    {
        Id = meetingId,
        Title = "Sprint 3.2 E2E Diarization Verification",
        Status = MeetingStatus.TranscriptReady,
        TranscriptSource = TranscriptSourceMode.AsyncRefined,
        PreferredLanguage = "en",
        DurationMs = 16000
    });
    await repo.ReplaceSpeakersAndSegmentsAsync(meetingId, TranscriptSourceMode.AsyncRefined, processed.Speakers, processed.Segments);
    var loaded = await repo.GetTranscriptAsync(meetingId);

    Console.WriteLine($"[Combined E2E SQLite] Speakers={loaded.Speakers.Count}, Segments={loaded.Segments.Count}, AssignedTokens={aligned.AssignedTokenCount}/{aligned.Tokens.Count}");
    foreach (var seg in loaded.Segments)
        Console.WriteLine($"  [{seg.StartMs}..{seg.EndMs}ms] ({seg.SpeakerId}) {seg.Text}");

    var report = new
    {
        timestampUtc = DateTime.UtcNow.ToString("O"),
        machine = new { architecture = RuntimeInformation.ProcessArchitecture.ToString(), logicalCpus = Environment.ProcessorCount },
        transcriptionQuality = transcriptionRuns,
        diarizationAcceptance = new
        {
            fixture = "1-two-speakers-en.wav",
            audioDurationSec = 16.0,
            diarizationMs = diarSw.ElapsedMilliseconds,
            whisperSmallMs = sttSw.ElapsedMilliseconds,
            predictedSpeakers = diarResult.SpeakerCount,
            diarizationSegments = diarResult.Segments,
            alignedTokens = aligned.AssignedTokenCount,
            uncertainTokens = aligned.UncertainTokenCount,
            totalTokens = aligned.Tokens.Count,
            sqliteSpeakers = loaded.Speakers.Count,
            sqliteSegments = loaded.Segments.Count,
            peakWorkingSetMb = Process.GetCurrentProcess().PeakWorkingSet64 / (1024 * 1024)
        }
    };

    Directory.CreateDirectory(Path.GetDirectoryName(outputJsonPath)!);
    await File.WriteAllTextAsync(outputJsonPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"Saved benchmark results to {outputJsonPath}");
}

static double ComputeWer(string reference, string hypothesis)
{
    static string[] Norm(string s) =>
        new string(s.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) || char.IsWhiteSpace(c) ? c : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);

    var r = Norm(reference);
    var h = Norm(hypothesis);
    if (r.Length == 0) return h.Length == 0 ? 0.0 : 1.0;
    var dp = new int[r.Length + 1, h.Length + 1];
    for (int i = 0; i <= r.Length; i++) dp[i, 0] = i;
    for (int j = 0; j <= h.Length; j++) dp[0, j] = j;
    for (int i = 1; i <= r.Length; i++)
        for (int j = 1; j <= h.Length; j++)
            dp[i, j] = Math.Min(
                Math.Min(dp[i - 1, j] + 1, dp[i, j - 1] + 1),
                dp[i - 1, j - 1] + (r[i - 1] == h[j - 1] ? 0 : 1));
    return (double)dp[r.Length, h.Length] / r.Length;
}

static async Task RunLiveOpenAiAcceptanceAsync(string outputJsonPath)
{
    const string repoRoot = @"C:\Users\Admin\Desktop\meeting-assistant";
    outputJsonPath = Path.GetFullPath(outputJsonPath);
    if (!outputJsonPath.StartsWith(repoRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        throw new ArgumentException("Acceptance evidence must remain inside the repository.");
    if (File.Exists(outputJsonPath)) throw new IOException("Use a new evidence path; existing API records must be preserved.");
    var qaDir = Path.Combine(repoRoot, ".tmp", "sprint-6g1-live-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(qaDir);

    var settings = new AppSettings { DataDirectory = qaDir };
    var secrets = new DpapiSecretStore(settings);
    var loadedSecrets = secrets.Load();
    Console.WriteLine($"API Key Resolved (via DPAPI/Env/.env): {!string.IsNullOrWhiteSpace(loadedSecrets.OpenAiApiKey)}");
    Console.WriteLine($"Configured Model: {settings.OpenAiReportModel} | ReasoningEffort: {settings.OpenAiReasoningEffort} | Endpoint: {settings.OpenAiApiBaseUrl}");
    if (string.IsNullOrWhiteSpace(loadedSecrets.OpenAiApiKey))
        throw new InvalidOperationException("OpenAI API key not resolved.");

    var repo = new SqliteMeetingRepository(settings);
    await repo.InitializeAsync();

    var meetingId = "qa-live-6g1";
    await repo.UpsertMeetingAsync(new MeetingRecord
    {
        Id = meetingId,
        Title = "Sprint 6G.1 Live Acceptance Sync",
        MeetingDate = new DateOnly(2026, 12, 6),
        Status = MeetingStatus.TranscriptReady,
        TranscriptSource = TranscriptSourceMode.AsyncRefined,
        PreferredLanguage = "tr",
        DurationMs = 18000
    });

    var spk1 = new SpeakerRecord { Id = "spk-ayse", MeetingId = meetingId, SourceChannel = AudioChannelKind.LocalMic, RawLabel = "diar_mic_1", DisplayName = "Ayşe Demir" };
    var spk2 = new SpeakerRecord { Id = "spk-kerem", MeetingId = meetingId, SourceChannel = AudioChannelKind.RemoteLoopback, RawLabel = "diar_remote_1", DisplayName = "Kerem Kaya" };
    var seg1 = new TranscriptSegment { MeetingId = meetingId, SpeakerId = spk1.Id, SourceMode = TranscriptSourceMode.AsyncRefined, SeqNo = 1, StartMs = 0, EndMs = 9000, PrimaryLanguage = "tr", Text = "Toplantıya hoş geldiniz. Yeni sürümü Cuma günü yayınlama kararı aldık. Kerem, performans testlerini Perşembe saat 17:00'ye kadar tamamlayacak." };
    var seg2 = new TranscriptSegment { MeetingId = meetingId, SpeakerId = spk2.Id, SourceMode = TranscriptSourceMode.AsyncRefined, SeqNo = 2, StartMs = 9500, EndMs = 18000, PrimaryLanguage = "tr", Text = "Tamam, Perşembe 17:00'ye kadar performans raporunu paylaşacağım. Also, we agreed to use gpt-6-luna as the default analysis model." };
    await repo.ReplaceSpeakersAndSegmentsAsync(meetingId, TranscriptSourceMode.AsyncRefined, [spk1, spk2], [seg1, seg2]);

    int actualHttpRequests = 0;
    using var countingHandler = new CountingHttpHandler(() => actualHttpRequests++);
    using var http = new HttpClient(countingHandler) { Timeout = TimeSpan.FromMinutes(2) };
    var provider = new OpenAiGpt54MiniProvider(http, settings, secrets, NullLogger<OpenAiGpt54MiniProvider>.Instance);

    await using var orchestrator = new JobOrchestrator(
        settings, secrets, repo,
        new MediaFoundationEncoderService(settings),
        new DummyStt(),
        new TranscriptPostProcessor(settings),
        provider,
        new ReportValidator(),
        NullLogger<JobOrchestrator>.Instance);

    var sw = Stopwatch.StartNew();
    await orchestrator.ProcessMeetingAsync(meetingId, requestReport: true);
    sw.Stop();
    var firstLatencyMs = sw.ElapsedMilliseconds;
    var afterFirst = await repo.GetMeetingAsync(meetingId);
    var reportRec = await repo.GetLatestReportAsync(meetingId);
    int callsAfterFirst = actualHttpRequests;
    bool firstReportSaved = reportRec is not null;
    Console.WriteLine($"[Live Call 1] Status={afterFirst?.Status}, Error={afterFirst?.ErrorMessage ?? "none"}, Latency={firstLatencyMs}ms, HttpCalls={actualHttpRequests}");

    int callsAfterInProcCache = callsAfterFirst, callsAfterRestartCache = callsAfterFirst;
    bool reportAvailableAfterSecond = false;
    if (firstReportSaved)
    {
        await orchestrator.ProcessMeetingAsync(meetingId, requestReport: true);
        callsAfterInProcCache = actualHttpRequests;
        reportAvailableAfterSecond = await repo.GetLatestReportAsync(meetingId) is not null;
        var restartedRepo = new SqliteMeetingRepository(settings);
        await restartedRepo.InitializeAsync();
        var restartedProvider = new OpenAiGpt54MiniProvider(http, settings, secrets, NullLogger<OpenAiGpt54MiniProvider>.Instance);
        await using var restartedOrch = new JobOrchestrator(
            settings, secrets, restartedRepo,
            new MediaFoundationEncoderService(settings), new DummyStt(), new TranscriptPostProcessor(settings),
            restartedProvider, new ReportValidator(), NullLogger<JobOrchestrator>.Instance);
        await restartedOrch.ProcessMeetingAsync(meetingId, requestReport: true);
        callsAfterRestartCache = actualHttpRequests;
    }
    else Console.WriteLine("Cache checks skipped: the first completion failed; no automatic follow-up paid request.");

    // Snapshot final persistence, independently of the first attempt's outcome.
    var finalMeeting = await repo.GetMeetingAsync(meetingId);
    reportRec = await repo.GetLatestReportAsync(meetingId);
    var attempts = await repo.GetAnalysisAttemptsAsync(meetingId);
    var summary = await repo.GetAggregateUsageSummaryAsync();

    var exporter = new MeetingAssistant.Core.Export.ReportExporter();
    var transcript = await repo.GetTranscriptAsync(meetingId);
    var parsedReport = reportRec is null ? null : JsonSerializer.Deserialize<BilingualMeetingReport>(reportRec.ReportJson);
    var exportedJson = exporter.BuildJson(finalMeeting!, parsedReport, transcript.Speakers, transcript.Segments, isReportStale: false, reportMetadata: reportRec);
    bool exportContainsSecret = exportedJson.Contains(loadedSecrets.OpenAiApiKey!, StringComparison.Ordinal);

    Console.WriteLine($"[Cache] InProcessCalls={callsAfterInProcCache}, RestartCalls={callsAfterRestartCache}, ExportContainsSecret={exportContainsSecret}");
    Console.WriteLine($"[Usage] Attempts={summary.TotalAttempts} (ok={summary.SucceededAttempts}, fail={summary.FailedBillableAttempts}), In={summary.KnownInputTokens}, Out={summary.KnownOutputTokens}, Reas={summary.KnownReasoningTokens}, Cached={summary.KnownCachedInputTokens}, EstCost={summary.TotalEstimatedCost} {summary.CostCurrency}");

    var evidence = new
    {
        timestampUtc = DateTime.UtcNow.ToString("O"),
        requestedModel = settings.OpenAiReportModel,
        reasoningEffort = settings.OpenAiReasoningEffort,
        endpoint = settings.OpenAiApiBaseUrl,
        qaDataDirectory = qaDir,
        firstMeetingStatus = afterFirst?.Status.ToString(),
        firstErrorMessage = afterFirst?.ErrorMessage,
        meetingStatus = finalMeeting?.Status.ToString(),
        errorMessage = finalMeeting?.ErrorMessage,
        firstRequestLatencyMs = firstLatencyMs,
        totalHttpRequests = actualHttpRequests,
        cacheChecksExecuted = firstReportSaved,
        inProcessCacheHit = firstReportSaved && callsAfterInProcCache == callsAfterFirst,
        crossRestartCacheHit = reportAvailableAfterSecond && callsAfterRestartCache == callsAfterInProcCache,
        exportContainsSecret,
        reportSaved = reportRec is not null,
        returnedProviderModel = attempts.FirstOrDefault()?.ProviderModel,
        attempts = attempts.Select(a => new
        {
            a.Outcome, a.ConfiguredModel, a.ProviderModel,
            a.InputTokens, a.CachedInputTokens, a.OutputTokens, a.ReasoningTokens, a.TotalTokens,
            a.EstimatedCostAmount, a.EstimatedCostCurrency, a.PricingSnapshotJson, a.FailureCodesJson
        }),
        aggregateUsage = summary,
        reportSummaryTr = parsedReport?.ExecutiveSummary?.Tr,
        reportSummaryEn = parsedReport?.ExecutiveSummary?.En,
        decisionsCount = parsedReport?.Decisions?.Count ?? 0,
        actionItemsCount = parsedReport?.ActionItems?.Count ?? 0
    };

    Directory.CreateDirectory(Path.GetDirectoryName(outputJsonPath)!);
    await File.WriteAllTextAsync(outputJsonPath, JsonSerializer.Serialize(evidence, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"Saved live acceptance evidence to {outputJsonPath}");
}

sealed class CountingHttpHandler(Action onSend) : DelegatingHandler(new HttpClientHandler())
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        onSend();
        return base.SendAsync(request, cancellationToken);
    }
}

sealed class DummyStt : IAsyncSttProvider
{
    public string ProviderName => "dummy";
    public Task<AsyncSttTranscriptResult> TranscribeAsync(string audioPath, AsyncSttOptions options, IProgress<int>? progress = null, CancellationToken ct = default)
        => throw new NotSupportedException();
}
