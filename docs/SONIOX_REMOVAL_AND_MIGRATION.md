# Soniox Removal, Legacy Data Migration, and Opt-In Soniox Async Amendment

> **Architectural Amendment (Owner-Approved, 17 December 2026):** Local on-device transcription (`Whisper.NET` + `Sherpa-ONNX`) remains the default and works completely offline without any API key. By explicit project-owner decision, a strictly scoped **opt-in Soniox Async** path (`SonioxAsyncClient` + `SonioxAsyncCoordinator`, `https://api.soniox.com/v1`, `stt-async-v6`) is authorized **only for completed audio recordings with per-meeting explicit user consent**. Legacy live WebSocket streaming (`SonioxRealtimeV6Client`), cloud translation, automatic cloud fallback, and the legacy `SonioxApiKey` field inside `secrets.dpapi` remain permanently retired. New opt-in Soniox Async credentials use a separate versioned DPAPI record (`soniox_async_secret.v2.dpapi`).

> Historical status (Sprint 3.1, 5 December 2026): All legacy Soniox batch, WebSocket realtime, translation, configuration, and secret-entry functionality was removed from production code and active runtime configuration. Historical meetings, transcripts, speakers, reports, and OpenAI credentials remain compatible.

## 1. Removed Active Soniox Functionality

| Removed Component / File | Previous Responsibility | Replacement / Disposition |
|---|---|---|
| `src/MeetingAssistant.Core/Providers/SonioxAsyncV6Provider.cs` | Multipart `/v1/files` upload, `/v1/transcriptions` creation (`stt-async-v6`), remote job polling, token fetch, remote job/file deletion | Deleted; replaced by direct local `WhisperLocalProvider` (`IAsyncSttProvider.TranscribeAsync`) |
| `src/MeetingAssistant.Core/Providers/SonioxRealtimeV6Client.cs` | WebSocket `wss://stt-rt.soniox.com/transcribe-websocket` (`stt-rt-v6`), live captions, two-way translation, keepalive | Deleted; no cloud streaming or live translation service remains |
| `src/MeetingAssistant.Core/Providers/IRealtimeTranslationProvider.cs` | Realtime streaming provider interface | Deleted |
| `src/MeetingAssistant.Core/Pipeline/LiveSessionCoordinator.cs` | Dual-stream live session orchestration and provisional/final event dispatch | Deleted |
| `src/MeetingAssistant.Tests/SonioxProviderTests.cs` & `LiveTranscriptionTests.cs` | 16 cloud-specific HTTP/WebSocket unit and coordinator test executions (plus 10 cloud-specific pipeline/parser tests in `CoreEngineTests` and `MeetingPipelineTests`) | Deleted; replaced by 31 local transcription, model manager, runtime, manual attribution, and legacy migration test executions |
| `AppSettings` (`SonioxApiBaseUrl`, `SonioxRealtimeEndpoint`) & `.env.example` / `compose.yaml` `SONIOX_API_KEY` | Cloud endpoints and environment variable fallback | Removed from `AppSettings`, `DpapiSecretStore`, `.env.example`, and `compose.yaml` |
| `SettingsWindow` (`SonioxKeyBox`, `SonioxStatusLabel`, `UiSonioxV6`) & `MainWindow` live-caption / floating-caption / hybrid-room controls | Cloud key entry and live streaming UI | Removed or collapsed; replaced by local Whisper model manager, device selector (`Automatic` / `CPU`), transcription language selector, and manual speaker attribution controls |
| `en-US.json` / `tr-TR.json` Soniox messages | Soniox error envelopes, badges, and consent/policy wording | Replaced by local-first privacy/policy wording and `Local.*` keys (zero `"Soniox"` occurrences in either catalog) |

## 2. Intentional Remaining Historical / Compatibility References

No active cloud transcription path remains. The following references are intentionally preserved for backward database/settings compatibility and historical audit records:

1. **`DpapiSecretStore.cs` (`TryGetProperty("SonioxApiKey", out _)`)**: Performs targeted one-way migration of existing `secrets.dpapi` files. When an older encrypted JSON payload contains `"SonioxApiKey"`, `DpapiSecretStore.Load()` re-saves `new ApiSecrets(openAi)` using atomic `.tmp` replacement and `CryptographicOperations.ZeroMemory(plain)`, removing the obsolete property **without reading or logging its value** while preserving `OpenAiApiKey`.
2. **`DomainModels.cs` (`ExternalTrackJobRef`, `MeetingRecord.ExternalJobsJson`, `MeetingRecord.LiveTranslationEnabled`, `AsyncSttTranscriptResult.ExternalJobId`) & `SqliteMeetingRepository`**: Preserved so existing SQLite `meetings`, `stt_track_results`, `transcript_segments` (`Realtime` and `AsyncRefined`), and `segment_translations` rows deserialize cleanly without destructive schema drops or data loss.
3. **`FloatingCaptionWindow.xaml(.cs)` and dormant `LiveTranslationEnabled` / `LocalMultiSpeaker` properties**: Unreachable from active user controls; retained only as harmless local WPF/model scaffolding so existing icon/XAML resource checks and legacy JSON deserialization remain non-breaking.
4. **Test fixtures (`CoreEngineTests.cs` line 213 `Provider = "soniox_rt_v6"`, `MeetingPipelineTests.cs` `SttProvider = "soniox_v6"`, `LocalTranscriptionTests.cs` synthetic secret/settings migration fixtures)**: Verify that legacy Soniox-era rows, settings JSON, and DPAPI files migrate and load safely without retranscription or remote calls.
5. **Historical documentation (`docs/SPRINT_1_1_IMPLEMENTATION_REPORT.md`, `docs/SPRINT_2_IMPLEMENTATION_REPORT.md`, `docs/SPRINT_3_IMPLEMENTATION_REPORT.md`, and historical sections of `docs/CURRENT_STATE_AUDIT.md`)**: Retained as immutable historical sprint records and explicitly marked superseded by Sprint 3.1 where applicable.

## 3. Legacy Meeting Migration Guarantees

- **Completed Soniox-era meetings** (`TranscriptSource = AsyncRefined`, `Status = Completed` or `TranscriptReady`): Retain their original audio files, canonical segments, segment IDs, speaker names, exclusion states, `segment_translations`, `ExternalJobsJson`, `SttProvider` (`"soniox_v6"`), and saved `meeting_reports`. Opening, editing speakers, exporting, or requesting OpenAI analysis **never** triggers automatic retranscription.
- **Incomplete Soniox-era jobs** (`Status` in `Encoding`, `Transcribing`, or `Summarizing` without `AsyncRefined` transcript): `RecoverPendingJobsAsync()` transitions the meeting locally to `Recorded` with **zero** network requests (never contacting Soniox to poll or delete historical remote IDs) and preserves `ExternalJobsJson`. When valid local audio exists on disk, the user can explicitly click **Transcribe locally / retry** (`TranscribeLocallyCommand`) to complete transcription locally with `WhisperLocalProvider`.
- **Legacy `settings.json`**: Unknown legacy JSON properties (`SonioxApiBaseUrl`, `SonioxRealtimeEndpoint`) are ignored safely by `System.Text.Json` during `AppSettings.LoadOrDefault`, preserving `LocalUserDisplayName`, `OpenAiReportModel`, `ApplicationLanguage`, and audio settings.
