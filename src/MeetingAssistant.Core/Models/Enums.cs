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
