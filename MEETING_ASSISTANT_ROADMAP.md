# Meeting Assistant Development Roadmap

> Current verification (Sprint 3.1, 5 December 2026): Local-first migration is complete within automated and bounded local-inference scope on branch `speakers` above pre-migration checkpoint `73bc547`. Soniox is completely removed from active code/configuration; `Whisper.net` `1.9.1` local CPU transcription, `LocalModelManager`, manual per-segment speaker attribution, and legacy migration pass **192 Windows** and **99 portable** tests, Release build/publish, and bounded real English/Turkish `base` CPU inference. See [Sprint 3.1 implementation report](docs/SPRINT_3_1_IMPLEMENTATION_REPORT.md).

Revision: 5 December 2026. Normative IDs and statuses live in [MEETING_ASSISTANT_REQUIREMENTS.md](MEETING_ASSISTANT_REQUIREMENTS.md); test mappings and blockers live in [docs/REQUIREMENTS_TRACEABILITY_MATRIX.md](docs/REQUIREMENTS_TRACEABILITY_MATRIX.md).

## Delivery target and architectural guardrails

- **Conditional academic delivery target:** **18 December 2026** is retained as a working planning constraint subject to schedule applicability, hardware test-session availability, and authorized OpenAI evaluation access. It is **not** a guaranteed completion date.
- **Permanent local-first workflow:** `WASAPI / Audio Import -> Local Audio Validation -> Local Audio Preparation -> Whisper.NET Local Inference -> Local Speaker Attribution -> Canonical Transcript -> SQLite Persistence -> Local Transcript Review -> Explicit OpenAI Analysis -> Structured Meeting Report -> Local Presentation and Export`.
- **Strict exclusions:** No Soniox (batch, live, fallback, or translation), WhisperX, Python workers, FastAPI, web/Electron layers, cloud diarization, external translation APIs, RAG/vector stores, AI agents, or local LLM servers. OpenAI is the sole external inference API and runs only on explicit user action.

## Ordered Sprint Plan and Status

### Sprint 0 — Audit and Requirements (Historical, Preserved)

- **Status:** Historical documentation and native baseline preserved.
- **Scope:** Repository audit, native C#/.NET 10/WPF/SQLite baseline verification, initial FR/NFR and traceability structure.
- **Remaining gate:** Clean-profile single-instance mutex check (`FR-001` / `M01`) carried to Sprint 6.

### Sprint 1 — Desktop UI (Existing Implementation Preserved)

- **Status:** Persistent WPF shell, ResourceDictionaries, dashboard, and local page navigation implemented and verified in offscreen renders (`1024x768`–`1920x1080`, `100/125/150%` raster scale).
- **Remaining gate:** Physical OS display scaling, keyboard-only traversal, screen-reader inspection, and first-time user usability session (`M17`) carried to Sprint 6.

### Sprint 1.1 — Branding, Localization and Docker (Existing Implementation Preserved)

- **Status:** Original SVG/PNG/7-frame ICO branding, runtime Turkish/English localization (`tr-TR` / `en-US`, now 378 keys), and deny-by-default portable `net10.0` / Docker test configuration preserved.
- **Remaining gate:** Actual Linux Docker container build/run remains independently tracked (`dockerDesktopLinuxEngine` unavailable on active host); Windows shell taskbar/Alt+Tab icon cache check carried to Sprint 6.

### Sprint 2 — Recording and Lifecycle (Existing Implementation Preserved)

- **Status:** WASAPI microphone/process/system capture coordination, `CrashSafePcmWriter`, `AudioIntegrity`, Media Foundation import/encoding, local-only startup recovery, and explicit OpenAI authorization (`FR-069`) preserved.
- **Remaining gate:** Physical microphone, process-isolated loopback (requires Windows build `20348+`; current host is `19045`), dual-channel drift, real device-loss/window-close timing, and codec dialog checks (`M02`–`M04`, `M07`) remain pending a dedicated hardware session.

### Sprint 3 — Transcript Review, Speaker Management and Playback (Provider-Independent Work Preserved; Soniox Superseded)

- **Status:** Deterministic `TranscriptPostProcessor`, canonical SQLite transactions, speaker rename/exclude/restore, validated transactional speaker merge (with self-merge rejection), speaker-ID transcript filtering, and testable `AudioPlaybackService` preserved. Historical Soniox batch/live adapters and remote checkpointing (`docs/SPRINT_3_IMPLEMENTATION_REPORT.md`) are **superseded** by Sprint 3.1.
- **Remaining gate:** Audible hardware playback/seek/channel sample verification (`M08`) and interactive merge confirmation click check (`M11`) carried to Sprint 6.

### Sprint 3.1 — Local-First Migration (Current Task — Completed Within Supported Scope)

- **Delivered scope:**
  - Complete removal of active Soniox batch, WebSocket live captioning, translation, settings, and secret entry (`FR-059`, `FR-064`, `FR-065` retired; `FR-025`, `FR-067`, `NFR-018` superseded).
  - Direct local transcription via `Whisper.net` `1.9.1` and `Whisper.net.Runtime` `1.9.1` (`WhisperLocalProvider`), thread-clamped (`1..4`, default `2`) off-UI CPU execution, local cancellation (`CancelMeeting`), and durable per-channel `stt_track_results` reuse (`FR-080`, `FR-081`, `FR-084`, `FR-088`).
  - `LocalModelManager` with pinned `ggerganov/whisper.cpp` (`5359861c739e955e79d9a303bcbc70fb988958b1`) multilingual `base`/`small`/`medium` catalog, explicit download authorization, free-space check, `.download` atomic finalization, SHA-256 verification, confirmed deletion, and storage display (`FR-082`, `FR-083`, `NFR-037`).
  - Safe CPU runtime enforcement after isolating native Vulkan crash `0xC0000005` (`LocalRuntime`, `NFR-038`).
  - Transactional manual per-segment speaker attribution (`AssignSegmentSpeakerAsync`, `AssignSegmentSpeakerCommand`) preserving text, segment IDs, timestamps, exclusions, and saved reports while updating report staleness (`FR-086`).
  - Non-destructive legacy meeting, settings, and targeted DPAPI `SonioxApiKey` migration (`FR-087`).
  - Actual bounded CPU inference verification with `ggml-base.bin` on English (`jfk.wav`) and CC0 Turkish (`tr-tesekkur-ederim-riff.wav`, `tr` and `auto`) with `0` HTTP handler requests and `0` `.NET System.Net` starts (`FR-085`, `NFR-036`, `NFR-039`).
  - Full requirements, traceability, architecture, roadmap, workspace rule, and A–N technical report reconciliation; **192 Windows / 99 portable** tests and `win-x64` Release publish verified.
- **Gate verdict:** **CONDITIONAL GO** for Sprint 3.2 and Sprint 4B development; **NO-GO** for unconditional production release pending Sprint 3.2/4B/5/6 gates.

### Sprint 3.2 — Local Diarization and Transcription Quality (Future Work — Not Started)

- **Planned scope:**
  - Prototype and verify automatic local anonymous speaker diarization in C# (evaluating `Sherpa-ONNX` `OfflineSpeakerDiarization`, native `onnxruntime.dll` `1.19.2` coexistence, and redistribution licenses for segmentation/embedding ONNX models) (`FR-027`).
  - Align diarization speaker intervals with `Whisper.NET` timestamped segments while preserving manual per-segment speaker attribution (`FR-086`) as fallback.
  - Evaluate `ggml-small.bin` (application default) and `ggml-medium.bin` recognition quality on Turkish, English, and mixed TR/EN multi-speaker recordings (`FR-080`, `FR-081`, `FR-066`).
  - Execute representative long-recording (`30–60` min) local CPU latency, memory, and thermal benchmarks (`NFR-004`, `NFR-036`).
  - Investigate optional GPU acceleration **only** if a safe out-of-process probe or verified runtime revision eliminates native `0xC0000005` crashes without risking desktop stability.

### Sprint 4A — AI Analysis Infrastructure (Existing Integrated Implementation Preserved)

- **Status:** Compact `TranscriptPreparation`, `TokenBudget` preflight (`64,000` input / `8,000` output / `80,000` context defaults), strict `StructuredReportValidation`, `ReportValidator` exact-quote grounding, concurrency guard (`NFR-016`), and per-request `AnalysisUsage` extraction are already integrated and verified in mocked/portable suites.

### Sprint 4B — AI Application Integration (Future Work — Not Started)

- **Planned scope:**
  - Persist complete analysis policy/cache identity (model + prompt + schema + preprocessing versions) and update `IsReportStale` accordingly (`FR-051`, `NFR-015`).
  - Persist returned OpenAI input/output/total token usage and outcome records (`NFR-017`).
  - Expose verified OpenAI model configuration and configurable token-budget settings in UI (`FR-060`, `NFR-014`, `NFR-023`).
  - Complete localized analysis failure envelopes and explicit end-to-end orchestration checks (`NFR-019`).

### Sprint 5 — Reporting, History and Settings (Remaining Gaps Reconciled)

- **Status:** Core local history, read-only tasks, bilingual report projections, Markdown/JSON/WAV exporters, and `SettingsWindow` OpenAI DPAPI persistence exist. Independent branch `feature/sprint-5a-report-export` (`d82b511`) contains no separate completed Sprint 5A work beyond the earlier UI checkpoint.
- **Planned scope:**
  - Automated JSON export round-trip/schema tests, history multi-status/sort tests (`FR-010`, `FR-011`, `FR-056`), corrupt settings/secrets and denied-write failure tests (`NFR-008`, `NFR-020`, `NFR-022`), and native save-dialog manual verification (`M05`, `M13`–`M15`).

### Sprint 6 — Final Integration and Delivery (Future Work — Not Started)

- **Planned scope:**
  - Physical WASAPI microphone, process loopback, and dual-channel recording acceptance (`FR-014`–`FR-016`, `FR-019`–`FR-021`).
  - Audible playback, timestamp seek, evidence routing, and speaker sample verification (`FR-023`, `FR-024`, `FR-035`, `FR-054`).
  - Representative long-meeting local Whisper (`small`) and automatic diarization (`FR-027`) benchmarks (`NFR-003`, `NFR-004`, `NFR-036`).
  - Physical OS-disconnected end-to-end offline workflow verification (`FR-085`, `NFR-039`).
  - Authorized bounded live OpenAI evaluation and bilingual semantic grounding review (`FR-039`–`FR-049`, `NFR-024`).
  - Actual Linux Docker container build/test run when Docker Desktop Linux engine is available (`NFR-031`–`NFR-034`).
  - Clean-machine Windows `x64` distribution test verifying .NET 10 Desktop Runtime, Visual C++ 2015–2022 Redistributable (`VCOMP140.DLL`, `MSVCP140.dll`, `VCRUNTIME140*.dll`), Media Foundation codecs, and CPU compatibility (`NFR-021`, `NFR-038`).
  - Manual keyboard, screen-reader, OS DPI scaling, shell icon cache, and final academic demonstration (`NFR-001`, `NFR-002`, `NFR-011`, `NFR-028`).

## Recommended Sequence

`Sprint 3.1 (review complete)` -> `Sprint 3.2 (local diarization & small-model/long-audio benchmarks)` -> `Sprint 4B (persistent AI identity, usage & budget settings)` -> `Sprint 5 (export/settings/security edge cases)` -> `Sprint 6 (hardware, offline, authorized OpenAI, Docker runtime, clean-machine delivery & demo)`.
