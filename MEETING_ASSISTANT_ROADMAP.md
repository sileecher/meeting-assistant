# Meeting Assistant Development Roadmap

> Current verification (Sprint 3, 5 December 2026): Sprint 2 and Sprint 4A are
> integrated on `speakers` at starting commit `8c2237d`. Release build/publish pass;
> 187 Windows and 98 portable tests pass with zero failures/skips. Catalogs have
> 373 matching keys. Hardware/live-provider acceptance and actual Docker execution
> remain open. Earlier milestone counts are historical. See the
> [Sprint 3 implementation report](docs/SPRINT_3_IMPLEMENTATION_REPORT.md).

Revision: 5 December 2026. Start from the existing native desktop application and
reuse its services, views, database and tests. This is a remaining-work and
verification roadmap, not a new application plan. Normative IDs are in
[requirements](MEETING_ASSISTANT_REQUIREMENTS.md); evidence and missing tests are
in [traceability](docs/REQUIREMENTS_TRACEABILITY_MATRIX.md).

## Delivery target and scope control

Retain **18 December 2026** as the working academic delivery target from the prior
plan, subject to confirmation that the academic deadline remains applicable.
This is a planning constraint, not a promised completion date. Sprint labels below
are ordered work packages; no elapsed completion dates or progress percentages
are asserted. Capacity and live-test access must be reviewed against that target.

Mandatory MVP: create -> record/import -> Soniox -> review -> OpenAI -> structured
report -> local save and Markdown/JSON export. Keep C#/.NET 10/WPF/MVVM, SQLite,
WASAPI/process loopback, Soniox and OpenAI. No replacement frontend, runtime,
provider, database or agent infrastructure is introduced.

All MUST requirements are release gates. SHOULD/COULD work follows the critical
path. Already implemented optional live translation, overlay, room mode, glossary,
WAV export are preserved and documented; legacy automatic reporting is superseded by explicit analysis authorization; they do not
justify delaying the mandatory workflow or silently increasing cost. Full text
editing (FR-031) is an optional improvement, not a prerequisite for transcript
review. New task completion, meeting deletion, storage relocation and automatic
speaker identity are not promised MVP deliverables.

## Sprint 0 - Current State Audit and Stabilization

| Field | Plan and acceptance boundary |
|---|---|
| Objective | Establish one evidence-based native desktop baseline and resolve architectural documentation conflicts. |
| Current implementation status | Documentation realignment produced in this revision; Release build/test baseline passes. Full startup/provider/device/distribution acceptance remains open. |
| Reuse | Three-project solution, existing Core interfaces/DI, source models, xUnit suite, UI verification documents and fixture renders. |
| Remaining implementation tasks | Mandatory: review audit/traceability, verify clean-profile startup and actual provider configuration without exposing keys, confirm live-test access/budget and academic date. Do not rebuild infrastructure. |
| Related FR identifiers | FR-001-FR-069, as audited inventory; direct runtime gate FR-001. |
| Related NFR identifiers | NFR-010, NFR-012; baseline planning for NFR-003, NFR-004, NFR-017, NFR-021. |
| Dependencies | Windows/.NET 10 environment; authorized provider configuration and suitable future device session. |
| Deliverables | Requirements, non-functional requirements, architecture, current-state audit, roadmap, traceability and README; captured build/test results. |
| Acceptance criteria | Every FR/NFR maps to a component/task/blocker; source/project hashes remain unchanged by documentation work; no unverified live feature is labeled complete. |
| Required tests | Release build, all 19 existing tests, documentation ID/link/status checks; M01 clean startup/mutex remains to be executed. |
| Definition of done | Documentation and runnable baseline are reviewed; all remaining gaps have owners/tasks. Provider/device gaps are explicitly open, not counted as finished. |
| Known blockers | B01/B02 live credentials/model access/budget; B03 active-PC constraints. Deadline applicability and team capacity are unconfirmed. |

## Sprint 1 - Desktop UI Foundation and Navigation

| Field | Plan and acceptance boundary |
|---|---|
| Objective | Verify and polish the existing WPF shell/design system for first-time desktop use. |
| Current implementation status | ResourceDictionaries, persistent shell, dashboard and local navigation already exist; offscreen fixture assertions pass. Real keyboard/screen reader/OS DPI acceptance is partial. |
| Reuse | MainWindow, nine resource dictionaries, Turkish strings, NavigateCommand, existing dashboard queries and UI fixtures. |
| Remaining implementation tasks | Mandatory: run M17 usability/keyboard/real-scale checks, fix demonstrated clipping/focus/labels, confirm actual empty/error states and every visible operation. Optional: consolidate remaining C# localization labels; avoid decorative features. |
| Related FR identifiers | FR-002-FR-005, FR-052, FR-065. |
| Related NFR identifiers | NFR-001, NFR-002, NFR-010-NFR-012. |
| Dependencies | S0 baseline; an uninterrupted desktop session or dedicated test machine. No provider calls are needed for ordinary navigation. |
| Deliverables | Reviewed UI evidence and targeted fixes to existing controls; updated accessibility/resizing checklist. |
| Acceptance criteria | Primary pages remain reachable, recording state survives navigation, no new binding errors, keyboard focus is visible, all actions fit requested sizes/scales. |
| Required tests | T19 plus M17 at 1024x768, 1280x720, 1366x768, 1920x1080 and actual 100/125/150% OS scaling; smallest effective work area included. |
| Definition of done | M17 results are recorded with real/fixture distinctions; demonstrated UI failures fixed and regression suite green. Existing foundations are not recreated. |
| Known blockers | B03; no screen-reader or per-monitor-DPI certification currently exists. |

## Sprint 1.1 - Branding, Localization and Development Infrastructure

| Field | Plan and acceptance boundary |
|---|---|
| Objective | Deliver original desktop branding, complete Turkish/English application-owned catalogs and a bounded portable test workflow without disturbing native capture or the active PC. |
| Current implementation status | Implementation and automated checks delivered: original vector/PNG/ICO assets, native icon resources, runtime/persisted language service, 32 Windows and 10 portable test executions passing. Linux image execution and actual Windows shell/device acceptance are pending, not declared complete. |
| Reuse | Existing WPF shell/design resources, MainViewModel commands, AppSettings JSON, Core interfaces/models/post-processing/exporter/repository, bilingual report data and all 19 original tests. |
| Remaining implementation tasks | Verify Docker image/run when the existing Linux engine is available; perform manual title/taskbar/Alt+Tab, keyboard/native file-dialog and real-recording language-switch checks on a suitable test session. No Docker/WSL restart or foreground automation is authorized by this milestone. |
| Related FR identifiers | FR-070-FR-079; preserve existing FR-001-FR-069 and independent report language FR-053. |
| Related NFR identifiers | NFR-025-NFR-035; preserve NFR-001/NFR-002/NFR-008/NFR-013. |
| Dependencies | Existing .NET 10/Windows build; validated catalogs and isolated fixture data. Linux Docker engine is currently unavailable (client installed). Real device/shell acceptance retains B03. |
| Deliverables | Original SVG/light/dark/native vector, PNGs and seven-frame ICO; embedded/window/sidebar/settings branding; shared tr-TR/en-US catalogs/service; Settings language selector; Dockerfile, deny-by-default context, pinned/locked Compose tests; branding/localization/Docker/Sprint report documents and bilingual offscreen evidence. |
| Acceptance criteria | Both catalogs have matching nonempty keys/placeholders and all references resolve; PE icon bytes match all seven frames; fixture switching retains navigation/input/active state/speech/report content; preference reloads with safe fallback; Soniox/OpenAI counters stay zero; container support never claims Linux WPF/WASAPI execution. |
| Required tests | All original T01-T19 plus BrandingIntegrationTests and PortableBehaviorTests; extended offscreen T19 checks providers, settings, fallback, dialogs and culture. Run Compose configuration validation and locked portable restore/build; execute actual Docker tests only with an available engine. |
| Definition of done | Feasible implementation, native build/tests and evidence pass; any pending Docker/shell/hardware acceptance is named and not mislabeled as verified. Existing Sprint 1 usability/accessibility/DPI gaps remain open. No feature or runtime/provider replacement occurs. |
| Known blockers | Missing Docker Desktop Linux engine endpoint prevents image build/run. B01/B02 live-provider and B03 non-disruptive hardware/desktop-session constraints remain. |

## Sprint 2 - Meeting Management and Recording Experience

| Field | Plan and acceptance boundary |
|---|---|
| Objective | Stabilize the real recording/import lifecycle and prove recoverable local audio before paid processing. |
| Current implementation status | Sprint 2 code and automated lifecycle/integrity/provider-isolation regression work delivered. Real audio, drift, window-close timing and hardware playback remain unverified. See docs/SPRINT_2_IMPLEMENTATION_REPORT.md. |
| Reuse | WasapiDualCaptureEngine, three capturers, process enumeration/COM, device watcher, CrashSafePcmWriter, Media Foundation encoder, Start/Stop/Import commands. |
| Remaining implementation tasks | Mandatory: execute M02-M04/M07; verify microphone/process/system/dual audio, source fallback disclosure, real duration/levels, concurrent-start rejection, stop/close during startup and shutdown, errors/disk pressure, import formats and restart. Fix observed defects in place. |
| Related FR identifiers | FR-004-FR-007, FR-014-FR-022. |
| Related NFR identifiers | NFR-005, NFR-009, NFR-018, NFR-022. |
| Dependencies | S1 navigation/lifecycle understanding; consenting microphone/application sample; supported process-loopback Windows build or explicit fallback test machine. |
| Deliverables | Playable consented audio fixtures kept outside source control, measured timing/drift/discontinuity report, lifecycle/import acceptance evidence and regression fixes. |
| Acceptance criteria | One session at a time; each intended track is nonempty/playable; fallback is not misreported as isolated capture; safe stop/restart preserves durable data with disclosed loss limits. |
| Required tests | T06/T15/T16/T18 plus real M02-M04/M07, including capture close/start races, missing devices, unsupported/empty/overlong import and interrupted recording. |
| Definition of done | Mandatory recording/import scenarios pass on the declared reference PC; observed defects fixed; no claim that synthetic PCM proves hardware reliability. |
| Known blockers | B03; current audit host build is below the code's process-loopback threshold, requiring another suitable machine for isolated capture acceptance. |

## Sprint 3 - Soniox Transcription and Speaker Management

| Field | Plan and acceptance boundary |
|---|---|
| Objective | Verify the existing Soniox final-transcript path and grounded speaker review. |
| Current implementation status | Sprint 3 stabilization is implemented: durable submission intent, cached-track reuse, deterministic processing, speaker filter/merge validation, live final retention and injected-output playback tests. Live Soniox and audible output remain unverified. |
| Reuse | IAsyncSttProvider/SonioxAsyncV6Provider, IRealtimeTranslationProvider/SonioxRealtimeV6Client, JobOrchestrator, TranscriptPostProcessor, AudioPlaybackService and speaker commands. |
| Remaining implementation tasks | Mandatory: M06/M08/M09/M11; verify real Soniox authentication and configured model, consented TR/EN/mixed speech, timestamps/labels, interruption/rate limits, durable retry/cleanup, audible seek/sample channels, merge cancel/confirm and invalid targets. Optional: M10 text corrections, M16 overlay/live reconnect, glossary and hybrid-room quality checks after MVP path. |
| Related FR identifiers | FR-013, FR-023-FR-038, FR-054, FR-064, FR-066, FR-067. |
| Related NFR identifiers | NFR-006, NFR-009, NFR-018, NFR-024. |
| Dependencies | S2 playable audio and timing evidence; B01 live access/budget; audio output device and a suitable session. No additional speech provider is permitted. |
| Deliverables | Persisted real Soniox final transcript, manually checked timestamps/labels, speaker workflow evidence and bounded retry/error report. |
| Acceptance criteria | Final source remains canonical, labels do not imply real identity, excluded speech stays stored, retries do not resubmit completed tracks, report errors never erase final speech. |
| Required tests | T01-T04, T07, T09-T17 and T19 plus live M06/M08/M09/M11; optional M10/M16 must remain separately labeled if deferred. |
| Definition of done | Real batch transcription/review/playback succeeds and failures preserve recoverable data; provider costs and any live/reconnect gaps are recorded. |
| Known blockers | B01/B03; live accuracy, configured model availability, real quota/latency and cleanup observations are unknown. No neural activity-gate asset is bundled. |

## Sprint 4 - AI Analysis and Token Optimization

| Field | Plan and acceptance boundary |
|---|---|
| Objective | Make the existing OpenAI report path bounded, measurable, cached and grounded. |
| Current implementation status | Integrated Sprint 4A provides compact preparation, strict validation, conservative token estimates/budgets, output cap, oversized-input rejection and per-request returned usage. Persistent policy/cache identity, usage storage and deployment settings remain Sprint 4B work. |
| Reuse | IReportProvider/OpenAiGpt54MiniProvider, ReportGenerationRequest, BilingualMeetingReport, ReportValidator, saved report versions and JobOrchestrator. |
| Remaining implementation tasks | Mandatory: M12/M19/M20; add configurable preflight/input/output limits; verify model-supported output parameter; persist returned usage; version prompt/schema/preprocessing in cache identity and stale policy; test concurrent/zero-call UI paths; preserve Sprint 2 explicit-analysis and local-only recovery safeguards; verify HTTP errors and one-request normal reports. Add bounded oversize policy, not ordinary-input chunking. |
| Related FR identifiers | FR-039-FR-051, FR-069. |
| Related NFR identifiers | NFR-013-NFR-017, NFR-019, NFR-023, NFR-024. |
| Dependencies | S3 canonical transcript/evidence IDs; B02 authorized OpenAI model access and small measured evaluation budget; requirements' proposed budget values are validated before release. |
| Deliverables | Tested token-policy configuration, request/usage metadata, full cache policy, concurrency guards, real evaluated bilingual report and separate Soniox/OpenAI cost worksheet. |
| Acceptance criteria | Ordinary transcript uses one successful request for all sections; unchanged full identity uses zero; UI-only actions use zero; duplicate pending submissions use at most one; budgets reject oversize input before sending; failures retain transcript. |
| Required tests | T05/T09/T11/T13/T19 plus M12/M19/M20, including request counts, model/prompt changes, exact quotation failures, missing assignee/date, refusal/truncation, malformed response and a live usage-recorded evaluation. |
| Definition of done | Mandatory controls and tests pass, actual returned token usage is recorded for an authorized sample, estimate/actual costs are distinct and unresolved semantic errors remain visibly drafts. |
| Known blockers | B02; input context/output compatibility, current pricing and token consumption are not verified by this audit. Sprint 2 requires explicit analysis; token/model/live-service acceptance remains open. |

## Sprint 5 - Reporting, History, Tasks and Settings

| Field | Plan and acceptance boundary |
|---|---|
| Objective | Verify stored-result review/export and reliable, secure configuration. |
| Current implementation status | History/search, local tasks, structured/bilingual reports, evidence routing, Markdown/JSON/WAV export actions and grouped settings exist. JSON/save dialogs, settings persistence/security failures, status/sort and complete evidence playback lack coverage. |
| Reuse | HistoryView/TasksView, report projection collections, ReportExporter, existing repository, SettingsWindow, AppSettings and DPAPI secret store. |
| Remaining implementation tasks | Mandatory: M05/M09/M13-M15; verify history status/sort, source task navigation, stale/unverified labels, saved Markdown/JSON contracts, settings relaunch, keys/environment fallback, corruption/write failures and redaction. Profile before optimizing overview N+1 queries. Optional: additional localization cleanup and retained WAV workflow checks. |
| Related FR identifiers | FR-008-FR-012, FR-052-FR-063, FR-068. |
| Related NFR identifiers | NFR-006-NFR-008, NFR-020, NFR-022. |
| Dependencies | Existing local fixture suite; S3 evidence/playback, S4 full cache/usage contract; a non-disruptive native dialog/security test environment. |
| Deliverables | Export golden/round-trip tests, configuration/security evidence, history/tasks acceptance and updated user guidance. |
| Acceptance criteria | All displayed data is saved local data; missing facts are unspecified; no task completion is invented; exports use zero AI requests; masked keys persist securely and do not enter logs/exports. |
| Required tests | T07/T08/T19 plus M05/M09/M13-M15, including malformed report/settings JSON, denied writes, canary secrets and wrong-user DPAPI testing. |
| Definition of done | Mandatory stored-result/export/settings cases pass and privacy/retention limitations are explicit; no unsupported deletion/relocation/export format is advertised. |
| Known blockers | B03 for desktop dialogs; wrong-user security and destructive failure simulation require isolated test profiles/directories. |

## Sprint 6 - Final Integration, Testing and Delivery

| Field | Plan and acceptance boundary |
|---|---|
| Objective | Demonstrate and package the complete reliable desktop MVP. |
| Current implementation status | The original 19 tests remain; current solution runs 187 Windows plus 98 portable cases and the source launcher exists. No complete real-device/live-service demo, benchmark or clean-machine published artifact has been verified. |
| Reuse | Entire existing application, stored report/export paths, regression suite, UI fixtures, traceability and manual checklist. |
| Remaining implementation tasks | Mandatory: run complete consented record and import workflows, real Soniox and OpenAI, usage/cost measurement, persistence/restart/error recovery, exports, actual window/scaling/accessibility review; execute M18/M21; validate Windows publish/launcher/runtime prerequisites; prepare user guide and academic demonstration. Freeze optional scope if release evidence is at risk. |
| Related FR identifiers | All MUST requirements among FR-001-FR-063 and FR-070-FR-079; retained optional FR-064-FR-069 documented separately; FR-031 remains SHOULD. |
| Related NFR identifiers | NFR-001-NFR-035; prioritize NFR-003/NFR-004/NFR-007/NFR-021 final measurement and delivery gates. |
| Dependencies | S1-S5 mandatory gates, B01/B02 provider access/budget, B03 scheduled hardware/GUI access, declared reference/clean Windows machines. |
| Deliverables | Windows distribution artifact, user setup/privacy/cost guidance, full acceptance record, performance/memory/usage evidence, academic demo and known-limitations list. |
| Acceptance criteria | Both record and import reach saved/exportable structured reports; restart retains data; provider failures are recoverable; results match traceability; clean-profile artifact works with documented prerequisites. |
| Required tests | Release build/all tests plus real M01-M09/M11-M15/M17-M21 as applicable; fixture-only or fake-provider results cannot substitute for live acceptance. |
| Definition of done | Every MUST acceptance criterion has recorded evidence or a formally accepted release limitation; unresolved MUST items are explicitly partial/blocked, never called verified. Publish/commit requires separate authorization. |
| Known blockers | B01-B03, model availability/current rate verification, unmeasured reference-PC performance and unconfirmed delivery capacity. |

## Critical path and next work

S0 baseline/access planning -> S1 remaining usability/navigation checks -> S1.1 branding/localization/infrastructure (implemented; Docker/manual gates pending) -> S2 real
capture and safe lifecycle -> S3 real Soniox/canonical review -> S4 bounded,
measured OpenAI analysis -> S5 verified exports/settings -> S6 clean Windows demo.
S5 local JSON/security tests can proceed while provider access is arranged, but
this does not remove S2-S4 live acceptance gates. Book suitable test access during
S0; lack of credentials must not cause an unplanned provider migration.

Sprint 1.1 preserves the S0-S6 sequence and does not restart it. Track its remaining Docker/shell checks with the existing Sprint 1 keyboard/scaling/usability gaps.
Sprint 2 implementation is delivered with hardware acceptance pending. Sprint 3 is conditionally ready for implementation work; its real-device/live-provider acceptance depends on the open Sprint 2 manual gates. Arrange B01/B02 access in parallel as an organizational dependency; no
parallel-agent execution is required or implied.

If 18 December remains the deadline and capacity is insufficient, first defer
SHOULD/COULD improvements and leave their status explicit. Do not remove validation,
privacy, token budgets, stable evidence, persistence, safe recording or provider
error handling to create an apparently finished demonstration.

## Sprint 2 delivery gate

See [Sprint 2 implementation report](docs/SPRINT_2_IMPLEMENTATION_REPORT.md).
Existing FR-069 now requires explicit analysis authorization; no automatic OpenAI
request is allowed after transcription or recovery. Soniox batch remains automatic
on validated stop/import with configured access and visible disclosure. Recovery
is local-only; explicit retry preserves cached results. Native/portable fixtures
and Release publish verify implementation, not hardware or live service quality.
The historical Sprint 2 gate permitted Sprint 3 implementation only; no unconditional verified GO until
microphone/application/dual capture, real stop/close/restart, meters/timing, codec
matrix and audible playback pass. Docker execution remains pending without a
separate corrective sprint. Sprint 3 implementation and its current acceptance gate are recorded below.

## Sprint 3 delivery gate (current)

Sprint 3 implementation is delivered within automated scope: reliable checkpoint
reuse, conservative ambiguity blocking, native transcript speaker filtering,
speaker persistence/merge validation, live final-event retention and bounded
playback tests. Reused Sprint 2 capture/authorization and Sprint 4A adapter
preparation/budget/validation infrastructure pass the integrated regression suite.
Release publish is under `artifacts/sprint-3/publish/`; no commit or push occurred.

CONDITIONAL GO for subsequent integration review and Sprint 4B planning only.
Do not start Sprint 4B without user authorization. Hardware and authorized live
Soniox/OpenAI acceptance remain open; production release is NO-GO. Docker CLI
cannot reach the existing Linux engine; Compose configuration and locked native
portable workflow pass. Sprint 5A branch `d82b511` has no separate completed
implementation to integrate. Do not recreate or prune missing external worktrees.

The integrated Sprint 4A provider already implements compact preparation, strict
local validation, input/output guardrails and returned usage extraction. Remaining
Sprint 4B scope is persistent complete cache identity/usage and deployment settings,
with verified model capacities and authorized evaluation. Earlier roadmap statements
that all token controls are absent are superseded; no such work is started here.
