using System.Text.Json.Serialization;

namespace MeetingAssistant.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CaptureMode
{
    DualLoopbackAndMic,
    LoopbackOnly,
    MicOnly,
    FileImport
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MeetingStatus
{
    Live,
    Encoding,
    Transcribing,
    TranscriptReady,
    Summarizing,
    Completed,
    Failed,
    Recorded,
    NoSpeech
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AudioChannelKind
{
    RemoteLoopback,
    LocalMic,
    Single
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TranscriptSourceMode
{
    Realtime,
    AsyncRefined
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TranslationTokenStatus
{
    None,
    Original,
    Translation
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MeetingTypeKind
{
    DecisionMeeting,
    DebateDiscussion,
    Brainstorming,
    StatusSync,
    Planning,
    ReviewRetrospective,
    InterviewQna,
    MonologueNote,
    Other
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RealtimeConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    Reconnecting,
    Faulted
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AsyncSttJobStatus
{
    Queued,
    Processing,
    Completed,
    Failed
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TokenTimingPrecision
{
    Word,
    Subword,
    Segment,
    Approximate,
    Unknown
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SegmentReviewReason
{
    UnknownSpeaker,
    PossibleSpeakerChange,
    OverlappingSpeech,
    NonSpeech,
    BackgroundCandidate,
    ApproximateTiming
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum JobOperationKind
{
    LocalTranscribe,
    RediarizeOnly,
    RegroupSonioxTokens,
    SonioxAsyncTranscribe,
    ResumeJob,
    GenerateReport
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum JobProgressStage
{
    Queued,
    Preparing,
    Transcribing,
    Diarizing,
    Uploading,
    RemoteQueued,
    RemoteProcessing,
    FetchingTranscript,
    CleaningUp,
    Summarizing,
    ReadyForReview,
    Completed,
    Cancelled,
    Failed
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RemoteJobState
{
    Preflight,
    UploadPending,
    Uploaded,
    CreatePending,
    Queued,
    Processing,
    Completed,
    TranscriptSaved,
    AmbiguousUpload,
    AmbiguousCreate,
    CancelledLocally,
    Failed
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RemoteCleanupState
{
    None,
    Pending,
    TranscriptionDeleted,
    Completed,
    Failed,
    SkippedOffline
}
