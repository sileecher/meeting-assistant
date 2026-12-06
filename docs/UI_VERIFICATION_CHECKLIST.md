# UI verification checklist

> Current verification (Sprint 3.1, 5 December 2026): Local-first migration on `speakers` above `73bc547`. Release build/publish pass; **192 Windows** and **99 portable** tests pass with zero failures/skips. Catalogs have **378** matching UTF-8 keys. Obsolete Soniox key, live-caption, floating-overlay, and hybrid-room controls are removed/collapsed; local model manager, device/language selectors, and manual per-segment speaker attribution controls are verified in offscreen STA tests. See [Sprint 3.1 implementation report](SPRINT_3_1_IMPLEMENTATION_REPORT.md).

Evidence date: 5 December 2026. A checked automated item is not a claim of
real-device or live-provider testing.

## Automated and inspected

- [x] Release solution build succeeds with .NET 10; zero warnings/errors.
- [x] Original 19 regressions retained; current suites pass 58 Windows and 20 portable executions.
- [x] Actual application startup and empty dashboard inspected.
- [x] Main navigation changes page without replacing session services.
- [x] Setup rejects blank title and missing target application before capture.
- [x] Concurrent setup/import guards and retained recording navigation state.
- [x] Safe recording-close implementation preserved by diff review.
- [x] Saved meeting, transcript, speakers and report loaded from real SQLite.
- [x] Transcript search and report inclusion filtering remain wired.
- [x] History title search/status filtering/date sort implemented locally.
- [x] Tasks use stored reports, searchable locally, without completion states.
- [x] Missing assignee/date displayed as Belirtilmedi.
- [x] Stored report switches languages locally; seven structured sections.
- [x] Evidence IDs/quotes retained; source selection, scrolling and audio command routed.
- [x] Speaker rename, exclude and restore persist through repository operations.
- [x] Speaker merging uses existing repository operation with new confirmation.
- [x] Report failure retains final transcript in existing regression test.
- [x] Missing report key displays a useful warning without submitting a job.
- [x] Existing provider retry, stored-result reuse and import encoding tests pass.
- [x] Existing Markdown export coverage passes; Markdown/JSON/WAV UI commands preserved.
- [x] WPF binding errors absent in presentation integration test.
- [x] All principal views laid out at requested logical window sizes.
- [x] Final actual WPF visual tree rendered offscreen at 100%, 125%, 150% raster scales.
- [x] Offscreen test fixtures are isolated from production storage and labeled.
- [x] No new AI calls in navigation, search, rendering, language switch or exports.
- [x] API key inputs remain PasswordBoxes; DPAPI storage unchanged.

## Manual verification still required

- [ ] Microphone-only, application-only, and dual-channel recording on real devices.
- [ ] Stop and window-close while starting/recording/stopping; confirm recoverable audio.
- [ ] Long recording duration accuracy, silence warnings and device reconnects.
- [ ] Real audio import through native file dialog.
- [ ] Real speaker samples, play/pause/stop, seek, and evidence audio position.
- [ ] Merge confirmation cancel/confirm, followed by report regeneration.
- [ ] Live captions/floating overlay with Soniox credentials.
- [ ] Real Soniox and OpenAI success and service-error workflows.
- [ ] Actual Markdown/JSON save dialogs and exported file inspection.
- [ ] Settings save/relaunch, microphone selection and secure key replacement.
- [ ] Every empty/error state and long multilingual content with screen reader.
- [ ] Keyboard-only traversal, focus, dropdown and tab operation on actual desktop.
- [ ] OS scaling at 100%, 125%, 150%, including moving between monitors.

Desktop automation was stopped when the user stated they were actively using
the PC. These pending checks must not be reported as complete from offscreen
renders or provider test doubles.

## Sprint 1.1 branding/localization/infrastructure

- [x] Original SVG/light/dark/native vector assets and transparent PNG dimensions.
- [x] Seven ICO frames match the compiled executable PE resources byte-for-byte.
- [x] All WPF windows reference the brand icon; sidebar/settings use native artwork.
- [x] Matching nonempty Turkish/English catalog keys and format placeholders.
- [x] Referenced XAML and C# keys resolve in both catalogs.
- [x] Runtime locale switching preserves navigation/filter IDs/unsaved fixture input.
- [x] Preference JSON round-trip, old settings compatibility and safe fallback.
- [x] Write failure retains previous preference and culture.
- [x] Report selection, original speaker/transcript data and fingerprint stay independent.
- [x] Report, batch-Soniox and realtime provider spies remain at zero calls.
- [x] Localized settings/confirmation dialogs rendered offscreen without activating.
- [x] Test harness explicitly suppresses production startup/recovery and uses empty secrets.
- [x] Portable net10.0 source-linked tests pass independently on the Windows host.
- [x] Docker Compose configuration validates; official image manifest verified/pinned.
- [x] Release publish succeeds to an isolated temporary directory; SVG output inspected.
- [ ] Actual Linux Docker image build/run: existing engine is unavailable.
- [ ] Actual taskbar/Alt+Tab/icon-cache appearance and full keyboard/screen reader checks.
- [ ] Language switching during an actual uninterrupted microphone/process recording.

The prior fixture used the production App constructor, which could schedule startup;
this was discovered and fixed in Sprint 1.1. Final tests use a plain test Application
with production startup/recovery suppressed. Existing fixture images are never real
recording or live-provider evidence. See [Sprint 1.1 report](SPRINT_1_1_IMPLEMENTATION_REPORT.md).

## Sprint 2 recording/lifecycle verification

- [x] One capture at a time; duplicate start rejected and concurrent stop disposes once.
- [x] Cancelled/failed initialization releases resources in injected-capture tests.
- [x] Every concurrent writer completion waits for queued samples and closed handles.
- [x] Stop result and pending metadata survive a persistence failure by implementation;
  setup remains blocked and Stop can retry. Actual denied/full-disk UI acceptance is pending below.
- [x] Invalid modes/paths and inactive stop cannot create a running session.
- [x] Silent synthetic WAV accepted; empty, corrupt, truncated, missing and unsupported rejected.
- [x] Sidecar/sample-count/meeting-association checks run before provider upload.
- [x] Interrupted odd trailing PCM sample is salvaged into a new file; original retained.
- [x] Reopened isolated SQLite recovers interrupted audio and preserves existing reports.
- [x] Legacy automatic-report setting cannot authorize analysis; recovery calls no providers.
- [x] Concurrent transcription and ten pending analysis requests do not duplicate calls.
- [x] Optional live-caption stop drains pending persistence and disposes other streams
  even after one disconnect fails (provider double only).
- [x] Policy text on Home/setup discloses automatic configured Soniox batch and explicit OpenAI.
- [x] All 361 bilingual keys/placeholders and resource references match; new Turkish
  characters and runtime recording-message translation are tested.
- [ ] Real microphone/application/dual capture, process isolation and device/target loss.
- [ ] Real repeated stop, close during start/stop/import, persisted restart and denied/full disk.
- [ ] Measure 60-minute timing/drift, real meters, silent audio warnings and buffer pressure.
- [ ] Verify navigation and runtime language changes during an actual recording.
- [ ] Verify installed MP3/M4A/MP4 codecs and native import dialogs; standard PCM/float WAV
  is the currently structurally validated WAV subset.
- [ ] Audible play/pause/stop/seek and speaker samples on real output hardware.
- [ ] Run portable Docker build/tests when the existing Linux engine is available.

No real microphone or computer audio was captured during Sprint 2 automated checks.
Actual foreground interaction remains pending a separately suitable test session.

- [x] Final review regression: microphone-only capture ignores a retained unavailable
  application selection and does not interrupt at the process-watch interval.
  This uses an injected microphone double, not physical device acceptance.

## Sprint 3 transcript, speakers and playback

- [x] ID-based speaker filter, clear filter, search and filler/exclusion controls are local.
- [x] Expanded offscreen presentation test checks filtering and source-text preservation.
- [x] Transcript clicks request the segment's bounded start/end interval.
- [x] Transactional merge rejects self/missing/cross-meeting/filtered targets.
- [x] Repository cancellation leaves relationships untouched; merge retains evidence IDs.
- [x] Rename/exclude/restore/merge reload and report fingerprint changes are tested.
- [x] Injected-output playback tests exercise seek clamps, pause/resume/stop,
  completion, rapid commands, meeting-file switching and failed initialization cleanup.
- [x] 39 current offscreen fixture PNGs, including bilingual dialogs, in
  `artifacts/sprint-3/ui/`; no mouse/keyboard/focus automation was used.
- [ ] Real microphone/application/dual recording and actual timestamp/channel alignment.
- [ ] Audible play/pause/resume/stop/seek, bounded speaker sample and device loss.
- [ ] Actual merge confirmation Cancel/Confirm and persistent restart.
- [ ] Authorized paid TR/EN/mixed Soniox batch and optional live/translation/overlay.
- [ ] Authorized explicit OpenAI evaluation and semantic review; report remains a draft.
- [ ] Actual keyboard/screen reader/OS DPI and clean-machine distribution acceptance.

Use the reproducible manual acceptance checklist in the Sprint 3 report; these
unchecked operations were not performed on the user's active desktop.

## Sprint 3.1 local-first UI and speaker attribution verification

- [x] Obsolete `SonioxKeyBox`, `SonioxStatusLabel`, `UiSonioxV6`, live translation checkbox, floating caption button, active-page live-caption preview, and nonfunctional hybrid-room toggle removed or collapsed.
- [x] `SettingsWindow` Transcription card exposes local Whisper model selector (`base`, `small`, `medium`), installation & storage MB status, explicit Download / Cancel / Delete buttons, download progress bar, processing device (`Automatic` / `CPU`), manual-speaker disclosure, and transcription language (`Automatic`, `Türkçe`, `English`).
- [x] `SettingsWindow` AI Analysis card persists newly entered OpenAI key via CurrentUser DPAPI and preserves existing key when blank (verified in `PresentationIntegrationTests`).
- [x] Meeting Detail header exposes **Transcribe locally / retry** (`TranscribeLocallyCommand`) alongside **Analysis / report**, and Processing card exposes **Cancel** (`CancelProcessingCommand`).
- [x] Transcript tab places manual speaker input (`ManualSpeakerName`) and companion existing-speaker selector (`SelectedManualSpeaker`) in the header row while keeping `TranscriptList` directly inside star-sized `Grid.Row="1"` for full virtualization and scroll routing.
- [x] Offscreen `PresentationIntegrationTests` verifies blank speaker-name warning, per-segment speaker assignment (`Selin`), preserved segment ID and spoken text, `IsReportStale == true`, retained saved report, and `0` external provider calls.
- [x] All **378** `tr-TR` and `en-US` catalog keys, format placeholders, UTF-8 Turkish diacritics, and XAML/C# resource references verified with zero WPF data-binding errors.
- [ ] Interactive desktop model download, progress bar, cancellation, and deletion confirmation walkthrough.
- [ ] Interactive manual per-segment speaker attribution, speaker merge modal Cancel/Confirm, and restart review on physical monitor.
- [ ] Physical WASAPI capture, audible playback/seek, OS-disconnected offline transcription walkthrough, authorized OpenAI report evaluation, keyboard/screen-reader/DPI audit, and clean-machine launch.
*(Note: Historical Soniox live-caption/batch items in earlier sections above are retired/superseded by Sprint 3.1.)*
