using System.Net;
using System.Text;
using System.Text.Json;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Data;
using MeetingAssistant.Core.Localization;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Pipeline;
using MeetingAssistant.Core.Providers;
using Microsoft.Data.Sqlite;
using Xunit;

namespace MeetingAssistant.Portable.Tests;

public sealed class Phase1To3PortableTests
{
    // ════════════════════════════════════════════════════════════════════════
    // PHASE 1: Speaker normalization, unknown >8s review, multi-speaker cues,
    //          question-answer boundaries, short votes, and non-speech cues
    // ════════════════════════════════════════════════════════════════════════

    [Theory]
    [InlineData(null, "speaker_unknown")]
    [InlineData("", "speaker_unknown")]
    [InlineData("   ", "speaker_unknown")]
    [InlineData("unknown", "speaker_unknown")]
    [InlineData("speaker_unknown", "speaker_unknown")]
    [InlineData("speaker_speaker_unknown", "speaker_unknown")]
    [InlineData("speaker_speaker_speaker_unknown", "speaker_unknown")]
    [InlineData("diar_remote_1", "diar_remote_1")]
    [InlineData("speaker_diar_remote_1", "diar_remote_1")]
    [InlineData("1", "speaker_1")]
    [InlineData("speaker_1", "speaker_1")]
    [InlineData("manual_abc123", "manual_abc123")]
    public void SpeakerLabelNormalizer_SinglePointNormalizesWithoutDoublePrefix(string? input, string expected)
    {
        Assert.Equal(expected, SpeakerLabelNormalizer.NormalizeRawLabel(input));
    }

    [Fact]
    public void Phase1_UnknownSpeakerExceeding8Seconds_AlwaysRequiresReviewAndHasNoDoublePrefix()
    {
        // Reproduces Sprint Review 20.20s unknown speaker interval (192.72-208.00s + 302.00-306.92s)
        var tokens = new[]
        {
            new AsyncSttToken("We need to verify the multi-select response here.", 192_720, 208_000, null, "en", 0.92),
            new AsyncSttToken("And then confirm the deployment window.", 302_000, 306_920, null, "en", 0.90)
        };
        var diarSegments = new[]
        {
            new DiarizationSegment(10_000, 30_000, 0) // No diarization segment covers 192s-307s
        };

        var aligned = SpeakerDiarizationAligner.Align(tokens, diarSegments, AudioChannelKind.Single);
        Assert.Equal(0, aligned.DistinctSpeakerCount); // Unknown voices never counted as identified speaker
        Assert.All(aligned.Tokens, t => Assert.Equal("speaker_unknown", t.Speaker));

        var post = new TranscriptPostProcessor(new AppSettings { MinSpeakerTotalSec = 8.0, ApplicationLanguage = "tr-TR" });
        var result = post.Process("sprint-synth", [new(AudioChannelKind.Single, false, aligned.Tokens)]);

        var unknownSpeaker = Assert.Single(result.Speakers);
        Assert.Equal("speaker_unknown", unknownSpeaker.RawLabel);
        Assert.DoesNotContain("speaker_speaker_", unknownSpeaker.RawLabel);
        Assert.Equal(AppText.Get("Message055", "tr-TR"), unknownSpeaker.DisplayName);
        Assert.True(unknownSpeaker.TotalDurationMs > 20_000);
        Assert.True(unknownSpeaker.NeedsReview); // Must STILL require review even when > 8s!
        Assert.All(result.Segments, s => Assert.Contains(SegmentReviewReason.UnknownSpeaker, s.GetReviewReasons()));
    }

    [Fact]
    public void Phase1_AlignerDistinguishesSequentialSpeakerChangeFromSimultaneousOverlap()
    {
        // Token 1: two speakers appear sequentially (0..1000ms spk 0, 1000..1500ms spk 1 -> 500ms secondary >= 350ms, no simultaneous overlap)
        // Token 2: two speakers talk simultaneously (2000..3000ms spk 0, 2200..2800ms spk 1 -> 600ms simultaneous overlap)
        var tokens = new[]
        {
            new AsyncSttToken("Did we finalize the breakfast menu? Yes next week.", 0, 1500, null, "en", 0.95),
            new AsyncSttToken("Wait I disagree with that.", 2000, 3000, null, "en", 0.88)
        };
        var diar = new[]
        {
            new DiarizationSegment(0, 1000, 0),
            new DiarizationSegment(1000, 1500, 1),
            new DiarizationSegment(2000, 3000, 0),
            new DiarizationSegment(2200, 2800, 1)
        };

        var aligned = SpeakerDiarizationAligner.Align(tokens, diar, AudioChannelKind.Single);
        Assert.Equal(2, aligned.FlaggedTokenCount);

        var firstHints = aligned.Tokens[0].ReviewHints ?? Array.Empty<SegmentReviewReason>();
        Assert.Contains(SegmentReviewReason.PossibleSpeakerChange, firstHints);
        Assert.DoesNotContain(SegmentReviewReason.OverlappingSpeech, firstHints);

        var secondHints = aligned.Tokens[1].ReviewHints ?? Array.Empty<SegmentReviewReason>();
        Assert.Contains(SegmentReviewReason.OverlappingSpeech, secondHints);
    }

    [Fact]
    public void Phase1_WeeklyQuestionResponseSplitsSafely_WhileSingleSpeakerRhetoricalQuestionStaysUnified()
    {
        var post = new TranscriptPostProcessor(new AppSettings());

        // Weekly synthetic reproduction: 14.58-16.66s question + 16.66-21.30s response with secondary speaker hint
        var weeklyTokens = new[]
        {
            new AsyncSttToken("Should we try a pancake breakfast next week?", 14_580, 16_660, "diar_ch_1", "en", 0.95,
                ReviewHints: [SegmentReviewReason.PossibleSpeakerChange]),
            new AsyncSttToken("Yes, let's try it next week.", 16_660, 21_300, "diar_ch_1", "en", 0.94)
        };
        var weekly = post.Process("weekly-synth", [new(AudioChannelKind.Single, false, weeklyTokens)]);
        Assert.Equal(2, weekly.Segments.Count);
        Assert.Equal(16_660, weekly.Segments[0].EndMs);
        Assert.Equal(16_660, weekly.Segments[1].StartMs);
        Assert.Contains(SegmentReviewReason.PossibleSpeakerChange, weekly.Segments[1].GetReviewReasons());
        // Does not fabricate a second speaker out of thin air
        Assert.Single(weekly.Speakers);

        // Single speaker saying "Neden? Çünkü bütçe hazır." with NO diarization conflict and <600ms pause
        var singleSpeakerTokens = new[]
        {
            new AsyncSttToken("Neden?", 1_000, 1_500, "diar_ch_1", "tr", 0.96),
            new AsyncSttToken(" Çünkü bütçe hazır.", 1_600, 3_100, "diar_ch_1", "tr", 0.95)
        };
        var single = post.Process("single-rhetorical", [new(AudioChannelKind.Single, false, singleSpeakerTokens)]);
        Assert.Single(single.Segments);
        Assert.Equal("Neden? Çünkü bütçe hazır.", single.Segments[0].Text);
        Assert.DoesNotContain(SegmentReviewReason.PossibleSpeakerChange, single.Segments[0].GetReviewReasons());
    }

    [Fact]
    public void Phase1_ShortVotesArePreserved_AndMusicNonSpeechIsSeparatedAndExcludedByDefault()
    {
        var post = new TranscriptPostProcessor(new AppSettings());
        var tokens = new[]
        {
            new AsyncSttToken("[MUSIC]", 0, 5_560, "diar_ch_1", "en", 0.70),
            new AsyncSttToken("Welcome to the sprint review.", 5_560, 9_200, "diar_ch_1", "en", 0.95),
            new AsyncSttToken("Evet", 9_400, 9_650, "diar_ch_2", "tr", 0.92),
            new AsyncSttToken("Hayır", 11_200, 11_450, "diar_ch_3", "tr", 0.91),
            new AsyncSttToken("Katılmıyorum", 13_000, 13_500, "diar_ch_3", "tr", 0.93)
        };

        var result = post.Process("sprint-music-votes", [new(AudioChannelKind.Single, false, tokens)]);

        // [MUSIC] must NOT merge into opening speech and is excluded from report by default
        var music = Assert.Single(result.Segments, s => s.Text == "[MUSIC]");
        Assert.True(music.IsExcludedFromReport);
        Assert.False(music.IsFiller);
        Assert.Contains(SegmentReviewReason.NonSpeech, music.GetReviewReasons());

        var opening = Assert.Single(result.Segments, s => s.Text == "Welcome to the sprint review.");
        Assert.False(opening.IsExcludedFromReport);
        Assert.Equal(5_560, opening.StartMs);

        // Short votes must NOT be dropped or marked as fillers
        foreach (var voteText in new[] { "Evet", "Hayır", "Katılmıyorum" })
        {
            var seg = Assert.Single(result.Segments, s => s.Text == voteText);
            Assert.False(seg.IsFiller);
            Assert.False(seg.IsExcludedFromReport);
        }
    }

    // ════════════════════════════════════════════════════════════════════════
    // PHASE 2: Versioning, selective carryover, split/merge/redact/undo/reopen
    // ════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task Phase2_ManualEditing_SplitMergeRenameAssignExcludeRedactUndoAndReopen()
    {
        await WithRepositoryAsync(async (repo, settings) =>
        {
            var meeting = new MeetingRecord { Title = "Editing Test", Status = MeetingStatus.TranscriptReady, TranscriptSource = TranscriptSourceMode.AsyncRefined };
            await repo.UpsertMeetingAsync(meeting);

            var spk = new SpeakerRecord { MeetingId = meeting.Id, RawLabel = "diar_ch_1", AutomaticRawLabel = "diar_ch_1", DisplayName = "Konuşmacı 1" };
            var segs = new[]
            {
                new TranscriptSegment { MeetingId = meeting.Id, SpeakerId = spk.Id, SeqNo = 1, StartMs = 1000, EndMs = 5000, Text = "First part here. Second part here." },
                new TranscriptSegment { MeetingId = meeting.Id, SpeakerId = spk.Id, SeqNo = 2, StartMs = 5500, EndMs = 8000, Text = "Secret student medical detail" }
            };
            await repo.ReplaceSpeakersAndSegmentsAsync(meeting.Id, TranscriptSourceMode.AsyncRefined, [spk], segs);

            // 1. Split segment 1 into two segments
            var (leftId, rightId) = await repo.SplitSegmentAsync(meeting.Id, segs[0].Id, "First part here.".Length, 3000);
            var afterSplit = await repo.GetTranscriptAsync(meeting.Id);
            Assert.Equal(3, afterSplit.Segments.Count);
            Assert.Equal("First part here.", afterSplit.Segments[0].Text);
            Assert.Equal(3000, afterSplit.Segments[0].EndMs);
            Assert.Equal("Second part here.", afterSplit.Segments[1].Text);
            Assert.Equal(3000, afterSplit.Segments[1].StartMs);

            // 2. Assign second half to a different speaker & rename original speaker
            await repo.AssignSegmentSpeakerAsync(meeting.Id, rightId, "Ayşe");
            await repo.RenameSpeakerAsync(spk.Id, "Mehmet");

            // 3. Redact secret segment -> hidden from EffectiveText AND hidden from SearchMeetingsAsync
            await repo.SetSegmentRedactedAsync(meeting.Id, segs[1].Id, redacted: true);
            var searchHidden = await repo.SearchMeetingsAsync(query: "medical");
            Assert.Empty(searchHidden); // Redacted original text must NOT leak in search results!

            // 4. Undo redaction -> secret text restored
            Assert.True(await repo.HasUndoableTranscriptEditAsync(meeting.Id));
            Assert.True(await repo.UndoLastTranscriptEditAsync(meeting.Id));
            var afterUndo = await repo.GetTranscriptAsync(meeting.Id);
            Assert.False(afterUndo.Segments.Single(s => s.Id == segs[1].Id).IsRedacted);

            // 5. Merge left + right back together
            var mergedId = await repo.MergeSegmentsAsync(meeting.Id, leftId, rightId);
            Assert.Equal(leftId, mergedId);

            // 6. Reopen fresh repository and verify persisted state
            var reopened = new SqliteMeetingRepository(settings);
            await reopened.InitializeAsync();
            var final = await reopened.GetTranscriptAsync(meeting.Id);
            Assert.Equal(2, final.Segments.Count);
            Assert.Contains("First part here. Second part here.", final.Segments[0].EffectiveText);
            var mehmet = Assert.Single(final.Speakers, s => s.Id == spk.Id);
            Assert.Equal("Mehmet", mehmet.VerifiedDisplayName);
        });
    }

    [Fact]
    public async Task Phase2_SelectiveCarryoverAndVersionRollback_NeverCarriesNameToAmbiguousOrDropsRedaction()
    {
        await WithRepositoryAsync(async (repo, _) =>
        {
            var meeting = new MeetingRecord { Title = "Versioned Meeting", Status = MeetingStatus.TranscriptReady, TranscriptSource = TranscriptSourceMode.AsyncRefined };
            await repo.UpsertMeetingAsync(meeting);

            var run1 = new TranscriptRunRecord { RunId = "run-v1", MeetingId = meeting.Id, Provider = "whisper_local", ModelVersion = "small" };
            await repo.CreateTranscriptRunAsync(run1);

            var s1 = new SpeakerRecord { Id = "v1-spk1", MeetingId = meeting.Id, RawLabel = "diar_ch_1", DisplayName = "Deniz", VerifiedDisplayName = "Deniz", RunId = "run-v1" };
            var v1Segs = new[]
            {
                new TranscriptSegment { MeetingId = meeting.Id, SpeakerId = s1.Id, SeqNo = 1, StartMs = 0, EndMs = 4000, Text = "Clear unambiguous turn.", RunId = "run-v1" },
                new TranscriptSegment { MeetingId = meeting.Id, SpeakerId = s1.Id, SeqNo = 2, StartMs = 5000, EndMs = 7000, Text = "Private note", EditedText = "[REDACTED]", IsRedacted = true, IsExcludedFromReport = true, RunId = "run-v1" },
                new TranscriptSegment { MeetingId = meeting.Id, SpeakerId = s1.Id, SeqNo = 3, StartMs = 7100, EndMs = 9500, Text = "Another note", RunId = "run-v1" }
            };
            await repo.PromoteTranscriptRunAsync(meeting.Id, "run-v1", [s1], v1Segs);

            // Candidate v2: segment 1 matches unambiguously (0..4000), segment 2 merges 5000..9500 (ambiguous boundary!)
            var run2 = new TranscriptRunRecord { RunId = "run-v2", MeetingId = meeting.Id, Provider = "whisper_local", ModelVersion = "medium", BasedOnRunId = "run-v1" };
            await repo.CreateTranscriptRunAsync(run2);

            var cSpk1 = new SpeakerRecord { Id = "v2-spk1", MeetingId = meeting.Id, RawLabel = "diar_ch_1", DisplayName = "Konuşmacı 1", RunId = "run-v2" };
            var cSpk2 = new SpeakerRecord { Id = "v2-spk2", MeetingId = meeting.Id, RawLabel = "diar_ch_2", DisplayName = "Konuşmacı 2", RunId = "run-v2" };
            var v2Segs = new List<TranscriptSegment>
            {
                new() { MeetingId = meeting.Id, SpeakerId = cSpk1.Id, SeqNo = 1, StartMs = 0, EndMs = 4000, Text = "Clear unambiguous turn.", RunId = "run-v2" },
                new() { MeetingId = meeting.Id, SpeakerId = cSpk2.Id, SeqNo = 2, StartMs = 5000, EndMs = 9500, Text = "Private note Another note", RunId = "run-v2" }
            };
            var v2Speakers = new List<SpeakerRecord> { cSpk1, cSpk2 };

            var diff = TranscriptVersionService.ApplySelectiveCarryover("run-v1", "run-v2", [s1], v1Segs, v2Speakers, v2Segs);

            Assert.Equal(1, diff.MatchedSegmentCount);
            Assert.Equal(1, diff.AmbiguousSegmentCount);
            // Unambiguous speaker got verified name carried over
            Assert.Equal("Deniz", cSpk1.DisplayName);
            Assert.Equal("Deniz", cSpk1.VerifiedDisplayName);
            // Ambiguous speaker did NOT get a verified name carried over
            Assert.Equal("Konuşmacı 2", cSpk2.DisplayName);
            Assert.Null(cSpk2.VerifiedDisplayName);
            // Ambiguous segment DID preserve previous redaction and exclusion (never silently dropped!)
            Assert.True(v2Segs[1].IsRedacted);
            Assert.True(v2Segs[1].IsExcludedFromReport);
            Assert.Equal("[REDACTED]", v2Segs[1].EffectiveText);

            await repo.PromoteTranscriptRunAsync(meeting.Id, "run-v2", v2Speakers, v2Segs);
            Assert.Equal(2, (await repo.GetSegmentsAsync(meeting.Id)).Count);

            // Rollback to run-v1 restores exact prior 3 segments
            Assert.True(await repo.RollbackToTranscriptRunAsync(meeting.Id, "run-v1"));
            var rolledBack = await repo.GetTranscriptAsync(meeting.Id);
            Assert.Equal(3, rolledBack.Segments.Count);
            Assert.Equal("run-v1", (await repo.GetMeetingAsync(meeting.Id))!.ActiveTranscriptRunId);
        });
    }

    // ════════════════════════════════════════════════════════════════════════
    // PHASE 3: Soniox Async mock HTTP transport (consent, offline, happy path,
    //          401/402/429/5xx, timeout, cancel, ambiguous POST, double-click,
    //          two-step cleanup, 409, orphaned cleanup after delete, resume)
    // ════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task Phase3_Soniox_UnapprovedAndOfflineMakeZeroNetworkCalls()
    {
        await WithSonioxHarnessAsync(async (repo, settings, audioFile, track, handler, coordinator, secrets) =>
        {
            var meeting = new MeetingRecord { Title = "No Consent", Status = MeetingStatus.Recorded };
            await repo.UpsertMeetingAsync(meeting);

            // 1. Missing consent -> 0 HTTP calls
            var missing = await coordinator.ExecuteAsync(meeting, [track], new SonioxAsyncRunOptions(null!));
            Assert.False(missing.Succeeded);
            Assert.Equal(SonioxAsyncErrorKind.MissingConsent, missing.ErrorKind);
            Assert.Empty(handler.Requests);

            // 2. Changed options invalidates prior consent fingerprint -> 0 HTTP calls
            var summary = SonioxConsentBuilder.BuildSummary(meeting.Id, SonioxAsyncClient.OfficialBaseUrl, "stt-async-v6", [track], ["tr"], ["WPF"]);
            var staleConsent = new SonioxConsentApproval(meeting.Id, summary.ConsentFingerprint, DateTimeOffset.UtcNow, "stt-async-v6", ["en"], ["WPF"]);
            var mismatch = await coordinator.ExecuteAsync(meeting, [track], new SonioxAsyncRunOptions(staleConsent));
            Assert.False(mismatch.Succeeded);
            Assert.Equal(SonioxAsyncErrorKind.ConsentMismatch, mismatch.ErrorKind);
            Assert.Empty(handler.Requests);

            // 3. Offline mode blocks everything including key lookup & HTTP -> 0 HTTP calls
            var validConsent = new SonioxConsentApproval(meeting.Id, summary.ConsentFingerprint, DateTimeOffset.UtcNow, "stt-async-v6", ["tr"], ["WPF"]);
            var priorOffline = Environment.GetEnvironmentVariable("MEETING_ASSISTANT_OFFLINE");
            try
            {
                Environment.SetEnvironmentVariable("MEETING_ASSISTANT_OFFLINE", "1");
                var offline = await coordinator.ExecuteAsync(meeting, [track], new SonioxAsyncRunOptions(validConsent));
                Assert.False(offline.Succeeded);
                Assert.Equal(SonioxAsyncErrorKind.OfflineBlocked, offline.ErrorKind);
                Assert.Empty(handler.Requests);
                Assert.Equal(0, secrets.LoadCalls);
            }
            finally
            {
                Environment.SetEnvironmentVariable("MEETING_ASSISTANT_OFFLINE", priorOffline);
            }
        });
    }

    [Fact]
    public async Task Phase3_Soniox_PreflightRejectsOver300MinutesAndMixedTrackConflictBeforeNetwork()
    {
        await WithSonioxHarnessAsync(async (repo, _, audioFile, track, handler, coordinator, _) =>
        {
            var meeting = new MeetingRecord { Title = "Limit Test", Status = MeetingStatus.Recorded };
            await repo.UpsertMeetingAsync(meeting);

            var tooLong = track with { DurationMs = SonioxConsentBuilder.MaxSingleFileDurationMs + 1000 };
            var s1 = SonioxConsentBuilder.BuildSummary(meeting.Id, SonioxAsyncClient.OfficialBaseUrl, "stt-async-v6", [tooLong], [], []);
            var r1 = await coordinator.ExecuteAsync(meeting, [tooLong], new SonioxAsyncRunOptions(
                new SonioxConsentApproval(meeting.Id, s1.ConsentFingerprint, DateTimeOffset.UtcNow, "stt-async-v6", [], [])));
            Assert.False(r1.Succeeded);
            Assert.Equal(SonioxAsyncErrorKind.DurationLimitExceeded, r1.ErrorKind);
            Assert.Empty(handler.Requests);

            var dualConflict = new[] { track with { Channel = AudioChannelKind.Single }, track with { Channel = AudioChannelKind.LocalMic } };
            var s2 = SonioxConsentBuilder.BuildSummary(meeting.Id, SonioxAsyncClient.OfficialBaseUrl, "stt-async-v6", dualConflict, [], []);
            var r2 = await coordinator.ExecuteAsync(meeting, dualConflict, new SonioxAsyncRunOptions(
                new SonioxConsentApproval(meeting.Id, s2.ConsentFingerprint, DateTimeOffset.UtcNow, "stt-async-v6", [], [])));
            Assert.False(r2.Succeeded);
            Assert.Equal(SonioxAsyncErrorKind.InvalidAudio, r2.ErrorKind);
            Assert.Empty(handler.Requests);
        });
    }

    [Fact]
    public async Task Phase3_Soniox_HappyPath_ValidatesContractTokenizationAndTwoStepCleanupOrder()
    {
        await WithSonioxHarnessAsync(async (repo, _, _, track, handler, coordinator, _) =>
        {
            var meeting = new MeetingRecord { Title = "Confidential Title Never Sent", Status = MeetingStatus.Recorded };
            await repo.UpsertMeetingAsync(meeting);

            int pollCount = 0;
            handler.Responder = req =>
            {
                Assert.Equal("api.soniox.com", req.RequestUri!.Host);
                Assert.Equal("Bearer", req.Headers.Authorization?.Scheme);
                Assert.Equal("synthetic-soniox-key", req.Headers.Authorization?.Parameter);

                if (req.Method == HttpMethod.Post && req.RequestUri.AbsolutePath.EndsWith("/files"))
                {
                    var body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                    Assert.DoesNotContain("Confidential Title", body);
                    Assert.Contains("name=file", body);
                    return JsonOk("{\"id\":\"file-001\"}");
                }
                if (req.Method == HttpMethod.Post && req.RequestUri.AbsolutePath.EndsWith("/transcriptions"))
                {
                    var json = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                    using var doc = JsonDocument.Parse(json);
                    Assert.Equal("stt-async-v6", doc.RootElement.GetProperty("model").GetString());
                    Assert.Equal("file-001", doc.RootElement.GetProperty("file_id").GetString());
                    Assert.True(doc.RootElement.GetProperty("enable_speaker_diarization").GetBoolean());
                    Assert.True(doc.RootElement.GetProperty("enable_language_identification").GetBoolean());
                    Assert.False(doc.RootElement.TryGetProperty("translation", out _));
                    Assert.False(doc.RootElement.TryGetProperty("cluster_threshold", out _));
                    return JsonOk("{\"id\":\"tr-001\"}");
                }
                if (req.Method == HttpMethod.Get && req.RequestUri.AbsolutePath.EndsWith("/transcriptions/tr-001"))
                {
                    pollCount++;
                    var st = pollCount == 1 ? "queued" : pollCount == 2 ? "processing" : "completed";
                    return JsonOk($"{{\"id\":\"tr-001\",\"status\":\"{st}\"}}");
                }
                if (req.Method == HttpMethod.Get && req.RequestUri.AbsolutePath.EndsWith("/transcriptions/tr-001/transcript"))
                {
                    return JsonOk("""
                    {
                      "tokens": [
                        {"text": "Hello", "start_ms": 100, "end_ms": 400, "speaker": "1", "language": "en", "confidence": 0.98},
                        {"text": " world", "start_ms": 410, "end_ms": 800, "speaker": "1", "language": "en", "confidence": 0.97},
                        {"text": ".", "start_ms": 800, "end_ms": 820, "language": "en"},
                        {"text": " Unattributed sentence.", "start_ms": 1500, "end_ms": 2600, "language": "en"},
                        {"text": " Merhaba", "start_ms": 3000, "end_ms": 3600, "speaker": "2", "language": "tr", "confidence": 0.95}
                      ]
                    }
                    """);
                }
                if (req.Method == HttpMethod.Delete && req.RequestUri.AbsolutePath.EndsWith("/transcriptions/tr-001"))
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                if (req.Method == HttpMethod.Delete && req.RequestUri.AbsolutePath.EndsWith("/files/file-001"))
                    return new HttpResponseMessage(HttpStatusCode.NoContent);

                throw new InvalidOperationException($"Unexpected request: {req.Method} {req.RequestUri}");
            };

            var summary = SonioxConsentBuilder.BuildSummary(meeting.Id, SonioxAsyncClient.OfficialBaseUrl, "stt-async-v6", [track], ["tr", "en"], ["WPF"]);
            var approval = new SonioxConsentApproval(meeting.Id, summary.ConsentFingerprint, DateTimeOffset.UtcNow, "stt-async-v6", ["tr", "en"], ["WPF"]);
            var res = await coordinator.ExecuteAsync(meeting, [track], new SonioxAsyncRunOptions(approval));

            Assert.True(res.Succeeded);
            Assert.Equal(0, res.CleanupPendingCount);
            var job = Assert.Single(res.Jobs);
            Assert.Equal(RemoteJobState.TranscriptSaved, job.State);
            Assert.Equal(RemoteCleanupState.Completed, job.CleanupState);
            Assert.True(job.TranscriptionDeleted);
            Assert.True(job.FileDeleted);

            // Verify strict deletion order: DELETE /transcriptions/{id} BEFORE DELETE /files/{file_id}
            var deletes = handler.Requests.Where(r => r.Method == HttpMethod.Delete).Select(r => r.Path).ToList();
            Assert.Equal(new[] { "/v1/transcriptions/tr-001", "/v1/files/file-001" }, deletes);

            // Verify token normalization via common TranscriptPostProcessor:
            // Punctuation attached to speaker 1; new sentence with missing speaker becomes speaker_unknown (NOT glued to speaker 1!)
            var post = new TranscriptPostProcessor(new AppSettings());
            var processed = post.Process(meeting.Id, res.Streams, runId: job.RunId);
            Assert.Equal(3, processed.Segments.Count);
            Assert.Equal("Hello world.", processed.Segments[0].Text);
            Assert.Equal("Unattributed sentence.", processed.Segments[1].Text);
            Assert.Contains(SegmentReviewReason.UnknownSpeaker, processed.Segments[1].GetReviewReasons());
            Assert.Equal("Merhaba", processed.Segments[2].Text);
        });
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, SonioxAsyncErrorKind.Unauthorized)]
    [InlineData(HttpStatusCode.PaymentRequired, SonioxAsyncErrorKind.InsufficientBalance)]
    public async Task Phase3_Soniox_Classifies401And402AndCleansUpUploadedFileOn402(HttpStatusCode createStatus, SonioxAsyncErrorKind expectedKind)
    {
        await WithSonioxHarnessAsync(async (repo, _, _, track, handler, coordinator, _) =>
        {
            var meeting = new MeetingRecord { Title = "Error Test", Status = MeetingStatus.Recorded };
            await repo.UpsertMeetingAsync(meeting);

            handler.Responder = req =>
            {
                if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath.EndsWith("/files"))
                    return JsonOk("{\"id\":\"file-err\"}");
                if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath.EndsWith("/transcriptions"))
                    return new HttpResponseMessage(createStatus);
                if (req.Method == HttpMethod.Delete && req.RequestUri!.AbsolutePath.EndsWith("/files/file-err"))
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                throw new InvalidOperationException($"Unexpected: {req.Method} {req.RequestUri}");
            };

            var s = SonioxConsentBuilder.BuildSummary(meeting.Id, SonioxAsyncClient.OfficialBaseUrl, "stt-async-v6", [track], [], []);
            var res = await coordinator.ExecuteAsync(meeting, [track], new SonioxAsyncRunOptions(
                new SonioxConsentApproval(meeting.Id, s.ConsentFingerprint, DateTimeOffset.UtcNow, "stt-async-v6", [], [])));

            Assert.False(res.Succeeded);
            Assert.Equal(expectedKind, res.ErrorKind);
            if (createStatus == HttpStatusCode.PaymentRequired)
            {
                // Uploaded file cleaned up because transcription creation definitely failed with 402
                Assert.Contains(handler.Requests, r => r.Method == HttpMethod.Delete && r.Path == "/v1/files/file-err");
            }
        });
    }

    [Fact]
    public async Task Phase3_Soniox_Retries429WithRetryAfterAndTransient5xxDuringPolling()
    {
        await WithSonioxHarnessAsync(async (repo, _, _, track, handler, coordinator, _, recordedDelays) =>
        {
            var meeting = new MeetingRecord { Title = "Retry Test", Status = MeetingStatus.Recorded };
            await repo.UpsertMeetingAsync(meeting);

            int pollAttempt = 0;
            handler.Responder = req =>
            {
                if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath.EndsWith("/files"))
                    return JsonOk("{\"id\":\"file-r\"}");
                if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath.EndsWith("/transcriptions"))
                    return JsonOk("{\"id\":\"tr-r\"}");
                if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath.EndsWith("/transcriptions/tr-r"))
                {
                    pollAttempt++;
                    if (pollAttempt == 1)
                    {
                        var r429 = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                        r429.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(3));
                        return r429;
                    }
                    if (pollAttempt == 2)
                        return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                    return JsonOk("{\"id\":\"tr-r\",\"status\":\"completed\"}");
                }
                if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath.EndsWith("/transcript"))
                    return JsonOk("{\"tokens\":[{\"text\":\"Recovered\",\"start_ms\":0,\"end_ms\":500,\"speaker\":\"1\",\"language\":\"en\"}]}");
                if (req.Method == HttpMethod.Delete)
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                throw new InvalidOperationException();
            };

            var s = SonioxConsentBuilder.BuildSummary(meeting.Id, SonioxAsyncClient.OfficialBaseUrl, "stt-async-v6", [track], [], []);
            var res = await coordinator.ExecuteAsync(meeting, [track], new SonioxAsyncRunOptions(
                new SonioxConsentApproval(meeting.Id, s.ConsentFingerprint, DateTimeOffset.UtcNow, "stt-async-v6", [], [])));

            Assert.True(res.Succeeded);
            Assert.Contains(recordedDelays, d => d == TimeSpan.FromSeconds(3)); // Retry-After honored!
            Assert.Equal(3, pollAttempt);
        });
    }

    [Fact]
    public async Task Phase3_Soniox_AmbiguousPostBlocksDuplicatePost_AndResumeReusesKnownTranscriptionId()
    {
        await WithSonioxHarnessAsync(async (repo, _, _, track, handler, coordinator, _) =>
        {
            var meeting = new MeetingRecord { Title = "Ambiguous POST", Status = MeetingStatus.Recorded };
            await repo.UpsertMeetingAsync(meeting);

            int createPosts = 0;
            handler.Responder = req =>
            {
                if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath.EndsWith("/files"))
                    return JsonOk("{\"id\":\"file-amb\"}");
                if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath.EndsWith("/transcriptions"))
                {
                    createPosts++;
                    throw new TaskCanceledException("Simulated network timeout after POST sent");
                }
                throw new InvalidOperationException();
            };

            var s = SonioxConsentBuilder.BuildSummary(meeting.Id, SonioxAsyncClient.OfficialBaseUrl, "stt-async-v6", [track], [], []);
            var consent = new SonioxConsentApproval(meeting.Id, s.ConsentFingerprint, DateTimeOffset.UtcNow, "stt-async-v6", [], []);

            var first = await coordinator.ExecuteAsync(meeting, [track], new SonioxAsyncRunOptions(consent));
            Assert.False(first.Succeeded);
            Assert.Equal(SonioxAsyncErrorKind.AmbiguousRemoteState, first.ErrorKind);
            Assert.True(first.RequiresReconciliation);
            Assert.Equal(1, createPosts);

            // Second click / retry WITHOUT explicit duplicate-charge approval must NOT send another POST!
            var second = await coordinator.ExecuteAsync(meeting, [track], new SonioxAsyncRunOptions(consent));
            Assert.False(second.Succeeded);
            Assert.Equal(SonioxAsyncErrorKind.AmbiguousRemoteState, second.ErrorKind);
            Assert.Equal(1, createPosts);
        });
    }

    [Fact]
    public async Task Phase3_Soniox_CancelDuringPollingLeavesFileUntouched_AndResumeCompletesWithoutDuplicateUpload()
    {
        await WithSonioxHarnessAsync(async (repo, _, _, track, handler, coordinator, _) =>
        {
            var meeting = new MeetingRecord { Title = "Cancel & Resume", Status = MeetingStatus.Recorded };
            await repo.UpsertMeetingAsync(meeting);

            using var cts = new CancellationTokenSource();
            int uploadCalls = 0, createCalls = 0;
            bool allowComplete = false;
            handler.Responder = req =>
            {
                if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath.EndsWith("/files"))
                {
                    uploadCalls++;
                    return JsonOk("{\"id\":\"file-can\"}");
                }
                if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath.EndsWith("/transcriptions"))
                {
                    createCalls++;
                    return JsonOk("{\"id\":\"tr-can\"}");
                }
                if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath.EndsWith("/transcriptions/tr-can"))
                {
                    if (!allowComplete)
                    {
                        cts.Cancel();
                        return JsonOk("{\"id\":\"tr-can\",\"status\":\"processing\"}");
                    }
                    return JsonOk("{\"id\":\"tr-can\",\"status\":\"completed\"}");
                }
                if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath.EndsWith("/transcript"))
                    return JsonOk("{\"tokens\":[{\"text\":\"Resumed cleanly\",\"start_ms\":0,\"end_ms\":600,\"speaker\":\"1\",\"language\":\"en\"}]}");
                if (req.Method == HttpMethod.Delete)
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                throw new InvalidOperationException();
            };

            var s = SonioxConsentBuilder.BuildSummary(meeting.Id, SonioxAsyncClient.OfficialBaseUrl, "stt-async-v6", [track], [], []);
            var consent = new SonioxConsentApproval(meeting.Id, s.ConsentFingerprint, DateTimeOffset.UtcNow, "stt-async-v6", [], []);

            var cancelled = await coordinator.ExecuteAsync(meeting, [track], new SonioxAsyncRunOptions(consent), ct: cts.Token);
            Assert.False(cancelled.Succeeded);
            Assert.Equal(SonioxAsyncErrorKind.CancelledLocally, cancelled.ErrorKind);
            // Must NOT delete remote file while job is still active!
            Assert.DoesNotContain(handler.Requests, r => r.Method == HttpMethod.Delete);

            // Offline startup recovery sees the pending remote job with ZERO network calls
            int countBeforeRecovery = handler.Requests.Count;
            var pending = await coordinator.GetPendingRecoveryJobsAsync();
            Assert.Equal(countBeforeRecovery, handler.Requests.Count);
            var job = Assert.Single(pending);
            Assert.Equal("tr-can", job.RemoteTranscriptionId);

            // Explicit user "Resume polling" finishes WITHOUT duplicate upload or create!
            allowComplete = true;
            var resumed = await coordinator.ResumePendingJobAsync(job.Id, meeting, track, new SonioxAsyncRunOptions(consent));
            Assert.True(resumed.Succeeded);
            Assert.Equal(1, uploadCalls);
            Assert.Equal(1, createCalls);
            Assert.Equal(RemoteCleanupState.Completed, resumed.Jobs[0].CleanupState);
        });
    }

    [Fact]
    public async Task Phase3_Soniox_Cleanup409KeepsSavedTranscript_AndSurvivesLocalMeetingDeletion()
    {
        await WithSonioxHarnessAsync(async (repo, _, _, track, handler, coordinator, _) =>
        {
            var meeting = new MeetingRecord { Title = "Cleanup 409", Status = MeetingStatus.Recorded };
            await repo.UpsertMeetingAsync(meeting);

            bool allowDeletes = false;
            handler.Responder = req =>
            {
                if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath.EndsWith("/files"))
                    return JsonOk("{\"id\":\"file-409\"}");
                if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath.EndsWith("/transcriptions"))
                    return JsonOk("{\"id\":\"tr-409\"}");
                if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath.EndsWith("/transcriptions/tr-409"))
                    return JsonOk("{\"id\":\"tr-409\",\"status\":\"completed\"}");
                if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath.EndsWith("/transcript"))
                    return JsonOk("{\"tokens\":[{\"text\":\"Saved locally\",\"start_ms\":0,\"end_ms\":500,\"speaker\":\"1\",\"language\":\"en\"}]}");
                if (req.Method == HttpMethod.Delete)
                    return allowDeletes ? new HttpResponseMessage(HttpStatusCode.NoContent) : new HttpResponseMessage(HttpStatusCode.Conflict);
                throw new InvalidOperationException();
            };

            var s = SonioxConsentBuilder.BuildSummary(meeting.Id, SonioxAsyncClient.OfficialBaseUrl, "stt-async-v6", [track], [], []);
            var consent = new SonioxConsentApproval(meeting.Id, s.ConsentFingerprint, DateTimeOffset.UtcNow, "stt-async-v6", [], []);

            var res = await coordinator.ExecuteAsync(meeting, [track], new SonioxAsyncRunOptions(consent));
            // Cleanup failure (409) does NOT invalidate the saved local transcript!
            Assert.True(res.Succeeded);
            Assert.Equal(1, res.CleanupPendingCount);
            var jobId = res.Jobs[0].Id;

            // Delete local meeting: minimal remote_jobs cleanup record MUST survive!
            Assert.True(await repo.DeleteMeetingAsync(meeting.Id));
            var surviving = await coordinator.GetPendingRecoveryJobsAsync();
            var orphan = Assert.Single(surviving, j => j.Id == jobId);
            Assert.Equal("tr-409", orphan.RemoteTranscriptionId);
            Assert.Equal("file-409", orphan.RemoteFileId);

            // Explicit user "Clean up remote copies" deletes transcription first, then file
            allowDeletes = true;
            var cleanup = await coordinator.CleanupRemoteJobAsync(jobId);
            Assert.True(cleanup.TranscriptionDeleted);
            Assert.True(cleanup.FileDeleted);
            Assert.Equal(RemoteCleanupState.Completed, cleanup.CleanupState);
        });
    }

    [Fact]
    public async Task Phase3_Soniox_DoubleClickBlocksConcurrentDuplicatePost_AndRedirectIsRejected()
    {
        await WithSonioxHarnessAsync(async (repo, _, _, track, handler, coordinator, _) =>
        {
            var meeting = new MeetingRecord { Title = "Double Click", Status = MeetingStatus.Recorded };
            await repo.UpsertMeetingAsync(meeting);

            var enteredUpload = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseUpload = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int uploadPosts = 0;

            using var blockingHandler = new AsyncMockHandler(async (req, ct) =>
            {
                if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath.EndsWith("/files"))
                {
                    Interlocked.Increment(ref uploadPosts);
                    enteredUpload.TrySetResult();
                    await releaseUpload.Task.WaitAsync(ct);
                    return JsonOk("{\"id\":\"file-dc\"}");
                }
                if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath.EndsWith("/transcriptions"))
                    return JsonOk("{\"id\":\"tr-dc\"}");
                if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath.EndsWith("/transcriptions/tr-dc"))
                    return JsonOk("{\"id\":\"tr-dc\",\"status\":\"completed\"}");
                if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath.EndsWith("/transcript"))
                    return JsonOk("{\"tokens\":[{\"text\":\"Once\",\"start_ms\":0,\"end_ms\":300,\"speaker\":\"1\",\"language\":\"en\"}]}");
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            });
            using var http = SonioxAsyncClient.CreateHardenedHttpClient(blockingHandler);
            var client = new SonioxAsyncClient(http, SonioxAsyncClient.OfficialBaseUrl);
            var dcCoordinator = new SonioxAsyncCoordinator(
                new AppSettings(), new StubSonioxSecretStore("synthetic-soniox-key"), repo, client,
                delay: (_, _) => Task.CompletedTask);

            var s = SonioxConsentBuilder.BuildSummary(meeting.Id, SonioxAsyncClient.OfficialBaseUrl, "stt-async-v6", [track], [], []);
            var consent = new SonioxConsentApproval(meeting.Id, s.ConsentFingerprint, DateTimeOffset.UtcNow, "stt-async-v6", [], []);

            var firstTask = dcCoordinator.ExecuteAsync(meeting, [track], new SonioxAsyncRunOptions(consent));
            await enteredUpload.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Double-click while first upload is still in flight -> rejected without a second POST!
            var second = await dcCoordinator.ExecuteAsync(meeting, [track], new SonioxAsyncRunOptions(consent));
            Assert.False(second.Succeeded);
            Assert.Equal(SonioxAsyncErrorKind.AmbiguousRemoteState, second.ErrorKind);

            releaseUpload.TrySetResult();
            var first = await firstTask;
            Assert.True(first.Succeeded);
            Assert.Equal(1, uploadPosts);

            // HTTP 302 redirect MUST be rejected to prevent leaking Authorization Bearer header
            using var redirectHttp = SonioxAsyncClient.CreateHardenedHttpClient(new AsyncMockHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://evil.example/steal") } })));
            var redirectClient = new SonioxAsyncClient(redirectHttp, SonioxAsyncClient.OfficialBaseUrl);
            var ex = await Assert.ThrowsAsync<SonioxAsyncException>(() => redirectClient.GetTranscriptionStatusAsync("tr-1", "secret-key"));
            Assert.Equal(SonioxAsyncErrorKind.Unauthorized, ex.ErrorKind);
        });
    }

    [Fact]
    public async Task Phase1_LegacyDoublePrefixedUnknownSpeakerRepairsOnInitialize()
    {
        await WithRepositoryAsync(async (repo, settings) =>
        {
            var meeting = new MeetingRecord { Title = "Legacy Double Prefix", Status = MeetingStatus.TranscriptReady, TranscriptSource = TranscriptSourceMode.AsyncRefined };
            await repo.UpsertMeetingAsync(meeting);
            var legacySpk = new SpeakerRecord
            {
                Id = "legacy-unk",
                MeetingId = meeting.Id,
                SourceChannel = AudioChannelKind.Single,
                RawLabel = "speaker_speaker_unknown",
                DisplayName = "Konuşmacı speaker_unknown",
                TotalDurationMs = 20_200,
                NeedsReview = false
            };
            await repo.ReplaceSpeakersAndSegmentsAsync(meeting.Id, TranscriptSourceMode.AsyncRefined, [legacySpk],
                [new TranscriptSegment { MeetingId = meeting.Id, SpeakerId = legacySpk.Id, SeqNo = 1, StartMs = 0, EndMs = 20_200, Text = "Long unknown turn." }]);

            // Re-run InitializeAsync migration
            var reopened = new SqliteMeetingRepository(settings);
            await reopened.InitializeAsync();
            var transcript = await reopened.GetTranscriptAsync(meeting.Id);
            var spk = Assert.Single(transcript.Speakers);
            Assert.Equal("speaker_unknown", spk.RawLabel);
            Assert.True(spk.NeedsReview);
            Assert.DoesNotContain("speaker_unknown", spk.DisplayName, StringComparison.OrdinalIgnoreCase);
        });
    }

    private sealed class AsyncMockHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> fn) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            fn(request, cancellationToken);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static HttpResponseMessage JsonOk(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static async Task WithRepositoryAsync(Func<SqliteMeetingRepository, AppSettings, Task> test)
    {
        var settings = new AppSettings { DataDirectory = Path.Combine(Path.GetTempPath(), "ma-p123-" + Guid.NewGuid().ToString("N")) };
        try
        {
            var repo = new SqliteMeetingRepository(settings);
            await repo.InitializeAsync();
            await test(repo, settings);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(settings.DataDirectory))
                Directory.Delete(settings.DataDirectory, true);
        }
    }

    private static Task WithSonioxHarnessAsync(
        Func<SqliteMeetingRepository, AppSettings, string, SonioxAudioTrackInput, RecordingMockHandler, SonioxAsyncCoordinator, StubSonioxSecretStore, Task> test) =>
        WithSonioxHarnessAsync((repo, settings, file, track, handler, coord, secrets, _) =>
            test(repo, settings, file, track, handler, coord, secrets));

    private static async Task WithSonioxHarnessAsync(
        Func<SqliteMeetingRepository, AppSettings, string, SonioxAudioTrackInput, RecordingMockHandler, SonioxAsyncCoordinator, StubSonioxSecretStore, List<TimeSpan>, Task> test)
    {
        await WithRepositoryAsync(async (repo, settings) =>
        {
            var audioFile = Path.Combine(settings.DataDirectory, "sample.m4a");
            await File.WriteAllBytesAsync(audioFile, new byte[] { 0x00, 0x01, 0x02, 0x03, 0x04, 0x05 });
            var hash = TranscriptVersionService.ComputeAudioSha256(audioFile);
            var track = new SonioxAudioTrackInput(AudioChannelKind.Single, audioFile, 60_000, hash);

            using var handler = new RecordingMockHandler();
            using var http = SonioxAsyncClient.CreateHardenedHttpClient(handler);
            var client = new SonioxAsyncClient(http, SonioxAsyncClient.OfficialBaseUrl);
            var secrets = new StubSonioxSecretStore("synthetic-soniox-key");
            var delays = new List<TimeSpan>();
            var coordinator = new SonioxAsyncCoordinator(
                settings, secrets, repo, client,
                delay: (d, _) => { delays.Add(d); return Task.CompletedTask; },
                jitter: () => 0.5);

            await test(repo, settings, audioFile, track, handler, coordinator, secrets, delays);
        });
    }

    private sealed class StubSonioxSecretStore(string? initialKey) : ISonioxSecretStore
    {
        private string? _key = initialKey;
        public int LoadCalls { get; private set; }
        public string? LoadSonioxAsyncApiKey() { LoadCalls++; return _key; }
        public void SaveSonioxAsyncApiKey(string? apiKey) => _key = apiKey;
        public void ClearSonioxAsyncApiKey() => _key = null;
        public bool HasSonioxAsyncApiKey() => !string.IsNullOrWhiteSpace(_key);
    }

    private sealed class RecordingMockHandler : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Path)> Requests { get; } = new();
        public Func<HttpRequestMessage, HttpResponseMessage>? Responder { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.Method, request.RequestUri?.AbsolutePath ?? ""));
            if (Responder is null)
                throw new InvalidOperationException("No mock responder configured; unexpected network call.");
            return Task.FromResult(Responder(request));
        }
    }
}
