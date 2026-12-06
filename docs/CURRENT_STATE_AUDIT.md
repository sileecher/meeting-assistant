# Current State Audit

> Current verification (Sprint 3.1, 5 December 2026): Local-first migration is integrated on `speakers` above pre-migration checkpoint `73bc547`. Active Soniox batch and live streaming providers are removed; `Whisper.net` `1.9.1` local CPU transcription, `LocalModelManager`, manual per-segment speaker attribution, and legacy migration pass **192 Windows** and **99 portable** tests, Release build/publish, and bounded real English/Turkish `base` CPU inference. Earlier Soniox-era sections below are retained as historical audit records and superseded by the Sprint 3.1 addendum at the end of this document. See [Sprint 3.1 implementation report](SPRINT_3_1_IMPLEMENTATION_REPORT.md).

Baseline audit date: 5 December 2026. The Sprint 2 addendum below is the current
implementation update; the earlier documentation-only scope/results are historical.

Historical scope: repository inspection, existing Release build
and tests, requirements/roadmap/architecture realignment. This revision changes
documentation only. Earlier uncommitted application/UI work remains intact; no
commit, push, production source edit, new provider, package or runtime was made.

## Confirmed stack and repository boundaries

| Component | Repository evidence | Finding |
|---|---|---|
| Application | MeetingAssistant.Wpf.csproj OutputType=WinExe, UseWPF=true | Native Windows desktop |
| Language/runtime | C# files; Directory.Build.props TargetFramework=net10.0-windows | C# / .NET 10 |
| Presentation | XAML views, CommunityToolkit.Mvvm 8.2.2, MainViewModel partials | WPF/XAML, MVVM |
| Dependency injection | ServiceCollectionExtensions; App.OnStartup | Existing Microsoft DI container |
| Database | Microsoft.Data.Sqlite 10.0.15; SqliteMeetingRepository | SQLite WAL, parameterized operations and transactional mutations |
| Audio | NAudio.Wasapi 2.2.1, Core Audio COM interop | WASAPI microphone/system and process loopback |
| Media | MediaFoundationEncoderService; AudioPlaybackService | Windows Media Foundation AAC/import and NAudio playback |
| Transcription | SonioxAsyncV6Provider; SonioxRealtimeV6Client | Soniox batch and optional streaming/translation only |
| Analysis | OpenAiGpt54MiniProvider; IReportProvider | Existing OpenAI structured bilingual adapter |
| Keys | ProtectedData 10.0.15; DpapiSecretStore | Windows CurrentUser DPAPI plus process environment fallback |
| Existing activity gate | OnnxRuntime 1.19.2; SileroVadProcessor | Optional activity detection, not local transcription; model asset absent and RMS fallback exists |
| Tests | Microsoft.NET.Test.Sdk 18.12.0, xUnit 2.6.6, runner 2.5.6 | Existing .NET tests, including offscreen STA WPF coverage |

The original repository baseline had three projects: Core (audio/config/data/models/providers/pipeline/
export), Wpf (application, views/resources, ViewModels and presentation conversion)
and Tests. WPF references Core; Tests references both. Core has no WPF reference.
No runtime frontend/server infrastructure or alternative transcription implementation
was found. Existing interfaces are retained, not invitations to add providers.

Inspection covered solution/project/compiler files, DI and startup/exit, all view
and presentation boundaries, Core domain/interface/implementation inventory, capture
and native interop, both Soniox paths, job/live pipelines, post-processing, report
request/schema/validator/exporter, repository/schema/recovery, settings/DPAPI,
automated test assertions, launch/environment templates and existing documentation.
Build outputs, installed dependencies and private account data are not source features.

## Executed baseline and evidence limits

Commands executed with the already installed session-local .NET 10 SDK on Windows:

```powershell
$env:PATH = "$env:LOCALAPPDATA\MeetingAssistant\dotnet;$env:PATH"
dotnet build MeetingAssistant.sln -c Release
dotnet test MeetingAssistant.sln -c Release
```

| Check | Actual result | Scope |
|---|---|---|
| SDK/runtime | SDK 10.0.404, runtime/WindowsDesktop 10.0.15 | Local installation used; default global SDK remains 8.0.418 |
| Release build | Exit 0, zero warnings, zero errors | All three projects |
| Release tests | Exit 0, 19 passed, zero failed, zero skipped | Existing suite, controlled providers and temporary storage |
| Host | Windows 10 build 19045 | Below code's process-loopback threshold 20348; no isolated capture claim |
| WPF | T19 uses an offscreen window with ShowActivated=false | No foreground navigation or keyboard automation during this audit |
| Devices/APIs | No real microphone/process capture or live paid API request made | Availability, model access, quality, actual latency/cost remain unverified |
| Measurements | No application startup/search/memory/token performance measurements | Test runtime is not an app performance benchmark |

Tests are catalogued exactly as T01-T19 in [traceability](REQUIREMENTS_TRACEABILITY_MATRIX.md).
T01-T08 cover parsing/config/post-processing/validation/PCM/SQLite/Markdown;
T09-T18 cover controlled pipeline/provider cleanup/retry/canonical source/recovery
and Media Foundation import; T19 covers stored ViewModel/UI projections and selected
repository changes. Final Sprint 1.1 T19 explicitly suppresses App startup. The earlier fixture could
schedule production App.OnStartup; its isolation claim is superseded. It does not
perform real capture, paid generation,
native save dialogs or hardware playback. Its recording flag is explicitly test
state, not microphone evidence. It does not prove every filter/sort/accessibility
case merely by rendering those controls.

Prior UI work documented an actual application launch and fixture PNGs on this
same date; that historical evidence is in UI_IMPLEMENTATION_REPORT.md. It is not
repeated or upgraded into final-source/device/provider certification here. The
user is actively using the PC; no new foreground GUI automation, input injection,
OS display change, recording or screenshot capture was performed.

## Classification and reuse

Definitions are normative in [requirements](../MEETING_ASSISTANT_REQUIREMENTS.md).
VERIFIED always names a narrow tested/configuration behavior. It never means
all hardware, service availability or semantic quality has been demonstrated.

| Status | Functional | Non-functional | Combined |
|---|---:|---:|---:|
| VERIFIED | 18 | 3 | 21 |
| IMPLEMENTED / UNVERIFIED | 29 | 0 | 29 |
| PARTIAL | 21 | 15 | 36 |
| NOT IMPLEMENTED | 0 | 6 | 6 |
| BLOCKED | 1 | 0 | 1 |
| Total | 69 | 24 | 93 |

| Feature family | Current classification and reuse boundary |
|---|---|
| Shell/dashboard/local navigation | VERIFIED for T19 fixture counts and CurrentPage assertions; real lifecycle/accessibility remains partial |
| History/detail/tasks | Reuse local repository/ViewModel views; fixture load/search verified, status/sort/large-data acceptance missing |
| Audio capture/process isolation/meters/time | IMPLEMENTED / UNVERIFIED; synthetic PCM writer timing does not validate actual devices |
| Safe recording termination/restart | PARTIAL; safe close code exists and PCM recovery tests pass, real start/stop/close/device races pending |
| Media import | PARTIAL; synthetic WAV goes through real Windows Media Foundation, remaining codecs/dialogs/error paths need acceptance |
| Batch Soniox | BLOCKED for live acceptance (B01); adapter and controlled pipeline tests already exist |
| Live captions/translation/overlay | IMPLEMENTED / UNVERIFIED beyond parser/config tests; optional and retained |
| Canonical transcripts/persistence | VERIFIED for real temporary SQLite migration/read and final-source assertions |
| Speaker rename/exclude/restore | VERIFIED fixture mutation subsets; sample playback unverified, merge repository subset verified but dialog/invalid targets partial |
| Transcript correction | PARTIAL; EditedText exists, no end-to-end text-editor operation/UI |
| OpenAI report content | IMPLEMENTED / UNVERIFIED; actual adapter exists but controlled report doubles do not verify live adapter/schema or semantic output |
| Grounding/cache | Structural quote checks and retry reuse have executed evidence; full semantics, prompt/model stale policy and concurrent guard testing are partial |
| Exports/settings/security | Existing implementations retained; Markdown formatter subset tested, JSON file/dialog/DPAPI/settings failure coverage missing |
| Token limits/usage/oversize handling | NOT IMPLEMENTED; clear Sprint 4 extensions to current interfaces |
| Distribution and performance/memory baselines | NOT IMPLEMENTED as measured/accepted release capabilities |

## Soniox integration findings

- Batch REST uses bearer authentication, audio multipart upload, transcription jobs,
  timestamped tokens and remote deletion. Configured models are stt-async-v6 and
  stt-rt-v6 for live streams; these identifiers have not been probed for current access.
- Language identification with default Turkish/English hints and optional structured
  glossary are implemented. Real language/diarization accuracy is not established.
- Track job/file IDs and returned tokens persist before final transcript replacement;
  retries can reuse completed channel results. Cleanup occurs only after durable
  local results, with pending cleanup checkpointed for later retries/recovery.
- Normal job polling is 2 seconds, selected transient failures back off 5 seconds,
  each pending job wait is 30 minutes and shared HTTP timeout is 10 minutes.
  Not all request stages have a complete rate-limit/retry policy.
- Live WebSocket configuration supports diarization, language ID, endpointing,
  provisional/final distinction and two-way translation. Keepalive and reconnect
  exist, but audio while disconnected is not durably replayed. Do not claim gapless
  translation or stable reconnect timestamp alignment without live tests.
- Soniox audio minutes/stream usage are separate from OpenAI text-token usage.
  Two capture tracks and optional live plus final batch processing can increase
  submitted audio independently of meeting wall-clock length.
- The provider source comment contains an approximate hourly price/duration claim.
  It is not verified pricing or a product guarantee and is deliberately not used
  in requirements, estimates or the academic cost report.

## OpenAI analysis and token-efficiency findings

### Existing implementation

IReportProvider is implemented by OpenAiGpt54MiniProvider; ModelName comes from
AppSettings.OpenAiReportModel (default gpt-5.4-mini). The adapter posts once to
`/chat/completions`, authenticates with a bearer key, requests strict JSON-schema
output and sets store=false. Configured identifiers and store flags do not prove
current model access or an external retention guarantee.

One normal successful request returns both languages and all structured report
sections. Local preprocessing removes report-excluded/filler speech and filtered/
merged/noncontributing speakers, retaining IDs/timestamps/language/text and review
flags. The prompt treats all transcript fields as untrusted data. Payload JSON is
compact, but there is no tokenizer/preflight count, duplicate-text normalization
policy or context-limit enforcement.

JobOrchestrator checks the latest input fingerprint plus model name before calling
the adapter, and _scheduled prevents parallel scheduling of the same meeting by
design. The frontend also disables pending analysis. T11 demonstrates report reuse
on retry; a 10-way concurrent provider-count assertion does not yet exist.

Current fingerprint identity covers title/date, active speaker ID/name/review state
and included segment ID/speaker/source/timing/language/effective text. Prompt/schema/
preprocessing versions are absent. IsReportStale compares only input, not model;
only the latest stored report is searched. These are bounded extensions to the
existing cache, not reasons to replace storage or add retrieval infrastructure.

Opening an existing meeting/report, switching tabs/languages, searching, playback,
renaming speakers, database operations and exporting stored objects do not call
OpenAI through their normal call paths. Renaming can make a report stale and
requires explicit regeneration. Full instrumented zero-call UI coverage is missing.

### Existing optional cost conflict

AutoGenerateReport defaults to true, and recovery of pending jobs can generate a
report. This is distinct from page-load rendering, but can create billable analysis
without a new click after transcription/restart. Retain the feature and add task
M12: decide/document default consent, show when automatic analysis will run, preserve
manual mode and verify recovery only resumes authorized work. No setting or behavior
is silently changed in this documentation-only revision. Optional Soniox live
translation adds speech API usage even when it adds no OpenAI tokens.

### Missing controls and proposed Sprint 4 policy

| Area | Current implementation | Proposed acceptance task |
|---|---|---|
| Input limit | No explicit count/budget/context guard | M19: configurable preflight, initially 8000 estimated total input tokens including prompt/schema reserve; validate against the configured model |
| Output limit | No explicit output-token request parameter | M19/M20: configure an initial 2000-token cap using the model-supported parameter and verify response completeness |
| Cache identity | Input SHA-256 plus separate model check | M12: add prompt/schema/preprocessing versions and consistent stale policy |
| Duplicate requests | In-memory scheduled dictionary plus UI pending guard | M12: concurrent submission/cancel/failure tests with actual adapter boundary counting |
| Returned usage | Response usage is not extracted or saved | M19: persist provider-returned input/output/total values, outcome/model/request metadata and estimation method |
| Errors | HTTP failures/refusal/incomplete/empty/invalid JSON reject; transcript retained by pipeline | M20: direct HTTP adapter tests and bounded explicit retry policy; no unlimited retries or hidden corrective LLM calls |
| Cost | No implemented ledger/rate table or measured token report | M19: separately parameterized Soniox/OpenAI worksheet with date/rate provenance; do not print keys/content |

These numbers are proposed configuration defaults, not existing limits or measured
values. Model context capacity and accepted output parameter must be checked before
implementation/release. Do not document arbitrary truncation as optimization.

### Oversized-input strategy - planned only

1. Count/estimate total request input locally, including system/schema overhead,
   and reserve output capacity against the validated model context.
2. Ordinary transcripts within budget use the existing single request.
3. MVP safe behavior for oversize input is an actionable preflight rejection and
   retained transcript. Offer report-inclusion review; never silently discard speech.
4. If bounded chunking is approved, split at segment/topic boundaries, retaining
   original segment/speaker IDs and bounded overlap. Plan all chunk and aggregation
   requests before any billable call and obtain informed approval for the total.
5. Proposed starting ceiling: at most four chunks plus one aggregation attempt,
   with a shared maximum of five calls including retries. Per-request input/output
   and total token/cost budgets all apply; retries consume that shared budget.
6. Aggregate bounded intermediate grounded results, resolve duplicates locally by
   original evidence IDs, validate citations against the full included transcript,
   and preserve contradictions/open questions. If aggregation cannot fit its budget,
   fail safely; do not silently truncate or emit an apparently complete report.
7. Cache final results against full transcript/model/policy identity and retain
   checkpointed chunk metadata. Add M19 tests before enabling this path.

No chunking is implemented or proposed for ordinary transcripts. No additional AI
provider or agent layer is required.

### Separate cost accounting - no fabricated rates

Use actual returned usage when available; label all preflight counts as estimates.
For OpenAI, a proposed worksheet is
`input_tokens/1e6 * input_rate + output_tokens/1e6 * output_rate`, applying any
provider-reported cached-token category only when known and separately priced.
For Soniox, sum billable submitted channel/stream duration multiplied by the
verified applicable batch/live/translation rate and billing unit. Include retries,
duplicate uploads, taxes/minimum units only when supported by the account terms.
Never label Soniox audio minutes as LLM tokens. Record currency, rate source/date,
model/mode and observed usage; rates and actual costs remain unmeasured here.

## Technical debt and missing capabilities

1. Token preflight/limits, returned usage persistence, cost telemetry and oversized
   analysis are absent; cache prompt/version identity and model-aware stale UI are partial.
2. MainViewModel couples dialogs, capture, repository and projections; several older
   mutation/export paths lack uniform exception handling. Introduce targeted tests
   before refactoring, not a replacement application.
3. Overview/tasks use one latest-report read per meeting on refresh; whole collection
   rebuilding, unbounded job queue and multiple workers need reference-PC profiling.
4. Settings load can silently fall back and save is non-atomic. Sprint 1.1 fixes
   discovery-path retention for preference saves, but DataDirectory changes still
   do not constitute an interactive data relocation workflow. Engine duration clamp
   (1-300 minutes) differs from UI range (15-120); default is 60.
5. DPAPI load catches CryptographicException only. Invalid decrypted JSON/I/O,
   key clearing, canary leakage, redaction and wrong-user behavior need tests.
6. Existing ONNX activity gate has no bundled model asset and uses an RMS fallback.
   TTS flag and voice-profile schema are unused scaffolding, not finished features.
7. No user text editor/TXT import, meeting deletion/retention automation, persistent
   task completion, storage relocation UI or additional report formats are implemented.
   Only optional text editing is explicitly scheduled as SHOULD.
8. Real process isolation/device reconnect/drift, audible playback, live provider
   behavior, merge dialog cancel, JSON contract, settings relaunch, screen reader,
   real scaling and clean distribution are missing acceptance evidence.
9. Start-MeetingAssistant.cmd discovers a conventional user SDK path or PATH; the
   session-local SDK has a different location. Document runtime-root setup for that
   environment; do not assume installing it changed the global SDK/launcher.
10. .env is a template, not loaded configuration. Only the two API-key process
    environment variables are consumed; sample duration variables are currently unused.
11. No app performance/memory/service-latency/semantic-accuracy measurements exist.
    Proposed targets must be benchmarked, not reported as achieved.
12. The original fixture left temporary data and could schedule production startup.
    Sprint 1.1 adds cleanup, a plain startup-suppressed Application, empty secret
    store and provider spies; final tests stay isolated from production records.

## Documentation reconciliation and recommended priorities

The obsolete platform proposal is replaced in requirements/roadmap/architecture.
Existing UI design/verification documents remain useful supporting evidence; their
historical architecture-conflict wording is updated to link here. Normative IDs
now have a single traceability table. Documentation is English; production UI stays
Turkish. No alternate transcription provider proposal remains in active plans.

The next execution gate is S1's remaining usability/accessibility/actual-DPI review.
The next production implementation sprint should be S2 recording/lifecycle
stabilization, using observed real-device failures rather than recreating completed
services. Arrange B01/B02 access and a dedicated B03 test session early; then verify
S3 Soniox, implement S4 token controls/adapter tests, finish S5 exports/settings and
S6 clean Windows demonstration. Preserve 18 December 2026 as a conditional academic
planning target; applicability/capacity are unconfirmed, not fabricated commitments.

## Sprint 1.1 current-state addendum

Current architecture now has a fourth **test-only** project,
MeetingAssistant.Portable.Tests (net10.0). It links selected production portable
sources, not the Windows Core project, and adds no web/backend/runtime service.
The production stack and provider integrations remain WPF/.NET 10/MVVM, SQLite,
WASAPI/process loopback, Soniox and OpenAI.

Original editable SVG/light/dark/native artwork, three transparent PNG sizes and
seven-frame ICO are integrated into sidebar/settings, all WPF windows and the
actual executable. PE resource tests verify all embedded frames. Original framework
icon assets are replaced through normal configuration, without hiding runtime metadata.

Core embeds 349 matching tr-TR/en-US text resources. ApplicationLanguage persists
through existing AppSettings, defaults/falls back to Turkish and is independent
of speech/live/report languages. Runtime switching refreshes local labels/culture/
filters/projections, retains user input and fixture recording state, and records
zero report/async-Soniox/realtime-provider calls. Stored content is not translated.
Final automated fixtures now explicitly suppress production startup/recovery and
clean their temporary data. The earlier harness's production App constructor was
an isolation defect, corrected during this milestone.

Current results: Release build zero warnings/errors; 32 Windows tests plus ten
portable assembly tests pass (42 executions, ten shared portable cases executed
in both assemblies). All 19 original regressions are preserved. Release publish
succeeds in an isolated temporary folder and SVG output is present. Offscreen
Turkish/English primary, settings and confirmation views are fixture evidence,
not interactive device/provider/shell acceptance.

Docker CLI 29.1.3 is installed; the desktop-linux engine pipe is unavailable.
Compose configuration validates. The official .NET SDK 10.0 manifest was checked
and pinned by digest; portable dependency restore is locked. No image was pulled,
engine restarted, WSL state changed or unrelated container modified. Actual Linux
image build/test remains pending. Native UI/audio/DPAPI are excluded from containers.

Requirements increase from 69 FR/24 NFR to **79 FR/35 NFR**, without renumbering
existing entries. Current status totals: 30 verified within stated test scope,
29 implemented/unverified, 48 partial, six not implemented and one blocked.
Sprint 1.1 is inserted after S1; remaining S1 and Docker/manual gates are explicit,
then resume **S2 recording/lifecycle stabilization**. Token budgeting/metering and
cache-policy work in S4 remains unimplemented; localization adds no AI usage.
See [the implementation report](SPRINT_1_1_IMPLEMENTATION_REPORT.md),
[branding](BRANDING.md), [localization](LOCALIZATION.md) and [Docker](DOCKER.md).

Sprint 1.1 also fixes redirected-data settings persistence: LoadOrDefault retains
the discovery file path, so language changes survive restart without moving data
or resetting provider options. The temporary-file test covers this edge case.

## Sprint 2 current-state addendum

The initial Sprint 2 rerun confirmed 32 native Windows and 10 portable passing
executions. Requirements remain 79 FR / 35 NFR. The current implementation fixes
writer completion races, partially initialized COM/device cleanup, source-loss
handling, safe stop/persistence retry, input integrity and provider authorization.
No schema migration or replacement service was introduced. See the
[Sprint 2 report](SPRINT_2_IMPLEMENTATION_REPORT.md) for exact changes and commands.

Current results: 58 native Windows + 20 portable passing executions; 20 shared
cases run in both assemblies (78 executions, 58 distinct native-suite scenarios).
Release build has zero warnings/errors and framework-dependent Release publish
succeeds. The published apphost hash matches the Release build. Catalogs contain
361 matching nonempty keys per language, retaining all 349 original keys. Branding
assets and all seven embedded icon payloads pass existing regression tests.

FR-069 now requires explicit analysis: AutoGenerateReport remains readable for old
settings but cannot trigger OpenAI. Startup recovery is local-only and calls neither
provider, including remote cleanup. Batch Soniox remains automatic after validated
normal stop/import with configured credentials and visible policy text; optional
configured live Soniox remains available. Interrupted capture preserves audio for
review and explicit retry. Existing valid reports/transcripts are retained.

Current status totals: 32 VERIFIED, 28 IMPLEMENTED / UNVERIFIED, 47 PARTIAL,
six NOT IMPLEMENTED and one BLOCKED (114). FR-004 moves to PARTIAL with engine
cleanup tests but manual WPF close timing open. FR-069 and NFR-016 gain narrowly
scoped controlled-provider authorization/concurrency evidence. Hardware requirements
are not upgraded from simulated capture. Earlier automatic-recovery/analysis policy
and next-S2 recommendations in historical sections are superseded by this addendum.

No foreground GUI, audio recording, live provider request, production database
verification, Docker restart, unrelated process termination or commit/push occurred.
Docker CLI still reports an unavailable desktop-linux engine pipe; Compose config
passes. Physical source isolation, drift/duration/meters, unplug/target exit, native
close/restart, codec matrix, audible playback and Linux execution remain pending.
Sprint 3 implementation readiness is conditional; full hardware readiness is unverified.

A repeated final run exposed an intermittent localization message-matcher timeout.
Sprint 2 now caches/prefix-filters regex patterns, leaves oversized diagnostics
unchanged and treats timeout as an unmatched envelope so language switching cannot
throw into capture/navigation. The corrected suite and large-diagnostic culture
assertions are included in the final evidence, with the intermediate failure
disclosed in the Sprint 2 report.

Final Sprint 2 review corrected microphone-only capture retaining an unrelated
setup application target. The new synthetic process-watch regression passes;
current native count is 58, portable remains 20. Final review/publication details,
branch discrepancy, security scope and future Sprint 4A overlap are recorded in
SPRINT_2_IMPLEMENTATION_REPORT.md. Hardware acceptance remains pending.

## Sprint 3 current-state audit

Starting branch `speakers`, HEAD `8c2237d97e5cf39b1f2b15d50dd4405f6c33c84278ccbf25814768efb5c790f6`.
Initial local changes were only workspace-policy `.gitignore`/`.dockerignore`
edits and new `AGENTS.md`; all were preserved. `git merge-base --is-ancestor`
returned 0 for both `4128869` and `38cbf86`. No repeated merge was necessary.
Remote `ls-remote --heads origin` advertised only main at HEAD; cached feature
remote references were not taken as evidence of currently advertised branches.
Three external worktree registrations point to missing directories; registrations
and branches were left untouched. Sprint 5A points to common checkpoint `d82b511`,
with no separate Sprint 5A report or completed changes found.

Baseline: 148 Windows + 88 portable passing tests. Current: 187 + 98, zero
failures/skips, SDK 10.0.404. Build has zero warnings/errors; locked portable restore
and tests and framework-dependent Release publish pass. Thirty-nine offscreen
fixture PNGs are in `artifacts/sprint-3/ui/`; they are not hardware/UI interaction
acceptance. Localization is 373 matching nonempty keys per language. Original
branding and embedded seven-frame icon regressions pass. Docker engine pipe is
absent; Compose config passes. All actual provider API request counts are zero.

Current risks: ambiguous non-idempotent submissions require provider reconciliation
before local checkpoint repair; there is no automatic reconciliation UI. Untimed
live tokens have no reliable duplicate identity and are preserved. No new live
stream is created automatically after interruption. Optional text editing remains
deferred. Real recording, audible output, provider quality/model-account access,
manual merge dialog and clean-machine distribution remain unverified.
Historical automatic-analysis and unlimited live-reconnect descriptions above are
superseded. Explicit analysis and local-only recovery safeguards remain enforced.

## Sprint 3.1 local-first migration audit (current)

Starting branch `speakers`, pre-migration checkpoint `73bc5478f3338c12f2bba9c48c7259cd37da3c6b40d47297ee5b8268ee3df561`.
Three prunable external worktree registrations and their branches remain preserved untouched per `AGENTS.md`.

### Active stack changes

- **Removed:** `SonioxAsyncV6Provider`, `SonioxRealtimeV6Client`, `IRealtimeTranslationProvider`, `LiveSessionCoordinator`, `SONIOX_API_KEY` environment fallback, `SonioxApiBaseUrl` / `SonioxRealtimeEndpoint` settings, `SonioxKeyBox` UI, live-caption / floating-caption / hybrid-room UI controls, and 26 cloud-specific HTTP/WebSocket test executions.
- **Added / Updated:** `WhisperLocalProvider` (`Whisper.net` `1.9.1` + `Whisper.net.Runtime` `1.9.1` `win-x64` CPU baseline), `LocalModelManager` (`base`/`small`/`medium` pinned to `ggerganov/whisper.cpp` rev `5359861c739e955e79d9a303bcbc70fb988958b1` with SHA-256 verification), `LocalRuntime` (disables Vulkan after `0xC0000005` native crash on `AMD Ryzen 7 5700U` iGPU), `SqliteMeetingRepository.AssignSegmentSpeakerAsync` + `MainViewModel.AssignSegmentSpeakerCommand` (manual per-segment speaker attribution), targeted `DpapiSecretStore` migration removing `"SonioxApiKey"` without reading its value, restored `SettingsWindow` OpenAI secret persistence, virtualized `TranscriptList` layout fix, and durable per-channel `stt_track_results` reuse.

### Current verification and open boundaries

- **SDK & Build:** `.NET 10.0.404` (`%LOCALAPPDATA%\MeetingAssistant\dotnet\dotnet.exe`), Release build `0` warnings / `0` errors, `win-x64` framework-dependent publish verified (`whisper.dll`, `ggml-cpu-whisper.dll`, `ggml-base-whisper.dll`, `ggml-whisper.dll` bundled; native PE imports require Visual C++ 2015–2022 Redistributable x64 including `VCOMP140.DLL`).
- **Automated Tests:** **192 Windows** and **99 portable** executions pass (`0` failed, `0` skipped; 99 shared cases). Localization parity is **378** UTF-8 keys per language with zero mojibake or Soniox strings.
- **Real Local CPU Inference:** Executed via `tools/InferenceAcceptance` (`2` threads) with `ggml-base.bin` on English `jfk.wav` (`11.0s` in `3.92s`–`4.76s`, RTF `0.36`–`0.43`, ~`377 MiB` peak WS) and CC0 Turkish `tr-tesekkur-ederim-riff.wav` (`" Teşekkür ederim."` in `tr` [`3.33s`] and `auto` [`6.17s`] modes) with `0` HTTP requests and `0` `.NET System.Net` starts.
- **Remaining Blockers:** Automatic local speaker diarization (`NOT IMPLEMENTED`, Sprint 3.2), GPU acceleration (`BLOCKED` by `0xC0000005`), `small`-model/long-meeting benchmarks (Sprint 3.2), persistent AI policy/usage settings (Sprint 4B), physical WASAPI capture & audible playback, authorized live OpenAI evaluation, Linux Docker daemon pipe, and clean-machine Windows certification (Sprint 6).
