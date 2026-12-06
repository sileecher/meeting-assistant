# Changelog

All notable changes to **Meeting Assistant** are documented in this file.

## [1.0.0] - 2026-12-06

### Added
- **Local Offline Transcription (`Whisper.NET 1.9.1`, CPU):** Multilingual `Base` / `Small` / `Medium` GGML model management (`LocalModelManager`) with on-demand SHA-256 verified downloads, cancellation, and confirmed deletion.
- **Mixed-Language Auto-Detection (`WhisperLocalProvider.SplitSpeechRegions`):** Per-region silence segmentation (`>= 400 ms` pauses, `28s` cap) for `auto` mode achieving `WER = 0.000` on `TR→EN`, `EN→TR`, and `TR→EN→TR` fixtures while preserving explicit `tr`/`en` single-pass modes.
- **Local Offline Speaker Diarization (`Sherpa-ONNX 2.0.3`, CPU):** `pyannote-segmentation-3-0.int8.onnx` (MIT) + `3dspeaker_speech_eres2net_sv_en_voxceleb_16k.onnx` (Apache-2.0) with deterministic maximum-overlap alignment (`SpeakerDiarizationAligner`) and graceful fallback to manual speaker attribution.
- **Persistent AI Analysis Cache & Usage Ledger:** `AnalysisIdentity`-keyed SQLite report cache across restarts, `analysis_attempts` ledger recording succeeded and failed billable attempts (input, cached input, output, reasoning tokens) with reproducible pricing snapshots, and `gpt-6-luna` default model (`reasoning_effort = "none"`).
- **Secure Credential Resolution:** Windows DPAPI per-user encryption (`secrets.dpapi`) with deterministic `OPENAI_API_KEY` environment variable and local `.env` fallback (never staged or packaged).
- **Meeting History & Structured Export:** Parameterized SQLite search (title, transcript, speaker names), status/type filtering, ASC/DESC date sorting, inline title renaming, confirmed deletion with path-traversal and reparse-point protection, and `meeting-export-v1` UTF-8 JSON & Markdown export.
- **Bilingual Localization:** Full Turkish (`tr-TR`) and English (`en-US`) UI parity (`399 / 399` matching keys) plus bilingual `README.md` and `README.tr.md`.
- **Windows `x64` Installer:** Bilingual Inno Setup 6 installer (`MeetingAssistant-Setup-1.0.0-win-x64.exe`, `8.85 MB`) with `.NET 10 Desktop Runtime` and VC++ 2015–2022 prerequisite checks and user-data preservation on upgrade/uninstall.

### Fixed
- **AudioPlaybackService AB-BA Deadlock (`DEFECT-HW-01`):** Detached NAudio `WasapiOut` resources under lock and executed `Stop()` / `Dispose()` outside `_lock` to prevent deadlock with `OnPlaybackStopped`.
- **Windows 10 Compatibility (`DEFECT-HW-02`):** Defaulted `SelectedCaptureMode` to `MicOnly` on Windows 10 `< Build 20348` without silently falling back to system-wide audio capture.
- **Audio Buffer LOH Pre-Allocation:** Pre-allocated `List<float>` capacities in `WhisperLocalProvider.ReadAudio` and `SherpaOnnxDiarizer.LoadMono16kFloatSamples` to eliminate repeated `2×` LOH reallocations on 30–60 minute audio.
- **WPF Integration & UIA Defects:** Wired `IMeetingRepository` into `SettingsWindow`, inline `Meeting.Rename` UI, `reportMetadata` in `ExportJson`, `NavigationRadioButton` UIA peer, settings validation, and triple-gated `DiagnosticRenderCapture`.
