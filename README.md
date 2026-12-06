<p align="center">
  <img src="src/MeetingAssistant.Wpf/Assets/Branding/app-icon-128.png" alt="Meeting Assistant Logo" width="96" height="96" />
</p>

<h1 align="center">Meeting Assistant</h1>

<p align="center">
  <strong>Local-first Windows desktop assistant for meeting recording, offline Whisper transcription, local speaker diarization, and explicit bilingual AI reporting.</strong>
</p>

<p align="center">
  <a href="README.md">English</a> · <a href="README.tr.md">Türkçe</a>
</p>

<p align="center">
  <img src="https://img.shields.io/badge/.NET-10.0%20WPF%20(win--x64)-512BD4" alt=".NET 10 WPF" />
  <img src="https://img.shields.io/badge/Transcription-Whisper.NET%201.9.1%20(CPU)-0F766E" alt="Whisper.NET" />
  <img src="https://img.shields.io/badge/Diarization-Sherpa--ONNX%202.0.3%20(CPU)-1D4ED8" alt="Sherpa-ONNX" />
  <img src="https://img.shields.io/badge/Storage-SQLite%20%2B%20DPAPI-334155" alt="SQLite + DPAPI" />
  <img src="https://img.shields.io/badge/Localization-tr--TR%20%7C%20en--US%20(397%20keys)-0369A1" alt="Localization" />
</p>

---

## Overview

**Meeting Assistant** is a privacy-first native Windows desktop application built with **.NET 10** and **WPF**. Audio capture, speech-to-text transcription, and anonymous speaker diarization run **100% locally on CPU** with zero cloud audio uploads. Structured bilingual meeting reports (Turkish & English) are generated **only on explicit user request** via OpenAI with persistent SQLite caching and transparent token/cost accounting.

## Key Features

- **Crash-Safe Dual-Channel Audio Capture:** WASAPI microphone, per-application process loopback, and dual-channel recording with PCM crash recovery and AAC/M4A encoding.
- **Offline Local Transcription (`Whisper.NET 1.9.1`):** CPU-only multilingual transcription (`Base` / `Small` / `Medium` GGML models) with explicit user-initiated downloads, SHA-256 verification, and zero auto-downloads at startup.
- **Offline Local Speaker Diarization (`Sherpa-ONNX 2.0.3`):** Automatic anonymous per-meeting speaker separation (`pyannote-segmentation-3-0` + `3D-Speaker ERes2Net`, ~28 MB total) with deterministic maximum-overlap timestamp alignment (`SpeakerDiarizationAligner`) and graceful fallback to manual attribution.
- **Transcript & Speaker Review:** Manual speaker renaming, merging, filtering, per-segment speaker assignment, segment exclusion, playback navigation, and stale-report detection.
- **Explicit Bilingual AI Reporting & Persistent Cache:** Single-request strict JSON-schema bilingual reports (`tr` & `en`), SHA-256 `AnalysisIdentity` SQLite report caching across restarts, configurable model & token budgets, persistent `analysis_attempts` usage ledger (input, cached input, output, and reasoning tokens), and historical pricing snapshots.
- **Meeting History & Safe Deletion:** Parameterized SQLite search (title, transcript, speaker names), status/type filtering, ASC/DESC date sorting, inline title renaming, and confirmed deletion with path-traversal and filesystem reparse-point protection.
- **Offline Export (`Markdown` & `meeting-export-v1` JSON):** UTF-8 exports preserving Turkish characters, speaker attribution, timestamps, structured reports, and analysis metadata with zero secrets.
- **Bilingual UI:** Full Turkish (`tr-TR`) and English (`en-US`) interface parity (**397 / 397** matching keys).

## Screenshots

<p align="center">
  <img src="docs/screenshots/home-view.png" alt="Meeting Assistant Home View" width="48%" />
  <img src="docs/screenshots/history-view.png" alt="Meeting Assistant History View" width="48%" />
</p>

## Architecture & Data Flow

```mermaid
flowchart LR
    A[WASAPI Mic / App Loopback / Import] --> B[Crash-Safe PCM & M4A]
    B --> C[Whisper.NET CPU Transcription]
    B --> D[Sherpa-ONNX CPU Diarization]
    C --> E[SpeakerDiarizationAligner]
    D --> E
    E --> F[TranscriptPostProcessor]
    F --> G[(Canonical SQLite DB)]
    G --> H[WPF Review, History & Playback]
    G --> I[Markdown & JSON Export]
    G -- Explicit User Request --> J{AnalysisIdentity Cache Hit?}
    J -- Yes --> H
    J -- No --> K[OpenAI Structured Analysis]
    K --> L[(meeting_reports + analysis_attempts)]
    L --> H
```

## Technology Stack

| Layer | Technology |
| --- | --- |
| UI Framework | .NET 10 (`net10.0-windows`), WPF, CommunityToolkit.Mvvm |
| Local Transcription | `Whisper.net` 1.9.1 + `Whisper.net.Runtime` 1.9.1 (CPU `win-x64`) |
| Local Diarization | `org.k2fsa.sherpa.onnx` 2.0.3 (CPU `win-x64`) |
| VAD & Audio | `Microsoft.ML.OnnxRuntime` 1.19.2 (Silero VAD), `NAudio.Wasapi` 2.2.1 |
| Persistence & Secrets | `Microsoft.Data.Sqlite` 10.0.15 (WAL), Windows DPAPI (`ProtectedData`) |
| Testing | xUnit (`MeetingAssistant.Tests` + portable `MeetingAssistant.Portable.Tests`) |

## Windows Prerequisites

- Windows 10/11 (`x64`)
- [.NET 10 SDK / Desktop Runtime](https://dotnet.microsoft.com/) (`x64`)
- Visual C++ 2015–2022 Redistributable (`x64`)

## Windows Installer & Build

### End-User Installer (`win-x64`, Zero Manual Runtime Downloads)
- Download and run **`MeetingAssistant-Setup-1.0.0-win-x64.exe`** (`72.86 MB`, Turkish & English Inno Setup 6 installer).
- Bundles the self-contained **.NET 10 Desktop Runtime (`win-x64`)** and official Microsoft-signed **Visual C++ 2015–2022 Redistributable (`x64`, `14.44.35211.0`)** — installs VC++ automatically only when missing, requiring **zero manual runtime downloads**.
- Upgrades and uninstallation preserve user data under `%LOCALAPPDATA%\MeetingAssistant` (`meetings.db`, recordings, models, DPAPI secrets).
- Local AI models (Whisper & Sherpa-ONNX) remain separate, explicit downloads inside **Settings**.
- *Note:* The installer is currently unsigned; Windows SmartScreen may prompt before first launch.

### Build from Source

```powershell
# Restore and run portable tests (locked mode, cross-platform net10.0)
dotnet restore src/MeetingAssistant.Portable.Tests/MeetingAssistant.Portable.Tests.csproj --locked-mode
dotnet test src/MeetingAssistant.Portable.Tests/MeetingAssistant.Portable.Tests.csproj -c Release --no-restore

# Build and run full Windows test suite
dotnet test src/MeetingAssistant.Tests/MeetingAssistant.Tests.csproj -c Release

# Publish Windows x64 Release (non-win-x64 native payloads automatically excluded)
dotnet publish src/MeetingAssistant.Wpf/MeetingAssistant.Wpf.csproj -c Release -r win-x64 --self-contained false -o artifacts/sprint-6e/publish

# Build Inno Setup installer
iscc installer/MeetingAssistant.iss
```

## Local Model & API Key Setup

1. **Local Whisper Models:** Open **Settings -> Transcription**, select `small` (default) or `base`, and click **Download model**. Models are downloaded on-demand with SHA-256 verification and stored under `%LOCALAPPDATA%\MeetingAssistant\models`.
2. **Local Diarization Models:** In **Settings -> Transcription**, click **Download diarization models** (~28 MB: `pyannote-segmentation-3-0.int8.onnx` + `3dspeaker_speech_eres2net_sv_en_voxceleb_16k.onnx`). If not installed, speakers remain anonymous/unknown for manual assignment.
3. **OpenAI API Key (Optional):** Open **Settings -> AI Analysis**, enter your API key, and click **Save**. Keys are encrypted per-user with Windows DPAPI (`%LOCALAPPDATA%\MeetingAssistant\secrets.dpapi`) and are never logged, exported, or sent without an explicit report request.

## AI Model Selection & Token Optimization

- **Default Model:** `gpt-6-luna` (`reasoning_effort = "none"`, standard pricing: \$0.10 / 1M input, \$0.01 / 1M cached input, \$0.50 / 1M output; configurable in Settings).
- **Token Budgets:** Configurable input limit (`64,000`), output limit (`8,000`), and context window (`80,000`) evaluated locally before any API call.
- **Persistent Caching & Usage Ledger:** Equivalent requests reuse cached SQLite reports with **0** additional API calls across restarts. Every billable attempt (including failed validation) is recorded in `analysis_attempts` with provider-reported input, cached input, output, and reasoning tokens plus reproducible pricing snapshots.

## Privacy & Local-First Design

- Raw audio, recordings, transcripts, and diarization never leave your computer.
- Zero automatic cloud uploads or background AI requests at startup.
- Exported Markdown and JSON files never contain API keys or credentials.
- Meeting deletion validates single-segment IDs, enforces recording directory boundaries, and refuses to follow filesystem reparse points/junctions.

## Project Structure

```text
src/
  MeetingAssistant.Core/           # Audio, Whisper, Sherpa-ONNX, SQLite, Analysis, Export, Localization
  MeetingAssistant.Wpf/            # WPF Views, ViewModels, Branding, Themes
  MeetingAssistant.Tests/          # Windows integration & offscreen WPF UI tests (195 tests)
  MeetingAssistant.Portable.Tests/ # Cross-platform net10.0 unit tests (111 tests, locked-mode)
tools/
  InferenceAcceptance/             # Local Whisper CPU inference harness
  DiarizationAcceptance/           # Local Sherpa-ONNX + Whisper E2E benchmark harness
docs/                              # Architecture, Requirements, Traceability & Sprint Reports
```

## Verification Results

- **Windows Test Suite (`MeetingAssistant.Tests`, Release):** **200 / 200 passed**
- **Portable Test Suite (`MeetingAssistant.Portable.Tests`, Release, `--locked-mode`):** **120 / 120 passed**
- **Mixed-Language Auto-Detection (`TR→EN`, `EN→TR`, `TR→EN→TR`):** **`WER = 0.000`** on both `Whisper Base` and `Whisper Small`
- **30-Min & 60-Min CPU Endurance (`Whisper Base` + `Sherpa-ONNX` + SQLite + Export):** 30m `RTF = 0.448x` STT / `0.160x` diarization; 60m `RTF = 0.334x` STT / `0.091x` diarization (`100%` monotonic timestamps)
- **Live OpenAI `gpt-6-luna` Acceptance (`reasoning_effort = "none"`):** Verified (`\$0.00145805` USD across 2 live attempts + `0` API calls on cross-restart cache hit)
- **Release `win-x64` Publish Size:** **28.41 MB** (`38` files, `0` non-`win-x64` native payloads, `.env` excluded)
- **NuGet Vulnerability Audit (`--vulnerable --include-transitive`):** **0 vulnerable packages**
- **Localization Parity:** **399 / 399** matching `tr-TR` / `en-US` keys

## Known Limitations

- Per-application process loopback requires **Windows 11 or Windows 10 Build 20348+**; on earlier Windows 10 builds, microphone capture and audio file import are used instead (never silently falls back to system-wide capture).
- The Windows installer is currently unsigned (SmartScreen warning expected until code-signed).
- Physical human-spoken microphone acceptance and clean-machine deployment validation remain manual release checks.

## Documentation & Sprint Reports

- [Sprint 3.1 Implementation Report](docs/SPRINT_3_1_IMPLEMENTATION_REPORT.md) (Local Whisper Migration)
- [Sprint 3.2 Implementation Report](docs/SPRINT_3_2_IMPLEMENTATION_REPORT.md) (Local Sherpa-ONNX Diarization)
- [Sprint 4B Implementation Report](docs/SPRINT_4B_IMPLEMENTATION_REPORT.md) (Persistent Analysis Cache & Usage Tracking)
- [Sprint 5 Implementation Report](docs/SPRINT_5_IMPLEMENTATION_REPORT.md) (Meeting History & Structured JSON Export)
- [Sprint 6A Technical Audit Report](docs/SPRINT_6A_TECHNICAL_AUDIT_REPORT.md)
- [Sprint 6G Full Application QA Report](docs/SPRINT_6G_FULL_APPLICATION_QA_REPORT.md)

## Third-Party Acknowledgments & Licenses

- **Whisper.NET / whisper.cpp / OpenAI Whisper:** MIT License
- **Sherpa-ONNX (`k2-fsa/sherpa-onnx`):** Apache-2.0 License
- **pyannote-segmentation-3.0 (CNRS):** MIT License
- **3D-Speaker ERes2Net (ModelScope):** Apache-2.0 License
- **Microsoft.ML.OnnxRuntime / NAudio:** MIT License
