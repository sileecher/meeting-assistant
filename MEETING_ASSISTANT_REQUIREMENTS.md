# Meeting Assistant Requirements

> Current verification (Sprint 3.1, 5 December 2026): Local-first migration is implemented on branch `speakers` above pre-migration checkpoint `73bc547`. Soniox active transcription/streaming is removed; `Whisper.net` `1.9.1` local CPU inference, `LocalModelManager`, manual per-segment speaker attribution, and legacy migration are integrated. Release build/publish pass; **192 Windows** and **99 portable** tests pass with zero failures/skips. Catalogs have **378** matching keys. Actual `base` CPU inference passed on English (`jfk.wav`) and CC0 Turkish (`tr-tesekkur-ederim-riff.wav`) samples with zero network starts. Automatic local diarization, GPU acceleration, physical recording/playback, authorized live OpenAI, clean-machine distribution, and Linux Docker runtime remain open. See [Sprint 3.1 implementation report](docs/SPRINT_3_1_IMPLEMENTATION_REPORT.md).

Revision: 5 December 2026 (Sprint 3.1 local-first realignment). Historical Sprint 0–3 requirement counts and statuses are preserved in historical sections and sprint reports.

## Vision and MVP scope

Meeting Assistant is a native Windows desktop application for recording or importing meetings locally, transcribing speech locally with `Whisper.NET` on CPU, reviewing timestamped speech with local speaker management and manual per-segment speaker attribution, and generating grounded Turkish/English OpenAI report drafts only upon explicit user authorization.

**Mandatory workflow:**
`WASAPI / Audio Import -> Local Audio Validation -> Local Audio Preparation -> Whisper.NET Local Inference -> Local Speaker Attribution -> Canonical Transcript -> SQLite Persistence -> Local Transcript Review -> Explicit OpenAI Analysis -> Structured Meeting Report -> Local Presentation and Export`

**Permanent stack:** C#, .NET 10 (`net10.0-windows`), WPF/XAML, MVVM, SQLite WAL, WASAPI and process loopback, Windows Media Foundation, `Whisper.net` / `Whisper.net.Runtime` (`1.9.1` CPU baseline), manual speaker attribution fallback (with future local anonymous diarization in Sprint 3.2), OpenAI structured analysis adapter (the sole external inference API), Turkish and English UI localization, original branding/Windows icon, and portable `net10.0` / Docker test support.

**Strictly out of scope:** Soniox (removed completely — not retained as optional, fallback, live, or translation provider), WhisperX, Python workers, FastAPI, web/Electron frontends, additional cloud transcription or cloud diarization APIs, external translation APIs, RAG/vector databases, autonomous AI agents, and local LLM servers. Raw meeting audio is never transmitted to any external inference service. Model download from pinned Hugging Face artifacts is an explicit one-time setup action, not paid inference.

## Status definitions and accounting rules

- **VERIFIED**: the stated narrow behavior has current executed test evidence, build/publish inspection, or bounded real local CPU inference evidence; it never implies unexecuted hardware, clean-machine, long-recording, or live paid API certification.
- **IMPLEMENTED / UNVERIFIED**: real production code exists, but its target hardware/live/end-to-end acceptance scenario has not yet been executed.
- **PARTIAL**: implemented and tested subsets exist, with explicit remaining acceptance or scale gaps.
- **NOT IMPLEMENTED**: the required production capability or benchmark measurement is not yet built/executed.
- **BLOCKED**: an external/environmental or native-runtime constraint prevents safe completion or execution.
- **SUPERSEDED**: historical requirement replaced by local-first Sprint 3.1 requirement(s); ID preserved for traceability, excluded from active totals.
- **RETIRED**: obsolete cloud-specific requirement intentionally removed by the local-first architecture; ID preserved for traceability, excluded from active totals.

IDs are never renumbered or reused for unrelated functionality:
- Original Sprint 0 baseline: `FR-001`–`FR-069` (69) and `NFR-001`–`NFR-024` (24).
- Sprint 1.1 additions: `FR-070`–`FR-079` (+10 = 79) and `NFR-025`–`NFR-035` (+11 = 35).
- Sprint 3.1 local-first realignment: retires **3 FR** (`FR-059`, `FR-064`, `FR-065`), supersedes **2 FR** (`FR-025`, `FR-067`) and **1 NFR** (`NFR-018`), and adds **9 FR** (`FR-080`–`FR-088`) and **5 NFR** (`NFR-036`–`NFR-040`).
- Current cataloged IDs: **88 FR** (**83 active**, **3 retired**, **2 superseded**) and **40 NFR** (**39 active**, **0 retired**, **1 superseded**).

See [traceability](docs/REQUIREMENTS_TRACEABILITY_MATRIX.md) for exact test mappings and open gates.

## Functional requirements

### A. Application and Navigation

| ID | Requirement | Priority | Implementation Status | Related Component | Acceptance Criteria |
|---|---|---|---|---|---|
| FR-001 | Start one native Windows desktop instance. | MUST | IMPLEMENTED / UNVERIFIED | `Wpf/App.OnStartup`; named mutex | On a clean profile one window opens without API keys; a second launch exits with an explanation. |
| FR-002 | Show database-derived dashboard counts and recent meetings. | MUST | VERIFIED | `RefreshOverviewAsync`; `RecentMeetings` | One saved meeting/report/action yields counts 1/1/1 and that recent meeting. |
| FR-003 | Navigate between primary WPF pages locally. | MUST | VERIFIED | `NavigateCommand`; `MainWindow.xaml` | Home, setup, history, tasks, settings and detail change `CurrentPage` in the existing window with zero external calls. |
| FR-004 | Coordinate orderly application exit and service disposal. | MUST | PARTIAL | `App.OnExit`; `MainWindow.OnClosing`; `WhisperLocalProvider.Dispose` | Idle/start/record/stop exit waits for supported shutdown and disposes native resources without unhandled exceptions. |
| FR-005 | Preserve active recording when navigating. | MUST | PARTIAL | Singleton `MainViewModel`; session banner | During real recording navigate home and return; the same session continues and audio remains recoverable. |

### B. Meeting Management

| ID | Requirement | Priority | Implementation Status | Related Component | Acceptance Criteria |
|---|---|---|---|---|---|
| FR-006 | Create a meeting after validating setup. | MUST | PARTIAL | `StartCaptureAsync`; `MeetingRecord` | Blank title/missing target is rejected; valid capture creates one persisted meeting ID without requiring API keys. |
| FR-007 | Retain meeting title, date, duration and audio source metadata. | MUST | IMPLEMENTED / UNVERIFIED | `MeetingRecord`; `UpsertMeetingAsync` | Reopen a recorded/imported meeting and compare all metadata to saved values. |
| FR-008 | List stored meetings in history. | MUST | VERIFIED | `Meetings`; `HistoryView`; `ListMeetingsAsync` | Persisted fixture meetings appear after initialization. |
| FR-009 | Search meeting titles locally. | MUST | VERIFIED | `HistorySearch`; `HistoryView.Filter` | Matching and absent title phrases produce expected nonempty/empty results locally. |
| FR-010 | Filter history by actual processing status. | MUST | IMPLEMENTED / UNVERIFIED | `HistoryStatus`; `HistoryStatuses` | Two different stored statuses filter correctly; All restores both. |
| FR-011 | Sort history by creation date in either direction. | MUST | IMPLEMENTED / UNVERIFIED | `OldestFirst`; `SortHistory` | Three `CreatedAt` values sort newest first by default and oldest first when selected. |
| FR-012 | Open the selected stored meeting detail. | MUST | VERIFIED | `SelectedMeeting`; `LoadMeetingDetailAsync` | Fixture loads its canonical transcript, speakers and latest report locally without API keys. |
| FR-013 | Persist meetings, canonical transcripts and reports locally. | MUST | VERIFIED | `IMeetingRepository`; `SqliteMeetingRepository` | Saved `AsyncRefined` segments remain canonical across reopen, legacy initialization and report retrieval. |

### C. Audio Capture and Playback

| ID | Requirement | Priority | Implementation Status | Related Component | Acceptance Criteria |
|---|---|---|---|---|---|
| FR-014 | Capture microphone audio with WASAPI. | MUST | IMPLEMENTED / UNVERIFIED | `WasapiDualCaptureEngine`; `MicrophoneTrackCapturer` | A real microphone session yields nonempty playable PCM and track metadata. |
| FR-015 | Capture a selected application without automatic source substitution. | MUST | IMPLEMENTED / UNVERIFIED | `ProcessLoopbackTrackCapturer`; `AppProcessEnumerator` | Supported process-tree capture is isolated; unsupported capture fails safely unless fallback is explicitly requested and warned. |
| FR-016 | Capture microphone and application tracks in one session. | MUST | IMPLEMENTED / UNVERIFIED | `CaptureMode.DualLoopbackAndMic` | Both real channels are playable; measure alignment/drift against a timed reference. |
| FR-017 | Select and validate audio source and required target. | MUST | VERIFIED | `AvailableCaptureModes`; `SelectedApp`; `StartCaptureCommand` | Application-only without a target is rejected before capture; microphone mode ignores stale app selections. |
| FR-018 | Display actual recording and local processing state. | MUST | PARTIAL | `IsRecording`; `JobProgressEvent`; `WhisperLocalProvider.StageChanged` | Engine and local transcription events drive recording/encoding/loading/CPU-progress states honestly. |
| FR-019 | Display elapsed capture duration. | MUST | IMPLEMENTED / UNVERIFIED | Capture session clock and `DispatcherTimer` | UI duration differs by at most 2 seconds from a timed 60-second recording (proposed tolerance). |
| FR-020 | Display measured audio levels and capture warnings. | MUST | IMPLEMENTED / UNVERIFIED | `CaptureHealthEvent`; `RemoteVuPercent`; `LocalVuPercent` | Sound/silence changes only the matching channel meter; silence/backlog warnings are observable. |
| FR-021 | Stop capture safely and drain audio writers. | MUST | PARTIAL | `StopCaptureAsync`; `MainWindow.OnClosing`; `CrashSafePcmWriter` | Stop/close during start, record and stop preserve recoverable PCM/meta and prevent a second session. |
| FR-022 | Import supported audio or video with audio locally. | MUST | PARTIAL | `ImportAudioFileCommand`; `MediaFoundationEncoderService` | WAV/MP3/M4A/MP4 import within duration limit; empty, unsupported and overlong input fails visibly before transcription. |
| FR-023 | Play, pause and stop stored meeting audio. | MUST | IMPLEMENTED / UNVERIFIED | `AudioPlaybackService`; playback commands | On a real output device play is audible, pause retains position and stop resets it. |
| FR-024 | Seek from the slider or a transcript timestamp. | MUST | IMPLEMENTED / UNVERIFIED | `PlaybackPositionMs`; `PlaySegmentCommand` | Audible playback begins within 500 ms of a known segment timestamp (proposed tolerance). |

### D. Transcription (Realigned for Local-First Architecture)

| ID | Requirement | Priority | Implementation Status | Related Component | Acceptance Criteria |
|---|---|---|---|---|---|
| FR-025 | *(Historical)* Generate final speech transcripts through Soniox batch processing. | MUST | SUPERSEDED | Superseded by `FR-080`–`FR-085` and `FR-088` | Superseded in Sprint 3.1 by local `Whisper.NET` CPU inference; Soniox batch adapter deleted. |
| FR-026 | Preserve ordered timestamps and stable segment references. | MUST | VERIFIED | `WhisperLocalProvider`; `TranscriptPostProcessor`; `SqliteMeetingRepository` | Local token timestamps are clamped/ordered deterministically and speaker edits/merges/attributions retain original segment IDs. |
| FR-027 | Provide automatic local anonymous speaker diarization without identity claims. | MUST | NOT IMPLEMENTED | Planned Sprint 3.2 local diarization engine (`docs/LOCAL_DIARIZATION.md`) | Multi-speaker local audio yields anonymous speaker clusters aligned to segments without claiming real-world identity; manual fallback `FR-086` active today. |
| FR-028 | Render original transcript text and legacy stored translations without altering source speech. | MUST | VERIFIED | `Captions`; `CaptionDisplayItem`; transcript tab | Stored segment text, speaker label, timestamp, and any historical `segment_translations` render locally without mutating source text. |
| FR-029 | Search transcript text locally. | MUST | VERIFIED | `TranscriptSearchQuery`; `ApplyTranscriptFilter` | Matching query returns matching segments; absent query returns empty; zero external requests. |
| FR-030 | Review filler and excluded speech without deleting source text. | MUST | PARTIAL | `HideFillers`; `HideExcludedSpeech`; `ToggleSegmentInReportCommand` | View filters do not delete speech; exclusion affects OpenAI input while source text remains exportable. |
| FR-031 | Support explicit transcript text correction preserving original data. | SHOULD | PARTIAL | `EditedText` / `EffectiveText`; deferred UI command | Domain fields exist; full edit UI/command preserving original text/IDs and invalidating reports remains deferred SHOULD work. |
| FR-032 | Handle local transcription errors, cancellation, and durable track/transcript reuse. | MUST | PARTIAL | `JobOrchestrator`; `CancelMeeting`; `stt_track_results` | Missing/invalid models or corrupt audio fail visibly and preserve audio/existing reports; active local work cancels cleanly; retries reuse completed per-track results; completed canonical transcripts are not retranscribed. |

### E. Speaker Management

| ID | Requirement | Priority | Implementation Status | Related Component | Acceptance Criteria |
|---|---|---|---|---|---|
| FR-033 | Show anonymous or user-assigned speaker labels without automatic identity claims. | MUST | VERIFIED | `SpeakerItemViewModel`; `TranscriptPostProcessor`; `Local.ManualSpeakers` | Local Whisper outputs `speaker_unknown` marked for review; UI discloses absence of automatic diarization and never claims biometric identity. |
| FR-034 | Rename a speaker persistently. | MUST | VERIFIED | `SaveSpeakerNameCommand`; `RenameSpeakerAsync` | Renaming updates persisted `display_name`, preserves segment IDs/text, and updates report staleness locally. |
| FR-035 | Listen to a bounded sample from the correct speaker channel. | MUST | IMPLEMENTED / UNVERIFIED | `PlaySpeakerSampleCommand`; `AudioPlaybackService` | Speaker sample plays from the matching track within its bounded `<= 5s` interval on real output hardware. |
| FR-036 | Merge duplicate speakers after confirmation and reject invalid targets. | MUST | PARTIAL | `MergeSpeakerCommand`; `MergeSpeakerAsync` | Self, missing, cross-meeting and filtered merges reject without mutation; confirmed merge retains segment IDs; interactive click check manual. |
| FR-037 | Exclude a speaker from report input. | MUST | VERIFIED | `ToggleSpeakerInReportCommand`; `SetSpeakerFilteredAsync` | Persisted filtered speaker is omitted from OpenAI `ReportGenerationRequest` while segments remain stored. |
| FR-038 | Restore an excluded speaker. | MUST | VERIFIED | `FilteredSpeakers`; `ToggleSpeakerInReportCommand` | Restored speaker returns to persisted active state and updates report fingerprint locally. |

### F. AI Meeting Analysis (OpenAI — Explicit Authorization Only)

| ID | Requirement | Priority | Implementation Status | Related Component | Acceptance Criteria |
|---|---|---|---|---|---|
| FR-039 | Generate a meeting summary. | MUST | IMPLEMENTED / UNVERIFIED | `OpenAiGpt54MiniProvider`; `ExecutiveSummary` | Review a real generated summary against a consented evaluation transcript and record unsupported claims. |
| FR-040 | Extract key discussion topics. | MUST | IMPLEMENTED / UNVERIFIED | `OpenAiGpt54MiniProvider`; `Topics` | Review real generated topics/viewpoints against source speech and record omissions or inventions. |
| FR-041 | Extract agreed decisions. | MUST | IMPLEMENTED / UNVERIFIED | `OpenAiGpt54MiniProvider`; `Decisions` | Proposals/questions remain distinct from agreed decisions on a reviewed evaluation transcript. |
| FR-042 | Extract action items. | MUST | IMPLEMENTED / UNVERIFIED | `OpenAiGpt54MiniProvider`; `ActionItems` | Real generated tasks are supported by source commitments; absent actions yield an empty list. |
| FR-043 | Identify action assignees only when grounded. | MUST | IMPLEMENTED / UNVERIFIED | `AssigneeSpeakerId` / `Assignee`; `ReportValidator` | Grounded assignee names map to speakers; missing information stays unspecified. |
| FR-044 | Identify deadlines only when grounded. | MUST | IMPLEMENTED / UNVERIFIED | `DueDateText` / `DueDateIso`; `ReportValidator` | Deadline text is supported by a source quote; absent deadlines stay unspecified. |
| FR-045 | Extract consensus points. | MUST | IMPLEMENTED / UNVERIFIED | `OpenAiGpt54MiniProvider`; `ConsensusPoints` | Real generated consensus statements are reviewed against explicit source agreement. |
| FR-046 | Extract disagreements. | MUST | IMPLEMENTED / UNVERIFIED | `OpenAiGpt54MiniProvider`; `Disagreements` | Reviewed sample retains meaningful objections and does not invent agreement. |
| FR-047 | Extract open questions. | MUST | IMPLEMENTED / UNVERIFIED | `OpenAiGpt54MiniProvider`; `OpenQuestions` | Reviewed sample separates unresolved questions from commitments and decisions. |
| FR-048 | Validate report evidence against included transcript segments. | MUST | VERIFIED | `ReportValidator.ValidateAndSanitize` | Invalid IDs/quotes are removed and statements flagged unverified; exact quotations survive. |
| FR-049 | Produce equivalent Turkish and English fields in one report. | MUST | PARTIAL | Strict report schema; `LocalizedText` | One normal-size request produces both languages; manually compare facts, dates and negations on a real sample. |
| FR-050 | Request analysis or regeneration through the existing queue. | MUST | PARTIAL | `RunOrRefreshAnalysisCommand`; `WriteReportAsync` | Requires canonical `AsyncRefined` transcript first (`Local.ReviewFirst`); unchanged input/model reuses latest report; pending duplicates are rejected. |
| FR-051 | Warn when a saved report is stale. | MUST | PARTIAL | `IsReportStale`; `ComputeInputFingerprint` | Speaker rename, merge, exclusion, or manual segment attribution warns without auto-regenerating; full policy-version cache identity is Sprint 4B. |

### G. Reporting and Export

| ID | Requirement | Priority | Implementation Status | Related Component | Acceptance Criteria |
|---|---|---|---|---|---|
| FR-052 | Display seven structured report sections and an action table. | MUST | VERIFIED | `ProjectReportSections`; `MainWindow` report tab | Stored fixture projects all seven sections with action assignee/date/evidence columns. |
| FR-053 | Switch or compare stored report languages locally. | MUST | VERIFIED | `ReportLanguageIndex`; bilingual section collections | English/Turkish switches use the same saved report and make zero external calls. |
| FR-054 | Navigate from evidence to source transcript and audio. | MUST | PARTIAL | `OpenEvidenceCommand`; `EvidenceSegmentRequested` | Citation selects/scrolls its segment in virtualized `TranscriptList` and seeks existing audio; audible device check pending. |
| FR-055 | Export stored results to Markdown. | MUST | PARTIAL | `ExportMarkdownCommand`; `ReportExporter.BuildMarkdown` | UTF-8 Markdown retains bilingual sections, evidence anchors and excluded transcript speech locally; native save dialog manual. |
| FR-056 | Export stored results to JSON. | MUST | IMPLEMENTED / UNVERIFIED | `ExportJsonCommand`; `ReportExporter.BuildJson` | Saved JSON parses and preserves metadata, report, speaker/segment IDs and stale flag without external calls. |
| FR-057 | Display searchable read-only tasks from stored reports. | MUST | VERIFIED | `RefreshOverviewAsync`; `TasksView`; `OpenTaskCommand` | Task search and assignee filter work locally; missing values read unspecified; no completion state is invented. |

### H. Settings and Configuration

| ID | Requirement | Priority | Implementation Status | Related Component | Acceptance Criteria |
|---|---|---|---|---|---|
| FR-058 | Configure existing audio and recording options. | MUST | IMPLEMENTED / UNVERIFIED | `SettingsWindow`; `AppSettings` | Saved microphone/name/language/duration settings survive relaunch and affect the next capture. |
| FR-059 | *(Historical)* Configure Soniox access and accurately name the provider. | MUST | RETIRED | Retired in Sprint 3.1 (`SonioxKeyBox` removed) | Retired: Soniox removed from active architecture; local transcription requires no API key (`FR-088`). |
| FR-060 | Configure OpenAI access and display its configured model. | MUST | PARTIAL | `OpenAiKeyBox`; `AiProviderLabel`; `SettingsWindow.OnSaveClick` | Masked OpenAI key persists via `ISecretStore.Save`, blank input preserves existing key, missing key blocks analysis while retaining transcript; live account check open. |
| FR-061 | Secure API keys with CurrentUser DPAPI and masked inputs. | MUST | PARTIAL | `DpapiSecretStore`; `PasswordBox` | CurrentUser DPAPI round-trips OpenAI key, zeroes plaintext buffers, and migrates out legacy `SonioxApiKey`; wrong-user OS profile check open. |
| FR-062 | Display storage location and open the recordings folder. | MUST | IMPLEMENTED / UNVERIFIED | `StorageDirectory`; `OpenRecordingsFolderCommand` | Settings shows actual path and opens it; no interactive relocation feature is claimed. |
| FR-063 | Expose useful advanced diagnostics away from primary screens. | SHOULD | PARTIAL | `DiagnosticsLog`; `OsCapabilityBadge`; binding trace | Advanced logs are bounded and relocalize application envelopes; full redaction audit remains Sprint 5/6. |

### I. Optional, Superseded, and Retired Historical Capabilities

| ID | Requirement | Priority | Implementation Status | Related Component | Acceptance Criteria |
|---|---|---|---|---|---|
| FR-064 | *(Historical)* Provide optional Soniox live captions and translation. | COULD | RETIRED | Retired in Sprint 3.1 (`SonioxRealtimeV6Client`, `LiveSessionCoordinator` deleted) | Retired: cloud streaming and external translation APIs are prohibited by the permanent local-first architecture. |
| FR-065 | *(Historical)* Provide an optional floating caption window. | COULD | RETIRED | Retired in Sprint 3.1 (active UI trigger removed) | Retired: depended exclusively on `FR-064` live streaming captions; nonfunctional live controls removed from `MainWindow`. |
| FR-066 | Pass user glossary terms as local Whisper prompt context. | SHOULD | PARTIAL | `StructuredGlossary`; `WhisperLocalProvider` (`WithPrompt`) | Up to 64 comma-separated terms (`<= 1024` chars) pass locally to `WhisperBuilder.WithPrompt`; recognition impact on domain vocabulary awaits Sprint 3.2 evaluation. |
| FR-067 | *(Historical)* Support existing optional hybrid-room local diarization. | COULD | SUPERSEDED | Superseded by `FR-027` and `FR-086` | Superseded: legacy Soniox `LocalMultiSpeaker` toggle collapsed; multi-speaker separation is tracked under `FR-027` (auto local) and `FR-086` (manual attribution). |
| FR-068 | Export raw recorded audio tracks as WAV. | COULD | PARTIAL | `ExportRecordedWavCommand`; `WrapPcmToWav` | Existing PCM/meta yield valid WAV; imported meetings without raw tracks disable the action. |
| FR-069 | Require explicit authorization for post-transcript OpenAI reporting while retaining legacy settings compatibility. | MUST | VERIFIED | `requestReport` guard; `RunOrRefreshAnalysisCommand`; `AutoGenerateReport` ignored | Legacy `AutoGenerateReport` and startup recovery make zero OpenAI calls; analysis requires reviewed `AsyncRefined` transcript and explicit user click; existing reports are retained. |

### J. Sprint 1.1 — Branding and Localization

| ID | Requirement | Priority | Implementation Status | Related Component | Acceptance Criteria |
|---|---|---|---|---|---|
| FR-070 | Professional product branding across application surfaces. | MUST | PARTIAL | `BrandLogo`; window resources; sidebar/settings | Original vector mark renders in views; actual taskbar/Alt+Tab inspection remains manual. |
| FR-071 | Maintain original editable vector logo and export assets. | MUST | VERIFIED | `Assets/Branding`; `BrandingIntegrationTests` | Original SVG/light/dark/native vectors and transparent 512/256/128 PNG assets exist with verified dimensions/transparency. |
| FR-072 | Embed multi-resolution Windows executable/window icons. | MUST | PARTIAL | `ApplicationIcon`; `app.ico`; `Window.Icon` | PE resources match all seven source ICO frames byte-for-byte; every WPF window sets `Icon`; shell cache check manual. |
| FR-073 | Provide a complete resource-based Turkish interface. | MUST | PARTIAL | `tr-TR.json` (378 keys); `AppText`; `LocalizationService` | All 378 keys have valid UTF-8 Turkish text with verified diacritics (`ğ, ü, ş, ı, ö, ç, İ`) and zero mojibake; manual desktop walkthrough pending. |
| FR-074 | Provide equivalent resource-based English interface. | MUST | PARTIAL | `en-US.json` (378 keys); `AppText`; `LocalizationService` | All 378 keys and format placeholders match Turkish; rendered workflows use English labels without translating stored speech or speaker names. |
| FR-075 | Switch the UI language immediately without restarting. | MUST | VERIFIED | `ApplicationLanguage`; `LocalizationService.SaveAndApply` | Offscreen switch updates dynamic labels, filters, and `Local.*` / `Recording.*` / `Message*` envelopes while preserving state with zero provider calls. |
| FR-076 | Persist the UI language with safe fallback and settings compatibility. | MUST | VERIFIED | `AppSettings.ApplicationLanguage`; `SaveAndApply` | JSON reload retains `en-US`, old settings default to `tr-TR`, invalid values fall back safely and failed saves roll back. |
| FR-077 | Keep UI language independent of speech and transcript data. | MUST | VERIFIED | `ApplicationLanguage` vs `PreferredLanguage`; local projections | Switching UI language preserves transcription language (`auto`/`tr`/`en`), meeting title, speaker names and stored segment text/IDs. |
| FR-078 | Keep UI language independent of stored report language. | MUST | VERIFIED | `ReportLanguageIndex`; bilingual stored report | UI switching preserves report language selection, content and fingerprint with zero OpenAI calls. |
| FR-079 | Localize application-owned states, errors and confirmation dialogs. | MUST | PARTIAL | `AppText` catalogs; `ConfirmationDialog`; `Local.*` envelopes | Validation, local model/runtime errors, and dialog buttons localize cleanly; interactive desktop error review pending. |

### K. Sprint 3.1 — Local-First Transcription, Model Management, Speaker Attribution, and Migration

| ID | Requirement | Priority | Implementation Status | Related Component | Acceptance Criteria |
|---|---|---|---|---|---|
| FR-080 | Transcribe meeting audio locally using Whisper.NET CPU inference. | MUST | PARTIAL | `WhisperLocalProvider`; `JobOrchestrator`; `TranscribeLocallyCommand` | Valid local `.pcm`/`.wav`/`.m4a` produces canonical `AsyncRefined` segments locally (`base` verified on real EN + TR clips; `small` default and long meetings pending Sprint 3.2/S6). |
| FR-081 | Support Turkish, English, and automatic language detection with multilingual local models. | MUST | PARTIAL | `LocalModelManager.Catalog`; `WhisperLocalProvider` (`auto`/`tr`/`en`) | Catalog provides multilingual `base`/`small`/`medium` models; `tr`, `en`, and `auto` execute locally (`base` EN + TR verified; mixed/long conversational corpus pending Sprint 3.2). |
| FR-082 | Manage local Whisper models (selection, readiness, download progress/cancel, disk check, SHA-256 verification, deletion, reuse). | MUST | PARTIAL | `LocalModelManager`; `SettingsWindow` | Explicit download checks free space, streams to `.download`, verifies size + SHA-256, moves atomically, reuses verified weights, and requires confirmation to delete; interactive UI download check manual. |
| FR-083 | Require explicit user action for model downloads and never silently download weights on startup or transcription. | MUST | VERIFIED | `LocalModelManager.RequireReadyAsync`; `App.OnStartup` | Startup and `TranscribeAsync` on missing models make zero HTTP requests and surface localized `Local.MissingModel`. |
| FR-084 | Execute local transcription on the verified CPU runtime and disable unverified/crashing GPU backends. | MUST | VERIFIED | `LocalRuntime`; `WhisperLocalProvider`; `SettingsWindow` | Active runtime uses `RuntimeLibrary.Cpu` (`UseGpu = false`); legacy `"gpu"` setting falls back safely to CPU; Vulkan `0xC0000005` path excluded. |
| FR-085 | Operate local transcription offline after model installation without external network calls. | MUST | PARTIAL | `WhisperLocalProvider`; `LocalModelManager`; `tools/InferenceAcceptance` | With verified model on disk, isolated real inference records `0` HTTP handler calls and `0` `.NET System.Net` socket/DNS/HTTP starts; OS-disconnected desktop run pending Sprint 6. |
| FR-086 | Attribute individual transcript segments manually to new or existing speakers while preserving text, IDs, timestamps, exclusions, and reports. | MUST | PARTIAL | `AssignSegmentSpeakerAsync`; `AssignSegmentSpeakerCommand`; `MainWindow.xaml` | Per-segment assignment creates or reuses speakers, keeps segment IDs/text/timestamps/exclusions/reports intact, updates `IsReportStale`, survives restart, and makes zero external calls; interactive desktop click check manual. |
| FR-087 | Preserve legacy Soniox-era meetings, audio, transcripts, speakers, reports, settings, and OpenAI keys while allowing explicit local retry of incomplete jobs. | MUST | VERIFIED | `SqliteMeetingRepository`; `JobOrchestrator`; `DpapiSecretStore`; `AppSettings` | Completed legacy meetings are never retranscribed; incomplete legacy jobs recover to `Recorded` with zero remote calls and can run locally; `SonioxApiKey` is removed without reading its value while `OpenAiApiKey` survives. |
| FR-088 | Require no transcription API key and provide no cloud transcription fallback. | MUST | VERIFIED | `ServiceCollectionExtensions`; `DpapiSecretStore`; `SettingsWindow`; `MainViewModel` | Users record, import, transcribe (once model installed), and review meetings with empty `ApiSecrets`; no cloud STT provider or fallback exists in active code/config. |

## Non-functional requirements

Numerical performance, memory, usability and accuracy targets remain proposed release targets unless accompanied by explicit measured fixture evidence below.

| ID | Requirement | Priority | Implementation Status | Related Component | Acceptance Criteria |
|---|---|---|---|---|---|
| NFR-001 | Usability and bilingual desktop presentation. | MUST | PARTIAL | WPF resources; `MainWindow`; `SettingsWindow` | Proposed release test: 3 first-time users complete create/import to local transcribe/review/export without technical instructions. |
| NFR-002 | Desktop resizing and display scaling. | MUST | PARTIAL | Grids; virtualized `TranscriptList`; wrapping rows | Offscreen renders pass at 1024x768, 1280x720, 1366x768, 1920x1080 and 100/125/150% raster scale; physical OS DPI monitor check pending. |
| NFR-003 | Measure interactive performance before enforcing targets. | MUST | NOT IMPLEMENTED | Planned startup/history/search profiling | Proposed reference-PC target: 1,000 saved meetings, startup `<= 5s`, local search p95 `<= 300ms` over 20 runs. |
| NFR-004 | Measure and bound desktop memory usage. | MUST | NOT IMPLEMENTED | Planned memory profiling; capture/inference lifecycle | Measure baseline + `small` model working set and 60-minute dual capture on declared PC (short `base` CLI peak working set measured ~`377 MiB`, not a 60-minute desktop certification). |
| NFR-005 | Preserve capture reliability and report overload. | MUST | PARTIAL | `CrashSafePcmWriter`; capture health/device recovery | Real 60-minute dual audio is playable; backlog/device loss warns and discontinuities are recorded. |
| NFR-006 | Maintain consistent local persistence. | MUST | VERIFIED | `SqliteMeetingRepository`; WAL; canonical transactions | SQLite round-trips canonical segments, speaker merges, manual segment attributions, and reports while preserving segment IDs. |
| NFR-007 | Make local and external data boundaries explicit. | MUST | PARTIAL | `Local.Privacy`; consent text; SQLite/audio; `OpenAiGpt54MiniProvider` | Raw audio and transcription stay strictly on-device; Hugging Face is contacted only on explicit model download; OpenAI receives included text only on explicit analysis; local retention/encryption guidance pending release. |
| NFR-008 | Protect API keys at rest and in outputs. | MUST | PARTIAL | `DpapiSecretStore`; `OpenAiKeyBox`; atomic `.tmp` save; zeroed buffers | CurrentUser DPAPI round-trips OpenAI key, blanks preserve existing key, legacy `SonioxApiKey` is purged without reading value; wrong-user OS profile check open. |
| NFR-009 | Recover interrupted jobs without losing durable results. | MUST | PARTIAL | `RecoverPendingJobsAsync`; `stt_track_results`; PCM salvage | Interrupted recordings salvage complete PCM samples; interrupted transcription resets to `Recorded` locally and reuses completed per-track results on explicit retry; real forced-crash check pending. |
| NFR-010 | Preserve MVVM and approved native service architecture. | MUST | VERIFIED | Solution references; `MainViewModel`; `Core` interfaces | Release build succeeds with 0 warnings/errors; WPF references Core, Core has no WPF reference, and no Python/web/extra runtime exists. |
| NFR-011 | Provide accessible keyboard and screen-reader operation. | MUST | PARTIAL | Focusable WPF controls; `AutomationProperties.Name` | Automation names exist on settings/search/speaker controls; physical keyboard-only and screen-reader audit pending. |
| NFR-012 | Keep verification reproducible without paid APIs. | MUST | VERIFIED | `MeetingAssistant.Tests`; `MeetingAssistant.Portable.Tests`; temporary SQLite | 192 native Windows and 99 portable tests pass in Release with zero paid API requests. |
| NFR-013 | Avoid external inference calls for ordinary desktop operations. | MUST | PARTIAL | Local projections; `WhisperLocalProvider`; explicit `RunOrRefreshAnalysisCommand` | Startup, recording, import, local transcription, manual speaker attribution, speaker edits, filtering, playback, UI language switch, and export make zero OpenAI calls; full manual desktop audit pending. |
| NFR-014 | Enforce configurable input and output token budgets for OpenAI analysis. | MUST | PARTIAL | Integrated `TokenBudget` / `AnalysisProviderOptions`; UI settings Sprint 4B | Integrated guardrails (`64,000` input, `8,000` output, `80,000` context) block oversize requests with zero HTTP calls; deployment settings/model capacity check pending Sprint 4B. |
| NFR-015 | Cache OpenAI reports with complete input and policy identity. | MUST | PARTIAL | `ComputeInputFingerprint`; `WriteReportAsync`; `meeting_reports` | Matching input fingerprint + model reuses stored report with zero OpenAI calls; prompt/schema/preprocessing version identity remains Sprint 4B. |
| NFR-016 | Prevent duplicate concurrent processing and analysis submissions. | MUST | VERIFIED | `JobOrchestrator._scheduled`; `WhisperLocalProvider._gate` | Ten concurrent requests for one meeting share at most one execution; cancellation releases guards safely. |
| NFR-017 | Distinguish local resource usage, explicit model downloads, and OpenAI token costs. | MUST | PARTIAL | `ProviderUsage`; `LocalModelManager.StorageBytes`; `InferenceAcceptance` | Obsolete Soniox billing removed; local CPU/RAM/disk usage, one-time Hugging Face model download bytes, and OpenAI input/output tokens are accounted separately; persistent usage storage is Sprint 4B. |
| NFR-018 | *(Historical)* Bound Soniox dependency errors and retries. | MUST | SUPERSEDED | Superseded by `NFR-036`, `NFR-038`, and `NFR-039` | Superseded in Sprint 3.1: Soniox cloud dependency removed; local model/runtime error bounds governed by `NFR-036`–`NFR-039`. |
| NFR-019 | Bound OpenAI failures while retaining transcripts and prior reports. | MUST | PARTIAL | `OpenAiGpt54MiniProvider`; `ProcessCoreAsync` | Budget/malformed/timeout failures return to `TranscriptReady` and preserve canonical segment IDs and prior saved report; live HTTP acceptance open. |
| NFR-020 | Provide diagnostics with sensitive-data controls. | MUST | PARTIAL | `DiagnosticsLog`; `ILogger`; optional binding trace | Scoped error messages avoid echoing credentials; comprehensive log/export canary audit remains Sprint 5/6. |
| NFR-021 | Deliver a repeatable Windows x64 distribution. | MUST | NOT IMPLEMENTED | `dotnet publish`; `Directory.Build.targets`; `Start-MeetingAssistant.cmd` | Framework-dependent `win-x64` publish verified locally (`artifacts/sprint-3.1/publish`), but clean-machine Windows/.NET 10 Desktop/VC++ OpenMP (`VCOMP140.DLL`) certification is not yet executed. |
| NFR-022 | Handle corrupt settings and write failures visibly. | MUST | PARTIAL | `AppSettings.LoadOrDefault/Save`; `SettingsWindow`; `DpapiSecretStore` | Legacy/unknown settings keys load safely and language-save failures roll back; full denied-write/corrupt-store matrix remains Sprint 5. |
| NFR-023 | Control oversized transcript analysis. | MUST | PARTIAL | Integrated preflight rejection; chunking deferred | Over-budget transcripts reject before HTTP submission while retaining full transcript; chunking is not enabled. |
| NFR-024 | Expose AI draft grounding limits. | MUST | PARTIAL | `ReportValidator`; draft/unverified UI; evaluation corpus | Invalid citations are stripped and flagged unverified; real bilingual semantic corpus review remains Sprint 4B/6. |

### Sprint 1.1 — Localization, Branding, and Development Infrastructure

| ID | Requirement | Priority | Implementation Status | Related Component | Acceptance Criteria |
|---|---|---|---|---|---|
| NFR-025 | Localization catalog completeness, UTF-8 integrity, and key parity. | MUST | VERIFIED | Embedded `tr-TR.json` & `en-US.json` (378 keys) | All 378 keys and placeholders match, UTF-8 Turkish diacritics are intact with zero `U+FFFD`/mojibake, and all XAML/C# references resolve. |
| NFR-026 | Centralized maintainable UI translation resources. | MUST | VERIFIED | `AppText` and `LocalizationService` | Shared XAML views use `DynamicResource` / `AppText` with zero external translation dependencies. |
| NFR-027 | Culture-aware presentation with invariant persisted data. | MUST | VERIFIED | `AppText.Culture`; converters; JSON/fingerprint | Dates/numbers format per UI culture while serialized JSON and report fingerprints remain invariant. |
| NFR-028 | Consistent scalable product branding. | MUST | PARTIAL | SVG/WPF vector; PNG; 7-frame ICO | Automated asset/PE tests and offscreen renders pass; live Windows taskbar/Alt+Tab shell review pending. |
| NFR-029 | Reliable non-disruptive language changes. | MUST | PARTIAL | `LocalizationService`; `MainViewModel.RefreshLanguage` | Fixture recording state, filters, unsaved speaker text and localized `Local.*` statuses survive switching; real WASAPI switch check manual. |
| NFR-030 | Zero external requests during UI language switching. | MUST | VERIFIED | Dependency-free `LocalizationService`; provider spies | Report and transcription spies record zero calls across `tr-TR`/`en-US` switches. |
| NFR-031 | Reproducible isolated Docker test builds. | MUST | PARTIAL | Pinned SDK digest; `packages.lock.json`; `Dockerfile` | Locked host portable restore/tests (99 cases) and `docker compose config` pass; Linux container execution blocked by unavailable engine pipe. |
| NFR-032 | Restrict container privileges and resource impact. | MUST | PARTIAL | `compose.yaml`; non-root `Dockerfile` | Configured `1654:1654`, `network_mode: none`, `read_only: true`, `cap_drop: ALL`, CPU/memory/PID caps; runtime inspection pending available daemon. |
| NFR-033 | Exclude user data, credentials, and model weights from containers. | MUST | PARTIAL | `.dockerignore` default-deny + `**/models/`, `**/*.bin`, `**/*.onnx`, `**/*.download` | Only portable C# source/test/catalog/lock files enter build context; no keys, audio, DBs, or GGML/ONNX weights enter context. |
| NFR-034 | Portable development tests with clear Windows boundaries. | MUST | PARTIAL | `MeetingAssistant.Portable.Tests` (99 cases) | Compiles and passes on `net10.0` without WPF, WASAPI, Media Foundation, DPAPI, or native `Whisper.net.Runtime`; Linux container run pending. |
| NFR-035 | Preserve native Windows runtime and device compatibility. | MUST | PARTIAL | Native `net10.0-windows` boundary | Native Release build/publish and 192 Windows tests pass; Docker never hosts WPF/WASAPI/Whisper Windows DLLs; physical device checks pending. |

### Sprint 3.1 — Local Inference, Model Integrity, Runtime Compatibility, Privacy, and Licensing

| ID | Requirement | Priority | Implementation Status | Related Component | Acceptance Criteria |
|---|---|---|---|---|---|
| NFR-036 | Bound local inference CPU threads, background execution, and measured resource reporting. | MUST | PARTIAL | `WhisperLocalProvider` (`Task.Run`, `1..4` threads); `InferenceAcceptance` | Inference executes off UI thread with default `2` threads (`1..4` clamp); short `base` runs measured (`3.92s`–`4.76s` on `11s` EN, RTF `0.36`–`0.43`, ~`377 MiB` peak working set; `3.33s` on `1.33s` TR); `small` and 60-minute meeting benchmarks pending Sprint 3.2/S6. Local inference consumes host CPU, RAM, storage, and electricity. |
| NFR-037 | Enforce model disk-space preflight, atomic installation, and SHA-256 integrity verification. | MUST | VERIFIED | `LocalModelManager` (`VerifyAsync`, `DownloadAsync`, `DeleteAsync`) | Pinned Hugging Face LFS byte sizes and SHA-256 hashes verified on download (`.download` atomic move) and before inference; `model.Bytes + 64 MiB` free space checked before HTTP GET; corrupt/partial files rejected. |
| NFR-038 | Package verified Windows x64 CPU native runtime and prevent unsafe GPU crashes. | MUST | PARTIAL | `Whisper.net.Runtime` `1.9.1`; `Directory.Build.targets`; `LocalRuntime` | Publish bundles `win-x64` `whisper.dll`, `ggml-cpu-whisper.dll`, `ggml-base-whisper.dll`, `ggml-whisper.dll`; crashing Vulkan runtime excluded; clean-machine VC++ OpenMP (`VCOMP140.DLL`) and CPU SIMD compatibility verification pending Sprint 6. |
| NFR-039 | Guarantee raw-audio local privacy and offline transcription after model setup. | MUST | PARTIAL | `WhisperLocalProvider`; `LocalModelManager`; `ServiceCollectionExtensions` | Raw meeting audio is never uploaded externally; isolated real inference verified `0` HTTP handler calls and `0` `.NET System.Net` socket/DNS/HTTP starts; full OS-disconnected desktop acceptance pending Sprint 6. |
| NFR-040 | Maintain permissive open-source licensing compliance for local inference dependencies and models. | MUST | VERIFIED | `Whisper.net` `1.9.1` (MIT); `ggerganov/whisper.cpp` GGML weights (MIT) | Active NuGet packages and pinned Whisper GGML model catalog use MIT-licensed components documented in `docs/MODEL_MANAGEMENT.md` and `docs/LOCAL_TRANSCRIPTION.md`. |

## Current Sprint 3.1 Requirement Accounting

| Category | Previous Sprint 3 Baseline | Retired in S3.1 | Superseded in S3.1 | Added in S3.1 | Current Active Total | Current Cataloged IDs |
|---|---:|---:|---:|---:|---:|---:|
| Functional (`FR-001`–`FR-088`) | 79 | 3 (`FR-059`, `FR-064`, `FR-065`) | 2 (`FR-025`, `FR-067`) | 9 (`FR-080`–`FR-088`) | **83** | 88 |
| Non-Functional (`NFR-001`–`NFR-040`) | 35 | 0 | 1 (`NFR-018`) | 5 (`NFR-036`–`NFR-040`) | **39** | 40 |
| **Combined** | **114** | **3** | **3** | **14** | **122** | **128** |

### Active Status Distribution (122 Active Requirements)

| Implementation Status | Active FR | Active NFR | Active Combined |
|---|---:|---:|---:|
| VERIFIED | 28 | 10 | **38** |
| IMPLEMENTED / UNVERIFIED | 24 | 0 | **24** |
| PARTIAL | 30 | 26 | **56** |
| NOT IMPLEMENTED | 1 (`FR-027`) | 3 (`NFR-003`, `NFR-004`, `NFR-021`) | **4** |
| BLOCKED | 0 | 0 | **0** |
| **Active Total** | **83** | **39** | **122** |

*(Note: GPU acceleration is an optional capability documented as blocked by native Vulkan `0xC0000005` crash while the baseline CPU requirement `FR-084`/`NFR-038` is active; Linux Docker container execution and hardware/paid OpenAI gates are tracked as partial acceptance blockers in traceability rather than inflating `BLOCKED` active requirement counts.)*
