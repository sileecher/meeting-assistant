using System.Text.Json;
using MeetingAssistant.Core.Analysis;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Data;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Pipeline;
using MeetingAssistant.Core.Providers;
using Microsoft.Data.Sqlite;
using Xunit;

namespace MeetingAssistant.Tests;

public sealed class TranscriptReviewTests
{
    [Theory]
    [InlineData("Merhaba, görüşürüz.", "tr")]
    [InlineData("Hello, see you.", "en")]
    [InlineData("Merhaba, see you — yarın!", "tr")]
    public void ProcessingOrdersNormalizesAndDeduplicatesWithoutChangingWords(string text, string language)
    {
        var early = new AsyncSttToken(text, -10, 100, "1", language, .9);
        var late = new AsyncSttToken("Second turn.", 3000, 2900, "2", "en", 1);
        var processor = new TranscriptPostProcessor(new AppSettings());
        var first = processor.Process("stable", [new(AudioChannelKind.Single, false, [late, early, early])]);
        var second = processor.Process("stable", [new(AudioChannelKind.Single, false, [early, late])]);
        Assert.Equal(2, first.Segments.Count);
        Assert.Equal(text, first.Segments[0].Text);
        Assert.Equal(0, first.Segments[0].StartMs);
        Assert.Equal(3000, first.Segments[1].EndMs);
        Assert.Equal(JsonSerializer.Serialize(first), JsonSerializer.Serialize(second));
    }

    [Fact]
    public void OverlapUnknownSpeakersAndLongUnicodeContentRemainReviewable()
    {
        var text = string.Concat(Enumerable.Repeat("İş planı — review. ", 4000)).Trim();
        var processed = new TranscriptPostProcessor(new AppSettings()).Process("m",
            [new(AudioChannelKind.Single, false, [new(text, 0, 1000, null, "tr", 1)]),
             new(AudioChannelKind.RemoteLoopback, false, [new("Overlapping speech", 50, 800, "1", "en", 1)])]);
        Assert.Equal(2, processed.Segments.Count);
        Assert.Contains(processed.Segments, s => s.Text == text);
        Assert.True(Assert.Single(processed.Speakers, s => s.RawLabel == "speaker_unknown").NeedsReview);
        Assert.Empty(new TranscriptPostProcessor(new AppSettings()).Process("m", []).Segments);
    }

    [Fact]
    public async Task SpeakerChangesPersistAndInvalidateReportsWhileEvidenceAndOriginalTextSurvive()
    {
        await WithRepository(async (repo, settings) =>
        {
            var meeting = new MeetingRecord { Status = MeetingStatus.Recorded };
            await repo.UpsertMeetingAsync(meeting);
            var a = new SpeakerRecord { MeetingId = meeting.Id, DisplayName = "Anonymous A" };
            var b = new SpeakerRecord { MeetingId = meeting.Id, DisplayName = "Anonymous B" };
            var segments = new[] {
                new TranscriptSegment { MeetingId = meeting.Id, SpeakerId = a.Id, Text = "Yarın review yapalım.", EndMs = 1000 },
                new TranscriptSegment { MeetingId = meeting.Id, SpeakerId = b.Id, Text = "Agreed.", StartMs = 1200, EndMs = 1500 }
            };
            await repo.ReplaceSpeakersAndSegmentsAsync(meeting.Id, TranscriptSourceMode.AsyncRefined, [a, b], segments);
            var originalIds = segments.Select(s => s.Id).ToArray();
            var validator = new ReportValidator();
            async Task<string> Fingerprint()
            {
                var transcript = await repo.GetTranscriptAsync(meeting.Id);
                return validator.ComputeInputFingerprint(ReportGenerationRequest.FromTranscript(meeting, transcript.Speakers, transcript.Segments));
            }
            var initial = await Fingerprint();
            await repo.SaveReportAsync(new() { MeetingId = meeting.Id, InputFingerprint = initial, ReportJson = "{\"retained\":true}" });
            await repo.RenameSpeakerAsync(a.Id, "Deniz");
            Assert.NotEqual(initial, await Fingerprint());
            var renamed = await Fingerprint();
            await repo.SetSpeakerFilteredAsync(a.Id, true);
            Assert.NotEqual(renamed, await Fingerprint());
            await repo.SetSpeakerFilteredAsync(a.Id, false);
            Assert.Equal(renamed, await Fingerprint());
            await repo.SetSegmentExcludedAsync(meeting.Id, segments[0].Id, true);
            Assert.NotEqual(renamed, await Fingerprint());
            await repo.SetSegmentExcludedAsync(meeting.Id, segments[0].Id, false);
            await repo.MergeSpeakerAsync(b.Id, a.Id);
            Assert.NotEqual(renamed, await Fingerprint());

            var reopened = new SqliteMeetingRepository(settings);
            await reopened.InitializeAsync();
            var final = await reopened.GetTranscriptAsync(meeting.Id);
            Assert.Equal(originalIds, final.Segments.Select(s => s.Id));
            Assert.Equal(segments.Select(s => s.Text), final.Segments.Select(s => s.Text));
            Assert.All(final.Segments, s => Assert.Equal(a.Id, s.SpeakerId));
            Assert.Equal("Deniz", Assert.Single(final.Speakers).DisplayName);
            var request = ReportGenerationRequest.FromTranscript(meeting, final.Speakers, final.Segments);
            var prepared = TranscriptPreparation.Prepare(request);
            Assert.Contains(originalIds[0].ToString(), prepared.Json);
            var report = await reopened.GetLatestReportAsync(meeting.Id);
            Assert.Equal("{\"retained\":true}", report!.ReportJson);
            Assert.Equal(initial, report.InputFingerprint);
        });
    }

    [Theory]
    [InlineData("self")]
    [InlineData("missing")]
    [InlineData("cross-meeting")]
    [InlineData("filtered")]
    public async Task InvalidMergeIsRejectedWithoutMutatingOriginalState(string kind)
    {
        await WithRepository(async (repo, _) =>
        {
            var meeting = new MeetingRecord(); var other = new MeetingRecord();
            await repo.UpsertMeetingAsync(meeting); await repo.UpsertMeetingAsync(other);
            var a = new SpeakerRecord { MeetingId = meeting.Id, DisplayName = "A" };
            var b = new SpeakerRecord { MeetingId = kind == "cross-meeting" ? other.Id : meeting.Id, DisplayName = "B", IsFiltered = kind == "filtered" };
            await repo.ReplaceSpeakersAndSegmentsAsync(meeting.Id, TranscriptSourceMode.AsyncRefined,
                b.MeetingId == meeting.Id ? [a, b] : [a],
                [new() { MeetingId = meeting.Id, SpeakerId = a.Id, Text = "Original", EndMs = 100 }]);
            if (b.MeetingId != meeting.Id)
                await repo.ReplaceSpeakersAndSegmentsAsync(b.MeetingId, TranscriptSourceMode.AsyncRefined, [b],
                    [new() { MeetingId = b.MeetingId, SpeakerId = b.Id, Text = "Other", EndMs = 100 }]);
            var before = JsonSerializer.Serialize(await repo.GetTranscriptAsync(meeting.Id));
            var target = kind == "self" ? a.Id : kind == "missing" ? "missing" : b.Id;
            await Assert.ThrowsAsync<InvalidOperationException>(() => repo.MergeSpeakerAsync(a.Id, target));
            Assert.Equal(before, JsonSerializer.Serialize(await repo.GetTranscriptAsync(meeting.Id)));
        });
    }

    [Fact]
    public async Task CancelledMergePreservesAllRelationships()
    {
        await WithRepository(async (repo, _) =>
        {
            var meeting = new MeetingRecord(); await repo.UpsertMeetingAsync(meeting);
            var a = new SpeakerRecord { MeetingId = meeting.Id }; var b = new SpeakerRecord { MeetingId = meeting.Id };
            await repo.ReplaceSpeakersAndSegmentsAsync(meeting.Id, TranscriptSourceMode.AsyncRefined, [a,b],
                [new() { MeetingId = meeting.Id, SpeakerId = a.Id, Text = "Original" }]);
            using var cancel = new CancellationTokenSource(); cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repo.MergeSpeakerAsync(a.Id, b.Id, cancel.Token));
            Assert.Equal(a.Id, Assert.Single((await repo.GetTranscriptAsync(meeting.Id)).Segments).SpeakerId);
        });
    }

    [Fact]
    public async Task ManualSpeakerAttribution_SupportsNewAndExistingSpeakersStalenessAndRestartPersistence()
    {
        await WithRepository(async (repo, settings) =>
        {
            var meeting = new MeetingRecord { Status = MeetingStatus.Completed, TranscriptSource = TranscriptSourceMode.AsyncRefined };
            await repo.UpsertMeetingAsync(meeting);
            var unknown = new SpeakerRecord { MeetingId = meeting.Id, SourceChannel = AudioChannelKind.Single, RawLabel = "speaker_unknown", DisplayName = "Konuşmacı (belirsiz)", NeedsReview = true };
            var existing = new SpeakerRecord { MeetingId = meeting.Id, SourceChannel = AudioChannelKind.Single, RawLabel = "manual_existing", DisplayName = "Ece" };
            var segments = new[]
            {
                new TranscriptSegment { MeetingId = meeting.Id, SpeakerId = unknown.Id, Text = "Bütçe kalemini onaylıyorum.", StartMs = 1000, EndMs = 9000 },
                new TranscriptSegment { MeetingId = meeting.Id, SpeakerId = unknown.Id, Text = "Takvimi yarın paylaşacağım.", StartMs = 9500, EndMs = 13500, IsExcludedFromReport = true },
                new TranscriptSegment { MeetingId = meeting.Id, SpeakerId = existing.Id, Text = "Teşekkürler, not aldım.", StartMs = 14000, EndMs = 17000 }
            };
            await repo.ReplaceSpeakersAndSegmentsAsync(meeting.Id, TranscriptSourceMode.AsyncRefined, [unknown, existing], segments);
            var originalIds = segments.Select(s => s.Id).ToArray();
            var validator = new ReportValidator();
            var initialRequest = ReportGenerationRequest.FromTranscript(meeting, [unknown, existing], segments);
            var initialFp = validator.ComputeInputFingerprint(initialRequest);
            await repo.SaveReportAsync(new() { MeetingId = meeting.Id, InputFingerprint = initialFp, ReportJson = "{\"preserved\":true}" });

            // 1. Reject invalid names and targets without mutating state.
            await Assert.ThrowsAsync<ArgumentException>(() => repo.AssignSegmentSpeakerAsync(meeting.Id, originalIds[0], "   "));
            await Assert.ThrowsAsync<ArgumentException>(() => repo.AssignSegmentSpeakerAsync(meeting.Id, originalIds[0], new string('x', 121)));
            await Assert.ThrowsAsync<InvalidOperationException>(() => repo.AssignSegmentSpeakerAsync(meeting.Id, 999999, "Deniz"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => repo.AssignSegmentSpeakerAsync("other-meeting", originalIds[0], "Deniz"));

            // 2. Create a new speaker via manual attribution; segment 0 is 8000ms so sample is bounded to 5000ms.
            await repo.AssignSegmentSpeakerAsync(meeting.Id, originalIds[0], "  Deniz  ");
            var afterNew = await repo.GetTranscriptAsync(meeting.Id);
            var deniz = Assert.Single(afterNew.Speakers, s => s.DisplayName == "Deniz");
            Assert.False(deniz.NeedsReview);
            Assert.Equal(8000, deniz.TotalDurationMs);
            Assert.Equal(1000, deniz.SampleStartMs);
            Assert.Equal(6000, deniz.SampleEndMs);
            var updatedFp = validator.ComputeInputFingerprint(ReportGenerationRequest.FromTranscript(meeting, afterNew.Speakers, afterNew.Segments));
            Assert.NotEqual(initialFp, updatedFp);

            // 3. Reassign excluded segment 1 to existing speaker "Ece" without duplicating "Ece".
            await repo.AssignSegmentSpeakerAsync(meeting.Id, originalIds[1], "Ece");

            // 4. Reopen repository across simulated restart and verify IDs, timestamps, text, exclusions and saved report.
            var reopened = new SqliteMeetingRepository(settings);
            await reopened.InitializeAsync();
            var persisted = await reopened.GetTranscriptAsync(meeting.Id);
            Assert.Equal(2, persisted.Speakers.Count); // "unknown" has 0 remaining segments so only Deniz and Ece appear.
            Assert.Contains(persisted.Speakers, s => s.DisplayName == "Deniz");
            var persistedEce = Assert.Single(persisted.Speakers, s => s.Id == existing.Id && s.DisplayName == "Ece");
            Assert.Equal(2, persistedEce.SegmentCount);
            Assert.Equal(originalIds, persisted.Segments.Select(s => s.Id));
            Assert.Equal(segments.Select(s => s.Text), persisted.Segments.Select(s => s.Text));
            Assert.Equal(segments.Select(s => (s.StartMs, s.EndMs)), persisted.Segments.Select(s => (s.StartMs, s.EndMs)));
            Assert.True(persisted.Segments[1].IsExcludedFromReport);
            var savedReport = await reopened.GetLatestReportAsync(meeting.Id);
            Assert.Equal("{\"preserved\":true}", savedReport!.ReportJson);
            Assert.Equal(initialFp, savedReport.InputFingerprint);
        });
    }

    private static async Task WithRepository(Func<SqliteMeetingRepository, AppSettings, Task> test)
    {
        var settings = new AppSettings { DataDirectory = Path.Combine(Path.GetTempPath(), "ma-review-" + Guid.NewGuid().ToString("N")) };
        try
        {
            var repo = new SqliteMeetingRepository(settings); await repo.InitializeAsync();
            await test(repo, settings);
        }
        finally { SqliteConnection.ClearAllPools(); if (Directory.Exists(settings.DataDirectory)) Directory.Delete(settings.DataDirectory, true); }
    }
}
