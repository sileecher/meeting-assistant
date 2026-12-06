# Sprint 3.1 — Local-First Whisper.NET Migration, Soniox Removal, and Final Verification Report

Verification date: **5 December 2026, Europe/Istanbul**.
Active branch: `speakers` (uncommitted working tree above pre-migration local checkpoint `73bc5478f3338c12f2bba9c48c7259cd37da3c6b40d47297ee5b8268ee3df561`).
No Git commit, branch deletion, history rewrite, worktree prune, push, merge, microphone capture, computer-audio capture, audible playback, Docker Desktop restart, or paid external API request was performed.

---

## A. Executive Summary

Sprint 3.1 migrates Meeting Assistant from a cloud-dependent Soniox speech-to-text pipeline to a **local-first native Windows architecture** powered by **`Whisper.net` `1.9.1`** and **`Whisper.net.Runtime` `1.9.1`** on CPU. Raw meeting audio now remains strictly on the user's computer from recording/import through transcription, speaker review, SQLite persistence, and local export. OpenAI remains the sole external inference API and executes only after explicit user authorization on a reviewed canonical transcript.

- **Inherited Codex Implementation (Preserved):** Complete deletion of `SonioxAsyncV6Provider`, `SonioxRealtimeV6Client`, `IRealtimeTranslationProvider`, and `LiveSessionCoordinator`; integration of `WhisperLocalProvider`, `LocalModelManager` (pinned `ggerganov/whisper.cpp` revision `5359861c739e955e79d9a303bcbc70fb988958b1` with authoritative Git LFS sizes and SHA-256 digests), and `LocalRuntime` (CPU-only enforcement after isolating a native Vulkan `0xC0000005` crash); targeted DPAPI removal of legacy `SonioxApiKey`; initial manual per-segment speaker attribution (`AssignSegmentSpeakerAsync`); repaired UTF-8 Turkish/English localization catalogs (378 keys); and isolated English CPU inference evidence (`jfk.wav`, `ggml-base.bin`).
- **Completed During Recovery Session:** Audited every modified and untracked file; uncovered and fixed **eight concrete implementation defects/gaps** (including missing `_secretStore.Save` in `SettingsWindow.OnSaveClick` that discarded OpenAI keys, out-of-range `RuntimeCombo` index `2` and leftover `"API key"` label in `SettingsWindow`, `TranscriptList` virtualization/scrolling broken by a wrapping `StackPanel`, leftover live-caption/hybrid-room UI remnants in `MainWindow`, undisposed `.pcm` `FileStream` in `WhisperLocalProvider.ReadAudio`, missing per-track `stt_track_results` cache reuse in `JobOrchestrator`, unbounded speaker sample window and missing canonical source filter in `AssignSegmentSpeakerAsync`, and missing `"Local.*"` dynamic relocalization in `AppText.TranslateMessage`); expanded regression suites to **192 Windows / 99 portable** tests; executed bounded actual **Turkish** local CPU inference (`tr` and `auto` modes) on a `CC0` Wikimedia Commons speech sample reusing the existing `ggml-base.bin` model; reconciled all normative requirements, roadmap, traceability, subsystem guides, `AGENTS.md`, and Antigravity workspace rules; and completed final Release build, locked portable tests, `win-x64` publish, and `git diff --check` verification.
- **Overall Readiness:** **CONDITIONAL GO** for Sprint 3.2 (automatic local diarization and `small`/long-meeting benchmarks) and Sprint 4B (persistent AI policy/usage settings). **NO-GO** for unconditional production release while automatic local diarization, representative long-recording benchmarks, physical hardware capture/playback, authorized live OpenAI evaluation, Linux Docker daemon execution, and clean-machine Windows certification remain open.

---

## B. Starting Repository State

| Item | Observed State at Recovery Handover |
|---|---|
| Approved project root | `C:\Users\Admin\Desktop\meeting-assistant` |
| Active Git branch | `speakers` |
| Current `HEAD` (pre-migration checkpoint) | `73bc5478f3338c12f2bba9c48c7259cd37da3c6b40d47297ee5b8268ee3df561` (`feat: stabilize transcription, speaker management and playback before local migration`) |
| Prior integrated main checkpoint | `8c2237d97e5cf39b1f2b15d50dd4405f6c33c84278ccbf25814768efb5c790f6` (`main`, `origin/main`; merges Sprint 2 `4128869` and Sprint 4A `38cbf86`) |
| External worktree registrations | 3 prunable registrations (`feature/sprint-4a-ai-optimization` at `38cbf86`, `integration/sprint-2-4a` at `4128869`, `feature/sprint-5a-report-export` at `d82b511`) pointing to absent external directories; preserved untouched per `AGENTS.md` |
| Initial staging / working tree | **0 staged files**; **31 unstaged tracked modifications/deletions** (`388` insertions, `2,208` deletions) + **9 untracked paths** (`Directory.Build.targets`, `Properties/AssemblyInfo.cs`, `LocalModelManager.cs`, `LocalRuntime.cs`, `WhisperLocalProvider.cs`, `LocalTranscriptionTests.cs`, 3 `packages.lock.json` files, and `tools/InferenceAcceptance/`) |
| Historical Sprint 3 test baseline | `187` native Windows / `98` portable (`artifacts/sprint-3.1/baseline/`) |
| Inherited Codex test state at interruption | `183` native Windows / `98` portable passing (`artifacts/sprint-3.1/test-expanded.log`) |
| Installed .NET SDKs | Session-local `%LOCALAPPDATA%\MeetingAssistant\dotnet\dotnet.exe` **`10.0.404`**; global `PATH` SDK **`8.0.418`** |
| Existing cached model & fixture in `.tmp/` | `.tmp/models/ggml-base.bin` (`147,951,465` B, SHA-256 `60ed5bc3...ba2efe`) and `.tmp/fixtures/jfk.wav` (`352,078` B); `%LOCALAPPDATA%\MeetingAssistant\models` not modified |
| Exact interruption point | Documentation realignment (`README.md`, `MEETING_ASSISTANT_REQUIREMENTS.md`, `MEETING_ASSISTANT_ROADMAP.md`, `docs/*` were untouched since Sprint 3), UI/settings defect audit, Turkish real-inference check, final Release publish, and Sprint 3.1 technical report |

---

## C. Architecture and Technical Decisions

### 1. Local-First End-to-End Data Flow

```mermaid
flowchart LR
    AudioIn["WASAPI Capture / Media Import"] --> Val["Local Audio Integrity & Media Foundation Validation"]
    Val --> Prep["Local Track Preparation (.m4a & dual playback.m4a)"]
    Prep --> Whisper["WhisperLocalProvider (Whisper.NET 1.9.1 CPU, 1..4 threads)"]
    Models["LocalModelManager (Pinned HF GGML + SHA-256)"] --> Whisper
    Whisper --> Post["TranscriptPostProcessor"]
    Post --> DB[("SQLite WAL (Canonical AsyncRefined)")]
    DB --> Review["Local Review & Manual Per-Segment Speaker Attribution"]
    Review -->|"Explicit User Action Only"| AI["OpenAiGpt54MiniProvider (Compact Text + TokenBudget)"]
    Secrets["DPAPI CurrentUser (OpenAI Key Only)"] --> AI
    AI --> Ground["StructuredReportValidation & ReportValidator"]
    Ground --> DB
    DB --> Out["Local Bilingual UI & Markdown / JSON / WAV Export"]
```

### 2. Key Engineering Decisions (Inherited vs. Recovery Work)

1. **Direct Local Speech-to-Text (`WhisperLocalProvider`)** *(Inherited + Recovery Hardened)*:
   - Replaced `IAsyncSttProvider`'s 6-method remote upload/create/poll/fetch/delete contract with a single local `TranscribeAsync(localAudioPath, options, progress, ct)` contract (`ProviderName = "whisper_local"`).
   - Resamples `.pcm`, `.wav`, and Media Foundation-decoded `.m4a`/`.mp3`/`.mp4` locally on the ThreadPool to `16 kHz` mono `float[-1, 1]`, short-circuits digital silence (`|s| < 0.0001f`) without loading native weights, reuses a single `WhisperFactory` guarded by `SemaphoreSlim(1, 1)`, clamps CPU threads to `1..4` (default `2`), supports `"tr"`, `"en"`, and `"auto"` language detection plus glossary prompts, and clamps segment timestamps to `[0, audioDurationMs]`.
   - *Recovery fixes:* Added deterministic `using FileStream? pcmStream` disposal so `RawSourceWaveStream` never leaks Windows file handles on `.pcm` tracks, explicit `File.Exists` precheck before Media Foundation COM opening, fallback to `options.Language` if native `segment.Language` is empty, and an `internal` runtime-loader constructor seam for deterministic failure/threading unit tests.
2. **Durable Per-Channel Track Cache Reuse (`JobOrchestrator`)** *(Recovery Restored)*:
   - Restored `GetTrackTranscriptAsync` / `SaveTrackTranscriptAsync` around `_asyncStt.TranscribeAsync` in `JobOrchestrator.TranscribeTracksAsync` so if a dual-track meeting completes channel 1 on CPU and is cancelled or fails on channel 2, explicit retry reuses channel 1's persisted tokens without repeating CPU inference.
3. **Pinned Cryptographic Model Management (`LocalModelManager`)** *(Inherited)*:
   - Pins multilingual `base` (`147,951,465` B), `small` (`487,601,967` B, default), and `medium` (`1,533,763,059` B) to `ggerganov/whisper.cpp` revision `5359861c739e955e79d9a303bcbc70fb988958b1` using authoritative Hugging Face Git LFS sizes and SHA-256 hashes (`.tmp/model-metadata.json`).
   - Enforces explicit user download, `model.Bytes + 64 MiB` free-space preflight, `.download` streaming, SHA-256 verification before atomic `File.Move` and before inference (with `(Length, LastWriteTimeUtc)` caching), path-traversal guards, and confirmed deletion.
4. **Vulkan Crash Isolation and CPU Baseline (`LocalRuntime`)** *(Inherited + Recovery UI Fix)*:
   - `Whisper.net.Runtime.Vulkan` `1.9.1` crashed an isolated child process with native access violation **`0xC0000005`** in `WhisperProcessorModelFileLoader.LoadNativeContext` (`artifacts/sprint-3.1/inference-auto.log`) on the host `AMD Ryzen 7 5700U` integrated Radeon GPU. Because managed `try/catch` cannot recover from native memory corruption inside the desktop process, Vulkan was removed from `MeetingAssistant.Core.csproj` and `LocalRuntime` forces `RuntimeLibrary.Cpu` (`UseGpu = false`).
   - *Recovery fix:* Aligned `SettingsWindow.xaml.cs` with the 2-item `RuntimeCombo` (`Automatic` / `CPU`) so legacy `"gpu"` settings map cleanly to index `0` (`"auto"`, executing on CPU) instead of out-of-range index `2`.
5. **Manual Per-Segment Speaker Attribution vs. Automatic Diarization** *(Inherited + Recovery Completed)*:
   - Automatic local speaker diarization is **NOT IMPLEMENTED** in Sprint 3.1 (`Sherpa-ONNX` requires separate segmentation + embedding ONNX models and careful native `onnxruntime.dll` `1.19.2` ABI coexistence verification, planned for Sprint 3.2; see [LOCAL_DIARIZATION.md](LOCAL_DIARIZATION.md)).
   - Transactional `AssignSegmentSpeakerAsync` allows assigning individual segments to new or existing speakers while preserving original spoken text, segment IDs, timestamps, exclusions, and saved reports.
   - *Recovery fixes:* Trimmed speaker names before length validation, restricted speaker duration/count/sample recalculation to canonical `source_mode` segments with `<= 5,000 ms` sample bounds, moved manual attribution UI controls out of the `StackPanel` that was breaking `TranscriptList` virtualization/scrolling, added a companion existing-speaker quick-selector (`SelectedManualSpeaker`), and surfaced localized `WarningBanner` feedback when speaker name input is blank.
6. **Legacy Soniox Migration and OpenAI Cost Boundaries** *(Inherited + Recovery Fixed)*:
   - `DpapiSecretStore.Load()` removes legacy `"SonioxApiKey"` JSON entries via atomic `.tmp` write and `CryptographicOperations.ZeroMemory` without reading the obsolete secret value, preserving `OpenAiApiKey`.
   - *Recovery fix:* Restored `_secretStore.Save(new ApiSecrets(newOpenAi))` in `SettingsWindow.OnSaveClick` (which an automated migration script had inadvertently deleted!) and guarded `DialogResult` assignment for non-modal test windows.

---

## D. File-by-File Change Inventory

Origin tags distinguish `[Inherited]` (uncommitted Codex work present at handover), `[Inherited + Recovery Fix]` (Codex file refined/repaired in this session), and `[Recovery Added / Reconciled]` (created or updated during this session).

| File | Change Type | Purpose | Reason | Related Requirement |
|---|---|---|---|---|
| `AGENTS.md` | Modified `[Recovery Reconciled]` | Canonical workspace boundary, safety, local-first architecture, and reporting rules | Enforce permanent project guardrails for all future agents | NFR-010/012/020 |
| `.agents/rules/project-policy.md` | Added `[Recovery Added]` | Antigravity `always_on` workspace rule referencing [AGENTS.md](../AGENTS.md) via `@` include directive | Official workspace-local rule discovery without duplicating `AGENTS.md` | NFR-010 |
| `.gitignore` | Modified `[Inherited]` | Exclude `models/`, `*.bin`, `*.onnx`, `*.download`, `.worktrees/`, `.tmp/`, `artifacts/` | Prevent committing model weights or scratch artifacts | NFR-012/037 |
| `.dockerignore` | Modified `[Inherited]` | Exclude `**/models/`, `**/*.bin`, `**/*.onnx`, `**/*.download` in default-deny context | Keep container builds free of weights and user data | NFR-033 |
| `.env.example` | Modified `[Inherited]` | Remove `SONIOX_API_KEY` | Eliminate obsolete cloud transcription variable | FR-088 |
| `compose.yaml` | Modified `[Recovery Fix]` | Remove `SONIOX_API_KEY: ""` from `portable-tests` environment | Complete active configuration cleanup | FR-088; NFR-032 |
| `Directory.Build.props` | Modified `[Inherited]` | Enable `RestorePackagesWithLockFile` across solution | Deterministic NuGet dependency locking | NFR-012/031 |
| `Directory.Build.targets` | Added `[Inherited]` | Strip unused `win-x86` and `win-arm64` `Whisper.net.Runtime` payloads | Keep `win-x64` build/publish lean and deterministic | NFR-021/038 |
| `src/MeetingAssistant.Core/MeetingAssistant.Core.csproj` | Modified `[Inherited]` | Add `Whisper.net` `1.9.1` and `Whisper.net.Runtime` `1.9.1` | Local speech-to-text engine | FR-080; NFR-038/040 |
| `src/MeetingAssistant.Core/Properties/AssemblyInfo.cs` | Added `[Inherited]` | `InternalsVisibleTo("MeetingAssistant.Tests")` | Allow unit testing internal `LocalModelManager` / `LocalRuntime` / `WhisperLocalProvider` seams | NFR-012 |
| `src/MeetingAssistant.Core/Providers/IAsyncSttProvider.cs` | Modified `[Inherited]` | Direct local `TranscribeAsync` contract; retain `ExternalJobId` field for legacy DB rows | Remove remote upload/poll/delete surface | FR-080/087/088 |
| `src/MeetingAssistant.Core/Providers/LocalModelManager.cs` | Added `[Inherited]` | Pinned `base`/`small`/`medium` catalog, SHA-256 check, disk check, `.download` atomic install, delete | Safe explicit local model lifecycle | FR-081/082/083; NFR-037 |
| `src/MeetingAssistant.Core/Providers/LocalRuntime.cs` | Added `[Inherited]` | Enforce `RuntimeLibrary.Cpu` and `UseGpu = false` | Prevent native `0xC0000005` Vulkan crash | FR-084; NFR-038 |
| `src/MeetingAssistant.Core/Providers/WhisperLocalProvider.cs` | Added `[Inherited + Recovery Fix]` | ThreadPool 16 kHz resampling, `WhisperFactory` reuse, `tr`/`en`/`auto` inference, deterministic `.pcm` `FileStream` disposal, missing-file guard, loader seam | Production local transcription adapter | FR-026/066/080/081/084/085; NFR-036/039 |
| `src/MeetingAssistant.Core/Providers/SonioxAsyncV6Provider.cs` | Deleted `[Inherited]` | Remove Soniox REST upload/job/poll/fetch/delete adapter | Complete Soniox removal | FR-025 (Superseded); FR-088 |
| `src/MeetingAssistant.Core/Providers/SonioxRealtimeV6Client.cs` | Deleted `[Inherited]` | Remove Soniox WebSocket streaming/translation client | Complete Soniox removal | FR-064 (Retired); FR-088 |
| `src/MeetingAssistant.Core/Providers/IRealtimeTranslationProvider.cs` | Deleted `[Inherited]` | Remove realtime translation interface | Complete Soniox removal | FR-064 (Retired) |
| `src/MeetingAssistant.Core/Pipeline/LiveSessionCoordinator.cs` | Deleted `[Inherited]` | Remove live streaming session coordinator | Complete Soniox removal | FR-064/065 (Retired) |
| `src/MeetingAssistant.Core/Pipeline/JobOrchestrator.cs` | Modified `[Inherited + Recovery Fix]` | Local track transcription, `CancelMeeting`, durable per-channel `stt_track_results` reuse, trailing-whitespace cleanup | Local error/cancel/retry orchestration and explicit OpenAI boundary | FR-032/069/080/087; NFR-009/016 |
| `src/MeetingAssistant.Core/Pipeline/TranscriptPostProcessor.cs` | Modified `[Inherited]` | Updated XML summary for manual speaker review | Honest local speaker semantics | FR-026/033 |
| `src/MeetingAssistant.Core/Config/AppSettings.cs` | Modified `[Inherited]` | Remove Soniox URLs; add `LocalModelId` (`"small"`), `LocalRuntime` (`"auto"`), `LocalThreads` (`2`), `ModelsDirectory` | Local runtime & model configuration | FR-080/081/082 |
| `src/MeetingAssistant.Core/Config/DpapiSecretStore.cs` | Modified `[Inherited]` | Single `OpenAiApiKey` secret record; targeted purge of legacy `SonioxApiKey` with `ZeroMemory` & `.tmp` move | Credential security & legacy migration | FR-061/087/088; NFR-008 |
| `src/MeetingAssistant.Core/Data/MeetingRepository.cs` | Modified `[Inherited + Recovery Fix]` | Add transactional `AssignSegmentSpeakerAsync` with canonical-source filter and `<= 5s` sample bound | Manual per-segment speaker attribution | FR-013/086; NFR-006 |
| `src/MeetingAssistant.Core/Models/DomainModels.cs` | Modified `[Inherited]` | Default `SttProvider = "whisper_local"`, `SegmentTranslation.Provider = "legacy"` | Local defaults while preserving legacy schema readability | FR-087 |
| `src/MeetingAssistant.Core/ServiceCollectionExtensions.cs` | Modified `[Inherited]` | Register `LocalModelManager` and `WhisperLocalProvider`; remove Soniox/live services | Clean local-first DI container | FR-080/088; NFR-010 |
| `src/MeetingAssistant.Core/Localization/AppText.cs` | Modified `[Inherited + Recovery Fix]` | Remove `SonioxError`; add `"Local."` prefix and nested `Local.*` error translation in `TranslateMessage` | Dynamic runtime `tr-TR`/`en-US` relocalization for local statuses/errors | FR-075/079; NFR-025/029 |
| `src/MeetingAssistant.Core/Localization/en-US.json` & `tr-TR.json` | Modified `[Inherited]` | Remove Soniox keys; add 28 `Local.*` keys (378 matching UTF-8 keys each) | Full Turkish/English UI parity | FR-073/074/079; NFR-025 |
| `src/MeetingAssistant.Wpf/MeetingAssistant.Wpf.csproj` | Modified `[Inherited]` | Lock-file compatibility | Deterministic WPF restore | NFR-012 |
| `src/MeetingAssistant.Wpf/ViewModels/MainViewModel.cs` | Modified `[Inherited + Recovery Fix]` | Remove `_liveCoordinator`/Soniox badge; add `TranscribeLocallyCommand`, `CancelProcessingCommand`, `ManualSpeakerName`, `SelectedManualSpeaker`, `AssignSegmentSpeakerCommand` with blank-name warning | Local transcription, cancellation, and manual speaker attribution UX | FR-032/080/086/088 |
| `src/MeetingAssistant.Wpf/Views/MainWindow.xaml` | Modified `[Inherited + Recovery Fix]` | Add transcribe/cancel/assign-speaker buttons; fix `TranscriptList` virtualization (`Grid.Row="0"` vs `Grid.Row="1"`); collapse `LocalMultiSpeaker`; remove `Page:Active` live-caption preview | Honest local-first UI with intact list virtualization & scrolling | FR-054/086/088; NFR-002 |
| `src/MeetingAssistant.Wpf/Views/SettingsWindow.xaml` | Modified `[Inherited + Recovery Fix]` | Replace Soniox card with local model manager, device (`Auto`/`CPU`), and language controls; replace leftover `UiApiAnahtar` label with `Local.Model` | Clear local model & OpenAI settings separation | FR-060/082/084/088 |
| `src/MeetingAssistant.Wpf/Views/SettingsWindow.xaml.cs` | Modified `[Inherited + Recovery Fix]` | Restore `_secretStore.Save(new ApiSecrets(newOpenAi))`; fix `RuntimeCombo` index mapping; ensure `RefreshModelStatus()` on open; modal `DialogResult` guard | Fix lost OpenAI key save bug and legacy `"gpu"` index bug | FR-060/061/082/084; NFR-008 |
| `src/MeetingAssistant.Core/packages.lock.json`, `Wpf/packages.lock.json`, `Tests/packages.lock.json` | Added `[Inherited]` | NuGet lock files | Reproducible builds | NFR-012 |
| `tools/InferenceAcceptance/*` | Added `[Inherited]` | Isolated real `WhisperLocalProvider` CLI harness with `DenyNetwork` & `System.Net` `EventListener` | Real English & Turkish CPU inference + managed network isolation evidence | FR-080/081/085; NFR-036/039 |
| `src/MeetingAssistant.Tests/SonioxProviderTests.cs` & `LiveTranscriptionTests.cs` | Deleted `[Inherited]` | Remove obsolete Soniox HTTP/WebSocket tests | Associated cloud adapters intentionally removed | NFR-012 |
| `src/MeetingAssistant.Tests/LocalTranscriptionTests.cs` | Added `[Inherited + Recovery Expanded]` | 23 tests covering `LocalModelManager`, `LocalRuntime`, `WhisperLocalProvider` (`ReadAudio`, silence, errors, ThreadPool offload), DPAPI/settings migration, `Local.*` relocalization | Comprehensive local STT & model manager coverage | FR-080–088; NFR-008/036–039 |
| `src/MeetingAssistant.Tests/CoreEngineTests.cs` | Modified `[Inherited + Recovery Expanded]` | Remove 2 Soniox realtime parser/config tests; restore provider-independent `TranscriptPostProcessor_ConcatenatesSubwordsWithoutAddingSpaces` | Preserve subword token joining regression | FR-026 |
| `src/MeetingAssistant.Tests/MeetingPipelineTests.cs` | Modified `[Inherited + Recovery Expanded]` | Remove Soniox remote-job tests; add local cancel, incomplete & completed legacy Soniox migration, dual-channel track-cache reuse, and manual attribution tests | Verify local pipeline, recovery, and migration safety | FR-032/069/086/087; NFR-009/016 |
| `src/MeetingAssistant.Portable.Tests/TranscriptReviewTests.cs` | Modified `[Recovery Expanded]` | Add shared portable/native `ManualSpeakerAttribution_SupportsNewAndExistingSpeakersStalenessAndRestartPersistence` | Cross-target SQLite manual attribution & staleness proof | FR-051/086; NFR-006/034 |
| `src/MeetingAssistant.Tests/PresentationIntegrationTests.cs` | Modified `[Inherited + Recovery Expanded]` | Update secret/provider doubles; add offscreen UI manual speaker attribution, staleness, and `SettingsWindow` OpenAI key save/preserve assertions | Offscreen STA UI regression coverage | FR-051/060/086/088; NFR-013/030 |
| `src/MeetingAssistant.Tests/AiProviderTests.cs` & `PlaybackTests.cs` | Modified `[Inherited]` | Adapt `ApiSecrets` single-parameter constructor and formatting | Compatibility with Soniox-free `ApiSecrets` | FR-061/088 |
| `README.md`, `MEETING_ASSISTANT_REQUIREMENTS.md`, `MEETING_ASSISTANT_ROADMAP.md`, `docs/architecture.md`, `docs/REQUIREMENTS_TRACEABILITY_MATRIX.md`, `docs/CURRENT_STATE_AUDIT.md`, `docs/UI_VERIFICATION_CHECKLIST.md`, `docs/LOCALIZATION.md`, `docs/DOCKER.md`, `docs/SPRINT_3_IMPLEMENTATION_REPORT.md` | Modified `[Recovery Reconciled]` | Realign all project documentation to local-first architecture; mark Sprint 3 Soniox report historical/superseded | Eliminate stale cloud-STT claims and reconcile FR/NFR/roadmap | All active FR/NFR |
| `docs/LOCAL_TRANSCRIPTION.md`, `docs/MODEL_MANAGEMENT.md`, `docs/LOCAL_DIARIZATION.md`, `docs/SONIOX_REMOVAL_AND_MIGRATION.md`, `docs/SPRINT_3_1_IMPLEMENTATION_REPORT.md` | Added `[Recovery Added]` | Permanent subsystem documentation and Sprint 3.1 A–N technical report | Independent auditability and maintainability | All Sprint 3.1 FR/NFR |

---

## E. Requirements Verification Matrix

### 1. Requirement Totals Reconciliation

- **Previous Sprint 3 Baseline:** `79 FR + 35 NFR = 114` active requirements.
- **Retired in Sprint 3.1 (`3 FR / 0 NFR`):** `FR-059` (Soniox key/provider config), `FR-064` (Soniox live captions/translation), `FR-065` (floating live-caption window).
- **Superseded in Sprint 3.1 (`2 FR / 1 NFR`):** `FR-025` (Soniox batch transcription -> `FR-080`–`FR-085`, `FR-088`), `FR-067` (Soniox hybrid-room diarization -> `FR-027`, `FR-086`), `NFR-018` (Soniox dependency/retry bounds -> `NFR-036`, `NFR-038`, `NFR-039`).
- **Added in Sprint 3.1 (`9 FR / 5 NFR`):** `FR-080`–`FR-088` and `NFR-036`–`NFR-040`.
- **Current Active Totals:** **`83 FR + 39 NFR = 122` active requirements** (`128` total cataloged IDs preserving full history).
- **Current Active Status Breakdown:** **`38 VERIFIED`** (`28 FR / 10 NFR`), **`24 IMPLEMENTED / UNVERIFIED`** (`24 FR / 0 NFR`), **`56 PARTIAL`** (`30 FR / 26 NFR`), **`4 NOT IMPLEMENTED`** (`FR-027`, `NFR-003`, `NFR-004`, `NFR-021`), **`0 BLOCKED`** active requirements (optional GPU acceleration and Linux Docker runtime are tracked explicitly as blockers `B04` and `B06`).

### 2. Sprint 3.1 Reconciled and Added Requirements Matrix

| FR/NFR ID | Requirement | Previous Status | Current Status | Evidence | Remaining Gap |
|---|---|---|---|---|---|
| FR-025 | Soniox batch speech transcription | BLOCKED | **SUPERSEDED** | `SonioxAsyncV6Provider` deleted; replaced by `FR-080`–`FR-085`, `FR-088` | Historical ID preserved |
| FR-026 | Ordered timestamps & stable segment IDs | VERIFIED | **VERIFIED** | `TranscriptReviewTests`, `CoreEngineTests` subword test, real EN/TR `InferenceAcceptance` | Long-meeting acoustic drift check in S3.2/S6 |
| FR-027 | Automatic local anonymous speaker diarization | PARTIAL (Soniox) | **NOT IMPLEMENTED** | `Sherpa-ONNX` evaluated (`docs/LOCAL_DIARIZATION.md`); manual fallback `FR-086` active | Prototype & integrate verified local engine in Sprint 3.2 (`B05`) |
| FR-031 | Optional transcript text correction | PARTIAL | **PARTIAL** | `EditedText`/`EffectiveText` retained | Deferred SHOULD editor UI |
| FR-032 | Local transcription errors, cancel & track reuse | PARTIAL | **PARTIAL** | `UserCanCancelActiveLocalWorkAndExplicitlyRetry`, `DualChannelRetryUsesPersistedTrackResult...`, `FailedJobCannotPersist...` | Interactive long-job UI cancellation check |
| FR-033–FR-038 | Speaker display, rename, sample, merge, exclude, restore | VERIFIED / PARTIAL / IMPL | **Preserved** (`33/34/37/38` VERIFIED; `36` PARTIAL; `35` IMPL/UNVERIFIED) | `TranscriptReviewTests`, `PresentationIntegrationTests`, `PlaybackTests`, `Local.ManualSpeakers` disclosure | Audible sample (`FR-035`) & modal merge click (`FR-036`) manual |
| FR-050–FR-051 | Explicit analysis queue (`Local.ReviewFirst`) & staleness warning | PARTIAL | **PARTIAL** | `MeetingPipelineTests`, `TranscriptReviewTests`, `PresentationIntegrationTests` (manual attribution flips `IsReportStale`) | Full prompt/schema/model stale identity in Sprint 4B |
| FR-054 | Evidence-to-transcript scroll & audio seek | PARTIAL | **PARTIAL** | Virtualized `TranscriptList` layout restored; `OpenEvidenceCommand` tested | Audible device seek verification |
| FR-059 | Configure Soniox access | PARTIAL | **RETIRED** | `SonioxKeyBox` & `SONIOX_API_KEY` removed | Replaced by `FR-088` (no STT key) |
| FR-060–FR-061 | OpenAI key config, model label & CurrentUser DPAPI | PARTIAL / IMPL | **PARTIAL** | Fixed `SettingsWindow.OnSaveClick` `_secretStore.Save`; `PresentationIntegrationTests` + `LocalTranscriptionTests` DPAPI migration | Wrong-user OS profile & live OpenAI account check |
| FR-064–FR-065 | Soniox live captions/translation & floating overlay | IMPL / UNVERIFIED | **RETIRED** | `SonioxRealtimeV6Client` & `LiveSessionCoordinator` deleted; UI triggers removed | Prohibited by local-first architecture |
| FR-066 | Glossary terms as local Whisper prompt context | PARTIAL | **PARTIAL** | `WhisperLocalProvider` passes `<= 64` terms (`<= 1024` chars) to `WithPrompt` | Measure domain-term accuracy in Sprint 3.2 |
| FR-067 | Hybrid-room Soniox diarization toggle | IMPL / UNVERIFIED | **SUPERSEDED** | Collapsed in `MainWindow.xaml`; replaced by `FR-027` & `FR-086` | Sprint 3.2 local diarization |
| FR-069 | Explicit OpenAI report authorization | VERIFIED | **VERIFIED** | `LegacyAutomaticSettingCannotAuthorizeAnalysis`, `StartupRecoveryNeverInvokesProviders...`, `Local.ReviewFirst` | Preserved intact |
| FR-073–FR-075, FR-079; NFR-025/029/030 | 378-key UTF-8 TR/EN catalogs & zero-call runtime switching | PARTIAL / VERIFIED | **Preserved** (`075`, `NFR-025/030` VERIFIED; `073/074/079`, `NFR-029` PARTIAL) | Strict UTF-8 check, 378 matching keys, `Local.*` `TranslateMessage` relocalization, 0 provider calls | Manual desktop walkthrough & live-capture switch |
| **FR-080** | Local speech-to-text via `Whisper.NET` CPU | *(New)* | **PARTIAL** | `WhisperLocalProvider` + real `ggml-base.bin` EN (`jfk.wav`) & TR (`tr-tesekkur-ederim-riff.wav`) runs | Default `small` model & long-meeting benchmarks (S3.2/S6) |
| **FR-081** | Multilingual `tr`/`en`/`auto` local model support | *(New)* | **PARTIAL** | `base`/`small`/`medium` catalog + real EN (`en`) & TR (`tr`, `auto`) runs + unit tests | Conversational TR/EN/mixed corpus evaluation (S3.2) |
| **FR-082** | Local model manager (download, progress, cancel, disk check, SHA-256, delete, reuse) | *(New)* | **PARTIAL** | 8 `LocalTranscriptionTests` cases + offscreen `SettingsWindow` render | Interactive desktop UI download/delete session |
| **FR-083** | Explicit model download authorization only | *(New)* | **VERIFIED** | `MissingModelNeverStartsNetwork` + startup call-path inspection | None |
| **FR-084** | Verified CPU runtime & disabled unsafe GPU | *(New)* | **VERIFIED** | `LocalRuntime`, `UnverifiedGpuCannotEnableUnsafeBackend`, `RuntimeInitializationFailure...`, real CPU runs | Optional GPU remains blocked (`B04`) |
| **FR-085** | Offline transcription after model setup | *(New)* | **PARTIAL** | `0` HTTP handler calls & `0` `.NET System.Net` starts across isolated real CPU runs | Physical OS-disconnected desktop run (S6) |
| **FR-086** | Manual per-segment speaker attribution | *(New)* | **PARTIAL** | `TranscriptReviewTests` (portable+native), `MeetingPipelineTests`, `PresentationIntegrationTests` | Interactive desktop click walkthrough (S6) |
| **FR-087** | Legacy Soniox meeting, settings & DPAPI migration | *(New)* | **VERIFIED** | `CompletedLegacySonioxMeeting...`, `InterruptedLegacyMetadata...`, `LegacyCredentialsAreRemoved...`, `LegacySettingsJson...` | Production DB deliberately untouched in tests |
| **FR-088** | No transcription API key & no cloud fallback | *(New)* | **VERIFIED** | Complete Soniox deletion, DI/config/publish audit, `EmptySecrets` pipeline/UI tests | None |
| NFR-007/013/017 | Data boundaries, zero ordinary LLM calls & cost separation | PARTIAL | **PARTIAL** | Raw audio local; Soniox billing removed; local CPU/storage vs model download vs OpenAI tokens separated | Persistent usage ledger (S4B) & retention guidance (S6) |
| NFR-018 | Soniox dependency error/retry bounds | PARTIAL | **SUPERSEDED** | Replaced by `NFR-036`, `NFR-038`, `NFR-039` | Historical ID preserved |
| NFR-021 | Clean-machine Windows `x64` distribution | NOT IMPLEMENTED | **NOT IMPLEMENTED** | `artifacts/sprint-3.1/publish` verified locally with PE import audit | Clean Windows profile test (`M21`) pending S6 |
| NFR-031–035 | Locked portable `net10.0` & isolated Docker boundaries | PARTIAL | **PARTIAL** | 99 locked portable tests + `docker compose config` pass; weights excluded in `.dockerignore` | Linux Docker daemon unavailable (`B06`) |
| **NFR-036** | Local inference thread bounds, ThreadPool offload & resource reporting | *(New)* | **PARTIAL** | ThreadPool offload test + `2`-thread `base` EN (`3.92s`–`4.76s`) & TR (`3.33s`–`6.17s`, ~`377 MiB` WS) runs | `small` & 60-min meeting benchmarks (S3.2/S6) |
| **NFR-037** | Model free-space preflight, `.download` atomicity & SHA-256 verification | *(New)* | **VERIFIED** | `LocalTranscriptionTests` (8 model cases) + real `ggml-base.bin` verification | None |
| **NFR-038** | Native `win-x64` Whisper CPU packaging & GPU safety | *(New)* | **PARTIAL** | 4 `win-x64` Whisper DLLs verified in publish; PE imports audited (`VCOMP140.DLL`, `MSVCP140.dll`) | Clean-machine VC++/CPU SIMD check (S6) |
| **NFR-039** | Raw-audio local privacy & offline process verification | *(New)* | **PARTIAL** | `DenyNetwork` + `System.Net` `EventListener` (`0` starts) | Physical disconnected-OS test (S6) |
| **NFR-040** | Permissive OSS & model licensing compliance | *(New)* | **VERIFIED** | MIT license verified for `Whisper.net` `1.9.1` and `ggerganov/whisper.cpp` GGML catalog | Re-audit if Sprint 3.2 adds diarization models |

---

## F. Defect and Risk Analysis

| # | Defect / Previous Behavior | Root Cause | Implemented Correction | Regression Test / Evidence | Residual Risk |
|---|---|---|---|---|---|
| 1 | **Native Vulkan `0xC0000005` process crash** when loading Whisper model with `auto`/GPU runtime | `Whisper.net.Runtime.Vulkan` `1.9.1` access-violated inside `WhisperProcessorModelFileLoader.LoadNativeContext` on host `AMD Ryzen 7 5700U` Radeon iGPU (Windows 10 `19045`); native AV cannot be caught by managed `try/catch` | Removed `Whisper.net.Runtime.Vulkan` package, removed GPU option from `SettingsWindow.xaml`, pinned `RuntimeOptions.RuntimeLibraryOrder = [RuntimeLibrary.Cpu]` and `UseGpu = false` in `LocalRuntime` | `UnverifiedGpuCannotEnableUnsafeBackend` (6 cases); `artifacts/sprint-3.1/inference-final.json` | GPU acceleration remains unavailable (`B04`); future GPU experiments must run out-of-process |
| 2 | **Turkish UTF-8 mojibake** in localization JSON and C# sources during migration | Helper script (`.tmp/finish-ui.py`) called Python `Path.read_text()` without `encoding='utf-8'`, decoding UTF-8 bytes under single-byte Windows codepage | Restored UTF-8 text and verified all `.json`/`.cs`/`.xaml` files with strict `UTF8Encoding(false, true)` and mojibake/diacritic scans | `LanguageCatalogsHaveMatchingNonEmptyKeysAndFormatPlaceholders`; `RecordingErrorsRelocalizeWithoutDamagingTurkishCharacters` | Always enforce explicit UTF-8 file encoding in scripts |
| 3 | **Silent loss of entered OpenAI API key** in `SettingsWindow` + `RuntimeCombo` index `2` out-of-bounds + `"API key"` label in local Transcription card + non-modal `DialogResult` throw *(Recovery catch)* | Automated UI migration scripts removed `_secretStore.Save(...)` alongside `newSoniox`, left `RuntimeCombo.SelectedIndex = 2` after removing the 3rd `ComboBoxItem`, and left `<TextBlock Text="{DynamicResource UiApiAnahtar}"/>` | Restored `_secretStore.Save(new ApiSecrets(newOpenAi))`; mapped `RuntimeCombo` cleanly to `0` (`auto`) / `1` (`cpu`); called `RefreshModelStatus()` on open; replaced leftover label with `Local.Model`; guarded `DialogResult` with `ComponentDispatcher.IsThreadModal` | `PresentationIntegrationTests` (`SettingsWindow` save & blank-preserve assertions); `BrandingIntegrationTests` | Wrong-user OS profile DPAPI test remains manual |
| 4 | **Broken `TranscriptList` virtualization/scrolling** and leftover live-caption / hybrid-room UI in `MainWindow.xaml` *(Recovery catch)* | Wrapping `<ListBox x:Name="TranscriptList">` inside a vertical `<StackPanel>` gave infinite layout height; `Page:Active` still rendered live-caption labels + prior meeting's `Captions`; `LocalMultiSpeaker` had no local diarization backend | Moved `ManualSpeakerName` + companion `SelectedManualSpeaker` `ComboBox` to `Grid.Row="0"`; restored `TranscriptList` directly inside star-sized `Grid.Row="1"`; replaced `Page:Active` live block with `Recording.ProviderPolicy`; collapsed `LocalMultiSpeaker` and added `Local.ManualSpeakers` note; added blank-name warning in `AssignSegmentSpeakerAsync` | `PresentationIntegrationTests` (offscreen layout at 4 sizes / 3 scales, zero binding errors, manual attribution & blank-name warning) | Interactive long-transcript mouse/keyboard scroll review remains manual |
| 5 | **Undisposed `.pcm` `FileStream`** and missing-file COM exception in `WhisperLocalProvider.ReadAudio` *(Recovery catch)* | `new RawSourceWaveStream(File.OpenRead(path), ...)` did not deterministically dispose the inner `FileStream` on `WaveStream.Dispose()`; missing `.m4a` hit unmanaged Media Foundation | Added explicit `using FileStream? pcmStream`, `File.Exists` precheck throwing localized `FileNotFoundException`, and fallback to `options.Language` when `segment.Language` is blank | `ReadAudio_ResamplesStereoWavAndPcmTo16kHzMonoAndReleasesFileHandles` (deletes `.pcm` immediately after read) | Installed Windows Media Foundation codecs still vary by OS edition |
| 6 | **Lost per-channel progress on interrupted dual-track local transcription** *(Recovery catch)* | `JobOrchestrator.TranscribeTracksAsync` stopped checking `GetTrackTranscriptAsync` and saving `SaveTrackTranscriptAsync` | Restored `GetTrackTranscriptAsync` reuse and `SaveTrackTranscriptAsync` persistence after each completed track | `DualChannelRetryUsesPersistedTrackResultWithoutRetranscribingCompletedChannel` | Single-track interruption mid-file restarts that track from 0% |
| 7 | **Unbounded speaker sample window & non-canonical segment inclusion** in `AssignSegmentSpeakerAsync` *(Recovery catch)* | SQLite stats update used uncorrelated `MIN(start_ms)`/`MIN(end_ms)` across all `source_mode` rows | Filtered stats/sample subqueries by canonical `source_mode` and bounded `sample_end_ms` to `MIN(end_ms, start_ms + 5000)` on the first non-filler segment | `ManualSpeakerAttribution_SupportsNewAndExistingSpeakersStalenessAndRestartPersistence` (asserts `8000 ms` segment yields `5000 ms` sample) | Sample selection after manual attribution uses earliest non-filler turn |
| 8 | **`Local.*` messages did not relocalize** on runtime UI language switch *(Recovery catch)* | `AppText.TranslateMessage` whitelisted `Message*`, `Recording.*`, and `Transcription.*` but omitted `Local.*` and nested `Local.*` reasons inside `Message040`/`Message041` | Added `Local.*` prefix and nested `Local.*`/`Recording.*`/`Transcription.*` reason translation in `AppText.TranslateMessage` | `LegacySettingsJsonLoadsCleanlyAndLocalEnvelopesRelocalize` | Arbitrary OS/native exception strings remain untranslated by design |

### Unresolved / External Format Observation

- **Non-compliant RIFF `chunkSize` in third-party Lingua Libre WAV files:** The raw Wikimedia Commons file `LL-Q256 (tur)-Veravi95-teşekkür ederim.wav` (`127,788` bytes) carried an off-by-4 RIFF `chunkSize` field (`127,776` instead of `127,780`), which `AudioIntegrity.ValidateWave` intentionally rejects (`MalformedAudioIsRejected("truncated")`). In normal user workflows, `ImportAudioFileCommand` normalizes imported media to `.m4a` via `MediaFoundationEncoderService` rather than passing raw external WAV headers directly to `WhisperLocalProvider.ReadAudio`. Correcting the 4-byte RIFF `chunkSize` header without altering a single PCM sample (`tr-tesekkur-ederim-riff.wav`) allowed `ValidateWave` and real Turkish CPU inference to succeed.

---

## G. Test Evidence

### 1. Test Count Reconciliation Across Milestones

| Milestone | Native Windows (`MeetingAssistant.Tests`) | Portable (`MeetingAssistant.Portable.Tests`) | Shared Cases | Distinct Automated Cases | Explanation |
|---|---:|---:|---:|---:|---|
| Sprint 3 Pre-Migration Baseline (`73bc547`) | **187** | **98** | 98 | 187 | Included 26 cloud-specific Soniox HTTP/WebSocket/checkpoint cases and 2 provider-independent cases inadvertently removed during initial migration |
| Codex Initial Migration Run (`migration` TRX) | 159 | 98 | 98 | 159 | `187 - 28 = 159` retained baseline cases |
| Codex Interruption Point (`expanded` TRX) | 183 | 98 | 98 | 183 | `159` retained + `24` new local transcription/migration/attribution executions (`21` in `LocalTranscriptionTests`, `3` in `MeetingPipelineTests`) |
| **Sprint 3.1 Final Recovery Suite (`final` TRX)** | **192** | **99** | **99** | **192** | `183 + 9 = 192` Windows and `98 + 1 = 99` portable executions: restored 2 provider-independent regressions (subword joining + dual-track cached retry) and added 7 targeted runtime/audio/migration/portable-attribution executions, plus expanded STA UI assertions inside `PresentationIntegrationTests` |

All **26 removed tests** (`SonioxRealtime_*` [2], `LiveTranscriptionTests` [3], `LiveStopDrainsFinalCaptions...` [1], Soniox remote job/upload/poll/delete cases in `MeetingPipelineTests` [7], and `SonioxProviderTests` [13]) tested deleted Soniox cloud protocols and have no active production counterpart. Zero provider-independent regressions were lost.

### 2. Executed Verification Summary

| Test / Group | Scenario | Expected Result | Actual Result | Status |
|---|---|---|---|---|
| `LocalTranscriptionTests` (23 cases) | Missing model (`0` HTTP), explicit download + reuse (`1` HTTP), incomplete/corrupt rejection, free-space check (`0` HTTP), cancel + guard release, confirmed delete + path traversal, multilingual catalog (`small` default), GPU block (6 modes), silent audio (`tr`/`en`/`auto`, `0` HTTP), empty/corrupt/odd-PCM/missing audio, stereo 44.1 kHz WAV & 16 kHz `.pcm` resampling + immediate file deletion, ThreadPool offload + localized `Local.RuntimeFailure` (`tr`/`en`/`auto`) + invalid language rejection, DPAPI `SonioxApiKey` purge preserving `OpenAiApiKey`, legacy `settings.json` + `Local.*` relocalization | Deterministic pass with mocked/denied HTTP | 23 / 23 passed | PASS (Unit / Integration) |
| `MeetingPipelineTests` (18 cases) | Canonical `AsyncRefined` replacement, filler/empty handling, manual speaker exclusion before OpenAI, local PCM crash recovery, QPC alignment, legacy SQLite column migration, Media Foundation WAV->M4A encode, `FR-069` explicit OpenAI guard, local-only startup recovery, corrupt media block, 10-way concurrency & cancel guard release, integrated `OpenAiGpt54MiniProvider` budget/malformed/timeout failure preservation, local `CancelMeeting` + retry, dual-channel `stt_track_results` retry reuse, incomplete & completed legacy Soniox meeting migration, manual speaker attribution | All local & OpenAI boundaries honored; `0` unauthorized calls | 18 / 18 passed | PASS (Native SQLite + Pipeline) |
| `TranscriptReviewTests` (11 shared cases) | Multilingual TR/EN/mixed deterministic token ordering, overlap/unknown speaker review flags, rename/exclude/restore/merge/reopen staleness, 4 invalid-merge rejections, cancelled merge, comprehensive manual per-segment speaker attribution (invalid inputs, new speaker, `<= 5s` sample clamp, existing speaker reuse, report staleness, restart persistence) | Identical pass in `net10.0` portable and `net10.0-windows` native suites | 11 / 11 passed in both assemblies | PASS (Shared SQLite) |
| `CoreEngineTests` (6 cases) | Short-speaker/filler/objection rules, subword concatenation without extra spaces, `ReportValidator` exact quotes & weekday conflict check, `CrashSafePcmWriter` silence gap & WAV wrap, WAL recovery & legacy segment translation, bilingual Markdown export | All core invariants preserved | 6 / 6 passed | PASS (Native Unit / SQLite) |
| `PresentationIntegrationTests` (1 comprehensive STA workflow) | Offscreen `MainWindow`, `SettingsWindow` (including OpenAI key save & blank-preserve), `ConfirmationDialog`; 6-page navigation; active-capture navigation & `tr-TR`/`en-US` live switch; speaker filter, rename, exclude/restore; manual per-segment speaker attribution (`Selin`), blank-name warning, `IsReportStale == true`, retained report; 4 window sizes & 3 scales (`39` PNGs); `0` WPF binding errors; `0` provider calls | Zero binding errors, zero external calls | Passed (`39` PNGs in `artifacts/sprint-3.1/ui/`) | PASS (Offscreen WPF STA) |
| `RecordingLifecycleTests` (17), `PlaybackTests` (4), `BrandingIntegrationTests` (3), `AiProviderTests` (24), `AiOptimizationTests` (68 shared), `PortableBehaviorTests` (10 shared), `AudioIntegrityTests` (10 shared) | Capture races/process watch, silent playback bounds/cleanup, SVG/PNG/7-frame PE icon & 378-key XAML/C# reference check, OpenAI strict schema/HTTP errors/token budgets, RIFF/PCM integrity | Zero regressions | All passed (`192` native / `99` portable total) | PASS |
| `InferenceAcceptance` — English (`inference-cpu.json`, `inference-final.json`) | Real `Whisper.net` `1.9.1` CPU (`2` threads) on `ggml-base.bin` + public-domain `jfk.wav` (`11.0s`, `en`) | Exact JFK sentence, `0` HTTP & `0` `.NET System.Net` starts | Matched reference wording (`3.92s` / `4.76s`, RTF `0.36` / `0.43`) | PASS (Real Native CPU Inference) |
| `InferenceAcceptance` — Turkish (`inference-turkish.json`, `inference-turkish-auto.json`) | Real `Whisper.net` `1.9.1` CPU (`2` threads) on `ggml-base.bin` + CC0 `tr-tesekkur-ederim-riff.wav` (`1.33s`, `tr` & `auto`) | Recognize `"Teşekkür ederim."`, detect `tr` in `auto`, `0` network starts | Recognized `" Teşekkür ederim."` (`0..1280 ms`, `Language = "tr"` in both `tr` [`3.33s`] and `auto` [`6.17s`]) | PASS (Bounded Short-Phrase Real CPU Inference) |
| Docker Linux container execution | `docker compose build/run portable-tests` | Requires active `dockerDesktopLinuxEngine` | `compose config` exit `0`; `docker version` server exit `1` (pipe absent) | **BLOCKED** (`B06`) |
| Physical hardware & live paid OpenAI acceptance | Real WASAPI mic/loopback, audible output, authorized live OpenAI | Dedicated manual session | Not executed per safety & zero-paid-API rules | **PENDING** (`B02`, `B03`) |

---

## H. External API and Local Resource Usage

### 1. External Network & API Accounting

- **Actual Soniox API requests:** **`0`** (Codex session: `0`; Recovery session: `0`).
- **Actual OpenAI API requests:** **`0`** (Codex session: `0`; Recovery session: `0`).
- **Model & Public Fixture Downloads:**
  - *Codex session (historical, reused without redownload):* Downloaded `ggml-base.bin` (`147,951,465` bytes, `artifacts/sprint-3.1/model-download.log` at `2026-12-05T20:34:51`) from `huggingface.co/ggerganov/whisper.cpp` and `jfk.wav` (`352,078` bytes, `artifacts/sprint-3.1/fixture-download.log` at `2026-12-05T20:34:53`).
  - *Explanation of apparent repeated model-download commands in Codex session:* Only one `model-download.log` and one `.tmp/models/ggml-base.bin` exist in repository artifacts (`%LOCALAPPDATA%\MeetingAssistant\models` was never created). `model-download.log` shows PowerShell 5.1 wrapping `curl.exe`'s `stderr` progress meter as `NativeCommandError` (`RemoteException`), which causes PowerShell scripts running under `$ErrorActionPreference = 'Stop'` or short CLI command timeouts during a ~45-second `141 MiB` transfer to abort and retry; however, because earlier failed attempts were not written to separate log files in `artifacts/sprint-3.1/`, the exact pre-`20:34:51` command invocations cannot be established beyond that observable PowerShell `stderr` behavior.
  - *Recovery session:* **`0` model downloads** (reused verified `.tmp/models/ggml-base.bin`). Downloaded one `CC0 1.0` Turkish speech WAV (`File:LL-Q256 (tur)-Veravi95-teşekkür ederim.wav`, `127,788` bytes) plus MediaWiki JSON metadata from `commons.wikimedia.org` / `upload.wikimedia.org` (`HTTP 429` occurred once under bare `Invoke-WebRequest` User-Agent before succeeding cleanly with a Wikimedia-compliant User-Agent string).

### 2. Measured Local CPU Inference Resource Consumption

Host: **`AMD Ryzen 7 5700U with Radeon Graphics`** (`8` physical cores / `16` logical processors, `x64`, Windows `10.0.19045.0`), `Whisper.net.Runtime` `1.9.1` (`RuntimeLibrary.Cpu`), `LocalThreads = 2`, `ggml-base.bin` (`147,951,465` bytes, SHA-256 `60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe`):

| Session | Artifact | Fixture & Duration | Lang | Wall Time | RTF | Peak Working Set | Network Verification Scope |
|---|---|---|---:|---:|---:|---:|---|
| Codex | `artifacts/sprint-3.1/inference-cpu.json` | `jfk.wav` (`11.00 s`, 16 kHz mono) | `en` | `3.92 s` | `0.36` | `395,476,992` B (`377.2 MiB`) | `DenyNetwork` `HttpMessageHandler` (`0` calls) |
| Codex | `artifacts/sprint-3.1/inference-final.json` | `jfk.wav` (`11.00 s`, 16 kHz mono) | `en` | `4.76 s` | `0.43` | `394,989,568` B (`376.7 MiB`) | `DenyNetwork` (`0`) + `.NET` `System.Net.Http`/`Sockets`/`NameResolution` `EventListener` (`0` starts) |
| Recovery | `artifacts/sprint-3.1/inference-turkish.json` | `tr-tesekkur-ederim-riff.wav` (`1.33 s`, 48->16 kHz mono) | `tr` | `3.33 s` | `2.50`* | `393,887,744` B (`375.6 MiB`) | `DenyNetwork` (`0`) + `.NET System.Net` `EventListener` (`0` starts) |
| Recovery | `artifacts/sprint-3.1/inference-turkish-auto.json` | `tr-tesekkur-ederim-riff.wav` (`1.33 s`, 48->16 kHz mono) | `auto` | `6.17 s` | `4.64`* | `392,331,264` B (`374.2 MiB`) | `DenyNetwork` (`0`) + `.NET System.Net` `EventListener` (`0` starts) |

*\*On a `1.33 s` clip, wall time is dominated by cold native model loading plus Whisper's fixed 30-second log-Mel encoder window (and a second language-identification pass when `lang = auto`). Local inference incurs zero API charges but consumes local storage (`148 MB`–`1.53 GB` per model), RAM (`~377 MiB` for `base`), CPU time, and battery/electricity.*

---

## I. Security and Data Integrity

- **DPAPI Credential Security & Migration:** `DpapiSecretStore` encrypts `ApiSecrets(OpenAiApiKey)` with `ProtectedData.Protect(..., DataProtectionScope.CurrentUser)`, writes atomically via `secrets.dpapi.tmp`, and zeroes plaintext byte arrays in `finally` (`CryptographicOperations.ZeroMemory`). Legacy `secrets.dpapi` payloads containing `"SonioxApiKey"` are rewritten without reading or logging the obsolete secret value. Production `%LOCALAPPDATA%\MeetingAssistant\meetings.db` and user secrets were never touched during testing.
- **Audio Privacy & Offline Scope:** Raw meeting audio is never uploaded to any external service. `InferenceAcceptance` verified both zero injected `HttpClient` calls and zero `.NET` `System.Net` socket/DNS/HTTP EventSource events during real inference; full OS-level network-adapter disconnection remains a manual Sprint 6 check because native C++ `whisper.dll` lies outside managed `EventSource` tracing (though `whisper.cpp` has no networking stack).
- **Model Integrity:** `LocalModelManager` pins immutable Hugging Face revision `5359861c739e955e79d9a303bcbc70fb988958b1` over HTTPS, validates exact byte length and SHA-256 before moving `.download` into place and before loading native weights, and prevents directory traversal in `PathFor`.
- **Legacy Meeting, Transcript & Report Integrity:** Completed Soniox-era meetings (`SttProvider = "soniox_v6"`, `TranscriptSource = AsyncRefined`) retain their audio, segment IDs, speakers, `ExternalJobsJson`, and saved reports with zero retranscription. Manual speaker attribution, speaker rename, merge, and exclusion preserve original spoken text, segment IDs, timestamps, and stored reports while updating `IsReportStale`.
- **Workspace Boundary Compliance:** All temporary build/test files, fixtures, models, and outputs stayed inside `C:\Users\Admin\Desktop\meeting-assistant` (`.tmp/` and `artifacts/sprint-3.1/`). No external Desktop folders, sibling repositories, or new worktrees were created, and the three missing external worktree registrations were preserved untouched.

---

## J. Build and Delivery Evidence

All commands were executed from `C:\Users\Admin\Desktop\meeting-assistant` with `TEMP`/`TMP` redirected to `.tmp\test-temp` and `.NET SDK 10.0.404` (`%LOCALAPPDATA%\MeetingAssistant\dotnet\dotnet.exe`):

| Command | Exit Code | Actual Result & Artifact Path |
|---|---:|---|
| `dotnet build MeetingAssistant.sln -c Release` | `0` | **`0` warnings, `0` errors** (`artifacts/sprint-3.1/final-build.log`) |
| `dotnet test MeetingAssistant.sln -c Release --no-build --logger "trx;LogFilePrefix=final" --results-directory artifacts/sprint-3.1/final-tests` (with `MEETING_ASSISTANT_UI_ARTIFACTS=artifacts/sprint-3.1/ui`) | `0` | **`192` native Windows passed, `99` portable passed, `0` failed, `0` skipped**; `39` offscreen UI PNGs (`artifacts/sprint-3.1/final-test.log`, `final_net10.0_20261205222616.trx`, `final_net10.0_20261205222633.trx`) |
| `dotnet restore src/MeetingAssistant.Portable.Tests/MeetingAssistant.Portable.Tests.csproj --locked-mode` | `0` | Locked restore succeeded (`artifacts/sprint-3.1/portable-restore.log`) |
| `dotnet test src/MeetingAssistant.Portable.Tests/MeetingAssistant.Portable.Tests.csproj -c Release --no-restore --logger "trx;LogFilePrefix=portable-locked" --results-directory artifacts/sprint-3.1/final-tests` | `0` | **`99` passed, `0` failed, `0` skipped** (`artifacts/sprint-3.1/portable-test.log`, `portable-locked_net10.0_20261205222645.trx`) |
| `dotnet publish src/MeetingAssistant.Wpf/MeetingAssistant.Wpf.csproj -c Release --no-restore --self-contained false -o artifacts/sprint-3.1/publish` | `0` | Framework-dependent `win-x64` output published (`artifacts/sprint-3.1/publish.log`); build & publish `MeetingAssistant.Wpf.exe` SHA-256 match |
| `docker version` | `1` | Client `29.1.3` present; `dockerDesktopLinuxEngine` named pipe unavailable (`artifacts/sprint-3.1/docker-version-final.log`) |
| `docker compose -p meeting-assistant-dev config --quiet` | `0` | Compose configuration valid (`artifacts/sprint-3.1/docker-compose-final.log`) |
| `git diff --check` | `0` | **Zero whitespace or patch formatting errors** after removing trailing whitespace in `JobOrchestrator.cs` (`artifacts/sprint-3.1/diff-check.log`) |

### Published Native Runtime Verification (`artifacts/sprint-3.1/publish/`)

- **Bundled Whisper CPU native binaries (`runtimes/win-x64/`):** `whisper.dll` (`484,864` B), `ggml-cpu-whisper.dll` (`782,848` B), `ggml-base-whisper.dll` (`636,928` B), `ggml-whisper.dll` (`67,072` B). Unused `win-x86` and `win-arm64` Whisper folders are absent (`Directory.Build.targets`).
- **Config cleanliness:** `MeetingAssistant.Wpf.deps.json` and `MeetingAssistant.Wpf.runtimeconfig.json` contain **`0` matches** for `soniox` or `vulkan`.
- **Native PE import prerequisites:** `ggml-cpu-whisper.dll` and `ggml-base-whisper.dll` import `VCOMP140.DLL`, `MSVCP140.dll`, `VCRUNTIME140.dll` / `VCRUNTIME140_1.dll`, and Windows Universal CRT (`api-ms-win-crt-*.dll`), requiring **Microsoft Visual C++ 2015–2022 Redistributable (`x64`)** alongside **.NET 10 Windows Desktop Runtime (`x64`)** on target machines.

---

## K. Limitations and Blockers

| Limitation | Severity | Cause | Impact | Next Action | Release Blocking |
|---|---|---|---|---|---|
| **Automatic speaker diarization not implemented** (`B05`) | High | `Whisper.NET` has no diarization; `Sherpa-ONNX` integration requires native `onnxruntime.dll` `1.19.2` coexistence & model license verification outside Sprint 3.1 recovery scope | Single-track multi-speaker audio produces `speaker_unknown`; users must assign segments manually | Prototype & integrate verified local C# diarization in Sprint 3.2 while retaining manual attribution fallback | **Yes** (for `FR-027` MUST gate) |
| **GPU acceleration blocked** (`B04`) | Low / Medium | `Whisper.net.Runtime.Vulkan` `1.9.1` crashed isolated test process with `0xC0000005` on host Radeon iGPU | All local inference runs on CPU (`1..4` threads); longer recordings take proportionally more CPU time | Keep CPU as permanent safe baseline; evaluate GPU only via isolated child-process probe in Sprint 3.2+ | **No** (CPU baseline satisfies architecture) |
| **Turkish & `small`-model inference tested only on short `base` clip** | High | Avoided unnecessary `487.6 MB` `ggml-small.bin` download and CPU stress on active user PC | Short `CC0` Turkish clip (`1.33 s`) proves pipeline/encoding/detection, **not** conversational Turkish/mixed accuracy or `small` RTF | Run multi-minute consented TR/EN/mixed evaluation with `ggml-small.bin` in Sprint 3.2 | **Yes** |
| **Representative long-meeting performance & memory unmeasured** | High | Only `1.33 s` and `11.0 s` `base` clips measured (`NFR-003`, `NFR-004`, `NFR-036`) | Behavior on 60-minute dual-track meetings and 1,000-meeting history unverified | Execute reference-PC 60-minute & 1,000-meeting benchmarks in Sprint 3.2 / Sprint 6 | **Yes** |
| **Offline verification is managed-process level, not OS-disconnected** | Medium | System-wide network adapters/firewall were not altered on active user PC (`B03`) | Zero `.NET` HTTP/socket/DNS starts proven, but full physical offline desktop session not yet run | Execute end-to-end airplane-mode / disconnected-NIC manual test in Sprint 6 | **Yes** |
| **Physical WASAPI recording & process-loopback isolation unverified** | High | Active-PC microphone/audio capture prohibition (`B03`) + host Windows 10 `19045` is below build `20348` process-loopback threshold | Real mic, isolated app capture (Windows 11 `20348+`), and dual-channel drift unverified | Execute hardware capture matrix on consented Windows 11 `20348+` and fallback Windows 10 hosts in Sprint 6 | **Yes** |
| **Audible playback, seek & speaker-sample output unverified** | High | Silent `IWavePlayer` test double used per active-PC rules (`B03`) | Physical WasapiOut latency, channel routing, and device-loss recovery unverified | Execute audible playback & evidence-seek checklist in Sprint 6 | **Yes** |
| **Authorized live OpenAI analysis & persistent usage/cache identity open** | High | Zero-paid-API rule (`B02`) and deferred Sprint 4B scope | Live `gpt-5.4-mini` schema behavior, semantic grounding quality, and persistent token telemetry unverified | Complete Sprint 4B integration and run bounded authorized OpenAI evaluation in Sprint 4B / Sprint 6 | **Yes** |
| **Docker Linux container execution blocked** (`B06`) | Medium | `dockerDesktopLinuxEngine` named pipe absent; Docker Desktop not restarted (`B03`) | `MeetingAssistant.Portable.Tests` (99) verified on Windows `.NET 10` host, not inside Linux container | Run `docker compose build/run portable-tests` when Linux engine is already active | **Yes** (for Docker runtime gate) |
| **Clean-machine Windows `x64` distribution unverified** | High | Published output tested only on development host (`NFR-021`, `NFR-038`) | Missing VC++ OpenMP (`VCOMP140.DLL`), `.NET 10 Desktop Runtime`, Media Foundation codecs, or older non-AVX2 CPUs could block startup/inference on clean PCs | Test `artifacts/sprint-3.1/publish` on clean Windows 10/11 `x64` VMs and document installer/prerequisite checks in Sprint 6 | **Yes** |

---

## L. Manual Acceptance Checklist

Do **not** run hardware capture, audible output, or paid OpenAI steps automatically on an active workstation. Execute these steps during a dedicated user-authorized acceptance session:

| # | Area | Reproducible User Steps | Expected Outcome | Cost / Hardware Note |
|---:|---|---|---|---|
| 1 | **Application startup** | Launch `artifacts/sprint-3.1/publish/MeetingAssistant.Wpf.exe` with no `secrets.dpapi` or environment keys; attempt a second launch while open | Single window opens with original brand icon, empty/existing dashboard, `OpenAI: missing` badge, `0` network calls; second instance exits cleanly | Free / Local |
| 2 | **Model selection & installation** | Open **Settings -> Edit settings -> Transcription**; verify `small` selected (`Not installed`); select `base` or `small`, click **Download model**, test **Cancel** mid-download, then complete download; test **Delete model** -> Cancel -> Confirm | Progress bar advances `0..100%`; Cancel removes `.download`; completed install shows `Installed (verified before inference)` and storage MB; Delete requires confirmation | Free HTTPS download from Hugging Face (`148 MB` `base` / `488 MB` `small`) |
| 3 | **CPU transcription** | Import a short spoken `.wav`/`.m4a` with `Automatic` or `CPU` device selected | Status progresses through `Preparing audio tracks` -> `Loading local model…` -> `Transcribing locally with CPU…` -> `TranscriptReady`; segments & timestamps appear | Free / Local CPU |
| 4 | **Offline transcription** | After model installation, disconnect Wi-Fi/Ethernet (airplane mode), import a second audio file, and click **Transcribe locally / retry** | Transcription completes identically with zero network errors; clicking **Analysis / report** while offline fails gracefully and retains transcript | Free / Disconnected PC |
| 5 | **Turkish audio** | With language set to `Türkçe` (and repeat with `Automatic`), import a consented multi-sentence Turkish recording | Turkish words and diacritics (`ğ, ü, ş, ı, ö, ç, İ`) are preserved accurately with ordered timestamps and `tr` language tag | Free / Local CPU |
| 6 | **English audio** | With language set to `English` (and repeat with `Automatic`), import a consented English recording | English speech and timestamps are preserved accurately with `en` language tag | Free / Local CPU |
| 7 | **Microphone recording** | On **New meeting**, choose **Microphone only**, enter title, start capture, speak timed phrases for 30s, observe VU meter, click **Finish meeting** | Local VU meter responds; `.pcm`/`.meta.json`/`.m4a` save cleanly; local transcription queues automatically | Hardware microphone |
| 8 | **Application audio recording** | On Windows 11 (`20348+`), choose **Application audio**, select a consenting app playing speech, record 30s, stop (on Windows 10 `<20348`, verify fallback warning) | Target app audio is captured (or fallback warning shown before capture); no silent substitution of another process | Loopback audio |
| 9 | **Combined recording** | Choose **Application + microphone**, record distinct local and remote phrases, stop | Separate `RemoteLoopback` and `LocalMic` tracks transcribe locally and merge chronologically into `playback.m4a` | Mic + Loopback |
| 10 | **Transcript review** | Search transcript text, filter by speaker dropdown, click **All speakers**, toggle filler and excluded-speech checkboxes | View filters locally with zero external calls; source text and segment IDs remain unchanged | Free / Local |
| 11 | **Manual speaker attribution** | In **Transcript** tab, type a new participant name (or pick an existing speaker from the companion dropdown) and click **Assign speaker** on specific segments; reassign a segment to correct a mistake | New/existing speaker updates on assigned segments; original spoken text, segment IDs, timestamps, and exclusions stay intact; any existing report shows stale warning | Free / Local |
| 12 | **Speaker editing** | In **Speakers** tab, rename a speaker, exclude and restore a speaker, test **Merge** -> **Cancel** and **Merge** -> **Confirm**, and verify self-merge rejection | Cancel mutates nothing; Confirm merges segments into target preserving segment IDs; Exclude omits speaker from future AI payload without deleting text | Free / Local |
| 13 | **Evidence navigation** | Open a meeting with a saved report, click a source quote in **AI Report** or **Evidence** tab | Switches to **Transcript** tab, scrolls `TranscriptList` to the cited segment ID, and starts bounded segment playback | Audible output |
| 14 | **Playback** | Click segment timestamps, speaker **Sample** button, **Play/Pause**, **Stop**, and drag seek slider | Audio is audible at expected timestamp (`<= 500 ms` tolerance), speaker sample stops at its `<= 5s` bound, Stop resets position | Audible output |
| 15 | **Application restart** | Close and relaunch the app after manual speaker attributions, renames, exclusions, and UI language switch (`tr-TR` <-> `en-US`) | All meetings, speaker assignments, exclusions, reports, stale state, and selected UI language persist; startup triggers zero external calls | Free / Local |
| 16 | **Legacy meeting access** | Open a copy of a historical Soniox-era `meetings.db` containing completed and interrupted meetings plus legacy `secrets.dpapi` | Completed legacy transcripts/speakers/reports open without retranscription; interrupted legacy meeting resets to `Recorded` for explicit local retry; `OpenAiApiKey` survives while `SonioxApiKey` is purged | Free / Isolated DB copy |
| 17 | **Explicit OpenAI analysis** | Configure a valid OpenAI API key in **Settings**, open a reviewed `TranscriptReady` meeting, and click **Analysis / report** once; click again without editing transcript | **PAID API CALL** on first click: one structured bilingual report is saved and validated; second click reuses cached report with `0` additional OpenAI calls | **PAID: OpenAI API tokens** |

---

## M. Final Verdict

| Assessment Area | Verdict | Evidence-Based Justification |
|---|---|---|
| 1. Soniox removal | **GO** | `SonioxAsyncV6Provider`, `SonioxRealtimeV6Client`, `IRealtimeTranslationProvider`, `LiveSessionCoordinator`, `SonioxKeyBox`, `SONIOX_API_KEY`, and Soniox catalog strings are completely removed; `deps.json` has `0` Soniox references; intentional compatibility remnants are documented. |
| 2. Local transcription implementation | **GO** | `WhisperLocalProvider` (`Whisper.net` `1.9.1`), 16 kHz resampling, deterministic `.pcm` disposal, thread clamping (`1..4`), local cancellation, and per-track cache reuse pass all unit/pipeline tests. |
| 3. Actual CPU inference | **CONDITIONAL GO** | Verified on host `AMD Ryzen 7 5700U` (`2` threads) with `ggml-base.bin` on real English (`11s`, RTF `0.36`–`0.43`) and short Turkish (`1.33s`) audio; default `small` model and 60-minute benchmarks remain Sprint 3.2/S6 gates. |
| 4. Turkish transcription acceptance | **CONDITIONAL GO** | Short `CC0` Turkish fixture (`" Teşekkür ederim."`) passed real CPU inference in both `tr` and `auto` modes with intact UTF-8 diacritics; multi-speaker/long conversational Turkish accuracy remains Sprint 3.2 scope. |
| 5. Offline acceptance | **CONDITIONAL GO** | `0` HTTP handler requests and `0` `.NET System.Net` socket/DNS/HTTP starts verified in isolated real inference runs; physical OS-disconnected desktop walkthrough remains Sprint 6 scope. |
| 6. Manual speaker attribution | **GO** (Automated) / **CONDITIONAL GO** (Desktop UX) | Transactional `AssignSegmentSpeakerAsync`, existing/new speaker handling, preserved text/IDs/timestamps/exclusions/reports, staleness update, and virtualized WPF layout verified across portable, native, and offscreen STA tests; interactive click review pending S6. |
| 7. Automatic speaker diarization | **NO-GO** | **NOT IMPLEMENTED** in Sprint 3.1 (`FR-027`); `Sherpa-ONNX` feasibility and `onnxruntime.dll` coexistence documented for Sprint 3.2; manual attribution fallback active. |
| 8. GPU acceleration | **NO-GO** | **BLOCKED** (`B04`): `Whisper.net.Runtime.Vulkan` `1.9.1` caused native `0xC0000005` crash on host Radeon iGPU and is safely disabled/removed in favor of CPU. |
| 9. Regression readiness | **GO** | **192 native Windows** and **99 portable** tests pass in Release (`0` failed, `0` skipped), `0` compiler warnings, `378`-key `tr-TR`/`en-US` parity, `git diff --check` exit `0`. |
| 10. Hardware acceptance | **NO-GO** | Physical WASAPI microphone, process loopback, and audible playback were not executed under active-computer safety rules (`B03`). |
| 11. OpenAI acceptance | **CONDITIONAL GO** (Infrastructure) / **NO-GO** (Live Paid Gate) | Sprint 4A budgets/validation, `FR-069` explicit guard, and repaired `SettingsWindow` DPAPI key persistence pass mocked tests; `0` live paid OpenAI calls executed (`B02`) and Sprint 4B telemetry/policy cache remains open. |
| 12. Docker readiness | **CONDITIONAL GO** | `Dockerfile`, `compose.yaml` (`SONIOX_API_KEY` removed), `.dockerignore` model exclusions, and locked host portable run (`99` passed) verified; actual Linux container execution is **BLOCKED** by unavailable `dockerDesktopLinuxEngine` (`B06`). |
| 13. Clean-machine distribution | **NO-GO** | Framework-dependent `win-x64` publish and native DLL layout verified locally, but clean-OS `.NET 10 Desktop Runtime` + VC++ OpenMP (`VCOMP140.DLL`) + codec verification (`NFR-021`) has not been executed. |
| 14. Production readiness | **NO-GO** | Release-blocking verification gates remain open (automatic diarization `FR-027`, long/conversational benchmarks, hardware capture/playback, disconnected-OS check, live OpenAI evaluation, clean-machine test). |
| 15. Sprint 3.2 readiness | **GO** | Clean local-first CPU baseline, model manager, post-processor, and manual speaker attribution foundation are verified and ready for local diarization prototyping and `small`-model/long-audio benchmarking. |
| 16. Sprint 4B readiness | **GO** | Canonical local transcript IDs, `IsReportStale` fingerprinting, DPAPI OpenAI secret store, and Sprint 4A `Analysis` primitives are stable and ready for persistent policy/usage integration. |

---

## N. Recommended Next Work

Do **not** begin these sprints without user review of the current Sprint 3.1 working tree:

1. **Sprint 3.2 — Automatic Local Speaker Diarization & Transcription Quality Benchmarks** *(Depends on: Sprint 3.1 local STT & `LocalModelManager`)*:
   - Prototype `Sherpa-ONNX` (`OfflineSpeakerDiarization`) in an isolated harness to verify `onnxruntime.dll` ABI compatibility alongside `Microsoft.ML.OnnxRuntime` `1.19.2` and audit redistribution licenses for segmentation + speaker-embedding ONNX models.
   - Integrate verified diarization intervals into `TranscriptPostProcessor` while keeping manual per-segment speaker attribution (`FR-086`) as an override/fallback.
   - Benchmark `ggml-small.bin` (default) on consented multi-minute Turkish, English, and mixed TR/EN audio, plus a 30–60 minute CPU/memory/RTF profile.
2. **Sprint 4B — AI Application Integration** *(Depends on: Sprint 3.1 canonical local transcript & repaired OpenAI secret persistence; independent of Sprint 3.2 diarization internals)*:
   - Persist full analysis cache identity (model + prompt + schema + preprocessing versions) and returned OpenAI token usage (`input`/`output`/`total`) in SQLite.
   - Expose configurable token-budget settings and model selection validation in `SettingsWindow`.
3. **Sprint 5 — Reporting, History, Export & Settings Edge Cases** *(Depends on: Sprint 4B report metadata)*:
   - Add automated `ReportExporter.BuildJson` schema/round-trip tests, multi-status/date-sort `HistoryView` tests (`FR-010`, `FR-011`, `FR-056`), and denied-write / corrupt-settings / canary-redaction security tests.
4. **Sprint 6 — Hardware, Offline, Live OpenAI, Docker Runtime & Clean-Machine Delivery** *(Depends on: Sprints 3.2, 4B, and 5 + dedicated test session)*:
   - Execute physical WASAPI mic/process-loopback/dual recording (on Windows 11 `20348+` and fallback Windows 10), audible playback/seek, physical airplane-mode offline workflow, bounded authorized live OpenAI evaluation, Linux Docker container run when engine is active, clean-VM Windows `x64` prerequisite/launcher verification (`VCOMP140.DLL` / `.NET 10`), accessibility/DPI review, and final academic demonstration ahead of the conditional **18 December 2026** target.
