using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Data;
using MeetingAssistant.Core.Export;
using MeetingAssistant.Core.Localization;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Pipeline;
using MeetingAssistant.Core.Providers;
using Microsoft.Data.Sqlite;
using Xunit;

namespace MeetingAssistant.Tests;

public sealed class PortableBehaviorTests
{
    [Fact]
    public void LanguageCatalogsHaveMatchingNonEmptyKeysAndFormatPlaceholders()
    {
        var tr = AppText.Catalog("tr-TR"); var en = AppText.Catalog("en-US");
        Assert.Equal(tr.Keys.Order(), en.Keys.Order());
        Assert.True(tr.Count >= 339);
        foreach (var key in tr.Keys)
        {
            Assert.False(string.IsNullOrWhiteSpace(tr[key]), key);
            Assert.False(string.IsNullOrWhiteSpace(en[key]), key);
            string[] Placeholders(string text) => Regex.Matches(text, @"\{\d+(?::[^}]+)?\}").Select(m => m.Value).Order().ToArray();
            Assert.Equal(Placeholders(tr[key]), Placeholders(en[key]));
        }
        Assert.Throws<KeyNotFoundException>(() => AppText.Get("MissingTestKey"));
    }

    [Theory]
    [InlineData(null, "tr-TR")]
    [InlineData("invalid", "tr-TR")]
    [InlineData("en-US", "en-US")]
    [InlineData("tr-TR", "tr-TR")]
    public void LanguageFallbackAndExistingSettingsRemainCompatible(string? language, string expected)
    {
        var old = JsonSerializer.Deserialize<AppSettings>("{\"PreferredLanguage\":\"en\",\"MaxMeetingMinutes\":45}")!;
        Assert.Equal("tr-TR", old.ApplicationLanguage);
        Assert.False(old.UseDarkTheme);
        Assert.Equal("en", old.PreferredLanguage);
        Assert.Equal(45, old.MaxMeetingMinutes);
        Assert.Equal(expected, AppText.Normalize(language));
    }

    [Fact]
    public void LanguagePreferencePersistsWithoutChangingSpeechOrProviderSettings()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ma-locale-" + Guid.NewGuid().ToString("N"));
        var settings = new AppSettings { DataDirectory = directory, ApplicationLanguage = "en-US", PreferredLanguage = "tr", MaxMeetingMinutes = 45, OpenAiReportModel = "configured-model" };
        try
        {
            settings.Save();
            var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(settings.SettingsJsonPath))!;
            Assert.Equal("en-US", loaded.ApplicationLanguage);
            Assert.Equal("tr", loaded.PreferredLanguage);
            Assert.Equal(45, loaded.MaxMeetingMinutes);
            Assert.Equal("configured-model", loaded.OpenAiReportModel);
            var redirected = Path.Combine(directory, "data-location");
            loaded = AppSettings.LoadOrDefault(settings.SettingsJsonPath);
            loaded.DataDirectory = redirected;
            loaded.ApplicationLanguage = "tr-TR";
            loaded.Save();
            var restarted = AppSettings.LoadOrDefault(settings.SettingsJsonPath);
            Assert.Equal("tr-TR", restarted.ApplicationLanguage);
            Assert.Equal(redirected, restarted.DataDirectory);
            Assert.Equal(settings.SettingsJsonPath, restarted.SettingsJsonPath);
            Assert.Equal("configured-model", restarted.OpenAiReportModel);
            Assert.False(File.Exists(Path.Combine(redirected, "settings.json")));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public void LocalizedErrorsAndFormattingDoNotTranslateUserContent()
    {
        try
        {
            AppText.SetLanguage("en-US");
            Assert.Equal("Enter a meeting title.", AppText.Get("Message091"));
            Assert.Equal("1,234.5", string.Format(AppText.Culture, "{0:N1}", 1234.5));
            Assert.Equal("Speaker updated: Deniz → Özgür", AppText.TranslateMessage("Konuşmacı güncellendi: Deniz → Özgür"));
            Assert.Equal("The Microphone recording buffer is full. Audio may contain a gap.",
                AppText.TranslateMessage("Mikrofon kayıt tamponu doldu. Kayıtta bir kesinti olabilir."));
            AppText.SetLanguage("tr-TR");
            Assert.Equal("1.234,5", string.Format(AppText.Culture, "{0:N1}", 1234.5));
            Assert.Equal("Toplantı başlığını girin.", AppText.Get("Message091"));
        }
        finally { AppText.SetLanguage("tr-TR"); }
    }

    [Fact]
    public void CultureSwitchLeavesReportSerializationAndFingerprintInvariant()
    {
        var speaker = new SpeakerRecord { Id = "s1", DisplayName = "Özgür", RawLabel = "speaker_1" };
        var meeting = new MeetingRecord { Id = "m1", Title = "Budget review", MeetingDate = new(2026,12,5) };
        var segment = new TranscriptSegment { Id = 7, SpeakerId = "s1", Text = "Cuma raporu göndereceğim.", StartMs = 1200, EndMs = 2400 };
        var request = ReportGenerationRequest.FromTranscript(meeting, new[] { speaker }, new[] { segment });
        var validator = new ReportValidator();
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            var tr = validator.ComputeInputFingerprint(request); var json = JsonSerializer.Serialize(meeting);
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            Assert.Equal(tr, validator.ComputeInputFingerprint(request));
            Assert.Equal(json, JsonSerializer.Serialize(meeting));
            Assert.Equal("Özgür", speaker.DisplayName);
            Assert.Equal("Cuma raporu göndereceğim.", segment.Text);
            var processor = new TranscriptPostProcessor(new AppSettings());
            var tokens = new[] { new ChannelTokenStream(AudioChannelKind.RemoteLoopback, false, new[] { new AsyncSttToken("Original speech", 0, 1000, "1", "en", 1) }) };
            AppText.SetLanguage("en-US");
            var englishUiSpeaker = Assert.Single(processor.Process("m", tokens).Speakers).DisplayName;
            AppText.SetLanguage("tr-TR");
            Assert.Equal(englishUiSpeaker, Assert.Single(processor.Process("m", tokens).Speakers).DisplayName);
        }
        finally { CultureInfo.CurrentCulture = original; }
    }

    [Fact]
    public void TranscriptAndGroundedReportUseOriginalEvidenceIds()
    {
        var processor = new TranscriptPostProcessor(new AppSettings());
        var processed = processor.Process("m", new[] { new ChannelTokenStream(AudioChannelKind.RemoteLoopback, false,
            new[] { new AsyncSttToken("Hayır, onaylamıyorum.", 1000, 2500, "1", "tr", 1) }) });
        var segment = Assert.Single(processed.Segments); segment.Id = 42;
        Assert.False(segment.IsFiller);
        var meeting = new MeetingRecord { Id = "m", Title = "Review" };
        var report = new BilingualMeetingReport { Decisions = new() { new() { Text = new() { Tr = "İtiraz var.", En = "An objection was raised." }, Evidence = new() { new(42, segment.Text) } } } };
        var outcome = new ReportValidator().ValidateAndSanitize(report, ReportGenerationRequest.FromTranscript(meeting, processed.Speakers, processed.Segments));
        Assert.Equal(0, outcome.InvalidCitationCount);
        var json = new ReportExporter().BuildJson(meeting, report, processed.Speakers, processed.Segments);
        using var document = JsonDocument.Parse(json);
        Assert.Contains("42", document.RootElement.ToString());
        Assert.Contains("segment-42", new ReportExporter().BuildMarkdown(meeting, report, processed.Speakers, processed.Segments));
    }

    [Fact]
    public async Task PortableSqliteRoundTripPreservesCanonicalSpeech()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ma-portable-" + Guid.NewGuid().ToString("N"));
        try
        {
            var repository = new SqliteMeetingRepository(Path.Combine(directory, "meetings.db"));
            await repository.InitializeAsync();
            var meeting = new MeetingRecord { Title = "Portable fixture", TranscriptSource = TranscriptSourceMode.AsyncRefined };
            await repository.UpsertMeetingAsync(meeting);
            var speaker = new SpeakerRecord { MeetingId = meeting.Id, DisplayName = "Deniz" };
            await repository.ReplaceSpeakersAndSegmentsAsync(meeting.Id, TranscriptSourceMode.AsyncRefined, new[] { speaker },
                new[] { new TranscriptSegment { MeetingId = meeting.Id, SpeakerId = speaker.Id, SourceMode = TranscriptSourceMode.AsyncRefined, Text = "Stored speech", EndMs = 1000 } });
            var transcript = await repository.GetTranscriptAsync(meeting.Id);
            Assert.Equal("Stored speech", Assert.Single(transcript.Segments).Text);
            Assert.Equal("Deniz", Assert.Single(transcript.Speakers).DisplayName);
        }
        finally { SqliteConnection.ClearAllPools(); if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
}
