# Meeting Assistant Architecture

> Current verification (Sprint 3, 5 December 2026): Sprint 2 and Sprint 4A are
> integrated on `speakers` at starting commit `8c2237d`. Release build/publish pass;
> 187 Windows and 98 portable tests pass with zero failures/skips. Catalogs have
> 373 matching keys. Hardware/live-provider acceptance and actual Docker execution
> remain open. Earlier milestone counts are historical. See the
> [Sprint 3 implementation report](SPRINT_3_IMPLEMENTATION_REPORT.md).

Revision: 5 December 2026. This describes the current repository. Explicitly
**planned** sections are future work. Acceptance status/evidence live in
[requirements](../MEETING_ASSISTANT_REQUIREMENTS.md), [traceability](REQUIREMENTS_TRACEABILITY_MATRIX.md)
and [audit](CURRENT_STATE_AUDIT.md).

## Solution and runtime

Meeting Assistant is one native Windows desktop application: C#, .NET 10
(`net10.0-windows`), WPF/XAML, MVVM, SQLite WAL and existing audio/provider services.
There is no web server, browser frontend or parallel data store.

```text
MeetingAssistant.sln
Directory.Build.props                  shared .NET 10 target/compiler options
src/
  MeetingAssistant.Wpf/
    App.xaml(.cs)                      resources, culture, mutex, DI, startup/exit
    Resources/                         eight style dictionaries plus native branding; locale service
    Views/                             main window, settings, floating captions
    ViewModels/                        MainViewModel and presentation partial
    Presentation/                      display/visibility conversion
  MeetingAssistant.Core/
    Audio/                             capture, PCM, encoding, playback, activity gate
    Config/                            AppSettings, ISecretStore, Windows DPAPI
    Data/                              IMeetingRepository, SQLite implementation
    Models/                            meetings, speakers, segments, bilingual reports
    Providers/                         Soniox batch/live and OpenAI report adapter
    Pipeline/                          live sessions, jobs, post-processing, validation
    Export/                            stored-result Markdown/JSON serialization
    ServiceCollectionExtensions.cs     existing service registrations
  MeetingAssistant.Tests/              native core/pipeline/STA/branding tests
  MeetingAssistant.Portable.Tests/     net10.0 source-linked portable tests only
docs/                                 audit, traceability, UI guidance and fixtures
```

## 1. High-level architecture - current

```mermaid
flowchart LR
    User[Windows user] --> WPF[WPF views and resources]
    WPF --> VM[Singleton MainViewModel and commands]
    VM --> Capture[WASAPI and process capture]
    VM --> Import[Media Foundation import]
    VM --> Playback[NAudio WASAPI playback]
    Capture --> Audio[Local PCM and metadata]
    Import --> Audio
    VM --> Jobs[JobOrchestrator]
    Audio --> Jobs
    Jobs --> Soniox[Soniox batch adapter]
    Soniox --> Post[TranscriptPostProcessor]
    Post --> Repo[SQLite repository]
    Repo --> Jobs
    Jobs --> OpenAI[OpenAI report adapter]
    OpenAI --> Validator[ReportValidator]
    Validator --> Repo
    Repo --> VM
    VM --> Export[Stored Markdown JSON and existing WAV export]
    Capture -. optional .-> Live[Soniox live coordinator]
    Live --> Repo
    Live --> VM
    Secrets[DPAPI CurrentUser secrets] --> Soniox
    Secrets --> OpenAI
    Secrets --> Live
```

Soniox receives submitted audio; OpenAI receives included speaker-labeled text
and meeting context. The database and recorded source audio stay local. This
flow does not claim offline-only processing or an externally guaranteed retention
policy. Microsoft DI registers the existing services; WPF references Core, and
Core does not reference WPF. No additional runtime/service is required.

## Presentation, MVVM and lifecycle

App.OnStartup restores the validated UI culture, acquires a named local mutex, loads settings,
builds the DI container, initializes SQLite and invokes pending-job recovery.
It then resolves the singleton MainWindow/MainViewModel. OnExit disposes services.
Generated async commands call Core services rather than duplicating pipeline logic
in XAML code-behind.

CurrentPage changes the persistent shell without replacing capture services.
Home/history/tasks read existing local records; report projections use the saved
bilingual object. Settings retains a modal save/cancel dialog behind its summary
page; developer diagnostics are advanced content. The sidebar adapts from 220 to
176 WPF units below an 1100-unit window width. Bounded lists use recycling
virtualization; fixture layouts are not a claim of real OS DPI certification.

OpenEvidenceCommand routes an existing source segment to selection/scroll and
playback. Code-behind handles visual scrolling only. MainWindow.OnClosing waits
for capture startup or stop before closure; real-device timing remains unverified.
The model supports one active capture and one loaded meeting detail. Opening
another meeting during recording returns to the active session. UI guards and
the capture engine lifecycle semaphore prevent simultaneous sessions by design.

## 2. Meeting recording lifecycle - current

```mermaid
stateDiagram-v2
    [*] --> Setup
    Setup --> Live: validate and start capture
    Live --> Recorded: finalized validated local audio
    Recorded --> Encoding: automatic batch with configured Soniox access
    Recorded --> Encoding: supported explicit analysis request
    Encoding --> Transcribing: prepare and submit tracks
    Transcribing --> TranscriptReady: save canonical final speech
    Transcribing --> NoSpeech: no reportable speech
    Encoding --> Failed: audio/transcription failure
    Transcribing --> Failed: transcription failure
    TranscriptReady --> Summarizing: explicit analysis action only
    Summarizing --> Completed: save validated draft
    Summarizing --> TranscriptReady: report error, retain transcript
    Completed --> Summarizing: changed input/model and requested analysis
    Completed --> Completed: reuse valid stored result
    Failed --> Encoding: supported retry using saved references
```

Names match MeetingStatus. Imports normalize media before creating a record,
then persist Recorded; configured Soniox access queues batch processing. They skip Live.
TranscriptReady may mean manual analysis mode, absent OpenAI access, or a report
error. NoSpeech is terminal for ordinary UI analysis. Recovery scans Live,
Encoding, Transcribing, Summarizing and records with pending cleanup of locally
saved channel results. Recovery is local-only and never queues provider work.

## Audio capture and media - current

WasapiDualCaptureEngine coordinates IAudioTrackCapturer implementations:
MicrophoneTrackCapturer, ProcessLoopbackTrackCapturer and SystemLoopbackTrackCapturer.
ProcessLoopbackNative contains Windows Core Audio COM interop. AppProcessEnumerator
resolves root process trees; its process-loopback capability threshold is build
20348. Older builds fail safely by default; system-audio fallback is available only through an explicit capture option and emits a warning. This
is not isolated application capture. Browser process capture may include other
tabs and the UI warns about this scope.

Setup maps to MicOnly, LoopbackOnly and DualLoopbackAndMic. MicOnly uses channel
Single; dual capture separates RemoteLoopback/LocalMic. Chunks are normalized to
16 kHz, 16-bit mono PCM with timing metadata. Captured RMS levels and byte counts
drive health events; capture faults, target exit and relevant device changes request safe stop without selecting another process/device.

CrashSafePcmWriter queues work off audio callbacks using a bounded 512-chunk
channel, periodically flushes, fills timing gaps and stores metadata. TryEnqueue
can fail when full; warnings do not guarantee lossless recording. Recovery restores
complete persisted samples, not data remaining in memory. Real clock drift,
dropouts and device switching need measurement.

MediaFoundationEncoderService preserves PCM and writes an AAC/M4A copy using the
64000-bit/s default, completing through a temporary output name. Import relies
on installed Windows codecs for WAV/MP3/M4A/MP4, checks duration and rejects other
formats requiring a separate converter. No new converter is planned for MVP.
AudioPlaybackService uses NAudio WasapiOut for playback, seek and bounded speaker
samples; actual output-device verification is pending.

## 3. Audio-to-transcript pipeline - current

```mermaid
flowchart TD
    Capture[WASAPI or process audio] --> PCM[Local PCM and metadata]
    Import[Supported imported media] --> Encode[Media Foundation AAC copy]
    PCM --> Encode
    Encode --> Cached{Saved result for this channel?}
    Cached -->|yes| Tokens[Persisted channel tokens]
    Cached -->|no| Upload[Soniox file upload]
    Upload --> Job[Soniox batch job]
    Job --> Poll[Poll persisted remote job ID]
    Poll --> Tokens
    Tokens --> Post[Post-process timing, labels and filler flags]
    Post --> Final[SQLite canonical AsyncRefined transcript]
    Tokens --> Cleanup[Delete remote job/file after durable result]
    Cleanup --> Pending[Checkpoint pending cleanup on failure]
```

### Soniox boundaries

IAsyncSttProvider is implemented by SonioxAsyncV6Provider. REST uses bearer keys
from ISecretStore, multipart POST `/files`, POST `/transcriptions` with
`stt-async-v6`, job polling, token retrieval and deletion. IRealtimeTranslationProvider
is implemented by SonioxRealtimeV6Client; its WebSocket initial configuration
contains the key and requests `stt-rt-v6`. These are repository-configured model
identifiers, not independently verified current service availability.

| Setting | Repository default |
|---|---|
| SonioxApiBaseUrl | `https://api.soniox.com/v1` |
| SonioxRealtimeEndpoint | `wss://stt-rt.soniox.com/transcribe-websocket` |
| OpenAiApiBaseUrl | `https://api.openai.com/v1` |

These values come from AppSettings; no network availability probe was performed.

Both paths request language identification and default to `tr`/`en` hints.
Optional glossary context is supplied. Do not infer accuracy for every language
from configurable hints. Batch diarization is enabled except the ordinary dual
local-user channel; microphone-only Single and hybrid-room mode allow labels for
multiple speakers. Labels do not recognize real-world identity.

JobOrchestrator has two workers and an in-memory per-meeting scheduling guard.
External job/file IDs and channel token results are persisted. Normal polls wait
two seconds, selected transient HTTP failures wait five seconds, and each pending
job has a 30-minute wait timeout. Shared HttpClient timeout is ten minutes.
Upload/start/fetch do not all have automatic retry policies. Cleanup attempts have
ten-second timeouts and treat missing resources as already removed. Tests verify
controlled recovery, not live availability or guaranteed deletion at the provider.

Optional live translation creates one/two streams and supports endpoint/final
tokens and keepalive. Sprint 3 requires explicit restart after interruption;
there is no automatic reconnect or durable audio replay. Provisional text is
presentation-only; final live segments/translations persist separately. Once
selected, the batch final source is canonical for UI/export/analysis.

### Existing activity gate

Microsoft.ML.OnnxRuntime 1.19.2 and SileroVadProcessor already exist for optional
speech-activity gating, not local speech recognition. No `Assets/silero_vad.onnx`
file is bundled in the inspected repository; missing/unloadable models fall back
to RMS energy. Optional high-pass filtering affects the transcription copy only.
Preserve these team contributions without adding inference dependencies or claiming
the neural model was exercised.

## Transcript review and speakers - current

TranscriptPostProcessor joins tokens, preserves channel/timing, flags fillers and
speaker-review cases, and retains meaningful short objections. Default short-speaker
review threshold is eight seconds; filler threshold is 700 ms. These are settings,
not accuracy metrics. Canonical source selection avoids mixing live and refined
segments in final analysis.

Speakers can be renamed, sampled, excluded/restored and merged. Repository merging
validates an active same-meeting target and moves references transactionally while
retaining segment IDs. Segments can be excluded from analysis independently.
EditedText/EffectiveText exist in the domain, but there is no completed text-editor
mutation/UI or TXT import. voice_profiles and VoiceProfileId are schema scaffolding,
not automatic identity recognition. No TTS service uses the existing placeholder
EnableLiveTtsByDefault setting.

## 4. Transcript-to-report pipeline - current and planned controls

```mermaid
flowchart TD
    Read[Read canonical transcript and speakers] --> Filter[Exclude filler and filtered speech]
    Filter --> Fingerprint[Compute input SHA-256 fingerprint]
    Fingerprint --> Cache{Latest fingerprint and model match?}
    Cache -->|yes| Reuse[Reuse saved report without AI]
    Cache -->|no| Budget[Existing Sprint 4A token preflight]
    Budget -->|within policy| Request[One OpenAI bilingual structured request]
    Budget -->|over budget| Retain
    Request --> Parse[Check completion and parse JSON]
    Parse --> Validate[Validate quotations and supported fields]
    Validate --> Store[Save report version and fingerprint]
    Request -->|failure| Retain[Keep transcript and show report error]
    Request --> Meter[Return usage metadata to adapter caller]
    Meter -. Sprint 4B .-> PersistUsage[Persist usage and full policy identity]
```

ReportGenerationRequest.FromTranscript removes fillers, excluded speech,
filtered/merged speakers and noncontributing speaker metadata. Compact JSON
retains title/date, speaker IDs/names/review flags, and ordered segment IDs,
timestamps, language and effective text. OpenAI receives text, not meeting audio.

OpenAiGpt54MiniProvider posts to configured `/chat/completions`, defaults to
`gpt-5.4-mini`, uses bearer authentication, `store=false` and strict JSON schema.
One successful request supplies executive summary, topics/viewpoints, decisions,
actions, consensus, disagreements, questions and meeting type in Turkish/English.
The prompt treats transcript content as untrusted data and forbids invented
commitments/assignees/dates. Instructions alone do not guarantee factual correctness.

The integrated Sprint 4A adapter rejects refusal, incomplete finish reasons, empty
content, malformed structure and invalid evidence. It estimates input conservatively,
enforces configured input/output limits, extracts returned usage and permits only
bounded temporary rate-limit retries. Failure returns the pipeline to TranscriptReady
with a report-specific error while retaining final speech and any existing report.
The orchestrator does not yet persist the detailed usage/complete policy identity.

ReportValidator retains exact contiguous quotes referencing active segments,
marks invalid/unverified items, resolves speaker-backed assignees and limits date
normalization to supported explicit forms. It catches some cross-language weekday
conflicts, not all semantics, numbers or negation. ExecutiveSummary and topic
summary/title have no evidence field; grounded viewpoints and other statement
items do. Not every summary sentence has a verified source citation.

The fingerprint covers title/date, active speaker ID/name/review state and segment
ID/speaker/source/time/language/effective text. Reuse also compares stored model
name against IReportProvider.ModelName. Prompt/schema/preprocessing versions are
not part of the cache identity. UI IsReportStale compares input fingerprint only,
not model. Only the latest report is considered; returning to older input cannot
reuse a matching non-latest version under current policy.

OpenAI generation requires requestReport=true from the explicit analysis action.
The legacy AutoGenerateReport JSON value remains readable but is ignored by the
pipeline; its obsolete Settings toggle is hidden. Startup recovery never queues
Soniox or OpenAI work. Ordinary stop/import still queues validated Soniox batch
transcription when a key is configured, disclosed on Home and setup. Configured
optional Soniox live captions remain available. Stored report reuse, navigation,
playback, export and language switching add no provider calls.

## 5. Local persistence and report retrieval - current

```mermaid
flowchart LR
    Config[Settings and encrypted secret file] --> DI[Configured singleton services]
    VM[ViewModel load/select] --> Repo[IMeetingRepository]
    Jobs[Live and batch pipelines] --> Repo
    Repo --> DB[(SQLite WAL)]
    DB --> Meetings[Meeting metadata and audio/job references]
    DB --> Speech[Speakers, segments, translations, channel results]
    DB --> Reports[Versioned report JSON and fingerprint]
    Meetings --> Repo
    Speech --> Repo
    Reports --> Repo
    Repo --> Project[Local history, tasks and bilingual projections]
    Project --> WPF[WPF display and language selector]
    Repo --> Export[Markdown and JSON exporter]
    Files[Local PCM/meta and M4A] --> Play[Playback or existing WAV export]
```

SQLite uses WAL, foreign keys, parameterized commands and transactional source
replacement/merge operations. Tables: meetings, speakers, transcript_segments,
segment_translations, meeting_reports, stt_track_results and unused voice_profiles
scaffolding. A read transaction selects canonical speakers/segments; startup
initialization performs existing column migrations. No replacement ORM/schema is
introduced.

Meetings store duration, status/error, source/capture metadata and external job
references. Durable channel results permit reuse before remote cleanup. Reports
store version, fingerprint, model, unverified count and JSON, but no token usage or
cost. Overview/tasks query latest reports per meeting and rebuild projections;
repeated N+1 reads are profiling/optimization debt, not an excuse to replace SQLite.

ReportExporter builds stored UTF-8 Markdown/JSON without analysis. Markdown has
source anchors and preserves excluded transcript speech; JSON retains domain and
stale metadata. WAV export wraps recorded PCM/meta only. No PDF/DOCX/slides exporter,
meeting deletion or persisted task completion is claimed.

## Configuration, key security and privacy - current

Default data directory: `%LOCALAPPDATA%/MeetingAssistant`, containing `meetings.db`,
`recordings/<meeting-id>/`, `settings.json` and `secrets.dpapi`. Audio, database and
settings are not encrypted by the application. Local retention and storage access
need explicit release guidance.

AppSettings.LoadOrDefault reads the default settings path and silently falls back
on parse/read errors. Sprint 1.1 retains that loaded discovery path for subsequent
saves even when DataDirectory redirects data; isolated restart tests cover the
preference edge case. There is still no interactive data relocation workflow.
Settings saves are not atomic replacements. Recording/import default is 60 minutes;
the engine clamp is 1-300 minutes and settings UI slider is 15-120 minutes. These
are separate code limits, not a verified provider duration limit.

DpapiSecretStore uses Windows CurrentUser DPAPI with process environment fallbacks
SONIOX_API_KEY and OPENAI_API_KEY. PasswordBoxes do not preload plaintext keys;
blank fields retain existing keys. No dotenv loader exists. The sample template's
MAX_MEETING_MINUTES and MIN_SPEAKER_TOTAL_SEC are not read by AppSettings and must
not be documented as effective environment overrides.

DPAPI load catches CryptographicException, but malformed decrypted JSON/file I/O
need tests. There is no explicit key-clear command, complete redaction policy,
automated retention or whole-store encryption. Authentication paths are designed
not to log keys, but absence of leaks in all failure paths is not established.
Opt-in binding diagnostics may include meeting context and need review before sharing.

## Planned improvements without replacement

Sprint 4 adds preflight/budgets, usage accounting, complete cache identity and a
bounded oversized-input policy; ordinary input remains one request. Sprints 2/3/6
verify devices, providers and interruptions. Sprint 5 closes settings/export/security
gaps. Optional text editing must retain original text and IDs. Profile before bulk
queries or incremental projections; validate Windows distribution on a clean profile.
Reuse existing interfaces/services throughout; no new speech engine, web layer,
provider or agent infrastructure is planned.

## Sprint 1.1 - Branding, localization and development infrastructure

The native production architecture and existing provider/database boundaries are
unchanged. Core now embeds `Localization/tr-TR.json` and `en-US.json` (349 keys
each). AppText centralizes application-owned labels/message formats; the WPF
LocalizationService applies a dynamic ResourceDictionary and culture updates.
ApplicationLanguage is a new JSON setting, independent of PreferredLanguage,
original transcript language, ReportLanguageIndex and optional live translation.
Unsupported/missing UI language falls back to Turkish. Settings persists a change
before applying it; write failure retains the previous preference and culture.

Runtime changes rebuild local presentation projections and notify bindings only.
They do not query provider services, restart capture, reload meeting data or change
stored speaker/transcript/report content. Stable filter IDs are separate from
translated labels. Date/enum/label MultiBindings observe culture changes; JSON and
fingerprints remain invariant. Application message envelopes can be relocalized
without translating captured names, titles or provider details. Existing bilingual
export/report language remains independent. Localized WPF confirmation/notification
windows avoid depending on OS Yes/No translations; native file-dialog chrome still
follows Windows language while application-supplied titles/filters are localized.

Original SVG assets, a WPF DrawingImage, transparent PNGs and a seven-resolution
ICO live in Wpf/Assets/Branding. ApplicationIcon embeds the icon into the native
apphost executable. Main, settings, floating captions and confirmation windows set
Window.Icon; sidebar and settings use the native vector. PNG/ICO resources and
SVG content are included in Release/publish output. No runtime metadata was altered
to conceal the framework. PE resource tests compare every embedded icon frame to
the original source bytes; shell/taskbar cache appearance needs manual acceptance.

MeetingAssistant.Portable.Tests targets net10.0 and links a deliberately limited
set of actual production source files: domain models, settings, localization,
provider interfaces, post-processing, validator, exporter and SQLite repository.
It is a test assembly, not a new backend or parallel business implementation.
It does not reference the Windows production project or compile WPF, capture,
Media Foundation, DPAPI or network provider implementations. Native tests also
execute the ten shared portable cases against the real Core assembly.

Docker uses an official .NET 10 SDK index pinned by verified manifest digest,
locked NuGet restoration and an isolated non-root test service. The default-deny
build context excludes user recordings/transcripts/databases/keys/configuration.
Compose declares no ports/bind mounts, disables runtime networking, uses a read-only
root plus temporary storage, drops capabilities and limits CPU/memory/processes.
WPF and WASAPI remain native Windows operations. Docker client and Compose validation
work, but the Linux engine is unavailable, so no successful Linux build/run is claimed.
See [branding](BRANDING.md), [localization](LOCALIZATION.md), [Docker](DOCKER.md)
and [the implementation report](SPRINT_1_1_IMPLEMENTATION_REPORT.md) for evidence.

## Sprint 2 lifecycle and integrity details

The capture semaphore serializes start, stop and disposal; the ViewModel also
serializes capture initialization/live startup against stop and metadata finalization.
Pending stop blocks setup/import. A finalized session result remains available for
retry when persistence fails; the stop action remains accessible and close waits.
The UI duration reads the engine session clock. Capture RMS/byte counters remain
the only meter source; language/navigation changes do not restart capture.

Stop detaches capture callbacks, stops/releases capturers, completes all writer
channels, waits for every queued sample and file-handle closure, then returns
track metadata. Concurrent CompleteAsync callers all await the writer task. PCM
uses CreateNew, sidecars are replaced atomically, and AAC is finalized to a temporary
file and moved without overwriting an existing destination. Initialization failure
releases partially allocated COM/device resources and retains usable local samples.
Writer failures trigger interruption; source loss never silently selects a new source.

AudioIntegrity checks bounded RIFF/WAVE chunks and PCM/float header consistency,
nonempty aligned samples, sidecar metadata and meeting-directory association.
Media Foundation fully decodes supported encoded media locally before upload;
format support depends on installed codecs. Silence is valid. Unsupported/empty/
invalid/missing/inaccessible files fail before provider submission. WAV import
currently accepts standard PCM/IEEE float RIFF, not compressed/RF64/extensible WAV.

Startup Live recovery salvages persisted PCM/meta, preserving original bytes when
copying an odd trailing sample into a new aligned recovery file. Encoding/Transcribing
reset to Recorded; Summarizing with a canonical transcript resets to TranscriptReady.
Completed meetings, transcripts, reports, remote references and cached track results
are retained. No recovery job is automatically submitted. Pending remote cleanup
is retained for a later explicit processing action. No database migration is needed.
Optional live stop drains pending final-caption persistence and disposes every stream
even if one disconnect fails. In-memory buffers lost to a hard crash cannot be restored.

## Sprint 3 integration and submission state

```mermaid
flowchart TD
    Audio[Validated local audio] --> Cache{Durable channel result?}
    Cache -->|yes| Tokens[Saved provider tokens]
    Cache -->|no| Check{Known job or uncertain submission?}
    Check -->|known job| Poll[Poll same job ID]
    Check -->|uncertain| Block[Local error: reconcile provider outcome]
    Check -->|new| Intent[Persist upload intent]
    Intent --> Upload[POST file once]
    Upload --> File[Persist file ID and job intent]
    File --> Create[POST transcription once]
    Create --> Job[Persist job ID despite caller cancellation]
    Job --> Poll
    Poll --> Tokens
    Tokens --> Post[Deterministic token order and filler flags]
    Post --> Canonical[Transactional canonical transcript]
    Tokens --> Cleanup[Checkpoint remote deletion after durable result]
    Canonical --> Review[Local speaker edits, filters and playback]
    Review --> Stale[Compare persisted report fingerprint]
    Review --> Explicit[Explicit analysis action]
    Explicit --> Prepare[Existing Sprint 4A compact preparation and budget]
    Prepare --> Report[Existing strict OpenAI adapter and grounding checks]
```

`ExternalTrackJobRef.UploadPending` and `CreationPending` are optional JSON
booleans in the existing meeting checkpoint column. Old JSON defaults to false;
no database migration is introduced. Intent remains set on timeout/network/5xx,
unknown response or in-flight cancellation. Known rejecting 4xx responses clear
the applicable intent so an explicit retry can reuse an uploaded file. Known IDs
and complete channel results are reused. Startup performs local recovery only.
An ambiguous intent conservatively requires provider reconciliation; no undocumented
idempotency header or forced reset action is used.

Local configuration validation occurs before new request intent. Soniox HTTP
failures map to localized messages without provider response text/reason phrases;
user cancellation retains checkpoints and a recoverable state. Polls are bounded
by the existing 30-minute deadline, with two-second ordinary/five-second transient
waits. Upload/create have no automatic retry. Fetch failure requires explicit retry
against the same job. Remote cleanup is attempted only after a durable channel result,
with ten-second per-resource timeout; startup does not invoke cleanup.

Live sessions no longer create fresh sockets automatically. They drain final
messages for up to three seconds at stop, preserve final buffered speech, serialize
commits and retain all endpoints in a batch. Exact timed final-token repeats are
ignored; untimed tokens are not deduplicated by guessed text identity. Batch refined
speech remains canonical. Live recovery/replay with verified timeline semantics is
not implemented. Optional translation and captions retain their existing boundaries.

Playback still defaults to native WasapiOut. An injected IWavePlayer factory supports
silent tests; seek/sample bounds, polling cancellation, stale callbacks and idempotent
disposal are guarded. UI speaker filtering compares IDs, including excluded speakers;
the clear action restores all speakers. Speaker mutations recompute report staleness
from the saved fingerprint without regeneration. Physical output accuracy is unverified.

Integrated Sprint 4A already provides compact preparation, strict shape/evidence
validation, conservative UTF-8 token estimates, output caps, usage extraction and
bounded rate-limit retries. Detailed usage/identity is returned by the adapter but
the orchestrator still persists only its existing report result/fingerprint/model.
Full persistent cache-policy identity, settings and usage are deferred Sprint 4B
integration work. Default guardrails are 64,000 estimated input / 8,000 output /
80,000 context, not verified model capabilities. Earlier planned-only text is
superseded by these integrated findings.
