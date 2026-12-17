# Meeting Assistant Architecture

> **Current Architecture Amendment (17 December 2026):** Local-first on-device processing (`WhisperLocalProvider` + `SherpaOnnxDiarizer`) remains the default and runs offline without API keys. An owner-approved **opt-in Soniox Async** path (`SonioxAsyncClient` + `SonioxAsyncCoordinator`, `https://api.soniox.com/v1`, completed audio files only, explicit per-meeting consent bound to content+options fingerprint, separate versioned DPAPI key `soniox_async_secret.v2.dpapi`, durable `remote_jobs` state machine + two-step remote cleanup) feeds into the same common `TranscriptPostProcessor` without running Sherpa-ONNX over Soniox speaker labels. Live streaming, cloud translation, and automatic cloud fallback remain prohibited.
>
> Historical checkpoint (Sprint 3.1, 5 December 2026): Local-first migration integrated on branch `speakers` above `73bc547`. Active speech-to-text uses `Whisper.net` `1.9.1` and `Whisper.net.Runtime` `1.9.1` on the native Windows `x64` CPU runtime (`WhisperLocalProvider`) with `LocalModelManager`, manual per-segment speaker attribution (`AssignSegmentSpeakerAsync`), and OpenAI exclusively for explicitly authorized transcript analysis. See [Sprint 3.1 implementation report](SPRINT_3_1_IMPLEMENTATION_REPORT.md).

Revision: 5 December 2026. Normative requirements live in [MEETING_ASSISTANT_REQUIREMENTS.md](../MEETING_ASSISTANT_REQUIREMENTS.md) and traceability in [REQUIREMENTS_TRACEABILITY_MATRIX.md](REQUIREMENTS_TRACEABILITY_MATRIX.md). Detailed subsystem references: [LOCAL_TRANSCRIPTION.md](LOCAL_TRANSCRIPTION.md), [MODEL_MANAGEMENT.md](MODEL_MANAGEMENT.md), [LOCAL_DIARIZATION.md](LOCAL_DIARIZATION.md), and [SONIOX_REMOVAL_AND_MIGRATION.md](SONIOX_REMOVAL_AND_MIGRATION.md).

## Solution and runtime

Meeting Assistant is a single native Windows desktop application implemented in C#, .NET 10 (`net10.0-windows`), WPF/XAML, MVVM, and SQLite WAL. There is no web backend, Electron shell, Python worker, FastAPI service, RAG/vector store, or external transcription/translation API.

```text
MeetingAssistant.sln
Directory.Build.props                  shared .NET 10 target, lock-file restore, compiler options
Directory.Build.targets                strips unused win-x86 / win-arm64 Whisper native payloads
src/
  MeetingAssistant.Wpf/
    App.xaml(.cs)                      resources, culture, single-instance mutex, DI, local recovery
    Assets/Branding/                   original SVG/PNG/Logo.xaml and 7-frame app.ico
    Resources/                         style dictionaries
    Views/                             MainWindow, SettingsWindow, ConfirmationDialog (plus dormant FloatingCaptionWindow)
    ViewModels/                        MainViewModel and MainViewModel.Presentation
    Presentation/                      LocalizationService and UiValueConverter
  MeetingAssistant.Core/
    Analysis/                          TranscriptPreparation, TokenBudget, ReportPrompt, StructuredReportValidation
    Audio/                             WASAPI/process capture, CrashSafePcmWriter, MediaFoundation, AudioIntegrity, Playback
    Config/                            AppSettings, ISecretStore, DpapiSecretStore (with targeted legacy migration)
    Data/                              IMeetingRepository, SqliteMeetingRepository (WAL + manual speaker attribution)
    Export/                            ReportExporter (UTF-8 Markdown and JSON)
    Localization/                      AppText and embedded tr-TR.json / en-US.json (378 keys each)
    Models/                            MeetingRecord, SpeakerRecord, TranscriptSegment, BilingualMeetingReport
    Pipeline/                          JobOrchestrator, TranscriptPostProcessor, ReportValidator
    Providers/                         IAsyncSttProvider, WhisperLocalProvider, LocalModelManager, LocalRuntime, IReportProvider, OpenAiGpt54MiniProvider
    ServiceCollectionExtensions.cs     Microsoft DI service registrations
  MeetingAssistant.Tests/              192 native Windows core, pipeline, local STT, playback, branding, STA UI tests
  MeetingAssistant.Portable.Tests/     99 source-linked net10.0 portable tests (also compiled into native suite)
tools/
  InferenceAcceptance/                 isolated CLI harness for real CPU Whisper inference & network-event verification
docs/                                  architecture, requirements traceability, subsystem guides, and sprint reports
```

## 1. High-level local-first architecture (current)

```mermaid
flowchart LR
    User["Windows User"] --> WPF["WPF Views & LocalizationService"]
    WPF --> VM["Singleton MainViewModel"]
    VM --> Capture["WASAPI Mic & Process Loopback"]
    VM --> Import["Media Foundation Local Import"]
    VM --> Playback["NAudio WASAPI Local Playback"]
    Capture --> Audio["Local PCM / .meta.json / .m4a"]
    Import --> Audio
    VM --> Models["LocalModelManager"]
    Models -. "Explicit user download only (HTTPS + SHA-256)" .-> HF["Pinned Hugging Face GGML Weights"]
    VM --> Jobs["JobOrchestrator"]
    Audio --> Jobs
    Jobs --> Whisper["WhisperLocalProvider (Whisper.NET 1.9.1 CPU)"]
    Models --> Whisper
    Whisper --> Post["TranscriptPostProcessor"]
    Post --> Repo["SQLite WAL Repository"]
    VM -->|"Manual segment speaker attribution, rename, merge, exclude"| Repo
    Jobs -->|"Explicit user authorization only (text + context)"| OpenAI["OpenAiGpt54MiniProvider"]
    Secrets["DPAPI CurrentUser Secrets (OpenAI only)"] --> OpenAI
    OpenAI --> Validator["ReportValidator"]
    Validator --> Repo
    Repo --> VM
    VM --> Export["Local Markdown, JSON & WAV Export"]
```

- **Strict Data & Privacy Boundary**: Raw meeting audio never leaves the local machine. Once a Whisper GGML model is installed under `%LOCALAPPDATA%\MeetingAssistant\models`, transcription executes completely locally on CPU without an API key or internet connection.
- **Sole External Inference API**: `OpenAiGpt54MiniProvider` is invoked only when `requestReport == true` from an explicit user action after a canonical `AsyncRefined` transcript exists (`Local.ReviewFirst`), sending compact included transcript text and meeting metadata (`store = false`).

## 2. Meeting lifecycle state machine (current)

```mermaid
stateDiagram-v2
    [*] --> Setup
    Setup --> Live: validate setup and start WASAPI capture
    Live --> Recorded: stop capture & validate local PCM
    Setup --> Recorded: normalize & validate imported media
    Recorded --> Encoding: automatic after capture/import or explicit TranscribeLocallyCommand
    Encoding --> Transcribing: validate tracks, encode M4A & mix dual playback
    Transcribing --> TranscriptReady: Whisper.NET local CPU inference + canonical SQLite write
    Transcribing --> NoSpeech: empty or pure-filler speech
    Encoding --> Failed: local audio validation/encoding error
    Transcribing --> Recorded: user cancellation (CancelMeeting)
    Transcribing --> Failed: missing/invalid local model or runtime error
    Failed --> Encoding: explicit local retry (reuses completed per-track results)
    TranscriptReady --> Summarizing: explicit RunOrRefreshAnalysisCommand only
    Summarizing --> Completed: save validated bilingual OpenAI report
    Summarizing --> TranscriptReady: OpenAI error or cancellation (retains transcript & prior report)
    Completed --> Completed: unchanged fingerprint + model reuses saved report
    Completed --> Summarizing: speaker/exclusion edit made report stale + explicit analysis action
```

Startup `RecoverPendingJobsAsync()` is strictly local: interrupted `Live` sessions salvage complete PCM samples to `Recorded`; interrupted `Encoding`/`Transcribing`/`Summarizing` records reset to `TranscriptReady` (if `AsyncRefined` exists) or `Recorded` (including incomplete legacy Soniox-era meetings) with zero external calls.

## 3. Local audio-to-transcript and speaker attribution pipeline (current)

```mermaid
flowchart TD
    Tracks["Local Recorded PCM or Imported Media"] --> Integrity["AudioIntegrity & MediaFoundation Validation"]
    Integrity --> M4A["Encode .m4a & optional dual-track playback.m4a"]
    M4A --> TrackCache{"Saved per-track result in stt_track_results?"}
    TrackCache -->|yes| Stream["ChannelTokenStream"]
    TrackCache -->|no| Resample["ReadAudio: 16 kHz mono float[-1, 1] on ThreadPool"]
    Resample --> ModelCheck["LocalModelManager.RequireReadyAsync (size + SHA-256)"]
    ModelCheck --> CpuLoad["LocalRuntime.Load (RuntimeLibrary.Cpu, UseGpu=false)"]
    CpuLoad --> WhisperRun["WhisperProcessor.ProcessAsync (1..4 threads, auto/tr/en)"]
    WhisperRun --> SaveTrack["SaveTrackTranscriptAsync"]
    SaveTrack --> Stream
    Stream --> PostProc["TranscriptPostProcessor (chronological order, filler & review flags)"]
    PostProc --> Canonical["Transactional ReplaceSpeakersAndSegmentsAsync (AsyncRefined)"]
    Canonical --> Attribution["Local Speaker Review & Manual Per-Segment Attribution"]
```

- **Local Model Manager**: Catalogs multilingual `base` (`147,951,465` B), `small` (`487,601,967` B, default), and `medium` (`1,533,763,059` B) pinned to `ggerganov/whisper.cpp` revision `5359861c739e955e79d9a303bcbc70fb988958b1` with authoritative Git LFS SHA-256 digests. Enforces `model.Bytes + 64 MiB` free disk space, `.download` temporary streaming, SHA-256 verification before atomic move and before inference, cached `(Length, LastWriteTimeUtc)` verification stamps, and confirmed deletion.
- **CPU Baseline & Disabled Vulkan**: `Whisper.net.Runtime` `1.9.1` bundles `win-x64` `whisper.dll`, `ggml-cpu-whisper.dll`, `ggml-base-whisper.dll`, and `ggml-whisper.dll` (requiring Windows `x64`, .NET 10 Desktop Runtime, and Visual C++ 2015–2022 Redistributable including `VCOMP140.DLL`). Vulkan GPU loading terminated an isolated test process with `0xC0000005` on the host iGPU and is excluded from active packages and UI.
- **Speaker Attribution Boundary**: Automatic multi-speaker diarization is **not implemented** in Sprint 3.1 (planned for Sprint 3.2; see [LOCAL_DIARIZATION.md](LOCAL_DIARIZATION.md)). Local Whisper produces `speaker_unknown` per audio channel (`NeedsReview = true`). Users can assign individual transcript segments to new or existing speakers via `AssignSegmentSpeakerAsync` / `AssignSegmentSpeakerCommand`, rename speakers, merge speakers with validation, exclude/restore speakers or segments from analysis, filter by speaker ID, and play bounded audio segments—all preserving original spoken text, segment IDs, timestamps, and stored reports while updating `IsReportStale`.

## 4. Transcript-to-report pipeline (preserved Sprint 4A + authorization guardrails)

```mermaid
flowchart TD
    Read["Read canonical AsyncRefined transcript & speakers"] --> Filter["Omit fillers, excluded segments & filtered speakers"]
    Filter --> Fingerprint["Compute SHA-256 input fingerprint"]
    Fingerprint --> Cache{"Matches latest stored fingerprint & ModelName?"}
    Cache -->|yes| Reuse["Reuse saved report (0 OpenAI requests)"]
    Cache -->|no| Budget["Sprint 4A TokenBudget preflight (64k in / 8k out / 80k ctx)"]
    Budget -->|over budget| Reject["Fail locally (0 HTTP requests); retain transcript & prior report"]
    Budget -->|within budget| OpenAI["Single OpenAI /chat/completions strict JSON schema request (store=false)"]
    OpenAI --> Validate["StructuredReportValidation & ReportValidator exact-quote check"]
    Validate --> Save["Persist new MeetingReportRecord version"]
    OpenAI -->|HTTP / timeout / malformed| Retain["Return to TranscriptReady; retain transcript & prior report"]
```

Persistent complete cache-policy identity (prompt/schema/preprocessing versions), persistent token-usage storage, and UI budget settings remain deferred to Sprint 4B.

## 5. Local persistence, configuration, and legacy compatibility

- **Storage Directory** (`%LOCALAPPDATA%\MeetingAssistant`):
  - `meetings.db` (+ WAL/SHM): `meetings`, `speakers`, `transcript_segments`, `segment_translations`, `meeting_reports`, `stt_track_results`, and dormant `voice_profiles` scaffolding.
  - `models/`: `ggml-base.bin`, `ggml-small.bin`, `ggml-medium.bin` (excluded from Git and Docker).
  - `recordings/<meeting-id>/`: raw `.pcm`, `.meta.json`, `.m4a`, and dual-channel `playback.m4a`.
  - `settings.json`: `AppSettings` (retains discovery path across saves; tolerates legacy unknown JSON keys).
  - `secrets.dpapi`: CurrentUser DPAPI encrypted `ApiSecrets(OpenAiApiKey)` (automatically purges legacy `"SonioxApiKey"` on load without reading its value, using zeroed buffers and atomic `.tmp` replacement).
- **Portable & Docker Boundary**: `MeetingAssistant.Portable.Tests` (`net10.0`) links pure portable domain, localization, analysis, audio-integrity, post-processor, validator, exporter, and SQLite repository sources (99 tests). WPF, WASAPI, Media Foundation, DPAPI, and native `Whisper.net.Runtime` Windows binaries remain strictly outside portable/Linux builds.

## Historical Architecture Notes (Superseded)

Earlier Sprint 0–3 architecture sections that described active `SonioxAsyncV6Provider`, `SonioxRealtimeV6Client`, `LiveSessionCoordinator`, `SONIOX_API_KEY`, remote upload/poll/cleanup state machines, and live WebSocket translation are **superseded by Sprint 3.1**. Historical Sprint 1.1, Sprint 2, Sprint 3, and Sprint 4A implementation details remain archived in their respective sprint reports under `docs/`.
