using System.Diagnostics;
using System.Text.Json;
using MeetingAssistant.Core.Audio;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Data;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Pipeline;
using MeetingAssistant.Core.Providers;
using NAudio.Wave;
using Xunit;

namespace MeetingAssistant.Tests;

public sealed class CoreEngineTests
{
    [Fact]
    public void SonioxRealtime_ParseServerMessage_SeparatesProvisionalFinalTranslationAndEndpoint()
    {
        const string json = """
        {
          "tokens": [
            { "text": "I'll send ", "is_final": true, "translation_status": "original", "language": "en", "speaker": "1", "start_ms": 100, "end_ms": 600 },
            { "text": "Raporu ", "is_final": true, "translation_status": "translation", "language": "tr" },
            { "text": "tomorrow", "is_final": false, "translation_status": "original", "language": "en", "speaker": "1" },
            { "text": "<end>", "is_final": true }
          ],
          "finished": false
        }
        """;

        var (batch, err) = SonioxRealtimeV6Client.ParseServerMessage(json, AudioChannelKind.RemoteLoopback);

        Assert.Null(err);
        Assert.NotNull(batch);
        Assert.Equal(4, batch!.Tokens.Count);
        Assert.True(batch.Tokens[0].IsFinal);
        Assert.Equal(TranslationTokenStatus.Original, batch.Tokens[0].TranslationStatus);
        Assert.Equal(TranslationTokenStatus.Translation, batch.Tokens[1].TranslationStatus);
        Assert.False(batch.Tokens[2].IsFinal);
        Assert.True(batch.Tokens[3].IsEndpoint);
    }

    [Fact]
    public void SonioxRealtime_BuildConfigPayload_IncludesTwoWayTranslationAndStructuredContext()
    {
        var opts = new RealtimeSessionOptions
        {
            Channel = AudioChannelKind.RemoteLoopback,
            EnableTwoWayTranslation = true,
            LanguageA = "tr",
            LanguageB = "en",
            Glossary = new StructuredGlossary
            {
                Terms = new List<string> { "Ece", "PostgreSQL" },
                General = new List<GlossaryGeneralItem> { new("domain", "Software") }
            }
        };

        var json = SonioxRealtimeV6Client.BuildConfigPayload("test-key", opts);
        using var doc = JsonDocument.Parse(json);

        Assert.Equal("stt-rt-v6", doc.RootElement.GetProperty("model").GetString());
        Assert.Equal("two_way", doc.RootElement.GetProperty("translation").GetProperty("type").GetString());
        Assert.Equal(2, doc.RootElement.GetProperty("context").GetProperty("terms").GetArrayLength());
    }

    [Fact]
    public void TranscriptPostProcessor_FlagsShortSpeakersAndFillers_AndKeepsShortObjectionsInReport()
    {
        var settings = new AppSettings { MinSpeakerTotalSec = 8.0, MaxFillerDurationMs = 700, LocalUserDisplayName = "Ben" };
        var processor = new TranscriptPostProcessor(settings);

        var remoteTokens = new List<AsyncSttToken>
        {
            // Speaker 1 speaks 10 seconds total (main participant)
            new("Raporu cuma göndersek mi?", 0, 10_000, "1", "tr", 0.99),
            // Speaker 2 (main participant, speaks 9s + isolated 400ms filler + short 1.2s decision answer)
            new("Projenin son durumu gayet iyi görünüyor, testleri bugün bitiriyoruz.", 12_000, 21_000, "2", "tr", 0.99),
            new("ııı", 23_000, 23_400, "2", "tr", 0.80), // Isolated 400ms pure filler after 2s pause -> flagged IsFiller
            new("Evet, cuma ben göndereceğim.", 25_000, 26_200, "2", "tr", 0.99), // 1.2s meaningful answer -> PRESERVED!
            // A real participant can speak only once during a meeting.
            new("Hayır, onaylamıyorum.", 27_000, 28_200, "3", "tr", 0.90)
        };

        var localTokens = new List<AsyncSttToken>
        {
            // Local user speaks 2 seconds -> never ghost-filtered because single local user channel
            new("Harika, teşekkürler.", 29_500, 31_500, null, "tr", 0.99)
        };

        var result = processor.Process("m1", new[]
        {
            new ChannelTokenStream(AudioChannelKind.RemoteLoopback, IsSingleLocalUser: false, remoteTokens),
            new ChannelTokenStream(AudioChannelKind.LocalMic, IsSingleLocalUser: true, localTokens)
        });

        var shortSpeaker = Assert.Single(result.Speakers, s => s.RawLabel == "speaker_3");
        Assert.True(shortSpeaker.NeedsReview);
        Assert.False(shortSpeaker.IsFiltered);

        var spk2 = Assert.Single(result.Speakers, s => s.RawLabel == "speaker_2");
        Assert.False(spk2.IsFiltered);

        var localUser = Assert.Single(result.Speakers, s => s.RawLabel == "local_user");
        Assert.False(localUser.IsFiltered);
        Assert.Equal("Ben", localUser.DisplayName);

        Assert.Contains(result.Segments, s => s.Text == "ııı" && s.IsFiller);
        Assert.Contains(result.Segments, s => s.Text == "Evet, cuma ben göndereceğim." && !s.IsFiller);
        var report = ReportGenerationRequest.FromTranscript(new MeetingRecord(), result.Speakers, result.Segments);
        Assert.Contains(report.ActiveSegments, s => s.Text == "Hayır, onaylamıyorum.");
        Assert.DoesNotContain(report.ActiveSegments, s => s.IsFiller);
    }

    [Fact]
    public void TranscriptPostProcessor_ConcatenatesSonioxSubwordsWithoutAddingSpaces()
    {
        const string json = """
            {"text":"Hello. Görüşürüz.","tokens":[
                {"text":"Hel","start_ms":10,"end_ms":90,"speaker":"1","language":"en"},
                {"text":"lo","start_ms":110,"end_ms":160,"speaker":"1","language":"en"},
                {"text":".","start_ms":160,"end_ms":160},
                {"text":" Gör","start_ms":210,"end_ms":300,"speaker":"1","language":"tr"},
                {"text":"üş","start_ms":300,"end_ms":400,"speaker":"1","language":"tr"},
                {"text":"ürüz.","start_ms":400,"end_ms":550,"speaker":"1","language":"tr"}
            ]}
            """;
        var response = SonioxAsyncV6Provider.ParseTranscriptPayload("test", json);
        var transcript = new TranscriptPostProcessor(new AppSettings()).Process("m", new[]
        {
            new ChannelTokenStream(AudioChannelKind.Single, false, response.Tokens)
        });

        var segment = Assert.Single(transcript.Segments);
        Assert.Equal(response.Text, segment.Text);
        Assert.Equal(10, segment.StartMs);
        Assert.Equal(550, segment.EndMs);
        Assert.Contains("en", segment.LanguagesJson);
        Assert.Contains("tr", segment.LanguagesJson);
    }

    [Fact]
    public void ReportValidator_ChecksExactQuotesAndCrossLanguageWeekdays()
    {
        var validator = new ReportValidator();
        var report = new BilingualMeetingReport
        {
            MeetingType = MeetingTypeKind.DecisionMeeting,
            Decisions = new List<GroundedStatement>
            {
                new() { Text = new() { Tr = "Rapor cuma.", En = "The report is due Friday." }, Evidence = new() { new(10, "raporu cuma") } },
                new() { Text = new() { Tr = "Rapor cuma.", En = "The report is due Monday." }, Evidence = new() { new(10, "raporu cuma") } },
                new() { Text = new() { Tr = "Onaylandı.", En = "Approved." }, Evidence = new() { new(888, "Onaylandı."), new(11, "Onaylandı.") } }
            }
        };

        var speakers = new[] { new SpeakerRecord { Id = "s1", DisplayName = "Konuşmacı 1" } };
        var segments = new[]
        {
            new TranscriptSegment { Id = 10, SpeakerId = "s1", Text = "Tamam, raporu cuma gönderiyoruz." },
            new TranscriptSegment { Id = 11, SpeakerId = "s1", Text = "Bugün hava güneşli." }
        };
        var meeting = new MeetingRecord();
        var request = ReportGenerationRequest.FromTranscript(meeting, speakers, segments);
        var outcome = validator.ValidateAndSanitize(report, request);

        Assert.Equal(2, outcome.InvalidCitationCount);
        Assert.Equal(2, outcome.UnverifiedItemCount);
        Assert.Single(report.Decisions[0].EvidenceSegmentIds, 10L);
        Assert.False(report.Decisions[0].Unverified);
        Assert.True(report.Decisions[1].Unverified);
        Assert.Empty(report.Decisions[2].EvidenceSegmentIds);
        Assert.True(report.Decisions[2].Unverified);

        var fp1 = validator.ComputeInputFingerprint(request);
        speakers[0].DisplayName = "Ece";
        var fp2 = validator.ComputeInputFingerprint(ReportGenerationRequest.FromTranscript(meeting, speakers, segments));
        Assert.NotEqual(fp1, fp2);
    }

    [Fact]
    public async Task CrashSafePcmWriter_WritesRawPcm_FillsSilenceGap_AndWrapsValidWav()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"ma_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var pcmPath = Path.Combine(tmpDir, "remote.pcm");
            var wavPath = Path.Combine(tmpDir, "remote.wav");
            long startQpc = Stopwatch.GetTimestamp();

            await using var writer = new CrashSafePcmWriter(AudioChannelKind.RemoteLoopback, pcmPath, startQpc, 16000, enableSilenceGapFill: true);

            // 100ms chunk (1600 samples = 3200 bytes)
            var chunkBytes = new byte[3200];
            chunkBytes[0] = 0x10;
            chunkBytes[1] = 0x05;

            writer.TryEnqueue(new AudioChunk(AudioChannelKind.RemoteLoopback, chunkBytes, startQpc + Stopwatch.Frequency / 10, 0, 0.2f));
            // Simulate a 500ms silence gap before next loopback callback
            writer.TryEnqueue(new AudioChunk(AudioChannelKind.RemoteLoopback, chunkBytes, startQpc + (long)(Stopwatch.Frequency * 0.7), 1600, 0.2f));

            var trackMeta = await writer.CompleteAsync();

            Assert.True(File.Exists(pcmPath));
            Assert.True(File.Exists(trackMeta.MetaPath));
            Assert.True(trackMeta.TotalSamplesWritten > 3200); // Includes zero-filled silence gap

            CrashSafePcmWriter.WrapPcmToWav(pcmPath, trackMeta.MetaPath, wavPath);
            using var wavReader = new WaveFileReader(wavPath);
            Assert.Equal(16000, wavReader.WaveFormat.SampleRate);
            Assert.Equal(1, wavReader.WaveFormat.Channels);
            Assert.Equal(trackMeta.TotalSamplesWritten * 2, wavReader.Length);
        }
        finally
        {
            Directory.Delete(tmpDir, recursive: true);
        }
    }

    [Fact]
    public async Task SqliteMeetingRepository_InitializesWal_PersistsAndRecoversMeetings()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"ma_db_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var dbPath = Path.Combine(tmpDir, "meetings.db");
            var repo = new SqliteMeetingRepository(dbPath);
            await repo.InitializeAsync();

            var meeting = new MeetingRecord
            {
                Id = "meet1",
                Title = "Haftalık Değerlendirme",
                Status = MeetingStatus.Transcribing,
                ExternalJobsJson = """[{"Channel":"RemoteLoopback","ExternalFileId":"f1","ExternalJobId":"j1","Completed":false,"RemoteFileDeleted":false}]"""
            };

            await repo.UpsertMeetingAsync(meeting);
            var recoverable = await repo.GetRecoverableMeetingsAsync();
            Assert.Single(recoverable, m => m.Id == "meet1");

            var speaker = new SpeakerRecord
            {
                Id = "spk1",
                MeetingId = "meet1",
                SourceChannel = AudioChannelKind.LocalMic,
                RawLabel = "local_user",
                DisplayName = "Ben"
            };
            var seg = new TranscriptSegment
            {
                MeetingId = "meet1",
                SpeakerId = "spk1",
                SourceMode = TranscriptSourceMode.Realtime,
                SeqNo = 1,
                StartMs = 0,
                EndMs = 1500,
                PrimaryLanguage = "tr",
                Text = "Raporu yarın göndereceğim."
            };
            var trans = new SegmentTranslation
            {
                TargetLang = "en",
                TranslatedText = "I'll send the report tomorrow.",
                Provider = "soniox_rt_v6"
            };

            long segId = await repo.InsertRealtimeSegmentAsync(speaker, seg, trans);
            Assert.True(segId > 0);

            var loadedSegs = await repo.GetSegmentsAsync("meet1");
            Assert.Single(loadedSegs);
            Assert.Equal("Raporu yarın göndereceğim.", loadedSegs[0].Text);

            await repo.RenameSpeakerAsync("spk1", "Ece");
            var spks = await repo.GetSpeakersAsync("meet1");
            Assert.Equal("Ece", Assert.Single(spks).DisplayName);
        }
        finally
        {
            try { Directory.Delete(tmpDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ReportExporter_BuildsConsistentBilingualMarkdown()
    {
        var exporter = new MeetingAssistant.Core.Export.ReportExporter();
        var meeting = new MeetingRecord { Id = "m2", Title = "Ürün Tartışması", DurationMs = 120_000 };
        var speakers = new List<SpeakerRecord> { new() { Id = "s1", DisplayName = "Ece" } };
        var segments = new List<TranscriptSegment>
        {
            new() { Id = 1, SpeakerId = "s1", StartMs = 5000, EndMs = 8000, PrimaryLanguage = "tr", Text = "Tamam, cuma ben göndereceğim." }
        };
        var report = new BilingualMeetingReport
        {
            MeetingType = MeetingTypeKind.DecisionMeeting,
            MeetingTypeLabel = new LocalizedText { Tr = "Karar Toplantısı", En = "Decision Meeting" },
            MeetingTypeRationale = new LocalizedText { Tr = "Net görev atandı.", En = "A clear task was assigned." },
            ExecutiveSummary = new LocalizedText { Tr = "Rapor teslimi planlandı.", En = "Report delivery was planned." },
            ActionItems = new List<ReportActionItem>
            {
                new()
                {
                    Task = new LocalizedText { Tr = "Raporu gönder", En = "Send the report" },
                    Assignee = "Ece",
                    DueDateText = "Cuma",
                    DueDateIso = "2026-12-04",
                    Evidence = new() { new(1, "cuma ben göndereceğim") }
                }
            }
        };

        var md = exporter.BuildMarkdown(meeting, report, speakers, segments);
        Assert.Contains("Türkçe Toplantı Raporu", md);
        Assert.Contains("English Meeting Report", md);
        Assert.Contains("Raporu gönder", md);
        Assert.Contains("Send the report", md);
        Assert.Contains("[00:00:05](#segment-1)", md);
    }
}
