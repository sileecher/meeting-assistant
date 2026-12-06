# Sprint 6G — Exhaustive Application QA, Live API Validation & Bug Fixing Report

## A. Executive Summary & Readiness Verdict

**Verdict: CONDITIONAL GO — Live OpenAI Acceptance BLOCKED (API Key Not Present in DPAPI Store)**

All automated engineering, offscreen WPF UI, portable (`--locked-mode`), native Windows, localization, and Release `win-x64` publish gates pass on branch `sprint6g`. Live OpenAI acceptance could **not** be executed because `%LOCALAPPDATA%\MeetingAssistant\secrets.dpapi` does not exist and `OPENAI_API_KEY` is not set in the environment. Zero live/paid API requests were attempted (`$0.00` spent).

## B. OpenAI Model & Credential Pre-Flight Verification

- **Default Model in Source Code (`AppSettings.cs`):** `gpt-5.4-mini`
- **Default API Endpoint:** `https://api.openai.com/v1`
- **Default Token Budgets:** Input `64,000`, Output `8,000`, Context Window `80,000`
- **User `settings.json` (`%LOCALAPPDATA%\MeetingAssistant\settings.json`):** Not present (defaults apply).
- **DPAPI Credential File (`%LOCALAPPDATA%\MeetingAssistant\secrets.dpapi`):** **Not present (`False`)**.
- **Environment `OPENAI_API_KEY`:** **Not set (`False`)**.
- **Live Requests Executed:** `0` (`0` succeeded, `0` failed, `$0.00` estimated cost).

## C. UI Control Inventory & Executed Test Matrix

| Screen | Controls Audited | Verification Mode | Result |
| --- | --- | --- | --- |
| `MainWindow` — Navigation | Record / History / Detail / Tasks / Settings tabs | Offscreen WPF (`PresentationIntegrationTests`, `BrandingIntegrationTests`) | **PASS** |
| `MainWindow` — History | `HistorySearch`, `HistoryStatuses` combo, `OldestFirst` checkbox, `HistoryView` list, empty state | Offscreen WPF + `Sprint5HistoryAndExportTests` | **PASS** |
| `MainWindow` — Detail | `EditTitleBox` + `Meeting.Rename`, `Meeting.Delete` + `ConfirmationDialog`, `Local.Transcribe`, `RunOrRefreshAnalysisCommand`, `ExportMarkdownCommand`, `ExportJsonCommand`, `ExportRecordedWavCommand`, stale banner | Offscreen WPF + `AnalysisCacheIntegrationTests` + `Sprint5HistoryAndExportTests` | **PASS** |
| `MainWindow` — Transcript & Speakers | `TranscriptList`, `TranscriptSearchQuery`, `TranscriptSpeakers`, speaker rename/merge/filter/manual attribution, playback controls | Offscreen WPF + `PlaybackTests` + `CoreEngineTests` | **PASS** |
| `SettingsWindow` | Mic selector, Local Whisper model selector/download/cancel/delete/progress, Auto-diarization toggle/download/cancel/delete/progress, OpenAI API key box, `OpenAiModelBox`, `InputBudgetBox`, `OutputBudgetBox`, `UsageSummaryText`, language selector, sliders, Save/Cancel | Offscreen WPF + `LocalDiarizationTests` + `AnalysisCachePersistenceTests` | **PASS** |
| `FloatingCaptionWindow` | Live caption overlay | Offscreen WPF | **PASS** |
| Live Desktop Foreground / Mic / Loopback / Live OpenAI | Hardware WASAPI capture, audible playback, live OpenAI HTTP call | Not executed (hardware/focus safety + missing DPAPI key) | **BLOCKED / DEFERRED** |

## D. Defects Found & Fixed (Cumulative Sprint 6A + 6G)

- `DEFECT-01` (MEDIUM, Fixed in 6A): Passed `_repository` into `SettingsWindow` so `UsageSummaryText` loads in the running app.
- `DEFECT-02` (MEDIUM, Fixed in 6A): Wired `EditTitleBox` + `Meeting.Rename` button to `RenameSelectedMeetingCommand` in `MainWindow.xaml`.
- `BLOCKER-01` (External): `%LOCALAPPDATA%\MeetingAssistant\secrets.dpapi` is missing; user must save their OpenAI API key in `Settings -> OpenAI API Key -> Save` before live OpenAI QA can run.

## E. Final Automated Verification Results

- **Portable Tests (`MeetingAssistant.Portable.Tests`, Release, `--locked-mode`):** **111 / 111 passed** (`0` failed)
- **Native Windows Tests (`MeetingAssistant.Tests`, Release, incl. Offscreen WPF UI):** **195 / 195 passed** (`0` failed)
- **Release `win-x64` Publish (`artifacts/sprint-6g/publish`):** **28.38 MB** (`38` files), **`0` non-`win-x64` files**
- **Localization Parity:** **397 / 397** matching `tr-TR` / `en-US` keys (`0` diff)
- **`git diff --check`:** exit `0`

## F–N. Remaining Blockers & Next Steps

1. User saves OpenAI API key in `Settings -> OpenAI API Key -> Save` (creates `%LOCALAPPDATA%\MeetingAssistant\secrets.dpapi`).
2. Execute live OpenAI acceptance (user manages budget via OpenAI platform; no arbitrary `$0.50` cap) comparing `gpt-5.4-mini` against current supported low-cost alternatives (such as `gpt-6-luna` / `gpt-5.6-luna` where available) on identical transcripts, preferring lowest supported reasoning effort when quality permits, and recording actual token usage and estimated USD cost.
3. Execute user-controlled live audio recording (mic/loopback/dual-channel) and 30–60 minute endurance soak test.
4. No commits, pushes, or merges performed without explicit authorization.
