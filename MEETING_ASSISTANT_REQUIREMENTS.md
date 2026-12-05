# Meeting Assistant Requirements

> Current verification (Sprint 3, 5 December 2026): Sprint 2 and Sprint 4A are
> integrated on `speakers` at starting commit `8c2237d`. Release build/publish pass;
> 187 Windows and 98 portable tests pass with zero failures/skips. Catalogs have
> 373 matching keys. Hardware/live-provider acceptance and actual Docker execution
> remain open. Earlier milestone counts are historical. See the
> [Sprint 3 implementation report](docs/SPRINT_3_IMPLEMENTATION_REPORT.md).

Revision: 5 December 2026. This document supersedes the earlier architectural
proposal. The repository implementation is the baseline for future work.

## Vision and MVP scope

Meeting Assistant is a lightweight native Windows desktop application for
recording/importing meetings, obtaining Soniox transcripts, reviewing labeled
speech, and generating grounded OpenAI report drafts. The academic objective is
practical generative AI analysis. Priorities are simplicity, reliability, usability,
maintainability, privacy and low operational cost. Developing speech recognition
models is not a project objective.

**Mandatory workflow:** Create meeting -> record/import -> Soniox final transcript
-> review -> OpenAI analysis -> structured report -> local save and Markdown/JSON
export. Preserve existing team contributions and reuse completed foundations.

The mandatory stack is C#, .NET 10 (`net10.0-windows`), WPF/XAML, MVVM, SQLite
WAL, WASAPI/process loopback, existing Soniox providers, existing OpenAI adapter,
and xUnit/.NET testing. No replacement service, provider or database is planned.

Out of scope: web/mobile clients, client-server web architecture, additional
transcription providers, local speech recognition or model training, cloud sync,
multi-user collaboration, enterprise authentication, meeting bots, chatbot,
RAG/vector storage, autonomous agents and unnecessary real-time LLM analysis.
No additional runtime/model-inference dependency is authorized. Retain the
existing optional audio-activity gate; it does not transcribe speech.

## Priorities and evidence

- **VERIFIED**: the stated narrow behavior has current executed test evidence
  or an explicit build/configuration check; this never implies live hardware/API success.
- **IMPLEMENTED / UNVERIFIED**: a real operation exists, but its acceptance
  scenario has not been demonstrated.
- **PARTIAL**: implemented/tested portions exist, with known acceptance gaps.
- **NOT IMPLEMENTED**: the completed capability or required measurement is absent.
- **BLOCKED**: a named external constraint prevents completing acceptance, even
  if an adapter exists. The blocker must be stated in the matrix.

MUST is mandatory MVP/release work; SHOULD follows the secured critical path;
COULD preserves optional functionality without becoming a release gate. OUT OF
SCOPE describes the exclusions above, which are not counted as implemented
requirements. A proposed target is not a measured result. IDs are stable and must not be renumbered. Sprint 1.1 appends FR-070-FR-079 and NFR-025-NFR-035 to the original 69/24 baseline.

See [traceability](docs/REQUIREMENTS_TRACEABILITY_MATRIX.md) for test aliases,
missing acceptance scenarios M01-M21 and blockers B01-B03. See [current-state
audit](docs/CURRENT_STATE_AUDIT.md) for measured evidence and limitations.

## Functional requirements

### A. Application and Navigation

| ID | Requirement | Priority | Implementation Status | Related Component | Acceptance Criteria |
|---|---|---|---|---|---|
| FR-001 | Start one native Windows desktop instance. | MUST | IMPLEMENTED / UNVERIFIED | Wpf/App.OnStartup; named mutex | On a clean profile one window opens; a second launch exits with an explanation. |
| FR-002 | Show database-derived dashboard counts and recent meetings. | MUST | VERIFIED | RefreshOverviewAsync; RecentMeetings | One saved meeting/report/action yields counts 1/1/1 and that recent meeting. |
| FR-003 | Navigate between primary WPF pages locally. | MUST | VERIFIED | NavigateCommand; MainWindow.xaml | Home, setup, history, tasks, settings and detail change CurrentPage in the existing window. |
| FR-004 | Coordinate orderly application exit and service disposal. | MUST | PARTIAL | App.OnExit; MainWindow.OnClosing | Idle/start/record/stop exit waits for supported shutdown without unhandled exceptions. |
| FR-005 | Preserve active recording when navigating. | MUST | PARTIAL | Singleton MainViewModel; session banner | During real recording navigate home and return; the same session continues and audio remains recoverable. |

### B. Meeting Management

| ID | Requirement | Priority | Implementation Status | Related Component | Acceptance Criteria |
|---|---|---|---|---|---|
| FR-006 | Create a meeting after validating setup. | MUST | PARTIAL | StartCaptureAsync; MeetingRecord | Blank title/missing target is rejected; valid capture creates one persisted meeting ID. |
| FR-007 | Retain meeting title, date, duration and audio source metadata. | MUST | IMPLEMENTED / UNVERIFIED | MeetingRecord; UpsertMeetingAsync | Reopen a recorded/imported meeting and compare all metadata to saved values. |
| FR-008 | List stored meetings in history. | MUST | VERIFIED | Meetings; HistoryView; ListMeetingsAsync | The persisted fixture meeting appears after initialization. |
| FR-009 | Search meeting titles locally. | MUST | VERIFIED | HistorySearch; HistoryView.Filter | Matching and absent title phrases produce the expected nonempty/empty results. |
| FR-010 | Filter history by actual processing status. | MUST | IMPLEMENTED / UNVERIFIED | HistoryStatus; HistoryStatuses | Two different stored statuses filter correctly; All restores both. |
| FR-011 | Sort history by creation date in either direction. | MUST | IMPLEMENTED / UNVERIFIED | OldestFirst; SortHistory | Three CreatedAt values sort newest first by default and oldest first when selected. |
| FR-012 | Open the selected stored meeting detail. | MUST | VERIFIED | SelectedMeeting; LoadMeetingDetailAsync | The fixture loads its transcript, speaker and latest report through the existing selection flow. |
| FR-013 | Persist meetings, canonical transcripts and reports locally. | MUST | VERIFIED | IMeetingRepository; SqliteMeetingRepository | Saved final segments remain canonical after legacy database initialization and report retrieval. |

### C. Audio Capture

| ID | Requirement | Priority | Implementation Status | Related Component | Acceptance Criteria |
|---|---|---|---|---|---|
| FR-014 | Capture microphone audio with WASAPI. | MUST | IMPLEMENTED / UNVERIFIED | WasapiDualCaptureEngine; MicrophoneTrackCapturer | A real microphone session yields nonempty playable PCM and track metadata. |
| FR-015 | Capture a selected application without automatic source substitution. | MUST | IMPLEMENTED / UNVERIFIED | ProcessLoopbackTrackCapturer; AppProcessEnumerator | Supported process-tree capture is isolated; unsupported capture fails safely unless fallback is explicitly requested and warned. |
| FR-016 | Capture microphone and application tracks in one session. | MUST | IMPLEMENTED / UNVERIFIED | CaptureMode.DualLoopbackAndMic | Both real channels are playable; measure alignment/drift against a timed reference. |
| FR-017 | Select and validate audio source and required target. | MUST | VERIFIED | AvailableCaptureModes; SelectedApp; StartCaptureCommand | Application-only without a target is rejected before capture; microphone mode does not require a target. |
| FR-018 | Display actual recording and processing state. | MUST | PARTIAL | IsRecording; JobProgressEvent; PresentationLabels | Engine/job events drive recording/stopping/processing states without fabricated percentages. |
| FR-019 | Display elapsed capture duration. | MUST | IMPLEMENTED / UNVERIFIED | Capture session clock and DispatcherTimer | UI duration differs by at most 2 seconds from a timed 60-second recording (proposed tolerance). |
| FR-020 | Display measured audio levels and capture warnings. | MUST | IMPLEMENTED / UNVERIFIED | CaptureHealthEvent; RemoteVuPercent; LocalVuPercent | Sound/silence changes only the matching channel meter; silence/backlog warnings are observable. |
| FR-021 | Stop capture safely and drain audio writers. | MUST | PARTIAL | StopCaptureAsync; MainWindow.OnClosing; CrashSafePcmWriter | Stop/close during start, record and stop preserve recoverable PCM/meta and prevent a second session. |
| FR-022 | Import supported audio or video with audio. | MUST | PARTIAL | ImportAudioFileCommand; MediaFoundationEncoderService | WAV/MP3/M4A/MP4 import within duration limit; empty, unsupported and overlong input fails visibly. |
| FR-023 | Play, pause and stop stored meeting audio. | MUST | IMPLEMENTED / UNVERIFIED | AudioPlaybackService; playback commands | On a real output device play is audible, pause retains position and stop resets it. |
| FR-024 | Seek from the slider or a transcript timestamp. | MUST | IMPLEMENTED / UNVERIFIED | PlaybackPositionMs; PlaySegmentCommand | Audible playback begins within 500 ms of a known segment timestamp (proposed tolerance). |

### D. Transcription

| ID | Requirement | Priority | Implementation Status | Related Component | Acceptance Criteria |
|---|---|---|---|---|---|
| FR-025 | Generate final speech transcripts through Soniox batch processing. | MUST | BLOCKED | IAsyncSttProvider; SonioxAsyncV6Provider; JobOrchestrator | Authorized real audio produces a saved timestamped transcript; supported retries reuse durable results. |
| FR-026 | Preserve ordered timestamps and stable segment references. | MUST | VERIFIED | TranscriptPostProcessor; TranscriptSegment; repository | Controlled token output is ordered and valid speaker merge retains source segment IDs. |
| FR-027 | Request and process speaker diarization labels. | MUST | PARTIAL | AsyncSttOptions; Soniox providers; post-processor | A consented two-speaker sample yields reviewable labels; record overlap/assignment errors without claiming identity recognition. |
| FR-028 | Render original transcript text and available translations. | MUST | VERIFIED | Captions; CaptionDisplayItem; transcript tab | Fixture text, speaker and timestamp render without altering stored source text. |
| FR-029 | Search transcript text locally. | MUST | VERIFIED | TranscriptSearchQuery; ApplyTranscriptFilter | A matching query returns the fixture segment; an absent query returns none. |
| FR-030 | Review filler and excluded speech without deleting source text. | MUST | PARTIAL | HideFillers; HideExcludedSpeech; ToggleSegmentInReportCommand | View filters do not delete speech; exclusion affects analysis input while source text remains exportable. |
| FR-031 | Support explicit transcript text correction preserving original data. | SHOULD | PARTIAL | EditedText/EffectiveText; planned edit command | A tested editor saves corrected text, retains original text/ID and invalidates the report; no current editor is claimed. |
| FR-032 | Handle transcription errors and supported retries. | MUST | PARTIAL | JobOrchestrator; per-track job/results | Failed tracks show transcription errors; retries reuse durable tracks; interruption/timeout retains local audio. |

### E. Speaker Management

| ID | Requirement | Priority | Implementation Status | Related Component | Acceptance Criteria |
|---|---|---|---|---|---|
| FR-033 | Show speaker labels without automatic identity claims. | MUST | VERIFIED | SpeakerItemViewModel; TranscriptPostProcessor | Fixture labels and review flags remain editable; no real identity is inferred from labels. |
| FR-034 | Rename a speaker persistently. | MUST | VERIFIED | SaveSpeakerNameCommand; RenameSpeakerAsync | Rename the fixture speaker to Deniz and reload the persisted name. |
| FR-035 | Listen to a sample from the correct speaker channel. | MUST | IMPLEMENTED / UNVERIFIED | PlaySpeakerSampleCommand; AudioPlaybackService | A known speaker sample plays from the matching channel at its bounded interval. |
| FR-036 | Merge duplicate speakers after confirmation. | MUST | PARTIAL | MergeSpeakerCommand; MergeSpeakerAsync | Cancel is non-mutating; confirm preserves segment IDs; invalid/cross-meeting targets are rejected. |
| FR-037 | Exclude a speaker from report input. | MUST | VERIFIED | ToggleSpeakerInReportCommand; SetSpeakerFilteredAsync | A persisted filtered speaker is omitted from active report speakers/segments. |
| FR-038 | Restore an excluded speaker. | MUST | VERIFIED | FilteredSpeakers; ToggleSpeakerInReportCommand | The restored fixture speaker returns to persisted active state. |

### F. AI Meeting Analysis

| ID | Requirement | Priority | Implementation Status | Related Component | Acceptance Criteria |
|---|---|---|---|---|---|
| FR-039 | Generate a meeting summary. | MUST | IMPLEMENTED / UNVERIFIED | OpenAiGpt54MiniProvider; ExecutiveSummary | Review a real generated summary against a consented evaluation transcript and record unsupported claims. |
| FR-040 | Extract key discussion topics. | MUST | IMPLEMENTED / UNVERIFIED | OpenAiGpt54MiniProvider; Topics | Review real generated topics/viewpoints against source speech and record omissions or inventions. |
| FR-041 | Extract agreed decisions. | MUST | IMPLEMENTED / UNVERIFIED | OpenAiGpt54MiniProvider; Decisions | Proposals/questions remain distinct from agreed decisions on a reviewed evaluation transcript. |
| FR-042 | Extract action items. | MUST | IMPLEMENTED / UNVERIFIED | OpenAiGpt54MiniProvider; ActionItems | A real generated task is supported by source commitments; absent actions yield an empty list. |
| FR-043 | Identify action assignees only when grounded. | MUST | IMPLEMENTED / UNVERIFIED | AssigneeSpeakerId/Assignee; ReportValidator | Grounded assignee names map to speakers; missing information stays unspecified. |
| FR-044 | Identify deadlines only when grounded. | MUST | IMPLEMENTED / UNVERIFIED | DueDateText/DueDateIso; ReportValidator | Deadline text is supported by a source quote; absent deadlines stay unspecified. |
| FR-045 | Extract consensus points. | MUST | IMPLEMENTED / UNVERIFIED | OpenAiGpt54MiniProvider; ConsensusPoints | Real generated consensus statements are reviewed against explicit source agreement. |
| FR-046 | Extract disagreements. | MUST | IMPLEMENTED / UNVERIFIED | OpenAiGpt54MiniProvider; Disagreements | A reviewed sample retains meaningful objections and does not invent agreement. |
| FR-047 | Extract open questions. | MUST | IMPLEMENTED / UNVERIFIED | OpenAiGpt54MiniProvider; OpenQuestions | A reviewed sample separates unresolved questions from commitments and decisions. |
| FR-048 | Validate report evidence against included transcript segments. | MUST | VERIFIED | ReportValidator.ValidateAndSanitize | Invalid IDs/quotes are removed and statements flagged unverified; exact quotations survive. |
| FR-049 | Produce equivalent Turkish and English fields in one report. | MUST | PARTIAL | Strict report schema; LocalizedText | One normal-size request produces both languages; manually compare facts, dates and negations on a real sample. |
| FR-050 | Request analysis or regeneration through the existing queue. | MUST | PARTIAL | RunOrRefreshAnalysisCommand; WriteReportAsync | Unchanged input/model reuses the latest report; changed input creates a version; pending duplicates are rejected. |
| FR-051 | Warn when a saved report is stale. | MUST | PARTIAL | IsReportStale; ComputeInputFingerprint | Changed input warns; unchanged input does not; planned model/prompt policy must invalidate cache and UI consistently. |

### G. Reporting and Export

| ID | Requirement | Priority | Implementation Status | Related Component | Acceptance Criteria |
|---|---|---|---|---|---|
| FR-052 | Display seven structured report sections and an action table. | MUST | VERIFIED | ProjectReportSections; MainWindow report tab | Stored fixture projects all seven sections with action assignee/date/evidence columns. |
| FR-053 | Switch or compare stored report languages locally. | MUST | VERIFIED | ReportLanguageIndex; bilingual section collections | English/Turkish switches use the same saved report and do not enqueue analysis. |
| FR-054 | Navigate from evidence to source transcript and audio. | MUST | PARTIAL | OpenEvidenceCommand; EvidenceSegmentRequested | A citation selects/scrolls its segment and seeks existing audio; absent sources warn visibly. |
| FR-055 | Export stored results to Markdown. | MUST | PARTIAL | ExportMarkdownCommand; ReportExporter.BuildMarkdown | Saved UTF-8 output retains bilingual sections, evidence anchors and excluded transcript text without analysis. |
| FR-056 | Export stored results to JSON. | MUST | IMPLEMENTED / UNVERIFIED | ExportJsonCommand; ReportExporter.BuildJson | Saved JSON parses and preserves metadata, report, speaker/segment IDs and stale flag without analysis. |
| FR-057 | Display searchable read-only tasks from stored reports. | MUST | VERIFIED | RefreshOverviewAsync; TasksView; OpenTaskCommand | Fixture task search works, missing values read unspecified and source meeting/evidence are available; no completion state is invented. |

### H. Settings and Configuration

| ID | Requirement | Priority | Implementation Status | Related Component | Acceptance Criteria |
|---|---|---|---|---|---|
| FR-058 | Configure existing audio and recording options. | MUST | IMPLEMENTED / UNVERIFIED | SettingsWindow; AppSettings | Saved microphone/name/language/duration settings survive relaunch and affect the next capture. |
| FR-059 | Configure Soniox access and accurately name the provider. | MUST | PARTIAL | SonioxKeyBox; AppSettings; ISecretStore | Masked replacement persists securely; absent access permits local audio and explains unavailable transcription. |
| FR-060 | Configure OpenAI access and display its configured model. | MUST | PARTIAL | OpenAiKeyBox; AiProviderLabel; OpenAiReportModel | Missing key prevents analysis and retains transcript; displayed configured model is accurate. |
| FR-061 | Secure API keys with CurrentUser DPAPI and masked inputs. | MUST | IMPLEMENTED / UNVERIFIED | DpapiSecretStore; PasswordBoxes | Same user reloads keys, wrong user cannot decrypt, outputs do not reveal keys and blank input preserves them. |
| FR-062 | Display storage location and open the recordings folder. | MUST | IMPLEMENTED / UNVERIFIED | StorageDirectory; OpenRecordingsFolderCommand | Settings shows the actual path and opens it; no interactive relocation feature is claimed. |
| FR-063 | Expose useful advanced diagnostics away from primary screens. | SHOULD | PARTIAL | DiagnosticsLog; OsCapabilityBadge; binding trace | Advanced logs are bounded and identify failures; shared output is reviewed for secrets and unnecessary content. |

### Existing optional functionality retained

| ID | Requirement | Priority | Implementation Status | Related Component | Acceptance Criteria |
|---|---|---|---|---|---|
| FR-064 | Provide optional Soniox live captions and translation. | COULD | IMPLEMENTED / UNVERIFIED | LiveSessionCoordinator; SonioxRealtimeV6Client | Real provisional text stays transient, final text persists, reconnect limitations are disclosed and batch final text remains canonical. |
| FR-065 | Provide an optional floating caption window. | COULD | IMPLEMENTED / UNVERIFIED | ToggleFloatingOverlayCommand; FloatingCaptionWindow | With live captions enabled, overlay updates and toggles without ending capture. |
| FR-066 | Pass user glossary terms to existing transcription requests. | SHOULD | PARTIAL | BuildGlossary; StructuredGlossary; Soniox context | Entered terms reach request context; measure real accuracy rather than promising it. |
| FR-067 | Support existing optional hybrid-room local diarization. | COULD | IMPLEMENTED / UNVERIFIED | LocalMultiSpeaker; AsyncSttOptions; live coordinator | Room mode enables local diarization; normal dual mode retains configured local-user mapping. |
| FR-068 | Export raw recorded audio tracks as WAV. | COULD | PARTIAL | ExportRecordedWavCommand; WrapPcmToWav | Existing PCM/meta yield valid WAV; imported meetings without raw tracks disable the action. |
| FR-069 | Require explicit authorization for post-transcript reporting while retaining legacy settings compatibility. | MUST | VERIFIED | requestReport; JobOrchestrator; legacy AutoGenerateReport ignored | Automatic setting and startup recovery make zero report calls; only the explicit analysis action authorizes generation; existing valid reports are retained. |

## Sprint 1.1 - Branding and localization

| ID | Requirement | Priority | Implementation Status | Related Component | Acceptance Criteria |
|---|---|---|---|---|---|
| FR-070 | Professional product branding across application surfaces. | MUST | PARTIAL | BrandLogo; window resources; sidebar/settings | The original mark replaces template branding in rendered views; actual taskbar/Alt+Tab inspection remains manual. |
| FR-071 | Maintain original editable vector logo and export assets. | MUST | VERIFIED | Assets/Branding; Generate-Branding.ps1 | Original SVG/light/dark/native vectors and transparent 512/256/128 PNG assets exist with tested dimensions. |
| FR-072 | Embed multi-resolution Windows executable/window icons. | MUST | PARTIAL | ApplicationIcon; app.ico; Window.Icon | PE resources match all seven source ICO frames; every WPF window has a brand icon; actual shell cache/display acceptance remains pending. |
| FR-073 | Provide a complete resource-based Turkish interface. | MUST | PARTIAL | tr-TR.json; AppText; LocalizationService | All application-owned view/message keys have nonempty Turkish values; offscreen workflows pass; real-device/native-dialog acceptance remains pending. |
| FR-074 | Provide equivalent resource-based English interface. | MUST | PARTIAL | en-US.json; AppText; LocalizationService | English has matching nonempty keys and placeholders; rendered workflows use English labels without translating stored/user speech. |
| FR-075 | Switch the UI language immediately without restarting. | MUST | VERIFIED | ApplicationLanguage; LocalizationService.SaveAndApply | Offscreen switch updates dynamic labels and filters while preserving navigation, input and fixture active state; providers receive no requests. |
| FR-076 | Persist the UI language with safe fallback and settings compatibility. | MUST | VERIFIED | AppSettings.ApplicationLanguage; SaveAndApply | JSON reload retains en-US, old settings default to tr-TR, invalid language falls back and failed save retains prior preference. |
| FR-077 | Keep UI language independent of speech and transcript data. | MUST | VERIFIED | ApplicationLanguage vs PreferredLanguage; local projections | Switching preserves PreferredLanguage, meeting title, speaker edit and original stored transcript text/IDs. |
| FR-078 | Keep UI language independent of stored report language. | MUST | VERIFIED | ReportLanguageIndex; bilingual stored report | UI switching preserves report index/content and input fingerprint and makes zero report requests. |
| FR-079 | Localize application-owned states, errors and confirmation dialogs. | MUST | PARTIAL | AppText catalogs; localized ConfirmationDialog; provider message envelopes | Validation/status/error keys and dialog controls translate; captured user/provider details remain original; exhaustive live error paths await acceptance. |

## Non-functional requirements

Numerical performance, memory, usability and accuracy limits below are proposed
release targets pending reference-machine measurement, not observed production
results. Existing code defaults and executed test results are identified separately.

| ID | Requirement | Priority | Implementation Status | Related Component | Acceptance Criteria |
|---|---|---|---|---|---|
| NFR-001 | Usability and bilingual desktop presentation. | MUST | PARTIAL | WPF resources; MainWindow; SettingsWindow | Proposed release test: 3 first-time users complete create/import to review/export without technical instructions; record failures. |
| NFR-002 | Desktop resizing and display scaling. | MUST | PARTIAL | Grids; wrapping rows; virtualized lists | At 1024x768, 1280x720, 1366x768 and 1920x1080 with OS scaling 100/125/150%, all actions remain reachable without overlap; check smallest effective work area. |
| NFR-003 | Measure interactive performance before enforcing targets. | MUST | NOT IMPLEMENTED | Planned startup/history/search profiling | Proposed reference-PC target: 1000 saved meetings, startup <=5s, local search p95 <=300ms over 20 runs; publish machine and dataset. |
| NFR-004 | Measure and bound desktop memory usage. | MUST | NOT IMPLEMENTED | Planned memory profiling; overview and capture queues | Proposed target: working set <=500 MiB for 1000 meetings and 60-minute dual capture; retained growth <=50 MiB after 10 load cycles on declared PC. |
| NFR-005 | Preserve capture reliability and report overload. | MUST | PARTIAL | CrashSafePcmWriter; capture health/device recovery | Real 60-minute dual audio is playable; backlog/device loss warns and all detected discontinuities are recorded. |
| NFR-006 | Maintain consistent local persistence. | MUST | VERIFIED | SqliteMeetingRepository; WAL; canonical source | SQLite round-trips canonical final segments/reports and valid speaker merge preserves segment IDs. |
| NFR-007 | Make local and external data boundaries explicit. | MUST | PARTIAL | Consent text; SQLite/audio; provider adapters | Document local retention and external audio/text transmission; inspect destinations; decide deletion/retention policy before release. |
| NFR-008 | Protect API keys at rest and in outputs. | MUST | PARTIAL | DpapiSecretStore; PasswordBoxes; exporters/loggers | Test DPAPI CurrentUser round-trip/wrong-user failure; injected canary keys never appear in logs, UI captures or exports. |
| NFR-009 | Recover interrupted jobs without losing durable results. | MUST | PARTIAL | RecoverPendingJobsAsync; track checkpoints; PCM recovery | Simulated retry reuses stored results; real restart recovers complete persisted samples and discloses possible buffer loss. |
| NFR-010 | Preserve MVVM and existing service architecture. | MUST | VERIFIED | Project references; ViewModels; Core interfaces | Release builds; WPF references Core, Core has no WPF reference and no second app/database/runtime is introduced. |
| NFR-011 | Provide accessible keyboard and screen-reader operation. | MUST | PARTIAL | Focusable WPF controls; automation labels | Keyboard reaches every action with visible focus; inspect screen-reader names/order and normal text contrast >=4.5:1. |
| NFR-012 | Keep verification reproducible without paid APIs. | MUST | VERIFIED | MeetingAssistant.Tests; temporary SQLite; provider doubles | On documented Windows/.NET 10 environment all native and portable tests pass without paid requests; fixture screenshots are labeled. |
| NFR-013 | Avoid LLM calls for ordinary desktop operations. | MUST | PARTIAL | Local views/projections; explicit report queue | Instrument IReportProvider: navigation/search/rename/playback/export/language switching make zero calls; recording, validation and startup recovery make zero OpenAI calls. |
| NFR-014 | Enforce configurable input and output token budgets. | MUST | PARTIAL | Integrated TokenBudget/AnalysisProviderOptions; deployment settings pending | Integrated defaults: 64000 estimated input tokens, 8000 output, 80000 context with framing reserve; these are local policy limits, not verified model capacities. Invalid/oversize input prevents submission; deployment settings/capacity acceptance is pending. |
| NFR-015 | Cache with complete input and policy identity. | MUST | PARTIAL | Fingerprint; WriteReportAsync; meeting_reports | Same input/model/prompt/schema/preprocessing versions reuse results; changing any identity consistently invalidates cache and stale warning. |
| NFR-016 | Prevent duplicate concurrent analysis submissions. | MUST | VERIFIED | JobOrchestrator._scheduled; async commands; pending guard | 10 simultaneous requests for one meeting cause <=1 provider call while pending; failures/cancellation release guards safely. |
| NFR-017 | Measure actual token usage and separate provider costs. | MUST | PARTIAL | ProviderUsage/GenerateAnalysisAsync; usage persistence pending | Persist returned input/output/total usage, model, outcome and rate timestamp; label estimates and account Soniox audio separately. |
| NFR-018 | Bound Soniox dependency errors and retries. | MUST | PARTIAL | Soniox adapters; JobOrchestrator | Test auth/rate-limit/network/timeout/deletion and cancellation; preserve local audio/job IDs and disclose reconnect gaps under a total retry budget. |
| NFR-019 | Bound OpenAI failures while retaining transcripts. | MUST | PARTIAL | OpenAiGpt54MiniProvider; report failure branch | Auth/timeout/refusal/truncation/invalid JSON shows report failure and retains transcript; explicit retries cannot loop or silently duplicate billing. |
| NFR-020 | Provide diagnostics with sensitive-data controls. | MUST | PARTIAL | DiagnosticsLog; ILogger; optional binding trace | Errors include safe stage/IDs; canary secret/content tests confirm documented redaction and retention rules. |
| NFR-021 | Deliver a repeatable Windows distribution. | MUST | NOT IMPLEMENTED | Start-MeetingAssistant.cmd; planned publish checklist | A clean supported Windows profile runs a documented artifact through record/import/export with runtime/codec/OS/architecture prerequisites declared. |
| NFR-022 | Handle corrupt settings and write failures visibly. | MUST | PARTIAL | AppSettings.LoadOrDefault/Save; SettingsWindow; secret store | Corrupt settings/secrets, denied writes and full storage yield actionable feedback without silent settings loss or secret exposure. |
| NFR-023 | Control oversized transcript analysis. | MUST | PARTIAL | Integrated preflight rejection; chunking deferred | Ordinary input uses one request; over-budget input is blocked or explicitly approved for bounded chunks/aggregation retaining original IDs, with no silent truncation. |
| NFR-024 | Expose AI draft grounding limits. | MUST | PARTIAL | ReportValidator; draft/unverified UI; evaluation corpus | Reject invalid quotations; review a TR/EN corpus for invented decisions/assignees and translation conflicts; never claim semantic guarantees from quote matches. |


### Sprint 1.1 - Localization, branding and development infrastructure

| ID | Requirement | Priority | Implementation Status | Related Component | Acceptance Criteria |
|---|---|---|---|---|---|
| NFR-025 | Localization catalog completeness and key parity. | MUST | VERIFIED | Embedded tr-TR/en-US JSON; catalog and source-key tests | Every key and format placeholder matches, values are nonempty, and referenced view/message keys resolve. |
| NFR-026 | Centralized maintainable UI translation resources. | MUST | VERIFIED | AppText and LocalizationService | Views are shared, application strings use catalogs and runtime translation has no AI/provider dependency. |
| NFR-027 | Culture-aware presentation with invariant persisted data. | MUST | VERIFIED | AppText.Culture; locale-aware converters; JSON/fingerprint | Turkish/English dates/numbers differ appropriately while serialized model values and fingerprint remain identical. |
| NFR-028 | Consistent scalable product branding. | MUST | PARTIAL | SVG/WPF vector; PNG; multi-frame ICO | Offscreen layouts and PE asset tests pass; manual taskbar/Alt+Tab/high-DPI shell review is explicitly pending. |
| NFR-029 | Reliable non-disruptive language changes. | MUST | PARTIAL | LocalizationService; local ViewModel refresh | Fixture active state, filters and unsaved input survive; actual ongoing WASAPI capture during switching remains a manual gate. |
| NFR-030 | Zero external requests during UI language switching. | MUST | VERIFIED | Dependency-free localization service; provider spies | Report, async transcription and realtime factories each record zero calls through tested language changes. |
| NFR-031 | Reproducible isolated Docker test builds. | MUST | PARTIAL | Pinned SDK manifest; packages.lock.json; Dockerfile | Locked restore and portable host tests pass; Compose configuration validates; actual Linux image build awaits an available daemon. |
| NFR-032 | Restrict container privileges and resource impact. | MUST | PARTIAL | compose.yaml; non-root Dockerfile | Configuration has no ports/mounts, no runtime network, read-only root, tmpfs, dropped capabilities and CPU/memory limits; inspect actual container when available. |
| NFR-033 | Exclude user data and credentials from containers. | MUST | PARTIAL | .dockerignore allowlist; no Windows secret implementation | Only selected source/test/catalog/lock files enter context; no keys/audio/databases/local configuration are copied; actual image inspection remains pending. |
| NFR-034 | Portable development tests with clear Windows boundaries. | MUST | PARTIAL | MeetingAssistant.Portable.Tests; linked production source | Portable project compiles/runs independently without WPF/audio/DPAPI/provider implementations; Linux container execution remains pending. |
| NFR-035 | Preserve native Windows runtime and device compatibility. | MUST | PARTIAL | Unchanged WPF/WASAPI platform boundary; native tests | Native Release build and all 19 original tests pass; Docker never hosts WPF/WASAPI; real devices and Windows shell acceptance remain pending. |

## Scope clarifications

- Supported review changes today are speaker rename/merge and report inclusion.
  EditedText exists, but FR-031 has no complete text editor/persistence command.
  Manual transcript/TXT import must not be advertised.
- Storage configuration currently means AppSettings.DataDirectory in JSON/code,
  plus displayed/openable recordings path. Interactive relocation, backup,
  retention/deletion and persistent task completion are absent; optional scope
  decisions are required before promising them.
- Live captions/translation, glossary, room mode, floating captions, raw WAV
  export and automatic reporting already exist. Their remaining verification is
  retained; this documentation revision removes no application feature.
- AutoGenerateReport defaults to false; historical values remain readable but do
  not authorize OpenAI. Startup recovery is local-only. Analysis requires an explicit
  action; configured Soniox batch after normal stop/import is separately disclosed.
- Normal analysis requests both languages together. Report language switching
  and side-by-side rendering read saved data only.

## Historical Sprint 1.1 status distribution

Previous baseline: **69 FR / 24 NFR**. Sprint 1.1 adds **10 FR / 11 NFR** without renumbering existing IDs. Current total: **79 FR / 35 NFR**.

| Status | Functional | Non-functional | Total |
|---|---:|---:|---:|
| VERIFIED | 23 | 7 | 30 |
| IMPLEMENTED / UNVERIFIED | 29 | 0 | 29 |
| PARTIAL | 26 | 22 | 48 |
| NOT IMPLEMENTED | 0 | 6 | 6 |
| BLOCKED | 1 | 0 | 1 |
| **Total** | **79** | **35** | **114** |

## Sprint 2 evidence boundary (5 December 2026)

No new FR/NFR identifiers or database columns are introduced. Recording lifecycle,
local audio integrity and recovery are implemented in the existing services. See
[the Sprint 2 report](docs/SPRINT_2_IMPLEMENTATION_REPORT.md) for actual tests,
modified files, provider policy and remaining acceptance. FR-069 now reflects the
explicit sprint instruction overriding legacy automatic analysis. Existing stored
settings remain readable; the legacy value cannot authorize an OpenAI request.
FR-004 is PARTIAL because automated engine cleanup is covered while actual WPF
close/device timing remains manual. NFR-016 is VERIFIED within the ten-concurrent
controlled-provider scenario; this does not certify provider-side idempotency after
a process crash. FR-014-FR-016, FR-019-FR-024 and NFR-005/NFR-009 retain hardware
or broader acceptance gaps; synthetic captures cannot close those gates.

## Sprint 3 implementation and acceptance boundary

Requirement identifiers remain 79 FR / 35 NFR. Batch submission now checkpoints
upload/job intent before POST, reuses known jobs/results, and blocks ambiguous
resubmission across restart. Local configuration validation precedes new intent.
Cancellation retains known IDs and marks recoverable state; startup remains local-only.
Transcript normalization is deterministic without removing meaningful speech;
speaker changes preserve segment/evidence IDs and the saved report. UI speaker
filtering uses internal IDs and performs no external work. Self-merges reject.
Live final batches retain multiple utterances, exact timed duplicates are ignored,
and disconnect drains final content. Live reconnect now requires explicit action.

FR-023/024/035 retain IMPLEMENTED / UNVERIFIED: injected-output tests are not
audible hardware acceptance. FR-025 remains BLOCKED on authorized live acceptance;
FR-027/032/036/064 and NFR-009/018 remain partial or unverified within their stated
acceptance criteria. FR-031 text editing remains deferred SHOULD scope.
NFR-014/017/023 are corrected to PARTIAL to reflect already-integrated Sprint 4A
provider budgets, returned usage and oversized-input rejection. Persistent usage,
settings integration and verified model capacities remain Sprint 4B work, not
new Sprint 3 implementation. No live quality or billing claim is made.

All current status totals are derived from the normative tables, not historical
milestone summaries. Evidence and remaining gates are recorded in the Sprint 3
report and traceability addendum.

## Current Sprint 3 status distribution

| Status | Count |
|---|---:|
| VERIFIED | 32 |
| IMPLEMENTED / UNVERIFIED | 28 |
| PARTIAL | 50 |
| NOT IMPLEMENTED | 3 |
| BLOCKED | 1 |
