using System.Text.Json.Nodes;
using MeetingAssistant.Core.Analysis;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Export;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Pipeline;
using MeetingAssistant.Core.Providers;
using Xunit;

namespace MeetingAssistant.Portable.Tests;

public sealed class AuditRegressionPortableTests
{
    [Fact]
    public void Finding1_MergedRowWithShortRedactedTail_PreservesRedactionAndNeverEntersReportPayload()
    {
        var spk = new SpeakerRecord { Id = "s1", DisplayName = "Speaker", SourceChannel = AudioChannelKind.Single };
        var before = new[]
        {
            new TranscriptSegment { Id = 1, SpeakerId = "s1", StartMs = 0, EndMs = 9_000, Text = "Public." },
            new TranscriptSegment
            {
                Id = 2,
                SpeakerId = "s1",
                StartMs = 9_000,
                EndMs = 10_000,
                Text = "PrivateDemo",
                IsRedacted = true,
                IsExcludedFromReport = true,
                EditedText = "[REDACTED]"
            }
        };
        var after = new[]
        {
            new TranscriptSegment { Id = 3, SpeakerId = "s1", StartMs = 0, EndMs = 10_000, Text = "Public. PrivateDemo" },
            new TranscriptSegment { Id = 4, SpeakerId = "s1", StartMs = 11_000, EndMs = 14_000, Text = "Safe follow-up line." }
        };

        TranscriptVersionService.ApplySelectiveCarryover("run-a", "run-b", [spk], before, [spk], after);

        Assert.True(after[0].IsRedacted);
        Assert.True(after[0].IsExcludedFromReport);
        Assert.Equal("[REDACTED]", after[0].EffectiveText);

        var req = ReportGenerationRequest.FromTranscript(new MeetingRecord(), [spk], after);
        var view = TranscriptPreparation.Prepare(req);
        Assert.DoesNotContain("PrivateDemo", view.Json);
        Assert.Contains("Safe follow-up line.", view.Json);
    }

    [Fact]
    public void Finding1b_StaleExportAfterRedaction_OmitsPriorSummaryAndQuotesByDefault()
    {
        var spk = new SpeakerRecord { Id = "s1", DisplayName = "Speaker" };
        var segments = new[]
        {
            new TranscriptSegment { Id = 1, SpeakerId = "s1", StartMs = 0, EndMs = 5_000, Text = "Public." },
            new TranscriptSegment
            {
                Id = 2,
                SpeakerId = "s1",
                StartMs = 5_000,
                EndMs = 8_000,
                Text = "PrivateDemo",
                IsRedacted = true,
                IsExcludedFromReport = true,
                EditedText = "[REDACTED]"
            }
        };
        var staleReport = new BilingualMeetingReport
        {
            ExecutiveSummary = new LocalizedText { Tr = "Özet: PrivateDemo", En = "Summary: PrivateDemo" }
        };
        var exporter = new ReportExporter();
        var meeting = new MeetingRecord { Id = "m1", Title = "Redaction Export Check" };

        var md = exporter.BuildMarkdown(meeting, staleReport, [spk], segments, isReportStale: true);
        var json = exporter.BuildJson(meeting, staleReport, [spk], segments, isReportStale: true);

        Assert.DoesNotContain("PrivateDemo", md);
        Assert.DoesNotContain("PrivateDemo", json);
    }

    [Fact]
    public void ReportValidation_CatchesExecutiveSummaryNumberMismatch_AndMultiQuestionResolvedOpenQuestion_WithoutFalsePolarityWarning()
    {
        var spk1 = new SpeakerRecord { Id = "spk-1", RawLabel = "soniox_ch_1", DisplayName = "Speaker 1" };
        var spk2 = new SpeakerRecord { Id = "spk-2", RawLabel = "soniox_ch_2", DisplayName = "Speaker 2" };
        var segments = new[]
        {
            new TranscriptSegment { Id = 6, SeqNo = 1, StartMs = 54_000, EndMs = 57_600, SpeakerId = spk1.Id, Text = "He's missed seven days already and it's only November." },
            new TranscriptSegment { Id = 5, SeqNo = 2, StartMs = 38_280, EndMs = 41_960, SpeakerId = spk2.Id, Text = "We should put up posters with tips for not getting sick since it's almost flu season." },
            new TranscriptSegment
            {
                Id = 24,
                SeqNo = 3,
                StartMs = 192_720,
                EndMs = 208_000,
                SpeakerId = spk1.Id,
                Text = "You're wondering in... Yeah, how much do you like that mark in front of it? What's the use case of that? Multi-selection is the thing why we originally had it."
            }
        };
        var req = ReportGenerationRequest.FromTranscript(new MeetingRecord { Title = "Audit Probes" }, [spk1, spk2], segments);
        var schema = ReportPrompt.BuildSchema();

        static JsonObject L(string tr, string en) => new() { ["tr"] = tr, ["en"] = en };
        static JsonObject Cit(long id, string q) => new() { ["segment_id"] = id, ["quote"] = q };

        // 1. "yedi gün" vs "70 days" in executive_summary -> must trigger bilingual_quantity_mismatch!
        var numMismatch = new JsonObject
        {
            ["meeting_type"] = "StatusSync",
            ["meeting_type_label"] = L("Haftalık toplantı", "Weekly sync"),
            ["meeting_type_rationale"] = L("Ekip devamsızlık durumunu inceliyor.", "The team reviews absenteeism."),
            ["meeting_type_evidence"] = new JsonArray(Cit(6, "He's missed seven days already")),
            ["executive_summary"] = L("Öğrenci yedi gün devamsızlık yapmış.", "The student has missed 70 days."),
            ["executive_summary_evidence"] = new JsonArray(Cit(6, "He's missed seven days already")),
            ["topics"] = new JsonArray(),
            ["decisions"] = new JsonArray(),
            ["consensus_points"] = new JsonArray(),
            ["disagreements"] = new JsonArray(),
            ["action_items"] = new JsonArray(),
            ["speaker_name_suggestions"] = new JsonArray(),
            ["open_questions"] = new JsonArray()
        };
        var vNum = StructuredReportValidator.Validate(numMismatch.ToJsonString(), schema, req);
        Assert.Contains(vNum.Issues, i => i.Code == "bilingual_quantity_mismatch");
        var dNum = new ReportValidator().ValidateAndSanitize(vNum.Report!, req);
        Assert.True(dNum.UnverifiedItemCount >= 1);

        // 2. Second question in multi-question segment answered in same segment -> must trigger resolved_question_in_open_questions!
        //    AND "preventing illness" / "korunma" citing "not getting sick" -> must NOT trigger false source_polarity_conflict!
        var answeredAndPrevent = new JsonObject
        {
            ["meeting_type"] = "ReviewRetrospective",
            ["meeting_type_label"] = L("İnceleme", "Review"),
            ["meeting_type_rationale"] = L("Geri bildirimler incelendi.", "Feedback was reviewed."),
            ["meeting_type_evidence"] = new JsonArray(Cit(24, "Multi-selection is the thing why we originally had it.")),
            ["executive_summary"] = L("Ekip çoklu seçimi ve hastalıktan korunma afişlerini konuştu.", "The team discussed multi-selection and illness-preventing posters."),
            ["executive_summary_evidence"] = new JsonArray(
                Cit(5, "We should put up posters with tips for not getting sick since it's almost flu season."),
                Cit(24, "Multi-selection is the thing why we originally had it.")),
            ["topics"] = new JsonArray(new JsonObject
            {
                ["title"] = L("Sağlık afişleri", "Health posters"),
                ["summary"] = L("Hastalıklardan korunma önerileri konuşuldu.", "Tips on preventing illness were discussed."),
                ["evidence"] = new JsonArray(Cit(5, "We should put up posters with tips for not getting sick since it's almost flu season.")),
                ["viewpoints"] = new JsonArray(new JsonObject
                {
                    ["speaker_id"] = "spk-2",
                    ["stance"] = L("Hastalıklardan korunma önerilerinin afişlerle paylaşılmasını önerdi.", "Suggested posters with tips on preventing illness."),
                    ["evidence"] = new JsonArray(Cit(5, "We should put up posters with tips for not getting sick since it's almost flu season."))
                })
            }),
            ["decisions"] = new JsonArray(),
            ["consensus_points"] = new JsonArray(),
            ["disagreements"] = new JsonArray(),
            ["action_items"] = new JsonArray(),
            ["speaker_name_suggestions"] = new JsonArray(),
            ["open_questions"] = new JsonArray(new JsonObject
            {
                ["text"] = L("İşaretin kullanım amacı neydi?", "What was the checkmark used for?"),
                ["evidence"] = new JsonArray(Cit(24, "What's the use case of that?"))
            })
        };
        var vAns = StructuredReportValidator.Validate(answeredAndPrevent.ToJsonString(), schema, req);
        Assert.Contains(vAns.Issues, i => i.Code == "resolved_question_in_open_questions");
        Assert.DoesNotContain(vAns.Issues, i => i.Code == "source_polarity_conflict");
    }

    [Fact]
    public void SubwordPostProcessing_NeverSplitsMidWordOrBeforeStandalonePeriod()
    {
        var tokens = new List<AsyncSttToken>
        {
            new("Start of long monologue", 0, 33_800, "soniox_ch_1", "en", 0.99, TokenTimingPrecision.Word, 0),
            new(" simp", 33_850, 33_980, "soniox_ch_1", "en", 0.99, TokenTimingPrecision.Word, 1),
            new("ly", 33_980, 34_120, "soniox_ch_1", "en", 0.99, TokenTimingPrecision.Subword, 2),
            new(".", 34_120, 34_150, "soniox_ch_1", "en", 0.99, TokenTimingPrecision.Subword, 3),
            new(" Next sentence.", 34_300, 35_500, "soniox_ch_1", "en", 0.99, TokenTimingPrecision.Word, 4)
        };

        var post = new TranscriptPostProcessor(new AppSettings()).Process(
            "m-subword", [new ChannelTokenStream(AudioChannelKind.Single, false, tokens)], runId: "r-subword");

        Assert.All(post.Segments, seg =>
        {
            Assert.False(seg.Text.StartsWith('.'), $"Segment started with orphan period: '{seg.Text}'");
            Assert.False(seg.Text.EndsWith(" simp", StringComparison.Ordinal), $"Segment split mid-word: '{seg.Text}'");
        });
        Assert.Contains(post.Segments, seg => seg.Text.Contains("simply.", StringComparison.Ordinal));
    }
}
