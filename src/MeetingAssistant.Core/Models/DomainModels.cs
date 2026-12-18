namespace MeetingAssistant.Core.Models;

public sealed record GlossaryGeneralItem(string Key, string Value);

public sealed class StructuredGlossary
{
    public List<GlossaryGeneralItem> General { get; init; } = new();
    public List<string> Terms { get; init; } = new();
    public List<string> LanguageHints { get; init; } = new() { "tr", "en" };
    public string? BackgroundText { get; init; }
}

public sealed record ExternalTrackJobRef(
    AudioChannelKind Channel,
    string? ExternalFileId,
    string? ExternalJobId,
    bool Completed,
    bool RemoteFileDeleted,
    bool RemoteJobDeleted = false,
    bool UploadPending = false,
    bool CreationPending = false);

public sealed record RecordedTrackMetadata(
    AudioChannelKind Channel,
    string PcmPath,
    string MetaPath,
    string? EncodedM4aPath,
    int SampleRate,
    int Channels,
    int BitsPerSample,
    long StartQpcTicks,
    long TotalSamplesWritten);

public sealed class MeetingRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = AppText.Get("Message031", "tr-TR");
    public DateOnly MeetingDate { get; set; } = DateOnly.FromDateTime(DateTime.Now);
    public CaptureMode CaptureMode { get; set; } = CaptureMode.DualLoopbackAndMic;
    public bool LocalMultiSpeaker { get; set; }
    public string? TargetAppName { get; set; }
    public bool LiveTranslationEnabled { get; set; }
    public string PreferredLanguage { get; set; } = "tr";
    public MeetingStatus Status { get; set; } = MeetingStatus.Live;
    public TranscriptSourceMode? TranscriptSource { get; set; }
    public string SttProvider { get; set; } = "whisper_local";
    public string ExternalJobsJson { get; set; } = "[]";
    public string AudioTracksJson { get; set; } = "[]";
    public string? PlaybackAudioPath { get; set; }
    public long DurationMs { get; set; }
    public string GlossaryJson { get; set; } = "{}";
    public string AudioSettingsJson { get; set; } = "{}";
    public int RetryCount { get; set; }
    public string? ErrorMessage { get; set; }
    public bool IsMeetingDateVerified { get; set; }
    public string? ActiveTranscriptRunId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class SpeakerRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string MeetingId { get; set; } = string.Empty;
    public AudioChannelKind SourceChannel { get; set; } = AudioChannelKind.Single;
    public string RawLabel { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public long TotalDurationMs { get; set; }
    public int SegmentCount { get; set; }
    public bool IsFiltered { get; set; }
    public bool NeedsReview { get; set; }
    public string? MergedIntoSpeakerId { get; set; }
    public string? VoiceProfileId { get; set; }
    public long SampleStartMs { get; set; }
    public long SampleEndMs { get; set; }
    public string? AutomaticRawLabel { get; set; }
    public string? SuggestedProfileName { get; set; }
    public string? VerifiedDisplayName { get; set; }
    public string? RunId { get; set; }

    public bool IsUnknownSpeaker =>
        string.IsNullOrWhiteSpace(RawLabel)
            ? string.IsNullOrWhiteSpace(DisplayName)
            : Pipeline.SpeakerLabelNormalizer.IsUnknownLabel(RawLabel);
}

public sealed class TranscriptSegment
{
    public long Id { get; set; }
    public string MeetingId { get; set; } = string.Empty;
    public string SpeakerId { get; set; } = string.Empty;
    public TranscriptSourceMode SourceMode { get; set; } = TranscriptSourceMode.AsyncRefined;
    public int SeqNo { get; set; }
    public long StartMs { get; set; }
    public long EndMs { get; set; }
    public string PrimaryLanguage { get; set; } = "tr";
    public string LanguagesJson { get; set; } = "[]";
    public bool IsFiller { get; set; }
    public bool IsExcludedFromReport { get; set; }
    public string Text { get; set; } = string.Empty;
    public string? EditedText { get; set; }
    public string? RunId { get; set; }
    public string? StableSegmentKey { get; set; }
    public string SourceTokensJson { get; set; } = "[]";
    public string ReviewReasonsJson { get; set; } = "[]";
    public bool IsRedacted { get; set; }

    public string EffectiveText => IsRedacted
        ? (string.IsNullOrWhiteSpace(EditedText) || string.Equals(EditedText, Text, StringComparison.Ordinal) ? "[REDACTED]" : EditedText!)
        : (string.IsNullOrWhiteSpace(EditedText) ? Text : EditedText!);

    public bool NeedsReview => !string.IsNullOrWhiteSpace(ReviewReasonsJson) && ReviewReasonsJson != "[]";

    public IReadOnlyList<SegmentReviewReason> GetReviewReasons()
    {
        if (string.IsNullOrWhiteSpace(ReviewReasonsJson) || ReviewReasonsJson == "[]")
            return Array.Empty<SegmentReviewReason>();
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<List<SegmentReviewReason>>(ReviewReasonsJson)
                ?? (IReadOnlyList<SegmentReviewReason>)Array.Empty<SegmentReviewReason>();
        }
        catch
        {
            return Array.Empty<SegmentReviewReason>();
        }
    }
}

public sealed class SegmentTranslation
{
    public long Id { get; set; }
    public long SegmentId { get; set; }
    public string TargetLang { get; set; } = "tr";
    public string TranslatedText { get; set; } = string.Empty;
    public string Provider { get; set; } = "legacy";
}

public sealed class MeetingReportRecord
{
    public long Id { get; set; }
    public string MeetingId { get; set; } = string.Empty;
    public int Version { get; set; } = 1;
    public string InputFingerprint { get; set; } = string.Empty;
    public MeetingTypeKind MeetingType { get; set; } = MeetingTypeKind.Other;
    public string ReportJson { get; set; } = "{}";
    public int UnverifiedCount { get; set; }
    public string ModelName { get; set; } = "gpt-6-luna";
    public string? AnalysisIdentity { get; set; }
    public long? InputTokens { get; set; }
    public long? OutputTokens { get; set; }
    public long? TotalTokens { get; set; }
    public long? CachedInputTokens { get; set; }
    public decimal? EstimatedCostAmount { get; set; }
    public string? EstimatedCostCurrency { get; set; }
    public string? EstimatedCostBasis { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class AnalysisAttemptRecord
{
    public long Id { get; set; }
    public string MeetingId { get; set; } = string.Empty;
    public string AnalysisIdentity { get; set; } = string.Empty;
    public string ConfiguredModel { get; set; } = string.Empty;
    public string? ProviderModel { get; set; }
    public string Outcome { get; set; } = "Succeeded";
    public long? InputTokens { get; set; }
    public long? OutputTokens { get; set; }
    public long? ReasoningTokens { get; set; }
    public long? CachedInputTokens { get; set; }
    public long? TotalTokens { get; set; }
    public decimal? EstimatedCostAmount { get; set; }
    public string? EstimatedCostCurrency { get; set; }
    public string? PricingSnapshotJson { get; set; }
    public string? FailureCodesJson { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed record AggregateUsageSummary(
    int TotalAttempts,
    int SucceededAttempts,
    int FailedBillableAttempts,
    long KnownInputTokens,
    long KnownOutputTokens,
    long KnownReasoningTokens,
    long KnownCachedInputTokens,
    long KnownTotalTokens,
    int UnknownUsageAttempts,
    decimal? TotalEstimatedCost,
    string? CostCurrency);

public sealed class TranscriptRunRecord
{
    public string RunId { get; set; } = Guid.NewGuid().ToString("N");
    public string MeetingId { get; set; } = string.Empty;
    public int VersionNumber { get; set; } = 1;
    public string Provider { get; set; } = "whisper_local";
    public string ModelVersion { get; set; } = string.Empty;
    public string SourceChannel { get; set; } = "All";
    public JobOperationKind OperationKind { get; set; } = JobOperationKind.LocalTranscribe;
    public string TriggerAction { get; set; } = "user_transcribe";
    public string? BasedOnRunId { get; set; }
    public string EffectiveOptionsJson { get; set; } = "{}";
    public string Status { get; set; } = "Working";
    public bool IsActive { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }
}

public sealed class RawTrackTranscriptCacheEntry
{
    public string CacheKey { get; set; } = string.Empty;
    public string MeetingId { get; set; } = string.Empty;
    public AudioChannelKind Channel { get; set; } = AudioChannelKind.Single;
    public string AudioHash { get; set; } = string.Empty;
    public string PrepVersion { get; set; } = "v1";
    public string Provider { get; set; } = "whisper_local";
    public string ModelVersion { get; set; } = string.Empty;
    public string Language { get; set; } = "auto";
    public string EffectiveOptionsJson { get; set; } = "{}";
    public string ResultJson { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class DiarizationCacheEntry
{
    public string CacheKey { get; set; } = string.Empty;
    public string MeetingId { get; set; } = string.Empty;
    public AudioChannelKind Channel { get; set; } = AudioChannelKind.Single;
    public string RawTranscriptCacheKey { get; set; } = string.Empty;
    public string DiarizationModel { get; set; } = "sherpa_onnx_v1";
    public float ClusterThreshold { get; set; } = 0.50f;
    public int? ExpectedSpeakerCount { get; set; }
    public string SegmentsJson { get; set; } = "[]";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class RemoteJobRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string MeetingId { get; set; } = string.Empty;
    public string RunId { get; set; } = string.Empty;
    public AudioChannelKind Channel { get; set; } = AudioChannelKind.Single;
    public string Provider { get; set; } = "soniox_async";
    public RemoteJobState State { get; set; } = RemoteJobState.Preflight;
    public RemoteCleanupState CleanupState { get; set; } = RemoteCleanupState.None;
    public string? RemoteFileId { get; set; }
    public string? RemoteTranscriptionId { get; set; }
    public string ClientReferenceId { get; set; } = string.Empty;
    public string ConsentFingerprint { get; set; } = string.Empty;
    public string ModelVersion { get; set; } = string.Empty;
    public string LanguageHintsJson { get; set; } = "[]";
    public long AudioDurationMs { get; set; }
    public bool TranscriptionDeleted { get; set; }
    public bool FileDeleted { get; set; }
    public string? LastErrorCode { get; set; }
    public string? LastErrorMessage { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed record TranscriptVersionComparison(
    string PreviousRunId,
    string CandidateRunId,
    int MatchedSegmentCount,
    int AmbiguousSegmentCount,
    int UnmatchedPreviousCount,
    int UnmatchedCandidateCount,
    int CarriedSpeakerCount,
    int PreservedRestrictionCount);
