# Requirements Traceability Matrix

> Current verification (Sprint 3.1, 5 December 2026): Local-first migration on `speakers` above `73bc547`. Release build/publish pass; **192 native Windows** and **99 portable** tests pass (zero failures/skips; 99 shared cases run in both assemblies = **192 distinct automated test cases**, plus **4 executed real CPU inference runs** in `artifacts/sprint-3.1/`). Catalogs have **378** matching keys. Active requirements: **83 FR + 39 NFR = 122** (plus **3 retired FR** and **2 superseded FR + 1 superseded NFR** preserved below). See [Sprint 3.1 implementation report](SPRINT_3_1_IMPLEMENTATION_REPORT.md).

Revision: 5 December 2026. Normative definitions live in [MEETING_ASSISTANT_REQUIREMENTS.md](../MEETING_ASSISTANT_REQUIREMENTS.md); sprint ownership lives in [MEETING_ASSISTANT_ROADMAP.md](../MEETING_ASSISTANT_ROADMAP.md).

## Test Suite Groups (Current Inventory: 192 Windows / 99 Portable)

| Alias / Class | Assembly Scope | Count | Evidence Boundary |
|---|---|---:|---|
| `CoreEngineTests` | Native Windows | 6 | `TranscriptPostProcessor` (fillers, short objections, subword concatenation), `ReportValidator`, `CrashSafePcmWriter`, `SqliteMeetingRepository` WAL/legacy segment translation, `ReportExporter` Markdown |
| `MeetingPipelineTests` | Native Windows | 18 | `JobOrchestrator` local STT -> post-processor -> SQLite -> explicit OpenAI flow, cancellation, concurrency guards, dual-track cached reuse, local-only startup recovery, integrated `OpenAiGpt54MiniProvider` failure preservation, manual speaker attribution, completed & incomplete legacy Soniox meeting migration |
| `LocalTranscriptionTests` | Native Windows | 23 | `LocalModelManager` (missing, download, reuse, incomplete, corrupt, disk full, cancel, confirmed delete, traversal, catalog), `LocalRuntime` GPU block, `WhisperLocalProvider` (`ReadAudio` WAV/PCM resampling & handle disposal, silent audio `tr`/`en`/`auto`, corrupt/empty audio, disposal/pre-cancel, ThreadPool offload & localized runtime failure), legacy DPAPI & settings migration, `Local.*` dynamic relocalization |
| `RecordingLifecycleTests` | Native Windows | 17 | `WasapiDualCaptureEngine` concurrency, start/stop/fault/cancel races, process watch, `CrashSafePcmWriter` salvage (injected capturer doubles) |
| `AiProviderTests` | Native Windows | 24 | `OpenAiGpt54MiniProvider` strict schema, usage extraction, HTTP auth/rate-limit/timeout/refusal/truncation/malformed handling (mocked HTTP) |
| `PlaybackTests` | Native Windows | 4 | `AudioPlaybackService` state transitions, seek clamps, bounded speaker sample across pause/resume, disposal (injected `IWavePlayer`, silent) |
| `BrandingIntegrationTests` | Native Windows | 3 | SVG/PNG dimensions & alpha, 7-frame PE executable icon byte parity, all XAML/C# `DynamicResource`/`AppText` key existence in `tr-TR` & `en-US` |
| `PresentationIntegrationTests` | Native Windows (STA) | 1 | End-to-end offscreen WPF `MainWindow`, `SettingsWindow` (including OpenAI key save & blank-preserve), `ConfirmationDialog`, local navigation, search, speaker rename/exclude/restore/filter, manual per-segment speaker attribution & report staleness, runtime `tr-TR`/`en-US` switching, zero provider calls |
| `PortableBehaviorTests` | Shared (Portable + Native) | 10 | 378-key catalog/placeholder parity, language fallback/persistence, culture formatting vs invariant JSON/fingerprints, grounded citations, portable SQLite round-trip |
| `AudioIntegrityTests` | Shared (Portable + Native) | 10 | RIFF/WAVE validation, malformed/truncated/unsupported rejection, PCM sidecar & meeting-directory association, Turkish error relocalization |
| `TranscriptReviewTests` | Shared (Portable + Native) | 11 | Multilingual TR/EN/mixed deterministic processing, overlap/unknown speakers, speaker rename/exclude/merge/invalid-merge/cancel, manual per-segment speaker attribution (new/existing/reassignment/staleness/restart persistence) |
| `AiOptimizationTests` | Shared (Portable + Native) | 68 | Compact transcript preparation, conservative UTF-8 token estimation, input/output/context budget enforcement, structured validation, prompt untrusted-data framing |
| `InferenceAcceptance` (CLI) | Isolated Native Process | 4 runs | Real `Whisper.net` `1.9.1` CPU inference with `ggml-base.bin` on English `jfk.wav` (`inference-cpu.json`, `inference-final.json`) and CC0 Turkish `tr-tesekkur-ederim-riff.wav` (`inference-turkish.json`, `inference-turkish-auto.json`), `0` HTTP requests & `0` `.NET System.Net` starts |

## Functional Requirement Mapping (`FR-001`–`FR-088`)

| ID | Description | Component | Executed Evidence / Gap | Status | Target Sprint |
|---|---|---|---|---|---|
| FR-001 | Single native desktop instance | `App.OnStartup`; mutex | Window fixture tested; `M01` clean-profile second-instance check pending | IMPLEMENTED / UNVERIFIED | S6 |
| FR-002 | Dashboard counts & recent meetings | `RefreshOverviewAsync` | `PresentationIntegrationTests` counts 1/1/1 | VERIFIED | S1 |
| FR-003 | Local page navigation | `NavigateCommand`; `MainWindow.xaml` | `PresentationIntegrationTests` all 6 pages, 0 network calls | VERIFIED | S1 |
| FR-004 | Orderly exit & resource disposal | `App.OnExit`; `MainWindow.OnClosing`; `WhisperLocalProvider.Dispose` | Engine/provider disposal tested; `M02` live hardware window-close pending | PARTIAL | S6 |
| FR-005 | Preserve recording across navigation | `MainViewModel`; session banner | `PresentationIntegrationTests` active session navigation; real mic pending | PARTIAL | S6 |
| FR-006 | Validate setup & create meeting | `StartCaptureAsync`; `MeetingRecord` | `PresentationIntegrationTests` blank/missing-target & synthetic capture; hardware pending | PARTIAL | S6 |
| FR-007 | Retain meeting metadata | `MeetingRecord`; `UpsertMeetingAsync` | `CoreEngineTests`; full `M04` capture/import metadata round-trip pending | IMPLEMENTED / UNVERIFIED | S5/S6 |
| FR-008 | List stored meetings in history | `Meetings`; `HistoryView` | `PresentationIntegrationTests` | VERIFIED | S5 |
| FR-009 | Search meeting titles locally | `HistorySearch`; `HistoryView.Filter` | `PresentationIntegrationTests` | VERIFIED | S5 |
| FR-010 | Filter history by status | `HistoryStatus`; `HistoryStatuses` | `M05` multi-status filter assertion pending | IMPLEMENTED / UNVERIFIED | S5 |
| FR-011 | Sort history by creation date | `OldestFirst`; `SortHistory` | `M05` multi-date sort assertion pending | IMPLEMENTED / UNVERIFIED | S5 |
| FR-012 | Open selected meeting detail | `SelectedMeeting`; `LoadMeetingDetailAsync` | `PresentationIntegrationTests` | VERIFIED | S5 |
| FR-013 | Persist meetings, canonical transcripts & reports | `SqliteMeetingRepository` | `CoreEngineTests`, `MeetingPipelineTests`, `TranscriptReviewTests` | VERIFIED | S3 |
| FR-014 | Capture microphone with WASAPI | `WasapiDualCaptureEngine`; `MicrophoneTrackCapturer` | `M03` real microphone session pending (`B03`) | IMPLEMENTED / UNVERIFIED | S6 |
| FR-015 | Isolated application capture / explicit fallback | `ProcessLoopbackTrackCapturer`; `AppProcessEnumerator` | `RecordingLifecycleTests` doubles; `M03` Windows 20348+ host check pending | IMPLEMENTED / UNVERIFIED | S6 |
| FR-016 | Simultaneous dual-track capture | `CaptureMode.DualLoopbackAndMic` | Synthetic QPC alignment tested; `M03` real hardware drift check pending | IMPLEMENTED / UNVERIFIED | S6 |
| FR-017 | Audio source & target validation | `AvailableCaptureModes`; `StartCaptureCommand` | `PresentationIntegrationTests`; `MicrophoneOnlyIgnoresAnUnavailableApplicationLeftInSetup` | VERIFIED | S2 |
| FR-018 | Display actual recording & local STT stages | `IsRecording`; `JobProgressEvent`; `WhisperLocalProvider.StageChanged` | Pipeline/UI stage events tested; real hardware session pending | PARTIAL | S6 |
| FR-019 | Display elapsed capture duration | Session clock; `DispatcherTimer` | `M03` 60-second timed hardware tolerance pending | IMPLEMENTED / UNVERIFIED | S6 |
| FR-020 | Display measured audio levels & warnings | `CaptureHealthEvent`; VU properties | `M03` real sound/silence meter check pending | IMPLEMENTED / UNVERIFIED | S6 |
| FR-021 | Safe stop & audio writer drain | `StopCaptureAsync`; `CrashSafePcmWriter` | `RecordingLifecycleTests` concurrent stop/salvage; `M02` live close pending | PARTIAL | S6 |
| FR-022 | Import supported local media | `ImportAudioFileCommand`; `MediaFoundationEncoderService` | `ImportedWavIsEncodedAndItsDurationIsKept`, `AudioIntegrityTests`; MP3/M4A/MP4 dialog matrix `M07` pending | PARTIAL | S6 |
| FR-023 | Play, pause & stop audio | `AudioPlaybackService` | `PlaybackTests` with fake `IWavePlayer`; `M08` audible output pending | IMPLEMENTED / UNVERIFIED | S6 |
| FR-024 | Seek from slider or segment timestamp | `PlaybackPositionMs`; `PlaySegmentCommand` | `PlaybackTests` bounds & `PresentationIntegrationTests`; `M08` audible seek pending | IMPLEMENTED / UNVERIFIED | S6 |
| FR-025 | *(Historical)* Soniox batch transcription | Deleted (`SonioxAsyncV6Provider`) | Superseded by `FR-080`–`FR-085`, `FR-088` | SUPERSEDED | S3.1 |
| FR-026 | Ordered timestamps & stable segment IDs | `WhisperLocalProvider`; `TranscriptPostProcessor`; `SqliteMeetingRepository` | `TranscriptReviewTests`, `CoreEngineTests` subwords, real EN/TR `InferenceAcceptance` | VERIFIED | S3.1 |
| FR-027 | Automatic local anonymous speaker diarization | Planned Sprint 3.2 engine (`docs/LOCAL_DIARIZATION.md`) | `Sherpa-ONNX` evaluated; not integrated in Sprint 3.1; manual fallback `FR-086` active | NOT IMPLEMENTED | S3.2 |
| FR-028 | Render original transcript & legacy translations | `Captions`; `LoadMeetingDetailAsync` | `PresentationIntegrationTests`, `CoreEngineTests` | VERIFIED | S3 |
| FR-029 | Search transcript text locally | `TranscriptSearchQuery`; `ApplyTranscriptFilter` | `PresentationIntegrationTests` | VERIFIED | S3 |
| FR-030 | Review filler & excluded speech non-destructively | `HideFillers`; `HideExcludedSpeech`; `ToggleSegmentInReportCommand` | `CoreEngineTests`, `MeetingPipelineTests`; `M09` manual UI walkthrough pending | PARTIAL | S5/S6 |
| FR-031 | Optional transcript text correction | `EditedText` / `EffectiveText` | Model property only; SHOULD scope deferred (`M10`) | PARTIAL | Deferred |
| FR-032 | Local transcription errors, cancel & track reuse | `JobOrchestrator`; `CancelMeeting`; `stt_track_results` | `UserCanCancelActiveLocalWorkAndExplicitlyRetry`, `DualChannelRetryUsesPersistedTrackResult...`, `FailedJobCannotPersist...`; interactive cancel check manual | PARTIAL | S3.1/S6 |
| FR-033 | Anonymous/manual speaker labels without identity claims | `TranscriptPostProcessor`; `Local.ManualSpeakers` | `TranscriptReviewTests`, UI disclosure in `MainWindow` & `SettingsWindow` | VERIFIED | S3.1 |
| FR-034 | Rename speaker persistently | `RenameSpeakerAsync`; `SaveSpeakerNameCommand` | `TranscriptReviewTests`, `PresentationIntegrationTests` | VERIFIED | S3 |
| FR-035 | Play bounded speaker channel sample | `PlaySpeakerSampleCommand`; `AudioPlaybackService` | `PlaybackTests` sample bound; `M08` audible channel output pending | IMPLEMENTED / UNVERIFIED | S6 |
| FR-036 | Confirmed speaker merge & invalid-target rejection | `MergeSpeakerAsync`; `MergeSpeakerCommand` | `TranscriptReviewTests` (`self`, `missing`, `cross-meeting`, `filtered`, cancel); `M11` modal click manual | PARTIAL | S6 |
| FR-037 | Exclude speaker from report input | `SetSpeakerFilteredAsync`; `ToggleSpeakerInReportCommand` | `MeetingPipelineTests`, `TranscriptReviewTests`, `PresentationIntegrationTests` | VERIFIED | S3 |
| FR-038 | Restore excluded speaker | `FilteredSpeakers`; `ToggleSpeakerInReportCommand` | `TranscriptReviewTests`, `PresentationIntegrationTests` | VERIFIED | S3 |
| FR-039–FR-047 | OpenAI summary, topics, decisions, actions, assignees, deadlines, consensus, disagreements, questions | `OpenAiGpt54MiniProvider`; `ReportValidator` | `AiProviderTests` & `AiOptimizationTests` mocked contracts; `B02` authorized live semantic evaluation pending | IMPLEMENTED / UNVERIFIED | S4B/S6 |
| FR-048 | Validate report evidence quotes against active segments | `ReportValidator.ValidateAndSanitize` | `CoreEngineTests`, `PortableBehaviorTests`, `AiOptimizationTests` | VERIFIED | S4A |
| FR-049 | Equivalent Turkish & English report fields | Strict JSON schema; `LocalizedText` | `AiProviderTests`, `PresentationIntegrationTests`; `B02` live semantic review pending | PARTIAL | S4B/S6 |
| FR-050 | Explicit analysis queue & `Local.ReviewFirst` guard | `RunOrRefreshAnalysisCommand`; `WriteReportAsync` | `MeetingPipelineTests` concurrency/reuse, `PresentationIntegrationTests`; full policy cache S4B | PARTIAL | S4B |
| FR-051 | Stale report warning on transcript/speaker edits | `IsReportStale`; `ComputeInputFingerprint` | `TranscriptReviewTests`, `PresentationIntegrationTests` (including manual segment attribution); model/prompt policy S4B | PARTIAL | S4B |
| FR-052 | Seven structured report sections & action table | `ProjectReportSections`; `MainWindow.xaml` | `PresentationIntegrationTests` | VERIFIED | S5 |
| FR-053 | Local report language switch & side-by-side view | `ReportLanguageIndex`; section collections | `PresentationIntegrationTests` (0 provider calls) | VERIFIED | S5 |
| FR-054 | Evidence-to-segment scroll & audio seek | `OpenEvidenceCommand`; virtualized `TranscriptList` | `PresentationIntegrationTests` routing; `M08` audible seek pending | PARTIAL | S5/S6 |
| FR-055 | Export stored results to Markdown | `ReportExporter.BuildMarkdown` | `CoreEngineTests`, `MeetingPipelineTests`; `M13` native save dialog pending | PARTIAL | S5 |
| FR-056 | Export stored results to JSON | `ReportExporter.BuildJson` | `M13` dedicated JSON contract/file test pending | IMPLEMENTED / UNVERIFIED | S5 |
| FR-057 | Searchable read-only tasks view | `RefreshOverviewAsync`; `TasksView` | `PresentationIntegrationTests` | VERIFIED | S5 |
| FR-058 | Configure audio & recording options | `SettingsWindow`; `AppSettings` | `M14` full audio-option relaunch matrix pending | IMPLEMENTED / UNVERIFIED | S5 |
| FR-059 | *(Historical)* Configure Soniox access | Removed (`SonioxKeyBox`) | Retired in Sprint 3.1; no transcription API key (`FR-088`) | RETIRED | S3.1 |
| FR-060 | Configure OpenAI key & display model | `SettingsWindow` (`OpenAiKeyBox`, `OnSaveClick`) | `PresentationIntegrationTests` verifies key save, blank-preserve & missing-key guard; live model access S4B | PARTIAL | S4B/S5 |
| FR-061 | CurrentUser DPAPI protection & legacy key purge | `DpapiSecretStore` | `LocalTranscriptionTests` DPAPI round-trip & `SonioxApiKey` purge; `M15` wrong-user OS profile pending | PARTIAL | S5 |
| FR-062 | Display storage path & open folder | `StorageDirectory`; `OpenRecordingsFolderCommand` | `M14` interactive folder-open check pending | IMPLEMENTED / UNVERIFIED | S5 |
| FR-063 | Bounded advanced diagnostics | `DiagnosticsLog`; `AppText.TranslateMessage` | `PresentationIntegrationTests`, `AudioIntegrityTests`; `M15` full redaction audit pending | PARTIAL | S5 |
| FR-064 | *(Historical)* Optional Soniox live captions/translation | Deleted (`SonioxRealtimeV6Client`, `LiveSessionCoordinator`) | Retired in Sprint 3.1 per local-first architecture | RETIRED | S3.1 |
| FR-065 | *(Historical)* Floating caption window | Trigger removed from `MainWindow.xaml` | Retired in Sprint 3.1 (depended on `FR-064`) | RETIRED | S3.1 |
| FR-066 | Glossary terms as local Whisper prompt context | `WhisperLocalProvider` (`WithPrompt`) | Builder wiring implemented (`<= 64` terms / `1024` chars); real lexical accuracy evaluation S3.2 | PARTIAL | S3.2 |
| FR-067 | *(Historical)* Hybrid-room Soniox diarization toggle | Collapsed (`LocalMultiSpeaker`) | Superseded by `FR-027` (auto local diarization) & `FR-086` (manual attribution) | SUPERSEDED | S3.1 |
| FR-068 | Export raw recorded PCM tracks as WAV | `ExportRecordedWavCommand`; `WrapPcmToWav` | `CoreEngineTests` WAV wrap; `M13` UI export check pending | PARTIAL | S5 |
| FR-069 | Explicit OpenAI authorization & local-only recovery | `JobOrchestrator`; `RunOrRefreshAnalysisCommand` | `LegacyAutomaticSettingCannotAuthorizeAnalysis`, `StartupRecoveryNeverInvokesProviders...` | VERIFIED | S2/S4A |
| FR-070 | Product branding across UI surfaces | `BrandLogo`; `MainWindow`; `SettingsWindow` | `BrandingIntegrationTests`, offscreen renders; taskbar/Alt+Tab manual | PARTIAL | S6 |
| FR-071 | Editable vector logo & PNG assets | `Assets/Branding` | `OriginalBrandingAssetsHaveRequiredDimensionsAndTransparency` | VERIFIED | S1.1 |
| FR-072 | Multi-resolution embedded Windows icon | `app.ico`; `ApplicationIcon` | `CompiledExecutableContainsAllSevenOriginalIconFrames`; shell cache manual | PARTIAL | S6 |
| FR-073 | Complete UTF-8 Turkish UI catalog | `tr-TR.json` (378 keys) | `PortableBehaviorTests`, `BrandingIntegrationTests`, UTF-8 scan; desktop walkthrough manual | PARTIAL | S6 |
| FR-074 | Equivalent English UI catalog | `en-US.json` (378 keys) | `PortableBehaviorTests`, `BrandingIntegrationTests`, offscreen renders; desktop walkthrough manual | PARTIAL | S6 |
| FR-075 | Immediate runtime UI language switch | `LocalizationService.SaveAndApply`; `AppText` | `PresentationIntegrationTests`, `LegacySettingsJsonLoadsCleanlyAndLocalEnvelopesRelocalize` | VERIFIED | S1.1/S3.1 |
| FR-076 | Persist UI language with safe fallback | `AppSettings.ApplicationLanguage` | `PortableBehaviorTests`, `PresentationIntegrationTests` | VERIFIED | S1.1 |
| FR-077 | Keep UI language independent of speech/transcripts | `ApplicationLanguage` vs `PreferredLanguage` | `PresentationIntegrationTests`, `PortableBehaviorTests` | VERIFIED | S1.1 |
| FR-078 | Keep UI language independent of report language | `ReportLanguageIndex` | `PresentationIntegrationTests` | VERIFIED | S1.1 |
| FR-079 | Localize states, `Local.*` errors & dialogs | `AppText`; `ConfirmationDialog` | `LocalTranscriptionTests`, `AudioIntegrityTests`, `PresentationIntegrationTests`; live desktop review pending | PARTIAL | S6 |
| FR-080 | Local speech-to-text via Whisper.NET CPU | `WhisperLocalProvider`; `JobOrchestrator` | Real `base` CPU inference on `jfk.wav` & `tr-tesekkur-ederim-riff.wav` + pipeline tests; `small` & long audio S3.2/S6 | PARTIAL | S3.1/S3.2 |
| FR-081 | Multilingual `tr`/`en`/`auto` local model support | `LocalModelManager.Catalog`; `WhisperLocalProvider` | `ModelSelectionIsMultilingualAndDefaultIsSmall`, `SilentAudio...`, real EN (`en`) & TR (`tr`, `auto`) `base` runs; mixed/long corpus S3.2 | PARTIAL | S3.1/S3.2 |
| FR-082 | Local model download, SHA-256 verify, delete & reuse | `LocalModelManager`; `SettingsWindow` | 8 `LocalTranscriptionTests` model cases + offscreen `SettingsWindow`; interactive UI download check manual | PARTIAL | S3.1/S6 |
| FR-083 | Explicit model download authorization only | `LocalModelManager.RequireReadyAsync` | `MissingModelNeverStartsNetwork`, startup inspection | VERIFIED | S3.1 |
| FR-084 | Verified CPU runtime & disabled unsafe GPU | `LocalRuntime`; `WhisperLocalProvider` | `UnverifiedGpuCannotEnableUnsafeBackend`, `RuntimeInitializationFailure...`, real CPU runs | VERIFIED | S3.1 |
| FR-085 | Offline transcription after model installation | `WhisperLocalProvider`; `InferenceAcceptance` | `0` HTTP calls & `0` `.NET System.Net` starts across 3 isolated real CPU runs; OS-disconnected desktop check S6 | PARTIAL | S3.1/S6 |
| FR-086 | Manual per-segment speaker attribution | `AssignSegmentSpeakerAsync`; `AssignSegmentSpeakerCommand` | `TranscriptReviewTests` (portable+native), `MeetingPipelineTests`, `PresentationIntegrationTests`; interactive click session S6 | PARTIAL | S3.1/S6 |
| FR-087 | Legacy Soniox meeting, settings & DPAPI migration | `SqliteMeetingRepository`; `DpapiSecretStore`; `JobOrchestrator` | `CompletedLegacySonioxMeeting...`, `InterruptedLegacyMetadata...`, `LegacyCredentialsAreRemoved...`, `LegacySettingsJson...` | VERIFIED | S3.1 |
| FR-088 | No transcription API key & no cloud fallback | `ServiceCollectionExtensions`; `SettingsWindow`; `MainViewModel` | Source/DI/config audit, `EmptySecrets` pipeline & UI tests | VERIFIED | S3.1 |

## Non-Functional Requirement Mapping (`NFR-001`–`NFR-040`)

| ID | Description | Component | Executed Evidence / Gap | Status | Target Sprint |
|---|---|---|---|---|---|
| NFR-001 | First-time bilingual desktop usability | WPF views & resources | Offscreen renders; `M17` 3-user usability test pending | PARTIAL | S6 |
| NFR-002 | Desktop resizing, virtualization & scaling | `MainWindow` grids; virtualized `TranscriptList` | Fixed `StackPanel` regression around `TranscriptList`; offscreen `1024`–`1920` & `100/125/150%` pass; physical DPI pending | PARTIAL | S6 |
| NFR-003 | Interactive startup/search benchmark (`1,000` meetings) | Profiling harness | `M18` benchmark not yet executed | NOT IMPLEMENTED | S6 |
| NFR-004 | Desktop & 60-min capture/`small`-model memory benchmark | Profiling harness | Short `base` CLI peak WS ~`377 MiB` measured; 60-min desktop/`small` benchmark `M18` pending | NOT IMPLEMENTED | S3.2/S6 |
| NFR-005 | Capture reliability & overload warnings | `CrashSafePcmWriter`; health events | Synthetic gap/salvage tests pass; 60-min hardware endurance `M03` pending | PARTIAL | S6 |
| NFR-006 | Consistent transactional SQLite WAL persistence | `SqliteMeetingRepository` | `CoreEngineTests`, `TranscriptReviewTests`, `PortableBehaviorTests` | VERIFIED | S3.1 |
| NFR-007 | Explicit local audio & external OpenAI data boundaries | `Local.Privacy`; `OpenAiGpt54MiniProvider` | Raw audio strictly local; local encryption/retention guidance `M15` pending | PARTIAL | S6 |
| NFR-008 | DPAPI key security & zeroed plaintext buffers | `DpapiSecretStore`; `SettingsWindow` | DPAPI round-trip, `SonioxApiKey` purge & UI save verified; wrong-user profile & full canary log check `M15` pending | PARTIAL | S5/S6 |
| NFR-009 | Local recovery & per-track result reuse | `RecoverPendingJobsAsync`; `stt_track_results` | `ReopeningDatabaseRecoversInterruptedRecording...`, `DualChannelRetryUsesPersistedTrackResult...`; real crash test pending | PARTIAL | S6 |
| NFR-010 | MVVM & native local-first service boundaries | Solution/DI structure | Release build 0 warnings/errors; no web/Python/cloud-STT layer | VERIFIED | S3.1 |
| NFR-011 | Keyboard & screen-reader accessibility | WPF `AutomationProperties` | Automation labels present; physical keyboard/screen-reader audit `M17` pending | PARTIAL | S6 |
| NFR-012 | Reproducible zero-paid-API test suites | `Tests` & `Portable.Tests` | 192 native + 99 portable pass in Release with 0 paid API calls | VERIFIED | S3.1 |
| NFR-013 | Zero LLM calls for ordinary desktop & local STT work | `MainViewModel`; `JobOrchestrator` | Provider spies in `PresentationIntegrationTests` & `MeetingPipelineTests` = 0; manual desktop check pending | PARTIAL | S4B/S6 |
| NFR-014 | Configurable OpenAI input/output token budgets | `TokenBudget`; `AnalysisProviderOptions` | `AiOptimizationTests` + integrated budget block (0 HTTP); UI settings & live model capacity S4B | PARTIAL | S4B |
| NFR-015 | Full input & policy-version report cache | `ComputeInputFingerprint`; `WriteReportAsync` | Input + model reuse verified; prompt/schema/preprocessing version identity S4B | PARTIAL | S4B |
| NFR-016 | Duplicate concurrent job/analysis prevention | `JobOrchestrator._scheduled`; `WhisperLocalProvider._gate` | `TenPendingAnalysisRequestsShareOneProviderCall...`, `ConcurrentRequestsDoNotDuplicateTranscription...` | VERIFIED | S4A/S3.1 |
| NFR-017 | Separate local resource, model download & OpenAI token accounting | `AnalysisUsage`; `LocalModelManager.StorageBytes` | Soniox billing removed; per-request usage extracted; persistent usage storage S4B | PARTIAL | S4B |
| NFR-018 | *(Historical)* Soniox error & retry bounds | Deleted (`SonioxAsyncV6Provider`) | Superseded by `NFR-036`, `NFR-038`, `NFR-039` | SUPERSEDED | S3.1 |
| NFR-019 | Bounded OpenAI failures preserving transcripts/reports | `OpenAiGpt54MiniProvider`; `ProcessCoreAsync` | `AiProviderTests` (24) + `IntegratedAiFailurePreservesCanonicalIdsAndPreviousReport` (3); live HTTP S4B/S6 | PARTIAL | S4B |
| NFR-020 | Diagnostics with sensitive-data redaction | `DiagnosticsLog`; `ILogger` | Scoped error checks pass; comprehensive canary export/log audit `M15` pending | PARTIAL | S5 |
| NFR-021 | Clean-machine Windows `x64` distribution | `artifacts/sprint-3.1/publish` | Local `win-x64` publish & native DLL layout verified; clean-OS `.NET 10` + VC++ (`VCOMP140.DLL`) test `M21` not executed | NOT IMPLEMENTED | S6 |
| NFR-022 | Corrupt settings & write-failure handling | `AppSettings`; `LocalizationService` | Legacy settings JSON & language-save rollback tested; denied-write matrix `M14` pending | PARTIAL | S5 |
| NFR-023 | Oversized transcript preflight control | `TokenBudget`; `OpenAiGpt54MiniProvider` | Over-budget preflight blocks with 0 HTTP calls; chunking deferred | PARTIAL | S4B |
| NFR-024 | AI draft grounding limits & bilingual review | `ReportValidator`; draft UI | Exact-quote & weekday checks pass; real semantic evaluation corpus `B02` pending | PARTIAL | S4B/S6 |
| NFR-025 | 378-key catalog parity & UTF-8 integrity | `tr-TR.json`; `en-US.json` | `PortableBehaviorTests`, `BrandingIntegrationTests`, UTF-8/mojibake audit | VERIFIED | S3.1 |
| NFR-026 | Centralized zero-API UI localization | `AppText`; `LocalizationService` | Shared XAML + embedded catalogs | VERIFIED | S1.1 |
| NFR-027 | Culture formatting with invariant serialized data | `UiValueConverter`; fingerprints | `PortableBehaviorTests`, `PresentationIntegrationTests` | VERIFIED | S1.1 |
| NFR-028 | Scalable vector/ICO branding | `Assets/Branding` | Asset/PE tests & offscreen renders pass; live Windows shell cache manual | PARTIAL | S6 |
| NFR-029 | Non-disruptive runtime language switching | `MainViewModel.RefreshLanguage`; `AppText` | Offscreen active-state & `Local.*` envelope relocalization verified; live WASAPI switch manual | PARTIAL | S6 |
| NFR-030 | Zero external calls on UI language switch | `LocalizationService` | `PresentationIntegrationTests` spies = 0 | VERIFIED | S1.1 |
| NFR-031 | Reproducible locked Docker test configuration | `Dockerfile`; `packages.lock.json` | Locked host restore/test (99) & `docker compose config` pass; Linux daemon unavailable | PARTIAL | S6 |
| NFR-032 | Container privilege & resource restrictions | `compose.yaml` (`SONIOX_API_KEY` removed) | Non-root `1654:1654`, `network_mode: none`, `read_only: true`, resource caps validated; runtime pending | PARTIAL | S6 |
| NFR-033 | Exclude user data, keys & model weights from Docker | `.dockerignore` | Default-deny + `**/models/`, `**/*.bin`, `**/*.onnx`, `**/*.download` verified | PARTIAL | S3.1/S6 |
| NFR-034 | Portable `net10.0` tests with Windows boundaries | `MeetingAssistant.Portable.Tests` | 99 portable tests pass on Windows host without WPF/WASAPI/Whisper DLLs; Linux run pending | PARTIAL | S6 |
| NFR-035 | Native Windows runtime & device boundary | `net10.0-windows` projects | 192 Windows tests + Release publish pass; physical devices pending | PARTIAL | S6 |
| NFR-036 | Local inference thread bounds, UI responsiveness & benchmarks | `WhisperLocalProvider`; `InferenceAcceptance` | ThreadPool offload test + `2`-thread `base` EN (`3.92s`–`4.76s`, RTF `0.36`–`0.43`) & TR (`3.33s`) runs; `small`/long benchmarks S3.2/S6 | PARTIAL | S3.1/S3.2 |
| NFR-037 | Model free-space check, `.download` atomicity & SHA-256 integrity | `LocalModelManager` | 8 unit tests + real `ggml-base.bin` SHA-256 check | VERIFIED | S3.1 |
| NFR-038 | Bundled `win-x64` CPU Whisper DLLs & GPU crash guard | `Whisper.net.Runtime` `1.9.1`; `LocalRuntime` | Publish DLL/PE import audit + `LocalRuntime` tests; clean-machine VC++/`VCOMP140.DLL`/AVX2 check S6 | PARTIAL | S3.1/S6 |
| NFR-039 | Raw-audio local privacy & offline inference verification | `WhisperLocalProvider`; `InferenceAcceptance` | `0` HTTP calls & `0` `.NET System.Net` socket/DNS/HTTP starts in isolated process; disconnected-OS check S6 | PARTIAL | S3.1/S6 |
| NFR-040 | Permissive OSS & model licensing compliance | `Whisper.net` (MIT); `whisper.cpp` GGML (MIT) | Verified package & Hugging Face `ggerganov/whisper.cpp` MIT metadata | VERIFIED | S3.1 |

## Open Blockers and Deferred Verification Gates

| ID | Description | Owning Sprint |
|---|---|---|
| B02 | Authorized OpenAI API access and bounded evaluation budget not used during offline/zero-paid-call development | S4B / S6 |
| B03 | Active user computer safety restrictions prohibit microphone/system audio capture, audible playback, foreground GUI input injection, and Docker Desktop/OS restarts | S6 |
| B04 | `Whisper.net.Runtime.Vulkan` `1.9.1` native `0xC0000005` access violation on host iGPU (`AMD Ryzen 7 5700U`, Windows 10 `19045`); GPU disabled in favor of verified CPU path | S3.2 (optional) |
| B05 | Automatic local speaker diarization engine (`Sherpa-ONNX` vs `Microsoft.ML.OnnxRuntime` `1.19.2` native coexistence & model licensing) not integrated in Sprint 3.1; manual attribution fallback active | S3.2 |
| B06 | Existing `dockerDesktopLinuxEngine` named pipe unavailable (`docker version` server error); host portable workflow passes, actual Linux container execution blocked | S6 |
