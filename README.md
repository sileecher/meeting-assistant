# Meeting Assistant

<img src="src/MeetingAssistant.Wpf/Assets/Branding/logo-light.svg" width="72" alt="Meeting Assistant original logo">

A local-first native Windows desktop application for recording or importing meetings, transcribing speech locally on CPU with **Whisper.NET**, reviewing timestamped transcripts with local speaker management and manual per-segment speaker attribution, and generating structured Turkish/English **OpenAI** report drafts only upon explicit user authorization.

All audio capture, media import, speech-to-text inference, transcript review, speaker attribution, SQLite persistence, and Markdown/JSON/WAV exports run locally on the user's computer. Raw meeting audio is never sent to any external service. After a local Whisper model is installed in Settings, transcription works offline without any API key.

## Technology Stack

- **Desktop UI & Architecture:** C#, .NET 10 (`net10.0-windows`), WPF/XAML, MVVM (`CommunityToolkit.Mvvm`)
- **Audio & Media:** WASAPI microphone, process-isolated loopback (Windows build `20348+`, with explicit warned system-loopback fallback on older builds), Windows Media Foundation, NAudio playback
- **Local Speech-to-Text:** `Whisper.net` `1.9.1` + `Whisper.net.Runtime` `1.9.1` (`win-x64` CPU baseline; pinned multilingual `ggerganov/whisper.cpp` GGML models verified by byte size and SHA-256)
- **Speaker Management:** Local speaker rename, confirmed merge, report exclusion/restoration, speaker filtering, and transactional manual per-segment speaker attribution (automatic local diarization is planned for Sprint 3.2 and is **not** active in Sprint 3.1)
- **Local Persistence:** SQLite WAL (`Microsoft.Data.Sqlite`) and Windows CurrentUser DPAPI (`secrets.dpapi` for optional OpenAI key)
- **Explicit AI Analysis:** OpenAI `/v1/chat/completions` (`gpt-5.4-mini` default, strict JSON schema, `store=false`, Sprint 4A token-budget preflight and exact-quote grounding validation)
- **Localization & Branding:** Immediate runtime Turkish (`tr-TR`) and English (`en-US`) UI switching (378 matching keys), original vector branding, and 7-frame embedded Windows executable icon

## Prerequisites

- **Operating System:** 64-bit Windows 10 or Windows 11 (`x64`). Process-isolated application loopback requires Windows build `20348+` (Windows 11 / Server 2022+); older Windows 10 builds warn before using broader system-audio fallback.
- **Runtimes:**
  - .NET 10 SDK (`10.0.x`) for building from source, or .NET 10 Windows Desktop Runtime (`x64`) for running framework-dependent publish output.
  - **Microsoft Visual C++ 2015–2022 Redistributable (`x64`)** — required by bundled native `Whisper.net` CPU libraries (`whisper.dll`, `ggml-cpu-whisper.dll`, `ggml-base-whisper.dll`, `ggml-whisper.dll`, including OpenMP `VCOMP140.DLL` and `MSVCP140.dll`).
  - Windows Media Foundation codecs for `.m4a`/`.mp3`/`.mp4` encoding and import.
- Clean-machine distribution verification on an unconfigured Windows profile remains a Sprint 6 gate.

## Build, Test, and Run

From `C:\Users\Admin\Desktop\meeting-assistant` in PowerShell (if global `PATH` points to an older .NET SDK, prepend the installed .NET 10 SDK first):

```powershell
$env:DOTNET_ROOT_X64 = "$env:LOCALAPPDATA\MeetingAssistant\dotnet"
$env:PATH = "$env:DOTNET_ROOT_X64;$env:PATH"
dotnet --version

dotnet build MeetingAssistant.sln -c Release
dotnet test MeetingAssistant.sln -c Release
dotnet run --project src/MeetingAssistant.Wpf/MeetingAssistant.Wpf.csproj -c Release
```

`Start-MeetingAssistant.cmd` builds and launches the WPF executable when .NET 10 is discoverable on `PATH` or standard user SDK paths.

## Model Setup, Privacy, and Optional OpenAI Configuration

1. **No API Key Needed for Recording or Local Transcription:** Open the app, record or import audio, and browse stored meetings without entering any credentials.
2. **Install a Local Whisper Model (One-Time Setup):**
   - Open **Ayarlar** (Settings) -> **Ayarları düzenle** (Edit settings).
   - Under **Transkripsiyon** (Transcription), select a multilingual Whisper GGML model (`small` default, `base`, or `medium`) and click **Modeli indir** (Download model).
   - `LocalModelManager` checks free disk space (`model size + 64 MiB`), streams from the pinned `ggerganov/whisper.cpp` revision (`5359861c739e955e79d9a303bcbc70fb988958b1`), verifies exact byte size and SHA-256 digest, and stores the model under `%LOCALAPPDATA%\MeetingAssistant\models`. Models are never downloaded silently at startup.
   - Processing device uses the verified **CPU** runtime (`Automatic` / `CPU`). Vulkan GPU acceleration is currently disabled due to an observed native `0xC0000005` initialization crash on the test host.
3. **Optional OpenAI Key for Meeting Reports:**
   - Enter an OpenAI API key in Settings (encrypted via Windows CurrentUser DPAPI in `secrets.dpapi`; blank input preserves an existing key) or set `OPENAI_API_KEY` in the process environment. `.env.example` is a documentation template only; `.env` files are not auto-loaded.
   - OpenAI is called **only** when you explicitly click **Analiz / Rapor** (Analysis / report) on a meeting with a completed canonical transcript. Only compact included transcript text and meeting context are sent—never raw audio.

## Typical Workflow

1. Create a meeting (**Yeni Toplantı**) with microphone, application audio, or both (after obtaining participant consent), or import a `.wav`, `.mp3`, `.m4a`, or `.mp4` file.
2. Transcribe locally on CPU (queued automatically after valid capture/import when a local model is installed, or triggered/retried anytime via **Yerelde transkripsiyon / yeniden dene**). Active local jobs can be cancelled safely.
3. Review timestamped segments, filter or search locally, rename/merge/exclude speakers, and use **Konuşmacı ata** (Assign speaker) to attribute individual segments manually when multiple people shared an audio source.
4. Optionally click **Analiz / Rapor** to generate a grounded Turkish/English OpenAI report draft, inspect source citations, and export stored results locally to **Markdown**, **JSON**, or **WAV** (raw recorded tracks).

## Portable Tests and Docker

`MeetingAssistant.Portable.Tests` (`net10.0`) validates portable domain, localization, audio-integrity, post-processing, report grounding, token-budget, and SQLite logic without WPF, WASAPI, DPAPI, or native Windows Whisper DLLs:

```powershell
dotnet restore src/MeetingAssistant.Portable.Tests/MeetingAssistant.Portable.Tests.csproj --locked-mode
dotnet test src/MeetingAssistant.Portable.Tests/MeetingAssistant.Portable.Tests.csproj -c Release --no-restore
docker compose -p meeting-assistant-dev config --quiet
# When an active Linux Docker engine is already running:
docker compose -p meeting-assistant-dev build portable-tests
docker compose -p meeting-assistant-dev run --rm --no-deps portable-tests
```

Model weights (`models/`, `*.bin`, `*.onnx`, `*.download`), user recordings, databases, and secrets are excluded from Git and Docker build contexts.

## Current Verification Status (Sprint 3.1 — 5 December 2026)

- **Build & Tests:** Release build passes with `0` warnings and `0` errors; **192 Windows** and **99 portable** test executions pass (`0` failed, `0` skipped).
- **Actual Local CPU Inference:** Verified in isolated `tools/InferenceAcceptance` runs with `ggml-base.bin` (`2` threads, `AMD Ryzen 7 5700U`) on public-domain English (`jfk.wav`, `11.0s` in `3.92s`–`4.76s`, RTF `0.36`–`0.43`) and `CC0` Turkish (`tr-tesekkur-ederim-riff.wav`, `" Teşekkür ederim."` in `tr` and `auto` modes) with `0` HTTP calls and `0` `.NET System.Net` starts.
- **Open Gates:** Automatic local speaker diarization (`Sprint 3.2`), representative `small`-model/long-meeting benchmarks (`Sprint 3.2`), persistent AI policy/usage settings (`Sprint 4B`), physical recording/audible playback, authorized live OpenAI evaluation, Linux Docker daemon execution, and clean-machine Windows distribution (`Sprint 6`).

## Documentation Index

- [Requirements (FR & NFR)](MEETING_ASSISTANT_REQUIREMENTS.md) · [Roadmap](MEETING_ASSISTANT_ROADMAP.md) · [Traceability Matrix](docs/REQUIREMENTS_TRACEABILITY_MATRIX.md)
- [System Architecture](docs/architecture.md) · [Current State Audit](docs/CURRENT_STATE_AUDIT.md)
- [Local Transcription](docs/LOCAL_TRANSCRIPTION.md) · [Model Management](docs/MODEL_MANAGEMENT.md) · [Local Diarization & Attribution](docs/LOCAL_DIARIZATION.md) · [Soniox Removal & Migration](docs/SONIOX_REMOVAL_AND_MIGRATION.md)
- [Localization](docs/LOCALIZATION.md) · [Branding](docs/BRANDING.md) · [Docker](docs/DOCKER.md) · [UI Verification Checklist](docs/UI_VERIFICATION_CHECKLIST.md)
- Sprint Reports: [Sprint 1.1](docs/SPRINT_1_1_IMPLEMENTATION_REPORT.md) · [Sprint 2](docs/SPRINT_2_IMPLEMENTATION_REPORT.md) · [Sprint 3 (historical Soniox)](docs/SPRINT_3_IMPLEMENTATION_REPORT.md) · [Sprint 4A](docs/SPRINT_4A_PARALLEL_IMPLEMENTATION_REPORT.md) · [Sprint 3.1](docs/SPRINT_3_1_IMPLEMENTATION_REPORT.md)
