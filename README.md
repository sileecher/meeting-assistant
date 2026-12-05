# Meeting Assistant

<img src="src/MeetingAssistant.Wpf/Assets/Branding/logo-light.svg" width="72" alt="Meeting Assistant original logo">

A native Windows desktop application for recording or importing meetings,
transcribing speech with Soniox, reviewing speaker-labeled transcripts and creating
structured Turkish/English OpenAI report drafts. Meetings, source audio and reports
are stored locally; audio/text processing uses the configured external providers.

The application is implemented in C#/.NET 10, WPF/XAML and MVVM with SQLite WAL,
WASAPI/process loopback and Windows Media Foundation. Continue developing the
existing solution and services; no browser frontend or local speech recognition
runtime is required.

## Build and run

Prerequisites: a Windows installation compatible with the chosen .NET 10 runtime,
.NET 10 SDK for source builds, Windows audio devices/codecs and Media Foundation.
Process-isolated loopback requires a Windows build satisfying the code's 20348+
capability check. On older builds, the application warns when using system-audio
fallback, which can include audio from other applications. Clean-machine OS/runtime
and distribution acceptance is still pending; build success is not certification
for every Windows version.

From the repository root in PowerShell:

```powershell
dotnet build MeetingAssistant.sln -c Release
dotnet test MeetingAssistant.sln -c Release
dotnet run --project src/MeetingAssistant.Wpf/MeetingAssistant.Wpf.csproj -c Release
```

`Start-MeetingAssistant.cmd` is the existing source launcher: it builds WPF and
starts the executable. It needs .NET 10 accessible through its conventional user
SDK location or PATH, and a discoverable .NET 10 desktop runtime. The audit's global
default SDK was 8.0.418, so these session-local settings were used:

```powershell
$env:PATH = "$env:LOCALAPPDATA\MeetingAssistant\dotnet;$env:PATH"
$env:DOTNET_ROOT_X64 = "$env:LOCALAPPDATA\MeetingAssistant\dotnet"
dotnet --version
```

That already-installed local SDK is 10.0.404; this path is environment-specific,
not a required deployment layout. No installer/published distribution has yet
been verified on a clean Windows profile.

## Application language and branding

Open Settings and choose Application Language under Appearance and Language
(Turkish: G?r?n?m ve Dil / Uygulama Dili). T?rk?e and English apply immediately,
persist in existing settings and safely default to Turkish for older/invalid preferences.
Switching preserves navigation, input, fixture active state and stored meeting/report
content, and makes no Soniox/OpenAI request. UI language is independent of speech,
live translation and the report-language selector. Actual switching during a real
recording remains a manual verification gate.

The original vector mark appears in sidebar/settings and every window uses the
embedded Windows icon. All seven executable icon frames are verified; actual
taskbar/Alt+Tab and icon-cache appearance require a manual session. See
[branding](docs/BRANDING.md) and [localization](docs/LOCALIZATION.md).

## Configure providers

Open **Ayarlar** (Settings), then **Ayarları düzenle** (Edit settings) to configure
microphone options and API keys. Keys are masked and saved using Windows DPAPI
CurrentUser protection. Blank key fields preserve existing keys; there is no
explicit clear-key action today. Soniox is used for transcription and optional
live translation; OpenAI is used for meeting report analysis. Settings displays
the configured OpenAI model, default `gpt-5.4-mini`; actual account/model access
must be verified separately.

The secret store also reads process environment variables `SONIOX_API_KEY` and
`OPENAI_API_KEY` when no stored key is available. `.env.example` is a template;
the application does **not** load `.env` files. Its example `MAX_MEETING_MINUTES`
and `MIN_SPEAKER_TOTAL_SEC` variables are not current environment overrides.
Use the existing settings UI/settings.json for implemented runtime configuration.
No API keys are needed for local recording; Soniox access is needed for final
transcription, and OpenAI access for new reports. Live acceptance also requires
working network/quota and an authorized account; it was not performed in the audit.

## Typical workflow

1. Choose **Yeni Toplantı** (New meeting) or upload supported WAV/MP3/M4A/MP4 media.
2. Enter a title and select microphone, application audio, or both. Select a target
   application when required, and obtain participants' consent before recording.
   Browser process capture may include other tabs; system fallback is broader.
3. Start recording, inspect measured levels and finish the meeting safely. Navigation
   preserves the active session; another meeting detail cannot load during capture.
4. Let Soniox prepare the final transcript, then review timestamps, speaker labels,
   names and report exclusions. Labels do not automatically identify real people.
5. Request **Analiz / Rapor** (Analysis/report) for an OpenAI bilingual draft. The
   existing **automatic report** setting defaults to enabled and may run after
   transcription; pending-job recovery may resume billable work after restart.
   Choose manual mode if review must precede analysis.
6. Inspect structured report sections and source quotations. Reports are drafts;
   quote matching does not prove semantic correctness. Missing assignee/date values
   remain unspecified. Changed transcript/speaker input can make a report stale.
7. Reopen results from history or local tasks and export Markdown or JSON. Report
   language switching, local search and stored-result export do not call OpenAI.

Existing optional functionality includes live captions/translation, floating
captions, glossary context, hybrid-room mode, side-by-side bilingual review and
WAV wrapping of raw recorded tracks. Tasks are read-only extracted items; no
persistent completion, meeting deletion or full transcript text editor is claimed.

## Storage, privacy and costs

Default local storage is `%LOCALAPPDATA%/MeetingAssistant`:

- `meetings.db` and SQLite WAL/SHM files: metadata, canonical transcripts, speakers,
  track results and versioned report JSON.
- `recordings/<meeting-id>/`: recorded PCM/metadata and encoded media.
- `settings.json`: application settings.
- `secrets.dpapi`: encrypted provider keys for the current Windows user.

Audio/database/settings files are not encrypted by the application. There is no
automated retention/deletion or tested interactive storage relocation workflow.
Soniox receives audio; OpenAI receives included transcript text/context. Obtain
informed consent and review provider/account data policies for the intended use.
No policy guarantee follows merely from a request flag.

Soniox audio/stream billing and OpenAI text-token billing are separate. Optional
live plus batch processing and dual tracks can increase audio submissions. Existing
analysis reuses the latest matching input/model report and prevents duplicate
scheduling by design. Configurable token limits, returned usage/cost persistence,
prompt-version cache identity and oversized-input controls still require Sprint 4.
No actual token consumption or provider prices were measured in this audit.

## Verification status

As of 5 December 2026: Release build passes with zero warnings/errors; all **19 original regressions are preserved**; **32 Windows tests and 10 portable
assembly cases pass** (42 executions, with ten shared cases checked in both assemblies) on the audit Windows/.NET 10 environment. Tests include real
temporary SQLite, synthetic PCM/Media Foundation conversion, controlled providers
and an offscreen WPF fixture. They do not certify real microphones/process capture,
paid API model availability, semantic accuracy, native dialogs or real monitor DPI.
The PC is actively used. Final fixtures suppress production startup/recovery, use
empty secrets and counting/failing providers, and render non-activating windows
offscreen. The earlier App-constructor test isolation defect was corrected in
Sprint 1.1. No real recording, paid provider verification or interactive shell check
is claimed by those fixtures.

Optional offscreen fixture images can be regenerated by setting
`MEETING_ASSISTANT_UI_ARTIFACTS` to an absolute directory before running the
presentation test. Existing [images](docs/screenshots/README.md) are labeled fixtures,
not live meeting evidence. `MEETING_ASSISTANT_BINDING_LOG` enables opt-in WPF
binding diagnostics when launching the app; logs may include meeting context.

## Project documentation

- [Requirements and priorities](MEETING_ASSISTANT_REQUIREMENTS.md): 79 functional,
  35 non-functional requirements (previous baseline 69/24) with acceptance criteria and explicit statuses.
- [Roadmap](MEETING_ASSISTANT_ROADMAP.md): S0-S6 with corrective Sprint 1.1, reuse/remaining work, dependencies
  and acceptance gates; conditional academic target of 18 December 2026.
- [Architecture](docs/architecture.md): actual service boundaries and five diagrams.
- [Current-state audit](docs/CURRENT_STATE_AUDIT.md): evidence, technical debt,
  provider/token findings and proposed oversized-input strategy.
- [Traceability](docs/REQUIREMENTS_TRACEABILITY_MATRIX.md): every requirement mapped
  to current components, tests, missing scenarios and target sprint.
- [UI design system](docs/UI_DESIGN_SYSTEM.md), [UI implementation record](docs/UI_IMPLEMENTATION_REPORT.md)
  and [manual verification checklist](docs/UI_VERIFICATION_CHECKLIST.md).

Sprint 1.1 delivers original branding, bilingual localization and portable development
tests; Linux Docker execution and manual S1/shell/device gates remain open.
The next execution gate is the remaining S1 desktop usability/accessibility review;
the recommended next production implementation work is S2 real recording/lifecycle
stabilization. Arrange authorized provider/test-device access early, then complete
the bounded and measured analysis path before final integration/distribution.

## Portable tests and Docker

The native WPF/audio application stays on Windows. A test-only net10.0 project
links the actual portable model/post-processing/validator/export/SQLite/settings/
localization source. It introduces no separate backend and no network provider.

```powershell
dotnet test src/MeetingAssistant.Portable.Tests/MeetingAssistant.Portable.Tests.csproj -c Release
docker compose -p meeting-assistant-dev config --quiet
# Only when the existing Linux Docker engine is already available:
docker compose -p meeting-assistant-dev build portable-tests
docker compose -p meeting-assistant-dev run --rm --no-deps portable-tests
```

The official SDK image is pinned, restore is locked and the context is deny-by-default.
Tests run non-root/offline with a read-only filesystem, temporary storage and resource
limits. No keys, user recordings, transcripts or SQLite files enter the image.
Docker CLI/Compose configuration and the registry manifest were verified; the engine
is unavailable, so actual image build/Linux test execution remain pending. Docker
Desktop/WSL and unrelated containers were not restarted or modified.

See [Docker workflow](docs/DOCKER.md), [Sprint 1.1 implementation report](docs/SPRINT_1_1_IMPLEMENTATION_REPORT.md)
and [bilingual offscreen renders](docs/screenshots/sprint-1-1/README.md).
