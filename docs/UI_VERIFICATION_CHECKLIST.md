# UI verification checklist

Evidence date: 5 December 2026. A checked automated item is not a claim of
real-device or live-provider testing.

## Automated and inspected

- [x] Release solution build succeeds with .NET 10; zero warnings/errors.
- [x] Original 19 regressions retained; current suites pass 32 Windows and 10 portable executions.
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
