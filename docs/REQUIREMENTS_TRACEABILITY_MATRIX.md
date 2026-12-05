# Requirements Traceability Matrix

> Current verification (Sprint 3, 5 December 2026): Sprint 2 and Sprint 4A are
> integrated on `speakers` at starting commit `8c2237d`. Release build/publish pass;
> 187 Windows and 98 portable tests pass with zero failures/skips. Catalogs have
> 373 matching keys. Hardware/live-provider acceptance and actual Docker execution
> remain open. Earlier milestone counts are historical. See the
> [Sprint 3 implementation report](SPRINT_3_IMPLEMENTATION_REPORT.md).

Revision: 5 December 2026. Status definitions and acceptance criteria are in
[requirements](../MEETING_ASSISTANT_REQUIREMENTS.md). S0-S6 refer to the
[roadmap](../MEETING_ASSISTANT_ROADMAP.md). A target sprint means remaining work
or verification, not rebuilding an implemented foundation. Existing tests passed
in the current Release run; many use controlled providers or synthetic audio.

## Executed test catalogue

| Alias | Existing test (exact class and method) | Evidence boundary |
|---|---|---|
| T01 | `CoreEngineTests.SonioxRealtime_ParseServerMessage_SeparatesProvisionalFinalTranslationAndEndpoint` | Pure parser, no live service |
| T02 | `CoreEngineTests.SonioxRealtime_BuildConfigPayload_IncludesTwoWayTranslationAndStructuredContext` | Payload only |
| T03 | `CoreEngineTests.TranscriptPostProcessor_FlagsShortSpeakersAndFillers_AndKeepsShortObjectionsInReport` | Controlled tokens |
| T04 | `CoreEngineTests.TranscriptPostProcessor_ConcatenatesSonioxSubwordsWithoutAddingSpaces` | Controlled token joining |
| T05 | `CoreEngineTests.ReportValidator_ChecksExactQuotesAndCrossLanguageWeekdays` | Structural grounding/fingerprint |
| T06 | `CoreEngineTests.CrashSafePcmWriter_WritesRawPcm_FillsSilenceGap_AndWrapsValidWav` | Synthetic PCM/WAV |
| T07 | `CoreEngineTests.SqliteMeetingRepository_InitializesWal_PersistsAndRecoversMeetings` | Real temporary SQLite |
| T08 | `CoreEngineTests.ReportExporter_BuildsConsistentBilingualMarkdown` | Formatter, no save dialog |
| T09 | `MeetingPipelineTests.FinalTranscriptReplacesLiveViewAndCanBeReportedWithOnlyAnOpenAiKey` | Fake providers, retained transcript/report error |
| T10 | `MeetingPipelineTests.EmptyFinalTranscriptStaysEmptyEvenIfThereWereLiveCaptions` | Fake providers, canonical empty final result |
| T11 | `MeetingPipelineTests.CloudCleanupFailureIsRetryableAfterDurableResultWithoutASecondUpload` | Fake provider, report call stays at one on retry |
| T12 | `MeetingPipelineTests.SonioxDeleteTreatsAbsentResourceAsCleanAndPropagatesTemporaryFailure` | Controlled HTTP deletion response |
| T13 | `MeetingPipelineTests.ManualReportCanExcludeBackgroundSpeechBeforeSendingText` | Fake providers, automatic report disabled |
| T14 | `MeetingPipelineTests.DualChannelRetryUsesThePersistedResultAndDoesNotUploadEitherTrackAgain` | Fake providers, cached track result |
| T15 | `MeetingPipelineTests.LiveRecordingIsRecoveredFromPcmWithoutCloudCredentials` | Synthetic disk files, no microphone |
| T16 | `MeetingPipelineTests.LocalAndRemoteWritersKeepTheSameTimeWhenCaptureStartsLate` | Synthetic timing, not device clock drift |
| T17 | `MeetingPipelineTests.LegacyDatabaseRestoresShortSpeakersAndSelectsTheSavedFinalTranscript` | Real temporary SQLite migration |
| T18 | `MeetingPipelineTests.ImportedWavIsEncodedAndItsDurationIsKept` | Media Foundation on synthetic WAV |
| T19 | `PresentationIntegrationTests.StoredMeetingsDriveNavigationReportsSearchTasksAndSpeakerEditsWithoutCredentials` | Real SQLite/ViewModel, offscreen fixture, recording flag is test state |

## Requirement mapping

| Requirement ID | Description | Implementation Component | Existing Test | Implementation Status | Target Sprint |
|---|---|---|---|---|---|
| FR-001 | Start one native Windows desktop instance. | Wpf/App.OnStartup; named mutex | T19 window construction only; M01 full startup/mutex missing | IMPLEMENTED / UNVERIFIED | S0 |
| FR-002 | Show database-derived dashboard counts and recent meetings. | RefreshOverviewAsync; RecentMeetings | T19 fixture count assertions | VERIFIED | S1 |
| FR-003 | Navigate between primary WPF pages locally. | NavigateCommand; MainWindow.xaml | T19 page assertions | VERIFIED | S1 |
| FR-004 | Coordinate orderly application exit and service disposal. | App.OnExit; MainWindow.OnClosing | M02 real lifecycle/close test missing | PARTIAL | S2 |
| FR-005 | Preserve active recording when navigating. | Singleton MainViewModel; session banner | T19 recording flag only; M02 actual capture pending | PARTIAL | S2 |
| FR-006 | Create a meeting after validating setup. | StartCaptureAsync; MeetingRecord | T19 rejection paths; M03 successful creation pending | PARTIAL | S2 |
| FR-007 | Retain meeting title, date, duration and audio source metadata. | MeetingRecord; UpsertMeetingAsync | T07 persistence subset; M04 complete round-trip missing | IMPLEMENTED / UNVERIFIED | S2 |
| FR-008 | List stored meetings in history. | Meetings; HistoryView; ListMeetingsAsync | T19 stored fixture | VERIFIED | S5 |
| FR-009 | Search meeting titles locally. | HistorySearch; HistoryView.Filter | T19 search assertions | VERIFIED | S5 |
| FR-010 | Filter history by actual processing status. | HistoryStatus; HistoryStatuses | M05 multi-status assertion missing | IMPLEMENTED / UNVERIFIED | S5 |
| FR-011 | Sort history by creation date in either direction. | OldestFirst; SortHistory | M05 ordering assertion missing | IMPLEMENTED / UNVERIFIED | S5 |
| FR-012 | Open the selected stored meeting detail. | SelectedMeeting; LoadMeetingDetailAsync | T19 stored detail assertions | VERIFIED | S5 |
| FR-013 | Persist meetings, canonical transcripts and reports locally. | IMeetingRepository; SqliteMeetingRepository | T07; T17; T19 real SQLite | VERIFIED | S3 |
| FR-014 | Capture microphone audio with WASAPI. | WasapiDualCaptureEngine; MicrophoneTrackCapturer | M03 real microphone check missing | IMPLEMENTED / UNVERIFIED | S2 |
| FR-015 | Capture a selected application without automatic source substitution. | ProcessLoopbackTrackCapturer; AppProcessEnumerator | M03 process/fallback check missing | IMPLEMENTED / UNVERIFIED | S2 |
| FR-016 | Capture microphone and application tracks in one session. | CaptureMode.DualLoopbackAndMic | T16 synthetic timing only; M03 hardware pending | IMPLEMENTED / UNVERIFIED | S2 |
| FR-017 | Select and validate audio source and required target. | AvailableCaptureModes; SelectedApp; StartCaptureCommand | T19 missing-target rejection; source mapping inspection | VERIFIED | S2 |
| FR-018 | Display actual recording and processing state. | IsRecording; JobProgressEvent; PresentationLabels | T19 fixture state only; M02/M06 real events pending | PARTIAL | S2 |
| FR-019 | Display elapsed capture duration. | Capture session clock and DispatcherTimer | M03 timing measurement missing | IMPLEMENTED / UNVERIFIED | S2 |
| FR-020 | Display measured audio levels and capture warnings. | CaptureHealthEvent; RemoteVuPercent; LocalVuPercent | M03 level/silence check missing | IMPLEMENTED / UNVERIFIED | S2 |
| FR-021 | Stop capture safely and drain audio writers. | StopCaptureAsync; MainWindow.OnClosing; CrashSafePcmWriter | T06/T15 synthetic subsets; M02 hardware close pending | PARTIAL | S2 |
| FR-022 | Import supported audio or video with audio. | ImportAudioFileCommand; MediaFoundationEncoderService | T18 two-second WAV; M07 codecs/dialogs pending | PARTIAL | S2 |
| FR-023 | Play, pause and stop stored meeting audio. | AudioPlaybackService; playback commands | M08 hardware playback missing | IMPLEMENTED / UNVERIFIED | S3 |
| FR-024 | Seek from the slider or a transcript timestamp. | PlaybackPositionMs; PlaySegmentCommand | T19 evidence routing only; M08 audible seek missing | IMPLEMENTED / UNVERIFIED | S3 |
| FR-025 | Generate final speech transcripts through Soniox batch processing. | IAsyncSttProvider; SonioxAsyncV6Provider; JobOrchestrator | T09/T11/T14 controlled providers; B01 live acceptance blocked | BLOCKED | S3 |
| FR-026 | Preserve ordered timestamps and stable segment references. | TranscriptPostProcessor; TranscriptSegment; repository | T03/T04; T19 merge ID assertions | VERIFIED | S3 |
| FR-027 | Request and process speaker diarization labels. | AsyncSttOptions; Soniox providers; post-processor | T03 controlled labels; B01 live quality pending | PARTIAL | S3 |
| FR-028 | Render original transcript text and available translations. | Captions; CaptionDisplayItem; transcript tab | T19 fixture render; T01 token parser | VERIFIED | S3 |
| FR-029 | Search transcript text locally. | TranscriptSearchQuery; ApplyTranscriptFilter | T19 transcript search | VERIFIED | S3 |
| FR-030 | Review filler and excluded speech without deleting source text. | HideFillers; HideExcludedSpeech; ToggleSegmentInReportCommand | T03/T09/T13 input subsets; M09 full UI toggles missing | PARTIAL | S3 |
| FR-031 | Support explicit transcript text correction preserving original data. | EditedText/EffectiveText; planned edit command | M10 mutation/UI tests absent; model field only | PARTIAL | S3 |
| FR-032 | Handle transcription errors and supported retries. | JobOrchestrator; per-track job/results | T12/T14 subsets; M06 live failure checks missing | PARTIAL | S3 |
| FR-033 | Show speaker labels without automatic identity claims. | SpeakerItemViewModel; TranscriptPostProcessor | T03/T17/T19 controlled labels | VERIFIED | S3 |
| FR-034 | Rename a speaker persistently. | SaveSpeakerNameCommand; RenameSpeakerAsync | T07/T19 rename assertions | VERIFIED | S3 |
| FR-035 | Listen to a sample from the correct speaker channel. | PlaySpeakerSampleCommand; AudioPlaybackService | M08 sample playback missing | IMPLEMENTED / UNVERIFIED | S3 |
| FR-036 | Merge duplicate speakers after confirmation. | MergeSpeakerCommand; MergeSpeakerAsync | T19 valid repository merge only; M11 dialog/rejection checks missing | PARTIAL | S3 |
| FR-037 | Exclude a speaker from report input. | ToggleSpeakerInReportCommand; SetSpeakerFilteredAsync | T13 input exclusion; T19 persisted state | VERIFIED | S3 |
| FR-038 | Restore an excluded speaker. | FilteredSpeakers; ToggleSpeakerInReportCommand | T19 restore assertion | VERIFIED | S3 |
| FR-039 | Generate a meeting summary. | OpenAiGpt54MiniProvider; ExecutiveSummary | T08 stored formatter subset; B02 live generation pending | IMPLEMENTED / UNVERIFIED | S4 |
| FR-040 | Extract key discussion topics. | OpenAiGpt54MiniProvider; Topics | T08 stored formatter subset; B02 semantic review pending | IMPLEMENTED / UNVERIFIED | S4 |
| FR-041 | Extract agreed decisions. | OpenAiGpt54MiniProvider; Decisions | T05 validator subset; B02 semantic review pending | IMPLEMENTED / UNVERIFIED | S4 |
| FR-042 | Extract action items. | OpenAiGpt54MiniProvider; ActionItems | T08/T19 stored fixture only; B02 live extraction pending | IMPLEMENTED / UNVERIFIED | S4 |
| FR-043 | Identify action assignees only when grounded. | AssigneeSpeakerId/Assignee; ReportValidator | T05/T19 validator/presentation subsets; B02 extraction pending | IMPLEMENTED / UNVERIFIED | S4 |
| FR-044 | Identify deadlines only when grounded. | DueDateText/DueDateIso; ReportValidator | T05/T19 structural/presentation subsets; B02 live extraction pending | IMPLEMENTED / UNVERIFIED | S4 |
| FR-045 | Extract consensus points. | OpenAiGpt54MiniProvider; ConsensusPoints | B02 live semantic evaluation missing | IMPLEMENTED / UNVERIFIED | S4 |
| FR-046 | Extract disagreements. | OpenAiGpt54MiniProvider; Disagreements | T03 short objections retained upstream; B02 generation pending | IMPLEMENTED / UNVERIFIED | S4 |
| FR-047 | Extract open questions. | OpenAiGpt54MiniProvider; OpenQuestions | B02 live semantic evaluation missing | IMPLEMENTED / UNVERIFIED | S4 |
| FR-048 | Validate report evidence against included transcript segments. | ReportValidator.ValidateAndSanitize | T05 structural citation assertions | VERIFIED | S4 |
| FR-049 | Produce equivalent Turkish and English fields in one report. | Strict report schema; LocalizedText | T05 weekday/T19 stored projections; B02 live equivalence pending | PARTIAL | S4 |
| FR-050 | Request analysis or regeneration through the existing queue. | RunOrRefreshAnalysisCommand; WriteReportAsync | T11 reuse/T13 manual trigger; M12 concurrency/policy missing | PARTIAL | S4 |
| FR-051 | Warn when a saved report is stale. | IsReportStale; ComputeInputFingerprint | T05 fingerprint/T19 stale fixture; M12 policy gaps | PARTIAL | S4 |
| FR-052 | Display seven structured report sections and an action table. | ProjectReportSections; MainWindow report tab | T19 projection/layout assertions | VERIFIED | S5 |
| FR-053 | Switch or compare stored report languages locally. | ReportLanguageIndex; bilingual section collections | T19 language assertions; local call-path inspection | VERIFIED | S5 |
| FR-054 | Navigate from evidence to source transcript and audio. | OpenEvidenceCommand; EvidenceSegmentRequested | T19 tab routing only; M08/M09 playback/missing source pending | PARTIAL | S5 |
| FR-055 | Export stored results to Markdown. | ExportMarkdownCommand; ReportExporter.BuildMarkdown | T08/T09 formatter subsets; M13 save/file check missing | PARTIAL | S5 |
| FR-056 | Export stored results to JSON. | ExportJsonCommand; ReportExporter.BuildJson | M13 JSON contract/file tests absent | IMPLEMENTED / UNVERIFIED | S5 |
| FR-057 | Display searchable read-only tasks from stored reports. | RefreshOverviewAsync; TasksView; OpenTaskCommand | T19 counts/search/missing-value assertions | VERIFIED | S5 |
| FR-058 | Configure existing audio and recording options. | SettingsWindow; AppSettings | M14 settings save/relaunch missing | IMPLEMENTED / UNVERIFIED | S5 |
| FR-059 | Configure Soniox access and accurately name the provider. | SonioxKeyBox; AppSettings; ISecretStore | Source inspection; M14 Soniox settings/key checks missing | PARTIAL | S5 |
| FR-060 | Configure OpenAI access and display its configured model. | OpenAiKeyBox; AiProviderLabel; OpenAiReportModel | T19 missing-key rejection; M14 model/key persistence pending | PARTIAL | S5 |
| FR-061 | Secure API keys with CurrentUser DPAPI and masked inputs. | DpapiSecretStore; PasswordBoxes | M15 DPAPI/canary/blank-input tests missing | IMPLEMENTED / UNVERIFIED | S5 |
| FR-062 | Display storage location and open the recordings folder. | StorageDirectory; OpenRecordingsFolderCommand | M14 path/folder action pending | IMPLEMENTED / UNVERIFIED | S5 |
| FR-063 | Expose useful advanced diagnostics away from primary screens. | DiagnosticsLog; OsCapabilityBadge; binding trace | T19 binding listener only; M15 log review missing | PARTIAL | S5 |
| FR-064 | Provide optional Soniox live captions and translation. | LiveSessionCoordinator; SonioxRealtimeV6Client | T01/T02 parser/config only; B01 live interruption pending | IMPLEMENTED / UNVERIFIED | S3 |
| FR-065 | Provide an optional floating caption window. | ToggleFloatingOverlayCommand; FloatingCaptionWindow | M16 real overlay workflow missing | IMPLEMENTED / UNVERIFIED | S1 |
| FR-066 | Pass user glossary terms to existing transcription requests. | BuildGlossary; StructuredGlossary; Soniox context | T02 context payload subset; B01 real effect pending | PARTIAL | S3 |
| FR-067 | Support existing optional hybrid-room local diarization. | LocalMultiSpeaker; AsyncSttOptions; live coordinator | T14 normal mapping only; B01 room check pending | IMPLEMENTED / UNVERIFIED | S3 |
| FR-068 | Export raw recorded audio tracks as WAV. | ExportRecordedWavCommand; WrapPcmToWav | T06 WAV wrapping only; M13 UI/file checks pending | PARTIAL | S5 |
| FR-069 | Require explicit authorization for post-transcript reporting while retaining legacy settings compatibility. | requestReport guard; legacy settings compatibility | LegacyAutomaticSettingCannotAuthorizeAnalysis; StartupRecoveryNeverInvokesProvidersAndRetainsCompletedReports | VERIFIED | S4 |
| NFR-001 | Usability and bilingual desktop presentation. | WPF resources; MainWindow; SettingsWindow | T19 views only; M17 usability session missing | PARTIAL | S1 |
| NFR-002 | Desktop resizing and display scaling. | Grids; wrapping rows; virtualized lists | T19 logical layouts/raster renders; M17 actual DPI pending | PARTIAL | S1 |
| NFR-003 | Measure interactive performance before enforcing targets. | Planned startup/history/search profiling | M18 benchmark absent; no measured baseline | NOT IMPLEMENTED | S6 |
| NFR-004 | Measure and bound desktop memory usage. | Planned memory profiling; overview and capture queues | M18 benchmark absent; target provisional | NOT IMPLEMENTED | S6 |
| NFR-005 | Preserve capture reliability and report overload. | CrashSafePcmWriter; capture health/device recovery | T06/T16 synthetic writers; M03 endurance/device-loss pending | PARTIAL | S2 |
| NFR-006 | Maintain consistent local persistence. | SqliteMeetingRepository; WAL; canonical source | T07/T17/T19 real SQLite assertions | VERIFIED | S3 |
| NFR-007 | Make local and external data boundaries explicit. | Consent text; SQLite/audio; provider adapters | Source review only; M15 privacy/retention review missing | PARTIAL | S6 |
| NFR-008 | Protect API keys at rest and in outputs. | DpapiSecretStore; PasswordBoxes; exporters/loggers | M15 security tests absent | PARTIAL | S5 |
| NFR-009 | Recover interrupted jobs without losing durable results. | RecoverPendingJobsAsync; track checkpoints; PCM recovery | T11/T14/T15 subsets; M02 real restart pending | PARTIAL | S2 |
| NFR-010 | Preserve MVVM and existing service architecture. | Project references; ViewModels; Core interfaces | Current build and project/DI inspection | VERIFIED | S0 |
| NFR-011 | Provide accessible keyboard and screen-reader operation. | Focusable WPF controls; automation labels | T19 binding checks only; M17 accessibility audit pending | PARTIAL | S1 |
| NFR-012 | Keep verification reproducible without paid APIs. | MeetingAssistant.Tests; temporary SQLite; provider doubles | Current Release run: 19 passed | VERIFIED | S0 |
| NFR-013 | Avoid LLM calls for ordinary desktop operations. | Local views/projections; explicit report queue | Call-path review and T19 projections; M12 boundary-spy coverage pending | PARTIAL | S4 |
| NFR-014 | Enforce configurable input and output token budgets. | Integrated TokenBudget/AnalysisProviderOptions; deployment settings pending | AiOptimizationTests/AiProviderTests; integrated budget rejection test; settings/capacity pending | PARTIAL | S4 |
| NFR-015 | Cache with complete input and policy identity. | Fingerprint; WriteReportAsync; meeting_reports | T05 input fingerprint; T11 reuse; M12 policy-version gaps | PARTIAL | S4 |
| NFR-016 | Prevent duplicate concurrent analysis submissions. | JobOrchestrator._scheduled; async commands; pending guard | TenPendingAnalysisRequestsShareOneProviderCallAndReuseSavedReport; ConcurrentRequestsDoNotDuplicateTranscriptionAndCancellationReleasesGuard | VERIFIED | S4 |
| NFR-017 | Measure actual token usage and separate provider costs. | ProviderUsage/GenerateAnalysisAsync; usage persistence pending | AiProviderTests usage extraction; persistent telemetry and B02 paid sample pending | PARTIAL | S4 |
| NFR-018 | Bound Soniox dependency errors and retries. | Soniox adapters; JobOrchestrator | T01/T02/T12/T14 subsets; M06 live outage/replay pending | PARTIAL | S3 |
| NFR-019 | Bound OpenAI failures while retaining transcripts. | OpenAiGpt54MiniProvider; report failure branch | T09 fake failure only; M20 real HTTP adapter contracts absent | PARTIAL | S4 |
| NFR-020 | Provide diagnostics with sensitive-data controls. | DiagnosticsLog; ILogger; optional binding trace | T19 binding errors only; M15 redaction tests absent | PARTIAL | S5 |
| NFR-021 | Deliver a repeatable Windows distribution. | Start-MeetingAssistant.cmd; planned publish checklist | M21 clean-machine publish verification absent | NOT IMPLEMENTED | S6 |
| NFR-022 | Handle corrupt settings and write failures visibly. | AppSettings.LoadOrDefault/Save; SettingsWindow; secret store | M14/M15 corruption/write tests absent | PARTIAL | S5 |
| NFR-023 | Control oversized transcript analysis. | Integrated preflight rejection; chunking deferred | AiOptimizationTests oversize tests; integrated zero-HTTP rejection; live capacity pending | PARTIAL | S4 |
| NFR-024 | Expose AI draft grounding limits. | ReportValidator; draft/unverified UI; evaluation corpus | T05 structural grounding only; B02 semantic review pending | PARTIAL | S4 |

## Missing acceptance scenarios and blockers

These are development/verification task IDs, not extra requirement IDs.

| Task | Remaining work or evidence | Owning sprint |
|---|---|---|
| M01 | Full startup, initialization failure and second-instance behavior | S0/S6 |
| M02 | Real start/stop/close timing, concurrent capture rejection, restart and interruption | S2/S6 |
| M03 | Microphone/process/system/dual capture, process isolation, meters, timing, drift and endurance | S2/S6 |
| M04 | Full metadata/import/capture persistence round-trip | S2 |
| M05 | Multi-status history filtering, date ordering and large fixtures | S5 |
| M06 | Soniox authentication/rate-limit/network/timeout/cancellation/recovery and observed cleanup | S3/S6 |
| M07 | Native import dialog, supported codecs, invalid/empty/overlong files | S2 |
| M08 | Hardware playback, audible timestamp seek and correct-channel speaker samples | S3 |
| M09 | Complete transcript filter/exclusion UI and missing evidence sources | S3/S5 |
| M10 | Optional text correction operation/UI preserving original text and IDs | S3, SHOULD after MVP |
| M11 | Merge cancel/confirm and invalid/cross-meeting target rejection | S3 |
| M12 | Concurrent submissions, zero-call UI spies, policy-version cache, automatic/recovery billing policy | S4 |
| M13 | Markdown/JSON file contracts and native save actions; existing WAV export UI | S5 |
| M14 | Settings save/relaunch, paths, environment fallback, corrupt settings and write failures | S5 |
| M15 | DPAPI/wrong-user/canary tests, redaction, privacy/retention and storage failure | S5/S6 |
| M16 | Optional overlay and live captions, retaining capture during disconnects | S3 |
| M17 | First-time usability, keyboard/screen reader, actual DPI and small work areas | S1/S6 |
| M18 | Reference-machine startup/search/memory/long-recording benchmark | S6 |
| M19 | Token counting/budgets, usage/cost persistence and oversized analysis tests | S4 |
| M20 | OpenAI HTTP request/schema/refusal/truncation/invalid JSON/timeout/auth contracts | S4 |
| M21 | Publish artifact, launcher and clean Windows distribution verification | S6 |
| B01 | Authorized Soniox credentials, a bounded billable-service test budget, consented audio and a suitable device session have not been supplied for live acceptance | S3/S6 |
| B02 | Authorized OpenAI credentials/model access and a bounded live evaluation budget have not been supplied; current model availability and actual usage are unverified | S4/S6 |
| B03 | User actively uses this PC; foreground automation, real audio capture and OS DPI changes are deferred to a suitable session | S2/S6 |

## Reconciliation and coverage gaps

The former platform proposal conflicted with the actual application. This revision
aligns all normative requirements and diagrams with the same native architecture.
The old short-form identifiers described a different proposal and are superseded
by FR-001–FR-069 and NFR-001–NFR-024; no valid one-to-one semantic mapping exists.
Other documents link to this requirement set rather than repeating normative rows.

Previously underdocumented existing functionality includes raw WAV export, live
translation, floating captions, glossary context, hybrid-room mode, canonical
transcript source selection, checkpointed remote cleanup and automatic/recovered
report jobs. A setting or database table is not evidence of completed TTS or
automatic speaker identity functionality; those are not planned deliverables.

Requirements without complete implementations: FR-031 (model field only),
NFR-003/004 (performance/memory measurement), NFR-014/017/023 (budgets, usage and
oversized analysis), NFR-021 (verified distribution). Broad untested paths are
M01–M03, M05–M08, M11–M15 and M20–M21. Existing test mappings explicitly name
subsets and do not upgrade their owning requirement to VERIFIED.

Token limits, returned usage and oversized handling are separate obligations:
one governs a request, one measures returned consumption, one governs input
above the limit. Diarization is distinct from identity recognition; extracted
tasks are distinct from persistent task management. These distinctions avoid
duplicate scope and misleading implementation claims.

## Sprint 1.1 evidence update

The original T01-T19 methods are preserved. T19 now uses a plain offscreen
Application subclass with production startup/recovery explicitly suppressed,
in-memory empty secrets and failing/counting report/batch/live provider boundaries.
Language changes retain fixture state and record zero provider calls. It also
checks language save failure, independent speech/report settings and user content.

New exact test coverage:

- BrandingIntegrationTests.OriginalBrandingAssetsHaveRequiredDimensionsAndTransparency
- BrandingIntegrationTests.CompiledExecutableContainsAllSevenOriginalIconFrames
- BrandingIntegrationTests.AllWindowsUseBrandIconAndEveryDynamicTextKeyExistsInBothCatalogs
- PortableBehaviorTests.LanguageCatalogsHaveMatchingNonEmptyKeysAndFormatPlaceholders
- PortableBehaviorTests.LanguageFallbackAndExistingSettingsRemainCompatible (four cases)
- PortableBehaviorTests.LanguagePreferencePersistsWithoutChangingSpeechOrProviderSettings
- PortableBehaviorTests.LocalizedErrorsAndFormattingDoNotTranslateUserContent
- PortableBehaviorTests.CultureSwitchLeavesReportSerializationAndFingerprintInvariant
- PortableBehaviorTests.TranscriptAndGroundedReportUseOriginalEvidenceIds
- PortableBehaviorTests.PortableSqliteRoundTripPreservesCanonicalSpeech

The ten portable cases execute against Core in the Windows test assembly and
against linked production sources in the net10.0 portable assembly. Current
solution results are 32 Windows + 10 portable = 42 successful executions, not
42 distinct scenarios. Actual Linux container build/run is blocked by an unavailable
Docker Linux engine; Compose configuration and the official pinned SDK manifest
were checked without starting Docker or pulling an image. Native shell/device
verification remains B03.

## Sprint 1.1 requirement mapping

| Requirement ID | Description | Implementation Component | Existing Test | Implementation Status | Target Sprint |
|---|---|---|---|---|---|
| FR-070 | Professional product branding across application surfaces. | BrandLogo; window resources; sidebar/settings | T19 bilingual renders; BrandingIntegrationTests; native shell pending | PARTIAL | S1.1 |
| FR-071 | Maintain original editable vector logo and export assets. | Assets/Branding; Generate-Branding.ps1 | BrandingIntegrationTests.OriginalBrandingAssetsHaveRequiredDimensionsAndTransparency | VERIFIED | S1.1 |
| FR-072 | Embed multi-resolution Windows executable/window icons. | ApplicationIcon; app.ico; Window.Icon | BrandingIntegrationTests.CompiledExecutableContainsAllSevenOriginalIconFrames; Window.Icon configuration; shell pending | PARTIAL | S1.1 |
| FR-073 | Provide a complete resource-based Turkish interface. | tr-TR.json; AppText; LocalizationService | PortableBehaviorTests catalog parity; referenced key tests; extended T19 Turkish render; manual workflows pending | PARTIAL | S1.1 |
| FR-074 | Provide equivalent resource-based English interface. | en-US.json; AppText; LocalizationService | PortableBehaviorTests catalog parity; referenced key tests; extended T19 English render; manual workflows pending | PARTIAL | S1.1 |
| FR-075 | Switch the UI language immediately without restarting. | ApplicationLanguage; LocalizationService.SaveAndApply | Extended T19 runtime switching, retained page/filter/input/fixture state and provider spies | VERIFIED | S1.1 |
| FR-076 | Persist the UI language with safe fallback and settings compatibility. | AppSettings.ApplicationLanguage; SaveAndApply | PortableBehaviorTests settings/fallback/persistence; T19 failed-save rollback | VERIFIED | S1.1 |
| FR-077 | Keep UI language independent of speech and transcript data. | ApplicationLanguage vs PreferredLanguage; local projections | Extended T19 speech/data preservation; invariant fingerprint/processing tests | VERIFIED | S1.1 |
| FR-078 | Keep UI language independent of stored report language. | ReportLanguageIndex; bilingual stored report | Extended T19 independent ReportLanguageIndex/content; zero report spy calls | VERIFIED | S1.1 |
| FR-079 | Localize application-owned states, errors and confirmation dialogs. | AppText catalogs; localized ConfirmationDialog; provider message envelopes | PortableBehaviorTests localized errors; T19 validation and offscreen confirmation/settings dialogs; live errors pending | PARTIAL | S1.1 |
| NFR-025 | Localization catalog completeness and key parity. | Embedded tr-TR/en-US JSON; catalog and source-key tests | Catalog nonempty/key/placeholder parity and referenced XAML/C# keys | VERIFIED | S1.1 |
| NFR-026 | Centralized maintainable UI translation resources. | AppText and LocalizationService | AppText/LocalizationService dependency/source inspection; same bilingual WPF views | VERIFIED | S1.1 |
| NFR-027 | Culture-aware presentation with invariant persisted data. | AppText.Culture; locale-aware converters; JSON/fingerprint | PortableBehaviorTests number/JSON/fingerprint/processing invariance; T19 short date conversion | VERIFIED | S1.1 |
| NFR-028 | Consistent scalable product branding. | SVG/WPF vector; PNG; multi-frame ICO | PNG/native resource/PE ICO tests; bilingual renders; actual Windows shell pending | PARTIAL | S1.1 |
| NFR-029 | Reliable non-disruptive language changes. | LocalizationService; local ViewModel refresh | Extended T19 fixture state/input/filter preservation; actual hardware language switch pending | PARTIAL | S1.1 |
| NFR-030 | Zero external requests during UI language switching. | Dependency-free localization service; provider spies | T19 report, async Soniox and realtime factory call counters all zero | VERIFIED | S1.1 |
| NFR-031 | Reproducible isolated Docker test builds. | Pinned SDK manifest; packages.lock.json; Dockerfile | Compose config exit 0; pinned official manifest; locked restore; actual Docker build pending | PARTIAL | S1.1 |
| NFR-032 | Restrict container privileges and resource impact. | compose.yaml; non-root Dockerfile | Compose non-root/read-only/no-network/resource-limit configuration inspection; runtime pending | PARTIAL | S1.1 |
| NFR-033 | Exclude user data and credentials from containers. | .dockerignore allowlist; no Windows secret implementation | Default-deny context/source-only copy review; actual image inspection pending | PARTIAL | S1.1 |
| NFR-034 | Portable development tests with clear Windows boundaries. | MeetingAssistant.Portable.Tests; linked production source | 10 net10.0 portable cases pass on Windows; actual Linux engine unavailable | PARTIAL | S1.1 |
| NFR-035 | Preserve native Windows runtime and device compatibility. | Unchanged WPF/WASAPI platform boundary; native tests | Native Release build and original regressions preserved; device/shell verification pending | PARTIAL | S1.1 |

## Sprint 2 executed evidence

New native tests use production capture coordination with injected capturer doubles,
real generated WAV/AAC, and isolated SQLite. Portable AudioIntegrityTests execute
against linked production validation on net10.0 and against Core in the native suite.

| Existing requirements | New evidence | Remaining acceptance |
|---|---|---|
| FR-004-FR-007, FR-017-FR-021; NFR-005/NFR-009/NFR-022 | RecordingLifecycleTests: duplicate start, concurrent stop, cancellation, failed initialization, capture fault, invalid mode/inactive stop, concurrent writer completion and odd-byte salvage | Physical capture, window-close timing, disk pressure and accurate device meters remain manual |
| FR-007/FR-013/FR-021; NFR-006/NFR-009 | ReopeningDatabaseRecoversInterruptedRecordingWithoutChangingExistingMeeting; existing T15/T17 | Real forced termination/buffer-loss measurements pending |
| FR-022/FR-068; NFR-005/NFR-012 | AudioIntegrityTests (10 cases); InvalidMediaNeverReachesProvider; ImportRejectsUnsupportedMissingAndExistingDestinations; T06/T18 | MP3/M4A/MP4 installed codec matrix, native dialogs and audible output pending |
| FR-032/FR-050/FR-069; NFR-013/NFR-016 | LegacyAutomaticSettingCannotAuthorizeAnalysis; StartupRecoveryNeverInvokesProvidersAndRetainsCompletedReports; concurrent transcription/cancellation and ten pending analysis requests | No live paid-provider requests; crash between provider acceptance and durable job-ID save remains a provider idempotency limitation |
| FR-064; FR-021 | LiveStopDrainsFinalCaptionsAndDisposesEveryStreamAfterDisconnectFailure | Optional real live-caption disconnect/reconnect acceptance pending |
| FR-073-FR-079; NFR-025/NFR-029/NFR-030 | Catalog parity, referenced keys, RecordingErrorsRelocalizeWithoutDamagingTurkishCharacters, extended offscreen ViewModel/engine lifecycle test | Actual language change/navigation during WASAPI capture remains manual |

FR-069 is explicitly superseded by the sprint's authorization policy, using its
existing ID. NFR-016 is verified for the controlled concurrency scenario, not a
claim of remote exactly-once billing across crashes. See the current counts and
command results in [the Sprint 2 report](SPRINT_2_IMPLEMENTATION_REPORT.md).

Final-review evidence: RecordingLifecycleTests.MicrophoneOnlyIgnoresAnUnavailableApplicationLeftInSetup
covers FR-017/FR-018/FR-021 with the production monitor and injected capture.
Native suite is now 58 cases; portable remains 20. This does not upgrade physical
microphone/process-capture requirements or broaden FR-069/NFR-016 claims.

## Sprint 3 verification overlay

All requirement IDs are retained. Status changes are restricted to correcting
NFR-014/017/023 from NOT IMPLEMENTED to PARTIAL for integrated Sprint 4A code;
no live/hardware requirement is promoted using test doubles.

| Requirement | Current evidence | Remaining gap / retained status |
|---|---|---|
| FR-013/026; NFR-006 | TranscriptReviewTests.SpeakerChangesPersistAndInvalidateReportsWhileEvidenceAndOriginalTextSurvive; existing legacy DB tests | VERIFIED within isolated SQLite scope; production DB untouched |
| FR-023/024/035 | PlaybackTests (4): seek/state/bounded sample/init failure/disposal with synthetic WAV and fake output | IMPLEMENTED / UNVERIFIED audible device acceptance |
| FR-025/032; NFR-009/018 | SonioxProviderTests (13), new MeetingPipelineTests checkpoint/ambiguity/rejection/cancellation cases | FR-025 BLOCKED live acceptance; dependency/recovery requirements remain PARTIAL |
| FR-027/033/066/067 | Existing payload/diarization/glossary tests plus deterministic multilingual TranscriptReviewTests | No new live accuracy claim |
| FR-028/029/030 | Existing presentation test expanded with ID-based speaker filter and original-text check | Search/filter local; full manual accessibility remains pending |
| FR-034/036/037/038 | TranscriptReviewTests: rename, exclusion/restoration, merge validation/cancel, reload/staleness | FR-036 PARTIAL pending actual confirmation-dialog acceptance; other scoped VERIFIED statuses retained |
| FR-048/054; NFR-024 | Existing evidence tests; speaker merge IDs unchanged; integrated AI-failure tests | Audible evidence routing/semantic corpus acceptance remain open |
| FR-064 | LiveTranscriptionTests (3), existing realtime parser/config and live-stop tests | IMPLEMENTED / UNVERIFIED real stream/translation/overlay; no automatic reconnect |
| FR-069; NFR-013/016 | Existing explicit-action/local-only recovery/provider-spy/concurrency tests; three IntegratedAiFailurePreservesCanonicalIdsAndPreviousReport cases | No automatic analysis added; no broad live-service guarantee |
| NFR-014/023 | IntegratedAiFailurePreservesCanonicalIdsAndPreviousReport("budget"); existing AiOptimizationTests and AiProviderTests | PARTIAL: capacity/settings acceptance pending; oversized input blocks without HTTP |
| NFR-017 | Existing AiProviderTests.SingleRequestPreservesStructuredBilingualContractAndCapturesUsage | PARTIAL: per-request usage exists; persistence/live billing remains open |
| NFR-025/026/030 | Existing catalog/placeholders/reference and provider-spy tests, 373 keys | Scoped VERIFIED retained |
| NFR-031-035 | Locked host portable tests and Compose config, preserved source inclusions/branding | Actual Linux and hardware acceptance remain pending |

Current execution totals: 187 native + 98 portable = 285 test executions; the
98 shared cases execute in both assemblies. There are 39 added distinct expanded
cases, ten shared and 29 native-only. No existing test was removed or skipped.
One existing cancellation test now asserts no resubmission after an ambiguous
upload, preserving its concurrency/guard-release purpose under the safer policy.
The complete scenario/results and unchanged-status rationale are in the Sprint 3 report.
