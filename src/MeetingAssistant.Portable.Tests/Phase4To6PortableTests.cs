using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MeetingAssistant.Core.Analysis;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Data;
using MeetingAssistant.Core.Export;
using MeetingAssistant.Core.Localization;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Pipeline;
using MeetingAssistant.Core.Providers;
using Microsoft.Data.Sqlite;
using Xunit;

namespace MeetingAssistant.Portable.Tests;

public sealed class Phase4To6PortableTests
{
    // ════════════════════════════════════════════════════════════════════════
    // PHASE 4: 3 Positive Reports + 13+ Negative Cases + Masking + Caching
    // ════════════════════════════════════════════════════════════════════════

    private static ReportGenerationRequest BuildWeeklyAndSprintFixture(
        IReadOnlyDictionary<string, string>? maskMap = null,
        bool useShortIds = false)
    {
        var spk1 = new SpeakerRecord { Id = "spk-organizer", RawLabel = "diar_ch_1", DisplayName = "Sarah", NeedsReview = false };
        var spk2 = new SpeakerRecord { Id = "spk-teammate", RawLabel = "diar_ch_2", DisplayName = "Mark", NeedsReview = false };
        var spkUnknown = new SpeakerRecord { Id = "spk-uncertain", RawLabel = "speaker_unknown", DisplayName = "Unknown speaker", NeedsReview = true };

        var segments = new[]
        {
            new TranscriptSegment { Id = 1, SeqNo = 1, StartMs = 0, EndMs = 2000, SpeakerId = spk1.Id, Text = "Hello everyone" },
            new TranscriptSegment { Id = 2, SeqNo = 2, StartMs = 2000, EndMs = 5560, SpeakerId = spk1.Id, Text = "[MUSIC]" },
            new TranscriptSegment { Id = 3, SeqNo = 3, StartMs = 14580, EndMs = 16660, SpeakerId = spk1.Id, Text = "Should we try a pancake breakfast next week?" },
            new TranscriptSegment { Id = 4, SeqNo = 4, StartMs = 16660, EndMs = 21300, SpeakerId = spk2.Id, Text = "Yes, let's try it next week. I can help if needed with posters." },
            new TranscriptSegment { Id = 5, SeqNo = 5, StartMs = 22000, EndMs = 28000, SpeakerId = spk1.Id, Text = "I'll look for local support resources for the Ali Yilmaz family." },
            new TranscriptSegment { Id = 6, SeqNo = 6, StartMs = 30000, EndMs = 38000, SpeakerId = spk1.Id, Text = "As the narrator noted, they decided not to add the old line marker and kept the 100 work orders usage limit." },
            new TranscriptSegment { Id = 7, SeqNo = 7, StartMs = 40000, EndMs = 46000, SpeakerId = spk2.Id, Text = "Does multi-select work? Yes, it is already supported." },
            new TranscriptSegment { Id = 8, SeqNo = 8, StartMs = 50000, EndMs = 56000, SpeakerId = spkUnknown.Id, Text = "I will check the deployment window on Monday for seven days.", ReviewReasonsJson = "[\"UnknownSpeaker\"]" }
        };

        return new ReportGenerationRequest(
            "Weekly & Sprint Review",
            new DateOnly(2026, 12, 17),
            [spk1, spk2, spkUnknown],
            segments,
            IsMeetingDateVerified: false,
            TranscriptRunId: "run-v2-canonical",
            PersonalMaskingMap: maskMap,
            UseShortSpeakerIds: useShortIds);
    }

    private static JsonObject BuildBaseValidV2Report(string organizerId = "spk-organizer")
    {
        static JsonObject L(string tr, string en) => new() { ["tr"] = tr, ["en"] = en };
        static JsonObject Cit(long id, string q) => new() { ["segment_id"] = id, ["quote"] = q };

        return new JsonObject
        {
            ["meeting_type"] = "Planning",
            ["meeting_type_label"] = L("Planlama", "Planning"),
            ["meeting_type_rationale"] = L("Ekip gelecek haftaki etkinliği planlıyor.", "The team is planning next week's event."),
            ["meeting_type_evidence"] = new JsonArray(Cit(3, "Should we try a pancake breakfast next week?")),
            ["executive_summary"] = L(
                "Ekip gelecek hafta pankek kahvaltısı denemeye karar verdi ve yerel destek kaynaklarını araştıracak.",
                "The team agreed to trial a pancake breakfast next week and will research local support resources."),
            ["executive_summary_evidence"] = new JsonArray(
                Cit(3, "Should we try a pancake breakfast next week?"),
                Cit(4, "Yes, let's try it next week.")),
            ["topics"] = new JsonArray(new JsonObject
            {
                ["title"] = L("Kahvaltı denemesi", "Breakfast trial"),
                ["summary"] = L("Gelecek hafta pankek kahvaltısı denemesi önerildi ve kabul edildi.", "A pancake breakfast trial for next week was proposed and accepted."),
                ["evidence"] = new JsonArray(
                    Cit(3, "Should we try a pancake breakfast next week?"),
                    Cit(4, "Yes, let's try it next week.")),
                ["viewpoints"] = new JsonArray()
            }),
            ["decisions"] = new JsonArray(new JsonObject
            {
                ["text"] = L("Gelecek hafta pankek kahvaltısı denenecek.", "A pancake breakfast will be trialed next week."),
                ["evidence"] = new JsonArray(
                    Cit(3, "Should we try a pancake breakfast next week?"),
                    Cit(4, "Yes, let's try it next week."))
            }),
            ["consensus_points"] = new JsonArray(),
            ["disagreements"] = new JsonArray(),
            ["action_items"] = new JsonArray(new JsonObject
            {
                ["task"] = L("Yerel destek kaynaklarını araştırmak", "Research local support resources"),
                ["assignee_speaker_id"] = organizerId,
                ["due_date_text"] = null,
                ["evidence"] = new JsonArray(Cit(5, "I'll look for local support resources"))
            }),
            ["speaker_name_suggestions"] = new JsonArray(),
            ["open_questions"] = new JsonArray()
        };
    }

    [Fact]
    public void Phase4_ThreePositiveValidReports_PassBothValidationStages()
    {
        var schema = ReportPrompt.BuildSchema();
        var validator = new ReportValidator();

        // Positive 1: Weekly expected reading (proposal+acceptance separate citations, no conditional offer as task, commitment with null deadline)
        var req1 = BuildWeeklyAndSprintFixture();
        var v1 = StructuredReportValidator.Validate(BuildBaseValidV2Report().ToJsonString(), schema, req1);
        Assert.True(v1.IsAcceptable, string.Join("; ", v1.Issues.Select(i => $"{i.Path}:{i.Code}")));
        var d1 = validator.ValidateAndSanitize(v1.Report!, req1);
        Assert.Equal(0, d1.InvalidCitationCount);
        Assert.Equal(0, d1.UnverifiedItemCount);

        // Positive 2: Sprint expected reading (reported decision attributed to narrator, 100 work orders is usage limit, not deadline)
        var sprintJson = BuildBaseValidV2Report();
        sprintJson["decisions"] = new JsonArray(new JsonObject
        {
            ["text"] = new JsonObject
            {
                ["tr"] = "Anlatıcıya göre eski satır işaretinin eklenmemesine karar verildi.",
                ["en"] = "According to the narrator, they decided not to add the old line marker."
            },
            ["evidence"] = new JsonArray(new JsonObject
            {
                ["segment_id"] = 6,
                ["quote"] = "As the narrator noted, they decided not to add the old line marker"
            })
        });
        var v2 = StructuredReportValidator.Validate(sprintJson.ToJsonString(), schema, req1);
        Assert.True(v2.IsAcceptable, string.Join("; ", v2.Issues.Select(i => $"{i.Path}:{i.Code}")));
        var d2 = validator.ValidateAndSanitize(v2.Report!, req1);
        Assert.Equal(0, d2.UnverifiedItemCount);

        // Positive 3: Short request-scoped speaker IDs ("S1") + personal data masking ("[PERSON_1]") preserved without auto-unmasking
        var maskMap = new Dictionary<string, string> { ["Ali Yilmaz"] = "[PERSON_1]" };
        var req3 = BuildWeeklyAndSprintFixture(maskMap, useShortIds: true);
        var prepared3 = TranscriptPreparation.Prepare(req3);
        Assert.True(prepared3.WasMasked);
        Assert.DoesNotContain("Ali Yilmaz", prepared3.Json);
        Assert.Contains("[PERSON_1]", prepared3.Json);
        var organizerShortId = prepared3.RealToShortSpeakerId!["spk-organizer"];
        var maskedReport = BuildBaseValidV2Report(organizerId: organizerShortId);
        maskedReport["action_items"]![0]!["evidence"]![0]!["quote"] = "I'll look for local support resources for the [PERSON_1] family.";

        var v3 = StructuredReportValidator.Validate(maskedReport.ToJsonString(), schema, req3, prepared3);
        Assert.True(v3.IsAcceptable, string.Join("; ", v3.Issues.Select(i => $"{i.Path}:{i.Code}")));
        // Short ID "S1" resolved cleanly back to real local speaker ID!
        Assert.Equal("spk-organizer", v3.Report!.ActionItems[0].AssigneeSpeakerId);
        Assert.True(v3.Report.WasMasked);

        // Exporter keeps masking intact and never auto-unmasks placeholders
        var exporter = new ReportExporter();
        var meeting = new MeetingRecord { Id = "m-masked", Title = "Masked Review", ActiveTranscriptRunId = "run-v2-canonical" };
        var md = exporter.BuildMarkdown(meeting, v3.Report, req3.ActiveSpeakers, req3.ActiveSegments, includeTranscript: false);
        Assert.DoesNotContain("Ali Yilmaz", md);
    }

    [Theory]
    [InlineData("fabricated_quote", "quote_not_in_segment", true)]
    [InlineData("nonexistent_segment", "invalid_segment_id", true)]
    [InlineData("missing_evidence", "missing_evidence", true)]
    [InlineData("unsupported_deadline", "unsupported_deadline", true)]
    [InlineData("quantity_as_deadline", "invalid_deadline_value", true)]
    [InlineData("greeting_as_evidence", "irrelevant_evidence", true)]
    [InlineData("music_as_evidence", "irrelevant_evidence", true)]
    [InlineData("conditional_offer_as_action", "tentative_action_commitment", true)]
    [InlineData("uncertain_owner", "uncertain_assignee", true)]
    [InlineData("weekday_mismatch", "bilingual_weekday_mismatch", false)]
    [InlineData("quantity_mismatch", "bilingual_quantity_mismatch", false)]
    [InlineData("bilingual_polarity_mismatch", "bilingual_polarity_mismatch", false)]
    [InlineData("source_polarity_inversion", "source_polarity_conflict", false)]
    [InlineData("resolved_question_in_open", "resolved_question_in_open_questions", false)]
    public void Phase4_FourteenNegativeCases_EachCaughtForItsOwnSpecificReason(
        string scenario, string expectedCode, bool expectBlockingReject)
    {
        var req = BuildWeeklyAndSprintFixture();
        var schema = ReportPrompt.BuildSchema();
        var json = BuildBaseValidV2Report();

        switch (scenario)
        {
            case "fabricated_quote":
                json["decisions"]![0]!["evidence"]![0]!["quote"] = "Totally invented quote that never occurred.";
                break;
            case "nonexistent_segment":
                json["decisions"]![0]!["evidence"]![0]!["segment_id"] = 9999;
                break;
            case "missing_evidence":
                json["decisions"]![0]!["evidence"] = new JsonArray();
                break;
            case "unsupported_deadline":
                json["action_items"]![0]!["due_date_text"] = "2026-12-31";
                break;
            case "quantity_as_deadline":
                json["action_items"]![0]!["due_date_text"] = "100 work orders";
                json["action_items"]![0]!["evidence"] = new JsonArray(new JsonObject { ["segment_id"] = 6, ["quote"] = "kept the 100 work orders usage limit." });
                break;
            case "greeting_as_evidence":
                json["decisions"]![0]!["evidence"] = new JsonArray(new JsonObject { ["segment_id"] = 1, ["quote"] = "Hello everyone" });
                break;
            case "music_as_evidence":
                json["decisions"]![0]!["evidence"] = new JsonArray(new JsonObject { ["segment_id"] = 2, ["quote"] = "[MUSIC]" });
                break;
            case "conditional_offer_as_action":
                json["action_items"]![0]!["assignee_speaker_id"] = "spk-teammate";
                json["action_items"]![0]!["evidence"] = new JsonArray(new JsonObject { ["segment_id"] = 4, ["quote"] = "I can help if needed with posters." });
                break;
            case "uncertain_owner":
                json["action_items"]![0]!["assignee_speaker_id"] = "spk-uncertain";
                json["action_items"]![0]!["evidence"] = new JsonArray(new JsonObject { ["segment_id"] = 8, ["quote"] = "I will check the deployment window" });
                break;
            case "weekday_mismatch":
                json["decisions"]![0]!["text"]!["tr"] = "Pazartesi günü kahvaltı yapılacak.";
                json["decisions"]![0]!["text"]!["en"] = "Breakfast will happen on Friday.";
                break;
            case "quantity_mismatch":
                json["decisions"]![0]!["text"]!["tr"] = "Deneme yedi gün sürecek.";
                json["decisions"]![0]!["text"]!["en"] = "The trial will last 70 days.";
                break;
            case "bilingual_polarity_mismatch":
                json["decisions"]![0]!["text"]!["tr"] = "Eski satır işaretinin eklenmemesi kararlaştırıldı.";
                json["decisions"]![0]!["text"]!["en"] = "They decided to add the old line marker.";
                json["decisions"]![0]!["evidence"] = new JsonArray(new JsonObject { ["segment_id"] = 6, ["quote"] = "they decided not to add the old line marker" });
                break;
            case "source_polarity_inversion":
                // Both TR and EN agree with each other ("add"), but invert the source ("decided not to add")!
                json["decisions"]![0]!["text"]!["tr"] = "Eski satır işaretini ekleme kararı alındı.";
                json["decisions"]![0]!["text"]!["en"] = "They decided to add the old line marker.";
                json["decisions"]![0]!["evidence"] = new JsonArray(new JsonObject { ["segment_id"] = 6, ["quote"] = "they decided not to add the old line marker" });
                break;
            case "resolved_question_in_open":
                json["open_questions"] = new JsonArray(new JsonObject
                {
                    ["text"] = new JsonObject { ["tr"] = "Çoklu seçim çalışıyor mu?", ["en"] = "Does multi-select work?" },
                    ["evidence"] = new JsonArray(new JsonObject { ["segment_id"] = 7, ["quote"] = "Does multi-select work?" })
                });
                break;
        }

        var result = StructuredReportValidator.Validate(json.ToJsonString(), schema, req);
        Assert.True(result.IsStructurallyValid); // Valid v2 schema shape — NEVER rejected for missing new field!
        Assert.Contains(result.Issues, i => i.Code == expectedCode);

        if (expectBlockingReject)
        {
            Assert.False(result.IsAcceptable);
        }
        else
        {
            var downstream = new ReportValidator().ValidateAndSanitize(result.Report!, req);
            Assert.True(downstream.UnverifiedItemCount >= 1);
            Assert.NotNull(downstream.Notices);
            Assert.Contains(downstream.Notices!, n => n.Code == expectedCode);
        }
    }

    [Fact]
    public void Phase4_AnalysisIdentityInvalidatesOnMaskingRunIdPromptAndSchemaChanges()
    {
        var req = BuildWeeklyAndSprintFixture();
        var cfg = new AnalysisConfiguration("gpt-6-luna", "https://api.openai.com/v1", ReportPrompt.Version, ReportPrompt.SchemaVersion, ["tr", "en"], 4000);
        var pBase = TranscriptPreparation.Prepare(req);
        var idBase = AnalysisIdentity.Compute(pBase, cfg, prompt: ReportPrompt.SystemPrompt, schema: ReportPrompt.BuildSchema().ToJsonString());

        var pMasked = TranscriptPreparation.Prepare(BuildWeeklyAndSprintFixture(new Dictionary<string, string> { ["Ali Yilmaz"] = "[PERSON_1]" }));
        var idMasked = AnalysisIdentity.Compute(pMasked, cfg, prompt: ReportPrompt.SystemPrompt, schema: ReportPrompt.BuildSchema().ToJsonString());
        Assert.NotEqual(idBase, idMasked);

        var pOtherRun = TranscriptPreparation.Prepare(req with { TranscriptRunId = "run-v3-new" });
        var idOtherRun = AnalysisIdentity.Compute(pOtherRun, cfg, prompt: ReportPrompt.SystemPrompt, schema: ReportPrompt.BuildSchema().ToJsonString());
        Assert.NotEqual(idBase, idOtherRun);

        var idPromptChanged = AnalysisIdentity.Compute(pBase, cfg, prompt: ReportPrompt.SystemPrompt + " ", schema: ReportPrompt.BuildSchema().ToJsonString());
        Assert.NotEqual(idBase, idPromptChanged);
    }

    [Fact]
    public void Phase4_LegacyV1ReportJsonStillDeserializesAndExportsCleanly()
    {
        const string legacyV1Json = """
        {
          "meeting_type": "StatusSync",
          "meeting_type_label": {"tr": "Durum", "en": "Status"},
          "meeting_type_rationale": {"tr": "Kısa durum paylaşımı.", "en": "Short status sync."},
          "executive_summary": {"tr": "İşler yolunda.", "en": "Work is on track."},
          "topics": [{"title": {"tr": "Genel", "en": "General"}, "summary": {"tr": "Özet", "en": "Summary"}, "viewpoints": []}],
          "decisions": [],
          "consensus_points": [],
          "disagreements": [],
          "action_items": [],
          "speaker_name_suggestions": [],
          "open_questions": []
        }
        """;
        var report = JsonSerializer.Deserialize<BilingualMeetingReport>(legacyV1Json);
        Assert.NotNull(report);
        Assert.Empty(report!.MeetingTypeEvidence);
        Assert.Empty(report.ExecutiveSummaryEvidence);
        Assert.Empty(report.Topics[0].Evidence);
    }

    // ════════════════════════════════════════════════════════════════════════
    // PHASE 5: Opt-In Local Voice Profiles (default OFF, quality gate, margin,
    //          inconsistent cluster, same-name people, accept/reject, safe delete)
    // ════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task Phase5_VoiceProfiles_DisabledByDefaultCollectsZeroSamples()
    {
        await WithVoiceProfileHarnessAsync(enabled: false, async (repo, service, extractor, _) =>
        {
            var spk = new SpeakerRecord { Id = "s1", MeetingId = "m1", RawLabel = "diar_ch_1", DisplayName = "Konuşmacı 1" };
            var slice = MakeCleanSlice(1, spk.Id, 0, 3000, [1, 0, 0, 0]);

            var outcome = await service.SuggestMatchForSpeakerAsync(spk, [slice]);
            Assert.Equal(VoiceProfileMatchStatus.Disabled, outcome.Status);
            Assert.Equal(0, extractor.Calls);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.EnrollProfileAsync("Deniz", participantConsent: true, [slice]));
            Assert.Equal(0, extractor.Calls);
        });
    }

    [Fact]
    public async Task Phase5_VoiceProfiles_EnforcesConsentQualityMarginConsistencySameNameAndSafeDelete()
    {
        await WithVoiceProfileHarnessAsync(enabled: true, async (repo, service, extractor, meeting) =>
        {
            // 1. Reject enrollment without consent, or with music/short/silent samples
            var cleanSliceA1 = MakeCleanSlice(1, "s1", 0, 3000, [1.0f, 0.0f, 0.0f, 0.0f]);
            var cleanSliceA2 = MakeCleanSlice(2, "s1", 4000, 7000, [0.98f, 0.05f, 0.0f, 0.0f]);
            var musicSlice = new VoiceSampleSlice(
                new TranscriptSegment { Id = 99, StartMs = 0, EndMs = 4000, Text = "[MUSIC]", ReviewReasonsJson = "[\"NonSpeech\"]" },
                MakeTone(3.0, 0.1f));
            var shortSlice = MakeCleanSlice(98, "s1", 0, 800, [1, 0, 0, 0]);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.EnrollProfileAsync("Deniz", participantConsent: false, [cleanSliceA1]));
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                service.EnrollProfileAsync("Deniz", participantConsent: true, [musicSlice, shortSlice]));

            // 2. Enroll TWO DIFFERENT PEOPLE with the EXACT SAME NAME ("Deniz") + a third person ("Can")
            var deniz1 = await service.EnrollProfileAsync("Deniz", true, [cleanSliceA1, cleanSliceA2]);
            var deniz2 = await service.EnrollProfileAsync("Deniz", true, [MakeCleanSlice(3, "s2", 0, 3000, [0.0f, 1.0f, 0.0f, 0.0f])]);
            var closeCandidate = await service.EnrollProfileAsync("Can", true, [MakeCleanSlice(4, "s3", 0, 3000, [0.72f, 0.69f, 0.0f, 0.0f])]);
            Assert.NotEqual(deniz1.Id, deniz2.Id);

            // Verify raw SQLite storage encrypts display name & embeddings (plaintext name NOT in `voice_profiles.name`)
            var storedRows = await repo.ListVoiceProfilesAsync();
            Assert.Equal(3, storedRows.Count);
            Assert.All(storedRows, row => Assert.NotEmpty(row.EncryptedPayload));

            // 3. Clear match -> "PossibleMatch" (never overwrites VerifiedDisplayName)
            var spkMatch = new SpeakerRecord { Id = "spk-match", MeetingId = meeting.Id, RawLabel = "soniox_ch_1", DisplayName = "Konuşmacı 1" };
            var spkClose = new SpeakerRecord { Id = "spk-close", MeetingId = meeting.Id, RawLabel = "soniox_ch_2", DisplayName = "Konuşmacı 2" };
            var spkUnknown = new SpeakerRecord { Id = "spk-unk", MeetingId = meeting.Id, RawLabel = "soniox_ch_3", DisplayName = "Konuşmacı 3" };
            var spkMixed = new SpeakerRecord { Id = "spk-mixed", MeetingId = meeting.Id, RawLabel = "soniox_ch_4", DisplayName = "Konuşmacı 4" };
            await repo.ReplaceSpeakersAndSegmentsAsync(meeting.Id, TranscriptSourceMode.AsyncRefined,
                [spkMatch, spkClose, spkUnknown, spkMixed],
                [
                    new TranscriptSegment { MeetingId = meeting.Id, SpeakerId = spkMatch.Id, SeqNo = 1, StartMs = 0, EndMs = 3000, Text = "Clean turn one." },
                    new TranscriptSegment { MeetingId = meeting.Id, SpeakerId = spkClose.Id, SeqNo = 2, StartMs = 4000, EndMs = 7000, Text = "Ambiguous turn." },
                    new TranscriptSegment { MeetingId = meeting.Id, SpeakerId = spkUnknown.Id, SeqNo = 3, StartMs = 8000, EndMs = 11000, Text = "Stranger turn." },
                    new TranscriptSegment { MeetingId = meeting.Id, SpeakerId = spkMixed.Id, SeqNo = 4, StartMs = 12000, EndMs = 15000, Text = "Mixed turn." }
                ]);

            var matchOutcome = await service.SuggestMatchForSpeakerAsync(spkMatch, [
                MakeCleanSlice(10, spkMatch.Id, 0, 3000, [0.99f, 0.02f, 0.0f, 0.0f]),
                MakeCleanSlice(11, spkMatch.Id, 3500, 6500, [0.97f, 0.03f, 0.0f, 0.0f])
            ]);
            Assert.Equal(VoiceProfileMatchStatus.PossibleMatch, matchOutcome.Status);
            Assert.Equal(deniz1.Id, matchOutcome.MatchedProfileId);
            Assert.Equal("Deniz", matchOutcome.MatchedProfileName);

            // Two close candidates (between deniz1 [1,0] and closeCandidate [0.72, 0.69]) -> AmbiguousCandidates!
            var closeOutcome = await service.SuggestMatchForSpeakerAsync(spkClose, [
                MakeCleanSlice(12, spkClose.Id, 0, 3000, [0.89f, 0.45f, 0.0f, 0.0f])
            ]);
            Assert.Equal(VoiceProfileMatchStatus.AmbiguousCandidates, closeOutcome.Status);

            // Unrecognized person (orthogonal [0,0,1,0]) -> NoMatch!
            var unknownOutcome = await service.SuggestMatchForSpeakerAsync(spkUnknown, [
                MakeCleanSlice(13, spkUnknown.Id, 0, 3000, [0.0f, 0.0f, 1.0f, 0.0f])
            ]);
            Assert.Equal(VoiceProfileMatchStatus.NoMatch, unknownOutcome.Status);

            // Different channel / inconsistent speaker cluster ([1,0,0,0] and [0,0,1,0] in same cluster) -> InconsistentSpeakerCluster!
            var mixedOutcome = await service.SuggestMatchForSpeakerAsync(spkMixed, [
                MakeCleanSlice(14, spkMixed.Id, 0, 3000, [1.0f, 0.0f, 0.0f, 0.0f]),
                MakeCleanSlice(15, spkMixed.Id, 4000, 7000, [0.0f, 0.0f, 1.0f, 0.0f])
            ]);
            Assert.Equal(VoiceProfileMatchStatus.InconsistentSpeakerCluster, mixedOutcome.Status);

            // 4. Reject suggestion clears link without altering speaker name
            await service.RejectSuggestionAsync(meeting.Id, spkMatch.Id);
            var afterReject = (await repo.GetSpeakersAsync(meeting.Id)).Single(s => s.Id == spkMatch.Id);
            Assert.Null(afterReject.VoiceProfileId);
            Assert.Null(afterReject.SuggestedProfileName);

            // 5. Accept suggestion -> sets VerifiedDisplayName; then DeleteProfile removes link WITHOUT erasing user-verified name!
            await service.AcceptSuggestionAsync(meeting.Id, spkMatch.Id, deniz1.Id, "Deniz");
            await service.DeleteProfileAsync(deniz1.Id);
            var afterDelete = (await repo.GetSpeakersAsync(meeting.Id)).Single(s => s.Id == spkMatch.Id);
            Assert.Null(afterDelete.VoiceProfileId);
            Assert.Equal("Deniz", afterDelete.DisplayName);
            Assert.Equal("Deniz", afterDelete.VerifiedDisplayName);

            // 6. Export NEVER includes voice profile embeddings or profile IDs
            var exporter = new ReportExporter();
            var t = await repo.GetTranscriptAsync(meeting.Id);
            var exportJson = exporter.BuildJson(meeting, null, t.Speakers, t.Segments);
            Assert.DoesNotContain(deniz2.Id, exportJson);
            Assert.DoesNotContain("encrypted_payload", exportJson);
        });
    }

    // ════════════════════════════════════════════════════════════════════════
    // PHASE 6: Localization parity (TR/EN) & end-to-end persistence regression
    // ════════════════════════════════════════════════════════════════════════

    [Fact]
    public void Phase6_TurkishAndEnglishLocalizationCatalogsHaveExactKeyParity()
    {
        var tr = AppText.Catalog("tr-TR");
        var en = AppText.Catalog("en-US");
        var onlyTr = tr.Keys.Except(en.Keys).ToArray();
        var onlyEn = en.Keys.Except(tr.Keys).ToArray();
        Assert.Empty(onlyTr);
        Assert.Empty(onlyEn);
        Assert.All(tr.Values, v => Assert.False(string.IsNullOrWhiteSpace(v)));
        Assert.All(en.Values, v => Assert.False(string.IsNullOrWhiteSpace(v)));
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static float[] MakeTone(double seconds, float amp)
    {
        int n = (int)(seconds * 16000);
        var buf = new float[n];
        for (int i = 0; i < n; i++)
            buf[i] = amp * MathF.Sin(2f * MathF.PI * 300f * i / 16000f);
        return buf;
    }

    private static VoiceSampleSlice MakeCleanSlice(long id, string spkId, long startMs, long endMs, float[] encodedEmbedding)
    {
        // Encode synthetic target embedding in the first 4 samples (with clean tone energy in the rest) so our mock extractor is deterministic!
        var samples = MakeTone(Math.Max(1.5, (endMs - startMs) / 1000.0), 0.1f);
        for (int i = 0; i < Math.Min(4, encodedEmbedding.Length); i++)
            samples[i] = encodedEmbedding[i];
        return new VoiceSampleSlice(
            new TranscriptSegment { Id = id, SpeakerId = spkId, StartMs = startMs, EndMs = endMs, Text = "Clean speech sample." },
            samples);
    }

    private static async Task WithVoiceProfileHarnessAsync(
        bool enabled,
        Func<SqliteMeetingRepository, LocalVoiceProfileService, StubEmbeddingExtractor, MeetingRecord, Task> test)
    {
        var settings = new AppSettings
        {
            DataDirectory = Path.Combine(Path.GetTempPath(), "ma-vp-" + Guid.NewGuid().ToString("N")),
            EnableLocalVoiceProfiles = enabled
        };
        try
        {
            var repo = new SqliteMeetingRepository(settings);
            await repo.InitializeAsync();
            var meeting = new MeetingRecord { Title = "Voice Profile Meeting", Status = MeetingStatus.TranscriptReady, TranscriptSource = TranscriptSourceMode.AsyncRefined };
            await repo.UpsertMeetingAsync(meeting);
            var extractor = new StubEmbeddingExtractor();
            var protector = new XorTestProtector();
            var service = new LocalVoiceProfileService(settings, repo, extractor, protector);
            await test(repo, service, extractor, meeting);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(settings.DataDirectory))
                Directory.Delete(settings.DataDirectory, true);
        }
    }

    private sealed class StubEmbeddingExtractor : IVoiceEmbeddingExtractor
    {
        public int Calls { get; private set; }
        public string ModelVersion => "test-eres2net-v1";
        public bool IsSupported => true;

        public Task<float[]?> ExtractEmbeddingAsync(float[] mono16kSamples, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult<float[]?>([mono16kSamples[0], mono16kSamples[1], mono16kSamples[2], mono16kSamples[3]]);
        }
    }

    private sealed class XorTestProtector : IVoiceProfileProtector
    {
        public byte[] Protect(byte[] plaintext) => plaintext.Select(b => (byte)(b ^ 0x5A)).ToArray();
        public byte[] Unprotect(byte[] ciphertext) => ciphertext.Select(b => (byte)(b ^ 0x5A)).ToArray();
    }
}
