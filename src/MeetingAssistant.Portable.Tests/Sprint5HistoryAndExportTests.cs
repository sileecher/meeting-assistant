using System.Text.Json;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Data;
using MeetingAssistant.Core.Export;
using MeetingAssistant.Core.Models;
using Xunit;

namespace MeetingAssistant.Portable.Tests;

public sealed class Sprint5HistoryAndExportTests : IDisposable
{
    private readonly string _tempDir;

    public Sprint5HistoryAndExportTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "MeetingAssistant_Sprint5_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
    }

    [Fact]
    public async Task History_SearchFilterSortRenameDelete_PersistsAcrossRestart_AndProtectsUnrelatedFiles()
    {
        var settings = new AppSettings { DataDirectory = _tempDir };
        var repo = new SqliteMeetingRepository(settings);
        await repo.InitializeAsync();

        var m1 = new MeetingRecord { Id = "m-1", Title = "Bütçe Planlama", MeetingDate = new DateOnly(2026, 12, 1), Status = MeetingStatus.Completed };
        var m2 = new MeetingRecord { Id = "m-2", Title = "Teknik Değerlendirme", MeetingDate = new DateOnly(2026, 12, 5), Status = MeetingStatus.TranscriptReady };
        await repo.UpsertMeetingAsync(m1);
        await repo.UpsertMeetingAsync(m2);

        var spk1 = new SpeakerRecord { Id = "s1", MeetingId = "m-1", SourceChannel = AudioChannelKind.RemoteLoopback, RawLabel = "diar_1", DisplayName = "Ayşe Yılmaz" };
        var seg1 = new TranscriptSegment { MeetingId = "m-1", SpeakerId = "s1", SourceMode = TranscriptSourceMode.AsyncRefined, SeqNo = 1, StartMs = 0, EndMs = 3000, PrimaryLanguage = "tr", Text = "Yıllık bütçe onaylandı." };
        await repo.ReplaceSpeakersAndSegmentsAsync("m-1", TranscriptSourceMode.AsyncRefined, [spk1], [seg1]);
        await repo.SaveReportAsync(new MeetingReportRecord { MeetingId = "m-1", Version = 1, InputFingerprint = "fp1", MeetingType = MeetingTypeKind.Planning, ReportJson = "{}", ModelName = "gpt-5.4-mini" });
        await repo.UpdateMeetingStatusAsync("m-1", MeetingStatus.Completed);

        // Search by transcript content & speaker name
        var byContent = await repo.SearchMeetingsAsync(query: "onaylandı");
        Assert.Single(byContent);
        Assert.Equal("m-1", byContent[0].Id);

        var bySpeaker = await repo.SearchMeetingsAsync(query: "Ayşe");
        Assert.Single(bySpeaker);
        Assert.Equal("m-1", bySpeaker[0].Id);

        // Filter by status & meeting type
        var completed = await repo.SearchMeetingsAsync(statusFilter: MeetingStatus.Completed);
        Assert.Single(completed);
        Assert.Equal("m-1", completed[0].Id);

        var planning = await repo.SearchMeetingsAsync(meetingTypeFilter: MeetingTypeKind.Planning);
        Assert.Single(planning);
        Assert.Equal("m-1", planning[0].Id);

        // Sort ascending vs descending
        var desc = await repo.SearchMeetingsAsync(sortAscending: false);
        Assert.Equal(new[] { "m-2", "m-1" }, desc.Select(m => m.Id).ToArray());
        var asc = await repo.SearchMeetingsAsync(sortAscending: true);
        Assert.Equal(new[] { "m-1", "m-2" }, asc.Select(m => m.Id).ToArray());

        // Rename persists across restart
        await repo.RenameMeetingAsync("m-2", "Mimari İnceleme");
        var restartedRepo = new SqliteMeetingRepository(settings);
        await restartedRepo.InitializeAsync();
        var reloaded = await restartedRepo.GetMeetingAsync("m-2");
        Assert.Equal("Mimari İnceleme", reloaded?.Title);

        // Delete removes only target meeting & its isolated recording folder, preserving unrelated files
        var recM1 = Path.Combine(settings.RecordingsDirectory, "m-1");
        var unrelated = Path.Combine(settings.RecordingsDirectory, "unrelated.txt");
        Directory.CreateDirectory(recM1);
        await File.WriteAllTextAsync(Path.Combine(recM1, "track.m4a"), "audio");
        await File.WriteAllTextAsync(unrelated, "keep");

        Assert.True(await restartedRepo.DeleteMeetingAsync("m-1", deleteRecordingDirectory: true));
        Assert.Null(await restartedRepo.GetMeetingAsync("m-1"));
        Assert.False(Directory.Exists(recM1));
        Assert.True(File.Exists(unrelated));
        await Assert.ThrowsAsync<ArgumentException>(() => restartedRepo.DeleteMeetingAsync("../escape"));
    }

    [Fact]
    public async Task JsonExport_PreservesSchemaTurkishCharsMetadata_ExcludesSecrets_AndSupportsCancellation()
    {
        var exporter = new ReportExporter();
        var meeting = new MeetingRecord { Id = "m-exp", Title = "Öğleden Sonra: Görüşme/Plan", MeetingDate = new DateOnly(2026, 12, 6), DurationMs = 65000, Status = MeetingStatus.Completed };
        var speakers = new[] { new SpeakerRecord { Id = "s1", MeetingId = "m-exp", DisplayName = "Çağrı Şahin", SourceChannel = AudioChannelKind.LocalMic } };
        var segments = new[]
        {
            new TranscriptSegment { Id = 1, SeqNo = 1, SpeakerId = "s1", StartMs = 1000, EndMs = 4000, PrimaryLanguage = "tr", Text = "İğneada güneşli ve güzel." },
            new TranscriptSegment { Id = 2, SeqNo = 2, SpeakerId = "s1", StartMs = 5000, EndMs = 6000, PrimaryLanguage = "tr", Text = "Gizli not", IsExcludedFromReport = true }
        };
        var reportMeta = new MeetingReportRecord
        {
            Version = 2, ModelName = "gpt-5.4-mini", AnalysisIdentity = "sha256-xyz",
            InputTokens = 400, OutputTokens = 120, TotalTokens = 520, EstimatedCostAmount = 0.0004m, EstimatedCostCurrency = "USD"
        };

        var json = exporter.BuildJson(meeting, report: null, speakers, segments, isReportStale: false, reportMetadata: reportMeta, includeExcludedSegments: false);
        Assert.Contains("İğneada güneşli ve güzel.", json);
        Assert.Contains("Çağrı Şahin", json);
        Assert.DoesNotContain("Gizli not", json);
        Assert.DoesNotContain("sk-", json);

        using var doc = JsonDocument.Parse(json);
        Assert.Equal(ReportExporter.JsonExportSchemaVersion, doc.RootElement.GetProperty("schemaVersion").GetString());
        Assert.Equal("gpt-5.4-mini", doc.RootElement.GetProperty("analysisMetadata").GetProperty("modelName").GetString());
        Assert.Equal(520, doc.RootElement.GetProperty("analysisMetadata").GetProperty("totalTokens").GetInt64());

        var safeName = ReportExporter.BuildSafeFileName(meeting.Title, meeting.MeetingDate, "json");
        Assert.StartsWith("2026-12-06_", safeName);
        Assert.EndsWith(".json", safeName);
        Assert.DoesNotContain("/", safeName);
        Assert.DoesNotContain(":", safeName);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ReportExporter.WriteUtf8FileAsync(Path.Combine(_tempDir, safeName), json, cts.Token));
    }

    [Fact]
    public void AppSettings_RecoversSafelyFromCorruptedSettingsJson()
    {
        var corruptedPath = Path.Combine(_tempDir, "settings.json");
        File.WriteAllText(corruptedPath, "{ invalid json !!!");
        var loaded = AppSettings.LoadOrDefault(corruptedPath);
        Assert.NotNull(loaded);
        Assert.Equal("small", loaded.LocalModelId);
        Assert.Equal("gpt-6-luna", loaded.OpenAiReportModel);
        Assert.Equal("none", loaded.OpenAiReasoningEffort);
        Assert.Equal(0.10m, loaded.AnalysisInputPricePerMillion);
        Assert.Equal(0.01m, loaded.AnalysisCachedInputPricePerMillion);
        Assert.Equal(0.50m, loaded.AnalysisOutputPricePerMillion);

        // Verify legacy gpt-5.4-mini settings migrate cleanly to gpt-6-luna
        var legacyPath = Path.Combine(_tempDir, "legacy-settings.json");
        File.WriteAllText(legacyPath, "{\"OpenAiReportModel\":\"gpt-5.4-mini\"}");
        var migrated = AppSettings.LoadOrDefault(legacyPath);
        Assert.Equal("gpt-6-luna", migrated.OpenAiReportModel);
    }
}
