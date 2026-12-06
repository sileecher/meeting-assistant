# Sprint 3 — Soniox transcription, speaker management and integration stabilization

> **Historical Notice (Superseded in Sprint 3.1):** The Soniox cloud batch/realtime transcription architecture documented in this Sprint 3 report has been **superseded** by the Sprint 3.1 local-first `Whisper.NET` migration ([SPRINT_3_1_IMPLEMENTATION_REPORT.md](SPRINT_3_1_IMPLEMENTATION_REPORT.md)). Provider-independent transcript post-processing, speaker management, playback, and SQLite safeguards from Sprint 3 remain active; this document is preserved unaltered below as the historical Sprint 3 record.

Verification date: **5 December 2026, Europe/Istanbul**. Branch: `speakers`.
Changes are uncommitted. No push, merge, branch deletion, worktree cleanup,
microphone capture, computer-audio capture, audible test or paid API call occurred.

## A. Executive Summary

Sprint 3 strengthens the existing native Windows audio-to-transcript and review
workflow. It reuses WPF/MVVM, SQLite, WASAPI/process capture, the Soniox batch/live
adapters, existing speaker commands, playback, and integrated Sprint 4A analysis
preparation. No replacement provider, backend, runtime or dependency was added.

Implemented changes cover durable non-idempotent submission intent, conservative
duplicate prevention after unknown completion, local configuration validation,
safe localized provider failures, cancellation checkpoint retention, deterministic
token processing, transactional self-merge rejection, local speaker filtering,
bounded segment playback and testable playback output. Live processing retains
multiple finalized utterances in one batch, suppresses exact timed repeats,
serializes persistence and drains final content. It no longer silently opens a
new paid session following a disconnect.

The integrated baseline passed before implementation: **148 Windows / 88 portable**.
Final results are **187 Windows / 98 portable**, zero failed or skipped cases.
Release build has zero warnings/errors; locked portable restore/tests and
framework-dependent Release publish pass. Catalog parity is **373 keys** per
language. Existing branding/icon and database compatibility tests pass.

Implementation is ready for conditional integration review. Production readiness
is **NO-GO** pending hardware, authorized live-provider, clean-machine and other
manual acceptance. Docker execution is blocked by the unavailable existing Linux
engine. Unknown submissions require provider reconciliation; no automated
reconciliation UI is claimed. Optional transcript text editing remains deferred.

## B. Starting Repository State

| Item | Observed baseline |
|---|---|
| Branch | `speakers`, not `main` |
| Starting commit | `8c2237d97e5cf39b1f2b15d50dd4405f6c33c84278ccbf25814768efb5c790f6` |
| Initial working tree | Modified `.gitignore`, `.dockerignore`, untracked `AGENTS.md` from the preceding workspace-policy task; preserved |
| Local/cached remote refs | `main` and cached `origin/main` at HEAD; Sprint 2 `4128869`, Sprint 4A `38cbf86`, integration branch `4128869`, Sprint 5A branch `d82b511` |
| Actual remote advertisement | `git ls-remote --heads origin` advertised only `main` at HEAD. Cached feature refs were not treated as current remote branches |
| Ancestry | `git merge-base --is-ancestor 4128869 HEAD` and the same command for `38cbf86` both exited 0 |
| Existing merges | `299a494` integrated Sprint 4A; `78348da` merged main into frontend work; `8c2237d` integrated frontend/Sprint 2 |
| Worktrees | Three external registrations marked prunable; all three recorded directories absent. No registration, branch or external path changed |
| Sprint 5A | Branch points to common checkpoint `d82b511`; no separate completed Sprint 5A implementation/report found. Left untouched |
| SDK | Existing `%LOCALAPPDATA%\MeetingAssistant\dotnet\dotnet.exe`, **10.0.404**; global PATH SDK is **8.0.418** |
| Baseline build | Release, exit 0, zero warnings/errors |
| Baseline tests | 148 native + 88 portable passed; zero failures/skips |
| Known blockers | Active-PC hardware restrictions, no authorized paid acceptance, unavailable Docker Linux pipe, unverified clean-machine distribution |

The existing checkout was already the integrated development baseline. No merge,
new worktree, checkout, fetch, reset, stash, commit or push was necessary.
The historical three proposed integration checks had no separate recoverable
uncommitted worktree directory. Three concrete integrated AI failure cases were
added here against the actual production adapter instead of claiming recovery of
unseen work.

## C. Architecture and Integration Findings

Batch processing validates and prepares local tracks, uploads each missing file,
creates one job, polls its saved ID, fetches tokens, saves a per-channel result,
post-processes it and transactionally selects AsyncRefined as the canonical source.
Cleanup follows durable channel-result persistence. Cached tracks and canonical
transcripts prevent re-upload and reprocessing of completed work.

The paid operation boundary is job creation/audio processing. File upload is also
an external operation with privacy/resource implications. The adapter contract
keeps upload, creation, polling, fetch and deletion separate. No undocumented
endpoint, idempotency header or request field was added. Public official references
were inspected without authenticating to the API:

- [Upload file](https://docs.soniox.com/api-reference/stt/files/upload_file): multipart upload contract.
- [Create transcription](https://docs.soniox.com/api-reference/stt/transcriptions/create_transcription): model, file, diarization, language and context fields.
- [Get transcript](https://docs.soniox.com/api-reference/stt/transcriptions/get_transcription_transcript): completed-job text and timed tokens.
- [Models](https://docs.soniox.com/stt/models): v6 identifiers are listed as active; account access remains untested.
- [Realtime transcription](https://docs.soniox.com/stt/rt/real-time-transcription): provisional and final token boundaries. Current documented final tokens are sent once; defensive duplicate handling does not redefine that contract.

```mermaid
flowchart TD
    Audio[Validated local track] --> Cached{Durable channel result?}
    Cached -->|yes| Tokens[Saved tokens]
    Cached -->|no| Known{Known ID or unknown submission?}
    Known -->|unknown| Block[Local reconciliation error]
    Known -->|known job| Poll[Poll same ID]
    Known -->|new| UploadIntent[Persist upload intent]
    UploadIntent --> Upload[Upload once]
    Upload --> JobIntent[Save file ID and creation intent]
    JobIntent --> Submit[Create job once]
    Submit --> Checkpoint[Save job ID despite caller cancellation]
    Checkpoint --> Poll
    Poll --> Tokens
    Tokens --> Canonical[Normalize and save canonical segments]
    Tokens --> Cleanup[Delete remote resources after durable result]
    Canonical --> Review[Local transcript and speaker review]
    Review --> Playback[Native playback / injected test output]
    Review --> Stale[Recompute saved-report fingerprint]
    Review --> Explicit[Explicit analysis only]
    Explicit --> Prepare[Existing Sprint 4A preparation and budget]
    Prepare --> AI[Existing strict OpenAI adapter]
```

`UploadPending` and `CreationPending` extend the existing JSON job checkpoint;
missing legacy fields default to false. No SQLite schema migration is needed.
Intent is persisted before POST. A response ID is persisted with a non-cancelled
local write, even if the caller cancelled after the response. Network/timeout/5xx,
invalid response and interrupted attempts retain intent; a future operation blocks
instead of guessing that the provider did nothing. Definite rejecting responses
clear applicable intent. This deliberately prefers a recoverable operator task to
an uncontrolled duplicate billable job.

Speakers remain local review labels, not verified identities. Rename and exclusion
retain text and segment IDs. Merge validates both speakers, meeting membership,
target eligibility and self-merge, then updates relationships in one transaction.
The existing fingerprint detects report-affecting edits on reload; the stored
report remains available until successful replacement. No staleness column or
automatic analysis trigger was introduced.

Playback still defaults to WasapiOut. Its optional IWavePlayer factory permits
silent output tests. Segment clicks now use both endpoints; speaker samples retain
their selected channel. Seek positions clamp to duration; sample pause/resume
retains its bound. Current polling provides approximate bounds, not sample-accurate
audio slicing or measured physical seek latency.

Sprint 2 recording/lifecycle, explicit OpenAI authorization and local-only startup
recovery are preserved. Sprint 4A compact preparation, strict report validation,
budgeting, returned usage and provider concurrency controls are already integrated.
The orchestrator retains its existing report fingerprint/model persistence; full
policy identity and usage persistence remain Sprint 4B work. Sprint 5A supplied no
additional verified implementation to import.

## D. File-by-File Change Inventory

Paths are relative to the approved project root. Earlier workspace-policy edits
are explicitly included; generated artifacts and helper scripts remain ignored.

| File | Change Type | Purpose | Reason | Related Requirement |
|---|---|---|---|---|
| `AGENTS.md` | Added/carried forward | Permanent boundary and reporting policy | Preserve workspace and evidence discipline | NFR-010/012/020 |
| `.gitignore` | Carried forward | Ignore internal worktrees/temp; artifacts already ignored | Keep project-local scratch/output unstaged | NFR-012/020 |
| `.dockerignore` | Carried forward | Explicit internal worktree/temp/artifact exclusions | Preserve restricted context | NFR-033 |
| `src/MeetingAssistant.Core/Providers/IAsyncSttProvider.cs` | Modified | Default local ValidateConfiguration hook | Reject local config before request intent without breaking doubles/contracts | FR-025/032 |
| `src/MeetingAssistant.Core/Providers/SonioxAsyncV6Provider.cs` | Modified | Secure endpoint validation, cancellation, escaped IDs, sanitized errors, response identity/type checks | Fail safely without echoing provider bodies; preserve contract | FR-025/032; NFR-018/020 |
| `src/MeetingAssistant.Core/Providers/SonioxRealtimeV6Client.cs` | Modified | Explicit connection lifecycle, injectable socket, bounded final drain, no auto reconnect | Prevent silent new usage and retain final tokens | FR-064; NFR-018 |
| `src/MeetingAssistant.Core/Models/DomainModels.cs` | Modified | Optional upload/create pending fields | Durable unknown-completion state without migration | FR-032; NFR-009/018 |
| `src/MeetingAssistant.Core/Pipeline/JobOrchestrator.cs` | Modified | Intent writes, rejection handling, cancellation state and durable response IDs | Avoid duplicate submissions across retry/restart | FR-025/032/069; NFR-009/018 |
| `src/MeetingAssistant.Core/Pipeline/TranscriptPostProcessor.cs` | Modified | Normalized/sorted tokens, exact timed deduplication, deterministic speaker IDs/channel order | Predictable processing without losing subword spacing or meaningful speech | FR-026/027/033 |
| `src/MeetingAssistant.Core/Pipeline/LiveSessionCoordinator.cs` | Modified | All endpoints retained, timed repeat suppression, serialized commits, stop flush | Previous one-slot commit could lose earlier utterances in a batch | FR-013/028/064 |
| `src/MeetingAssistant.Core/Data/MeetingRepository.cs` | Modified | Reject self-merge | Invalid operation must not silently succeed | FR-036; NFR-006 |
| `src/MeetingAssistant.Core/Audio/AudioPlaybackService.cs` | Modified | Output injection, range checks, retained sample end, polling/callback/disposal guards | Silent lifecycle tests and dependable resource handling | FR-023/024/035 |
| `src/MeetingAssistant.Core/Localization/AppText.cs` | Modified | Translate new transcription message envelopes | Persisted errors follow local language switches | FR-070-079; NFR-025/026 |
| `src/MeetingAssistant.Core/Localization/en-US.json` | Modified | Twelve new keys | Provider/cancellation/filter messages | NFR-025/026 |
| `src/MeetingAssistant.Core/Localization/tr-TR.json` | Modified | Matching twelve keys | Turkish parity without translating meeting content | NFR-025/026 |
| `src/MeetingAssistant.Wpf/ViewModels/MainViewModel.cs` | Modified | ID-based speaker filter, clear action, bounded segment play, stop on meeting change | Local review and correct playback interval | FR-023/024/028/029/030 |
| `src/MeetingAssistant.Wpf/Views/MainWindow.xaml` | Modified | Existing transcript tab gains speaker selector/clear action | Close demonstrated filter gap without redesign | FR-028/029/030 |
| `src/MeetingAssistant.Portable.Tests/TranscriptReviewTests.cs` | Added | Ten shared expanded cases | TR/EN/mixed determinism, SQLite edits/merge/staleness/evidence | FR-013/026/034/036-038; NFR-006 |
| `src/MeetingAssistant.Tests/MeetingAssistant.Tests.csproj` | Modified | Link shared review tests | Same production-source behavior in both suites | NFR-012/034 |
| `src/MeetingAssistant.Tests/MeetingPipelineTests.cs` | Modified | Nine added cases, counters/hooks; one revised cancellation expectation | Durable request counts and real Sprint 4A adapter failure integration | FR-025/032/069; NFR-009/013/018/019 |
| `src/MeetingAssistant.Tests/SonioxProviderTests.cs` | Added | Thirteen mocked HTTP/parser cases | Contract, auth/rate errors, malformed payload, timeout/config/cancel | FR-025/032; NFR-018/020 |
| `src/MeetingAssistant.Tests/LiveTranscriptionTests.cs` | Added | Three controlled socket/coordinator cases | No partial persistence, repeated events, multiple endpoints, interruption/drain | FR-064; NFR-018 |
| `src/MeetingAssistant.Tests/PlaybackTests.cs` | Added | Four synthetic-WAV/fake-output cases | Lifecycle, seek bounds, sample resume, failed init and cleanup | FR-023/024/035 |
| `src/MeetingAssistant.Tests/PresentationIntegrationTests.cs` | Modified | Existing fixture gains speaker-ID filter/source preservation assertions | Demonstrate local review and zero-call compatibility | FR-028/029/030; NFR-013/030 |
| `MEETING_ASSISTANT_REQUIREMENTS.md` | Modified | Current evidence/status reconciliation | Preserve IDs and scoped acceptance | Existing 79 FR/35 NFR |
| `MEETING_ASSISTANT_ROADMAP.md` | Modified | Delivered Sprint 3 gate and Sprint 4A integration findings | Remove misleading next-sprint baseline | NFR-010/012 |
| `docs/architecture.md` | Modified | Submission-state data flow and current integration boundaries | Explain ownership, cost and recovery decisions | FR-013/032/064/069 |
| `docs/REQUIREMENTS_TRACEABILITY_MATRIX.md` | Modified | Current tests/status overlay | Tie every changed status to evidence | NFR-012 |
| `docs/CURRENT_STATE_AUDIT.md` | Modified | Actual Git/SDK/build/test/blocker findings | Separate current evidence from historical reports | NFR-012/020 |
| `docs/UI_VERIFICATION_CHECKLIST.md` | Modified | Automated/manual review and playback gates | Avoid equating fake output with audible acceptance | FR-023/024/035/036/064 |
| `docs/SPRINT_3_IMPLEMENTATION_REPORT.md` | Added | Complete A–N technical report | Independent reproducibility and readiness assessment | NFR-012/020 |

## E. Requirements Verification Matrix

Status scope follows the normative requirements. No identifiers were invented.
Grouped rows share the same evidence boundary, not a blanket verification claim.

| FR/NFR ID | Requirement | Previous Status | Current Status | Evidence | Remaining Gap |
|---|---|---|---|---|---|
| FR-013; NFR-006 | Local canonical persistence | VERIFIED | VERIFIED, scope retained | Shared speaker/reload test, existing legacy SQLite tests | Production DB deliberately untouched |
| FR-023/024/035 | Playback, seek, speaker samples | IMPLEMENTED / UNVERIFIED | Same | PlaybackTests; existing channel resolution | Audible device, latency and channel acceptance |
| FR-025 | Soniox final transcription | BLOCKED | BLOCKED for live acceptance; automated path strengthened | Mocked HTTP workflow; pipeline request-count tests | Authorized actual service/audio quality |
| FR-026 | Ordered timestamps/stable references | VERIFIED | VERIFIED within controlled scope | Deterministic multilingual processing; merge/reload/AI failure IDs | Real timeline accuracy |
| FR-027 | Diarization | PARTIAL | PARTIAL | Existing payload tests, anonymous-label processing | Consented overlap/assignment evaluation |
| FR-028/029 | Transcript rendering/local search | VERIFIED | VERIFIED within fixture scope | Expanded presentation integration test | Actual accessibility/long-content acceptance |
| FR-030 | Filler/exclusion visibility | PARTIAL | PARTIAL | Existing filters; source preservation and exclusion round-trip | Full manual review workflow |
| FR-031 | Optional correction editor | PARTIAL | PARTIAL, deferred SHOULD | Existing EditedText/EffectiveText reused | No editor added |
| FR-032; NFR-009/018 | Errors, durable recovery, bounded dependency behavior | PARTIAL | PARTIAL, stronger automated evidence | Ambiguity/rejection/cancellation/reuse tests; no auto live reconnect | Real crash/network/service acceptance; operator reconciliation |
| FR-033/034 | Anonymous labels/rename | VERIFIED | VERIFIED within scoped tests | Multilingual processing and SQLite reload | No identity/biometric claim |
| FR-036 | Confirmed speaker merge | PARTIAL | PARTIAL | Four invalid target cases, cancellation, transactional valid merge | Actual WPF Cancel/Confirm acceptance |
| FR-037/038 | Exclude/restore speakers | VERIFIED | VERIFIED within scoped tests | Fingerprint/exclusion/restore/reload test | No source deletion |
| FR-054 | Evidence-to-source/audio | PARTIAL | PARTIAL | Existing source navigation, retained IDs, bounded playback | Audible source routing |
| FR-064 | Optional live captions/translation | IMPLEMENTED / UNVERIFIED | Same, strengthened simulated behavior | Three live tests and existing parser/config/stop tests | Real live/translation/overlay acceptance |
| FR-066 | Glossary | PARTIAL | PARTIAL | Existing structured context payload tests | Actual accuracy evaluation |
| FR-067 | Optional room diarization | IMPLEMENTED / UNVERIFIED | Same | Existing ordinary-local/diarized options retained | Real room acceptance |
| FR-048/069; NFR-013/016/024 | Grounding, explicit analysis and isolation | Mixed scoped VERIFIED/PARTIAL | Existing statuses retained | Three real-adapter failure integration cases; existing authorization/concurrency/spies | Semantic corpus and broader manual acceptance |
| NFR-014 | Input/output budget | NOT IMPLEMENTED in stale docs | PARTIAL, correction for integrated Sprint 4A | Existing AiOptimizationTests/AiProviderTests; integrated budget blocks with zero HTTP | Deployment settings and verified model limits |
| NFR-017 | Usage and separate costs | NOT IMPLEMENTED in stale docs | PARTIAL, correction for integrated Sprint 4A | Existing SingleRequestPreservesStructuredBilingualContractAndCapturesUsage | Persistent usage/rate metadata and actual billing |
| NFR-023 | Oversized analysis | NOT IMPLEMENTED in stale docs | PARTIAL, correction for integrated Sprint 4A | Existing budget tests and integrated preservation test | Capacity/deployment acceptance; chunking not enabled |
| NFR-025/026/030 | Localization and zero-call switching | VERIFIED | VERIFIED within existing scope | 373 matching keys/placeholders/references; presentation spies | Hardware language-switch scenario remains separate |
| NFR-031-035 | Docker/native boundaries | PARTIAL | PARTIAL | Compose config, locked host portable run, branding tests | Actual Linux engine and native hardware acceptance |

Current normative totals: **79 FR + 35 NFR = 114**; **32 VERIFIED**, **28
IMPLEMENTED / UNVERIFIED**, **50 PARTIAL**, **3 NOT IMPLEMENTED**, **1 BLOCKED**.
The three status corrections describe recovered documentation accuracy, not new
Sprint 4B implementation. Remaining NOT IMPLEMENTED entries are measurement and
clean-distribution obligations; none is hidden by test counts.

## F. Defect and Risk Analysis

| Defect / previous behavior | Root cause | Correction | Regression evidence | Residual risk |
|---|---|---|---|---|
| Lost upload/create response could lead to another POST on retry | Only response IDs were checkpointed | Persist intent before POST; block unknown outcome across restart | AmbiguousSubmissionIsDurablyBlockedAcrossRestartWithoutDuplicateRequests, two cases; revised concurrent-cancel test | Conservative block also covers crash before request actually leaves; provider reconciliation required |
| Cancellation after a received ID could prevent local checkpoint | Response save used caller cancellation | Persist ID with non-cancelled local write | CancellationAfterJobResponseStillCheckpointsIdAndResumesWithoutResubmission | Disk failure still requires recovery; no distributed exactly-once guarantee |
| Live drops silently opened new sessions indefinitely | Automatic reconnect loop reset attempt tracking | No automatic reconnect; visible localized interruption | InterruptedSocketDoesNotReconnectOrSendMoreConfiguration | Audio during interruption is not live-captioned; local recording remains authoritative recovery input |
| Earlier utterances in a multi-endpoint frame could be lost | Single pending commit variable overwritten | Collect/serialize every finalized utterance | RepeatedPartialAndTimedFinalEventsPersistEachUtteranceOnce | Untimed repeated text cannot safely be deduplicated by identity |
| Stop could discard final messages or buffered final speech | Immediate cancellation/unsubscription | Three-second final drain and stop flush | EndOfAudioDrainsFinalMessageAndCancellationDisposesSocket; existing live-stop test | Provider may exceed drain deadline; batch final transcription remains canonical |
| Identical timed events could duplicate speech | No timed repeat identity | Exact timed-token deduplication | Shared deterministic tests; live repeated-event test | Untimed whitespace/subwords preserved to avoid content loss |
| Self-merge silently succeeded | Early return | Localized invalid-merge exception | InvalidMergeIsRejectedWithoutMutatingOriginalState("self") | Interactive modal confirmation still manual |
| Sample resumed beyond its intended end | Play cleared sample bound | Preserve bound during resume; clamp intervals | BoundedSampleSurvivesPauseAndResumeAndStopsAtItsEnd | Polling/output buffering may overshoot; not sample-accurate slicing |
| Late polling/callback could affect switched/disposed playback | Missing cancelled-token/current-output checks | Locked getters, stale callback guards, idempotent disposal | Playback transitions/rapid commands/init cleanup | Physical device removal and real shutdown latency unverified |
| Malformed/wrong-job response could become misleading transcript data | Weak token type/response identity checks | Reject nonobject/nontext tokens and mismatched IDs | Five malformed payload cases | Missing optional timing remains normalized, not acoustically verified |
| Provider diagnostics could echo private content | Raw error messages/reason phrases | Safe localized HTTP/job/live messages | Five HTTP canary cases | This is scoped adapter hardening, not certification of every historical diagnostic path |

No new persistent cache/usage architecture was introduced. Optional FR-031 editor,
full live replay, real semantic accuracy, physical output and clean distribution
remain explicitly unverified or deferred.

## G. Test Evidence

| Test Name / Group | Scenario | Expected Behavior | Actual Result | Status |
|---|---|---|---|---|
| SonioxProviderTests.MockedHttpWorkflowUsesDocumentedContractAndOneSubmission | Upload/create/status/fetch/delete | Six mocked requests, one create, correct fields | Passed | Mocked provider |
| HttpFailuresRetainStatusButNeverEchoPrivateProviderBody (5) | 400/401/403/429/503 | One attempt; status retained; no canary body/reason | Passed | Mocked provider |
| InvalidConfigurationAndMissingKeySendNoRequests | Unsafe endpoint/missing key | Zero handler calls | Passed | Unit/mock boundary |
| MalformedTranscriptsCannotBecomeSuccessfulEmptyResults (5) | Missing tokens, null/nontext token, wrong ID, text-only response | Reject without successful persistence | Passed | Parser |
| TimeoutAndCancellationNeverRetryRequests | In-flight timeout/pre-cancelled call | Local timeout; no automatic retry; cancelled call not sent | Passed after correction | Mocked transport |
| AmbiguousSubmissionIsDurablyBlockedAcrossRestartWithoutDuplicateRequests (2) | Lost upload/create response | One attempted upload; at most one create; restart/retry blocked | Passed | Native SQLite + provider double |
| DefiniteRateLimitReusesUploadedFileOnExplicitRetry | Rejected create then explicit retry | One upload, two explicit create attempts | Passed | Native integration |
| CancellationAfterJobResponseStillCheckpointsIdAndResumesWithoutResubmission | Cancel at response boundary | Known ID retained, one create total | Passed | Native integration |
| FailedJobCannotPersistATranscriptOrEraseAnExistingReport | Failed remote job | No transcript fetch/result; prior report unchanged | Passed | Native integration |
| PollFailureReusesDurableJobOnNextExplicitOperation | Auth failure while polling | Retry same job; completed track reused | Passed | Native integration |
| IntegratedAiFailurePreservesCanonicalIdsAndPreviousReport (3) | Real OpenAI adapter budget/malformed/timeout failures | Zero HTTP for budget; one for malformed/timeout; old report and full canonical IDs/text retained | Passed | Cross-sprint native integration, mocked HTTP |
| TranscriptReviewTests.ProcessingOrdersNormalizesAndDeduplicatesWithoutChangingWords (3) | Turkish/English/mixed tokens | Deterministic ordering/labels; normalized times; words preserved | Passed in both targets | Shared unit |
| OverlapUnknownSpeakersAndLongUnicodeContentRemainReviewable | Empty/overlap/long Unicode/unknown speaker | No invented content/identity; long text preserved | Passed in both targets | Shared unit |
| SpeakerChangesPersistAndInvalidateReportsWhileEvidenceAndOriginalTextSurvive | Rename/exclude/restore/merge/reopen | Stale fingerprints, preserved original IDs/text/report and AI preparation compatibility | Passed in both targets | Shared SQLite integration |
| InvalidMergeIsRejectedWithoutMutatingOriginalState (4) | Self/missing/cross-meeting/filtered target | Reject; state unchanged | Passed in both targets | Shared SQLite integration |
| CancelledMergePreservesAllRelationships | Cancelled repository merge | Original relationships retained | Passed in both targets | Shared SQLite integration, not modal click |
| LiveTranscriptionTests (3) | Provisional/final/repeated/out-of-order utterances, multiple endpoints, socket drop, drain/cancel/dispose | Partial text transient; all timed finals once; one connection; final drain | Passed | Controlled WebSocket/coordinator |
| PlaybackTests (4) | State/seek/bounded sample/rapid commands/file switch/failure/cleanup | Clamps, preserved sample bound, output/reader disposed | Passed | Synthetic WAV + fake IWavePlayer; no sound |
| PresentationIntegrationTests existing fixture | Local search/speaker-ID filter, edits, language, rendering | Original text unchanged, provider counters zero, no binding errors | Passed; 39 fixture PNGs generated | Native offscreen WPF |
| Existing recording/AI/branding/localization/database tests | Sprint 2 and 4A regressions | All baseline test names retained; no skipped cases | Passed | Scoped regressions |
| Docker container tests | Actual Linux image/build/run | Requires existing engine | Not executed: named pipe unavailable | BLOCKED |
| Physical hardware / paid provider tests | Recording, audible output, real quality/billing | Separate authorized session | Not executed | PENDING |

Counts: baseline **148 + 88 = 236 executions**; final **187 + 98 = 285**.
There are **39 added distinct expanded cases**: ten shared cases run in both
assemblies and 29 native-only cases. Shared execution is not counted as extra
unique functionality. TRX comparison retained every baseline test name in its
corresponding final assembly; evidence is `regression-retention.json`.

No tests were deleted, renamed or skipped. The existing
`ConcurrentRequestsDoNotDuplicateTranscriptionAndCancellationReleasesGuard` keeps
its concurrency/guard checks but now expects an unknown upload to remain blocked,
instead of re-uploading after in-flight cancellation. Safe known-job resume is
covered independently. No baseline test was relaxed to permit duplicate requests.

The first expanded run passed 98 portable and 182/184 native cases. Its failures
were (1) cancelled HTTP handler entry and (2) the older re-upload expectation.
The provider now checks pre-cancellation before sending; the second expectation
was updated to the required conservative policy. The corrected run passed 184/98.
Three integrated adapter cases were then added; the final build/test passed 187/98.
No unresolved test failure remains. Intermediate logs/TRX are retained.

## H. External API and Cost Analysis

**Actual Soniox API requests: 0. Actual OpenAI API requests: 0.** Documentation
browsing was public read-only web access, not authenticated service execution.
All provider development tests used synthetic secrets and injected local handlers
or WebSocket doubles. No credentials or production stores were needed.

| User operation / pipeline stage | External/cost behavior |
|---|---|
| Configured normal stop or validated import | Existing policy automatically permits Soniox batch; this can incur transcription usage |
| File upload | External audio transfer; no claim of separately measured billing |
| Create transcription | Potentially billable transcription job; no automatic POST retry |
| Poll/fetch | Reuses the saved job ID; does not create another transcription |
| Cleanup | Deletes known job/file only after durable result; no startup cleanup calls |
| Explicit processing retry | Reuses known files/jobs/results; uncertain upload/create blocks pending reconciliation |
| Configured live session | One/two existing stream channels may incur separate live/translation usage |
| Live interruption | No silent reconnect/new session; explicit new session may incur additional usage |
| Explicit analysis | Can invoke OpenAI after transcript review; existing valid latest result may be reused |
| Startup, review, filters, speaker edits, playback, language switch, saved export | Local-only; zero provider calls in scoped tests |

Polling uses the existing two-second normal/five-second transient waits and
30-minute per-job deadline. Cleanup uses a ten-second timeout per resource.
HTTP upload/create/fetch do not automatically retry. Definite creation rejection
permits a later explicit retry against the uploaded file. A malformed/lost/timeout
creation response is ambiguous and remains blocked; no unsupported idempotency
claim is made. Complete tracks are cached durably before remote deletion.

The application singleton orchestrator's per-meeting guard covers concurrent
processing in the supported single-instance app. Cross-process/distributed
exactly-once delivery is not provided. Existing OpenAI rate-limit policy belongs
to the integrated Sprint 4A adapter; its retries and token costs are distinct from
Soniox audio usage. Actual rates, billed amounts, latency and savings were not
measured or fabricated. Provider-side unknown resources require reconciliation
and potentially manual cleanup; no blind reset control was added.

## I. Security and Data Integrity Review

- DPAPI secret storage and production settings discovery were preserved. Tests
  inject synthetic stores; no production database/credential content was read.
- Soniox configuration requires secure HTTPS/WSS. Bearer keys/configuration
  frames are not logged. New HTTP failure messages omit provider body/reason
  phrases; canary assertions verify the scoped error paths.
- Live receive errors log only safe failure type; provider error content is not
  echoed. This is a scoped review, not a proof that every legacy diagnostic path
  or historical Git object is free of private material.
- Canonical segments remain the analysis source; provisional captions never enter
  persisted content. Filler/exclusion are flags; renaming never edits speech.
  Exact timed duplicate removal preserves untimed repeated subwords/whitespace.
- Segment IDs survive speaker operations and failed analysis. Reports remain
  stored until successful replacement. Staleness is derived from persisted input
  fingerprints; no automatic OpenAI regeneration is triggered.
- No schema migration was introduced. Existing legacy database tests, checkpoint
  reuse, WAL persistence and shared reopen tests pass. Optional checkpoint JSON
  fields preserve backward readability; downgrading to old code would not enforce
  the new ambiguity policy and is not a safe recovery procedure.
- All project-generated temporary files use repository `.tmp/`; command-scoped
  TEMP/TMP were redirected for builds/tests. Build outputs remain under project
  bin/obj and `artifacts/sprint-3/`. SDK installations and system-managed package
  caches remain in their existing locations under the permitted exemption.
- `.worktrees/`, `.tmp/`, `artifacts/` are ignored; Docker remains deny-by-default.
  No project directory was created outside the approved root. Missing external
  worktree registrations and their branches were preserved without pruning.

## J. Build and Delivery Evidence

Commands ran from `C:\Users\Admin\Desktop\meeting-assistant` using the existing
SDK. Prefix for .NET commands:

```powershell
$env:TEMP = Join-Path (Get-Location) '.tmp'
$env:TMP = $env:TEMP
$env:DOTNET_ROOT_X64 = Join-Path $env:LOCALAPPDATA 'MeetingAssistant\dotnet'
& "$env:DOTNET_ROOT_X64\dotnet.exe" --version
```

Output: **10.0.404**. Offscreen capture on the final solution run additionally set
`MEETING_ASSISTANT_UI_ARTIFACTS` to the absolute `artifacts\sprint-3\ui` path.

In the table, `dotnet` means the absolute executable invoked above, not PATH's .NET 8.

| Exact command after executable | Exit | Actual result / artifact |
|---|---:|---|
| `build MeetingAssistant.sln -c Release` (baseline) | 0 | Zero warnings/errors; `baseline-build.log` |
| `test MeetingAssistant.sln -c Release --no-build --logger 'trx;LogFilePrefix=baseline' --results-directory artifacts/sprint-3` | 0 | 148 native / 88 portable; `baseline-test.log`, two baseline TRX |
| `test MeetingAssistant.sln -c Release --logger 'trx;LogFilePrefix=implementation' --results-directory artifacts/sprint-3` | 1 | 182/184 native, 98 portable; two cancellation failures disclosed above |
| `test MeetingAssistant.sln -c Release --logger 'trx;LogFilePrefix=corrected' --results-directory artifacts/sprint-3` | 0 | 184 native / 98 portable after corrections |
| `build MeetingAssistant.sln -c Release` (final) | 0 | Zero warnings/errors; `final-build.log` |
| `test MeetingAssistant.sln -c Release --logger 'trx;LogFilePrefix=final' --results-directory artifacts/sprint-3` | 0 | 187 native / 98 portable; no failed/skipped cases; `final-test.log`, two final TRX |
| `restore src/MeetingAssistant.Portable.Tests/MeetingAssistant.Portable.Tests.csproj --locked-mode` | 0 | Lock unchanged; `portable-restore.log` |
| `test src/MeetingAssistant.Portable.Tests/MeetingAssistant.Portable.Tests.csproj -c Release --no-restore --logger 'trx;LogFilePrefix=portable-locked' --results-directory artifacts/sprint-3` | 0 | 98 passed; `portable-test.log` and TRX |
| `publish src/MeetingAssistant.Wpf/MeetingAssistant.Wpf.csproj -c Release --no-restore --self-contained false -o artifacts/sprint-3/publish` | 0 | Framework-dependent output; `publish.log`; no emitted warning/error |
| `docker version` | 1 | Client installed, existing `dockerDesktopLinuxEngine` pipe absent; `docker-version.log` |
| `docker compose -p meeting-assistant-dev config --quiet` | 0 | Configuration valid; `compose-config.log` |
| `git diff --check` | 0 | No whitespace errors; checkout LF/CRLF policy notices are not compiler warnings |

All referenced logs are under **`artifacts/sprint-3/`**. Final TRX files are
`final_net10.0_20261205193025.trx` (98 portable) and
`final_net10.0_20261205193043.trx` (187 native). Baseline/final test-name retention
comparison is saved as `regression-retention.json`, with both assemblies true.

Release build/publish apphost SHA-256 matches:
`575A8D2D4FCE7671CB918AF6254B1D5508A50AFAC4179C843EF1304FBAE721C8`.
The existing original branding/seven-frame embedded-icon tests pass. Publish was
not launched on the active desktop and is not clean-machine installation evidence.

The portable project preserves every existing Sprint 2 audio-integrity and Sprint
4A analysis source link. New shared tests compile against the existing linked
sources; no Windows capture/playback/provider implementation was added to Linux
testing. Dockerfile, Compose isolation and package lock remain unchanged. No
image/container was built or run after the engine check failed. Host portable
success is not reported as container execution.

## K. Known Limitations and Blockers

| Limitation | Severity | Cause | Impact | Required Next Action | Release Blocking |
|---|---|---|---|---|---|
| Physical microphone/application/dual capture and timeline acceptance missing | High | Active-PC constraints | No real isolation/drift/source quality claim | Consented dedicated Windows session | Yes |
| Audible playback/seek/sample/device-loss acceptance missing | High | Silent fake output only | No measured physical timing/quality guarantee | Known audible fixture and channel checks | Yes |
| Live Soniox/OpenAI acceptance and costs missing | High | No paid-call authorization | Account/model access, quality, actual usage and billing unverified | Authorize bounded consented samples separately | Yes |
| Unknown submission requires reconciliation | Medium | No guaranteed server idempotency token in current implementation | Track may be blocked even if request never left; unknown remote resource may persist | Inspect provider account/checkpoints, reconcile known IDs before operator repair; never blindly clear pending flags | Case-dependent; prevents automatic recovery claim |
| Untimed repeated live token identity unavailable | Medium | Optional timing/identity absent | Text-only deduplication could erase legitimate speech | Preserve content; rely on canonical batch and evaluate real streams | Optional live gate |
| Live drain deadline and playback polling are approximate | Medium | Three-second stop drain, 120-ms playback polling plus device buffers | Late live finals/sample overshoot possible | Measure real provider/output behavior; canonical batch recovery | Conditional |
| Modal merge Cancel/Confirm unverified | Medium | No foreground/input automation | Repository cancellation is not click acceptance | Run manual UI checklist | Yes for full workflow acceptance |
| Docker Linux engine unavailable | Medium | Missing existing engine pipe | Image build/Linux runtime not exercised | Run preserved workflow when engine is already available | Yes for Docker gate |
| Clean-profile distribution and accessibility pending | High | Offscreen/current-host checks only | Runtime/codec/shell/keyboard/screen-reader compatibility unknown | Dedicated clean Windows validation | Yes |
| Full persistent AI identity/usage/settings missing | Medium | Explicitly deferred Sprint 4B | Current cache still latest input/model; detailed usage not stored by orchestrator | Authorized Sprint 4B integration | Broader AI release gate |
| FR-031 text editor remains deferred | Low | SHOULD scope, existing model only | No original-preserving edit UI promised | Prioritize after mandatory acceptance if authorized | No for defined MVP |

## L. Manual Acceptance Checklist

These tests were **not performed automatically**. Use a suitable consenting test
session and synthetic/consented material. Configuring Soniox credentials causes
validated normal stop/import to initiate batch usage under the existing disclosed
policy. Enabling live translation adds separate potential usage. OpenAI runs only
on explicit analysis. Do not perform an acceptance test with unapproved accounts
or content.

| Step | Reproducible action | Expected outcome | Potential paid operation |
|---|---|---|---|
| 1 | Start the published executable on a supported clean Windows profile; choose TR then EN | Original branding/icon; persistent UI language; unchanged meeting content | None |
| 2 | Create a microphone-only meeting, keep optional live off, speak a consented timed phrase, stop | One playable local track; no unrelated app dependency; durable duration/audio | Soniox batch on stop if key configured |
| 3 | Select a consenting test app playing known speech, record application-only, stop | Correct selected source; unsupported isolation/fallback disclosed; no hidden source substitution | Configured Soniox batch |
| 4 | Record combined app+mic with distinct phrases and known timestamps | Separate channels preserved; mixed playback timeline checked against both sources | Batch per submitted track; live if explicitly enabled |
| 5 | Import known Turkish WAV/MP3/M4A/MP4 and explicitly observe configured transcription | Saved Turkish words/timestamps; provider failures visible; no OpenAI call | Soniox batch |
| 6 | Repeat with English and mixed TR/EN speech, including punctuation and overlap | Original Unicode and mixed speech retained; record speaker/timing errors honestly | Soniox batch |
| 7 | Open transcript; search text, select speaker, hide/show fillers/exclusions, clear filters | Results local, originals unchanged; no provider invocation | None |
| 8 | Rename anonymous speaker to a chosen name, save, reopen meeting | Name persists; spoken text and segment IDs unchanged; previous report stale if applicable | None |
| 9 | Select valid merge target; open confirmation and Cancel, then repeat and Confirm | Cancel changes nothing; confirm moves relationships once; evidence IDs still usable | None |
| 10 | Exclude speaker, reopen, restore, reopen | Source text remains; analysis eligibility and stale fingerprint follow persisted state | None |
| 11 | Click a known segment and speaker sample; pause/resume/stop/seek, switch meetings, close app | Correct channel/timeline; bounds honored within measured tolerance; no leaked output | None |
| 12 | With a saved report present, rename/merge/exclude/restore and navigate reports | Stale warning follows meaningful inputs; saved report retained; no regeneration | None |
| 13 | Choose explicit analysis after review; record approved usage | One normal bounded structured bilingual request; grounded draft; failures retain previous report/transcript | OpenAI |
| 14 | Simulate provider interruption only in a controlled environment, restart app without selecting processing | Recovery local-only; IDs/results retained; no automatic POST/analysis/cleanup | None on startup; explicit retry may use provider |
| 15 | For a known-ID incomplete job, explicitly retry after inspection | Poll same ID; completed tracks not resubmitted; cleanup follows durable result | Existing Soniox job usage; no new create unless known absent/failed |
| 16 | For an unknown submission, inspect checkpoint and provider account before any repair | No new job is silently created. Document whether remote job/file exists; preserve backup and original IDs | Provider account inspection; repair/new submission requires deliberate consent |
| 17 | Optionally enable live captions with a bounded budget, interrupt connection, stop | Partial text temporary; finals retained; no automatic new connection; batch remains canonical | Soniox live/translation and later batch |
| 18 | Restart after speaker changes and report generation; inspect exports and citations | Persistent names/inclusion/timing/evidence/report; exports local | None |

Also verify keyboard-only navigation, screen-reader names, real OS DPI, device
unplug and shutdown timing on the dedicated session. Record machine/build,
reference audio offsets, expected/actual speaker labels, errors, provider request
counts, returned usage and evidence separately. Do not call estimated price actual
billed cost.

## M. Final Verdict

| Decision | Verdict | Evidence-based explanation |
|---|---|---|
| Implementation completion | CONDITIONAL GO | Requested stabilization delivered within automated scope; optional editor deferred; reconciliation and manual acceptance limits explicit |
| Automated regression readiness | GO within tested scope | Baseline retained; 187 native/98 portable pass, zero failures/skips, build/publish pass |
| Hardware acceptance | NO-GO | No microphone/process/dual or audible output acceptance executed |
| Live-provider acceptance | NO-GO | Zero real requests; quality/model-account access/billing unverified |
| Docker readiness | CONDITIONAL GO for configuration; NO-GO for executed Linux evidence | Compose/locked host workflow pass; engine unavailable |
| Production readiness | NO-GO | Release-critical hardware/provider/distribution/manual gates remain open |
| Readiness for Sprint 4B | CONDITIONAL GO for review/planning only | Canonical IDs/preparation compatibility and failure preservation pass; persistent policy/usage/settings dependencies documented. Do not start without authorization |

There is no unconditional production or live acceptance claim. No commit/push or
next-sprint work is authorized by this report.

## N. Recommended Next Work

1. Run the dedicated hardware/manual session before release claims: microphone,
   application, dual tracks, actual playback offsets/channels, modal merge and
   restart. These determine whether timestamps and source selection are usable
   before paying for provider evaluation.
2. Authorize a bounded TR/EN/mixed Soniox acceptance sample and optional live sample
   separately. Record actual model access, diarization/overlap errors, final-drain
   behavior, resource deletion and billed usage; do not use test doubles as evidence.
3. Define an operator reconciliation procedure for pending upload/create intent,
   with backup, provider-account inspection and known-ID restoration. A future UI
   must not simply clear flags and resubmit; that would remove the cost safeguard.
4. When the existing Linux engine is available, run the preserved Compose build/run
   commands and inspect the image/context. Do not restart Docker/WSL or alter
   unrelated containers as part of that verification.
5. After explicit authorization, integrate Sprint 4B persistent complete identity,
   per-request usage storage and settings with verified model capacities. Preserve
   explicit analysis, local-only startup, immutable canonical evidence and zero-call
   review. Do not begin cache/usage architecture in this sprint.
6. Validate clean Windows publish/runtime/codec prerequisites and real accessibility
   before packaging. Optional FR-031 editing and richer live recovery follow
   mandatory acceptance rather than delaying or disguising it.
